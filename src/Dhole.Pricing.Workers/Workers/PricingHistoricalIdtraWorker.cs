using Dhole.Pricing.Persistence.Repositories;
using Dhole.Pricing.Application.Abstractions.Services;
using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Pricing.Domain.Rates.Entities;
using CustomCodeFramework.Messaging.Outbox;
using CustomCodeFramework.Workers.Abstractions;
using Dhole.Pricing.Application.Abstractions.Messaging;
using Dhole.Pricing.Application.Features.Rates.SetRateStatus;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Worker.Workers;

/// <summary>Idempotent historical import and explicit-IDTRA reconciliation; no mutation of Pricing records.</summary>
internal sealed class PricingHistoricalIdtraWorker(
    ServiceDbContext db,
    IIntegrationEventOutboxWriter outbox,
    IConfiguration configuration,
    ILogger<PricingHistoricalIdtraWorker> logger, IPricingConfigCatalogClient? catalog = null) : IBackgroundWorker
{
    public string Name => "pricing.historical-idtra";
    public async Task ExecuteAsync(IWorkerExecutionContext context, CancellationToken ct)
    {
        await RecoverMissingAcceptanceAsync(ct);
        await RecoverLinkedRevisionsAsync(ct);
        if (!configuration.GetValue("Pricing:HistoricalIdtra:Enabled", true)) return;
        // Do not fabricate a commercial acceptance date or associate an ambiguous
        // legacy identifier. Surface excluded records in the migration log.
        const int batch = 100;
        var queued = 0; var skipped = 0; var alreadyQueued = 0;
        for (var offset = 0; ; offset += batch)
        {
            var rates = await db.RateHeaders.AsNoTracking()
                .Where(r => !r.IsDeleted && !r.OperationalIdtraOverride && r.IdtraNumber != null && r.IdtraNumber != "" &&
                    ((r.ConfirmedOperationsIdtras == null || r.ConfirmedOperationsIdtras == "") || r.QuoNumber == "QUO-00000-000722"))
                .OrderBy(r => r.Id).Skip(offset).Take(batch).Select(r => r.Id).ToListAsync(ct);
            if (rates.Count == 0) break;
            foreach (var rateId in rates)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                    {
                        db.ChangeTracker.Clear();
                        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                        var key = "historical-idtra:" + rateId.ToString("N");
                        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
                        await db.Database.SqlQueryRaw<Guid>("SELECT id AS \"Value\" FROM pricing.\"RateHeaders\" WHERE id = {0} FOR UPDATE", rateId).ToArrayAsync(ct);
                        var rate = await db.RateHeaders.AsNoTracking()
                            .Include(r => r.RateDetails).Include(r => r.RateContainers).Include(r => r.RateServices)
                            .AsSplitQuery().SingleOrDefaultAsync(r => r.Id == rateId && !r.IsDeleted && !r.OperationalIdtraOverride, ct);
                        if (rate is null || rate.Status != RateStatus.AcceptedByClient || rate.AcceptedAtUtc is null ||
                            rate.AcceptedAtUtc.Value.Year < 2000 ||
                            !AcceptedQuoteSnapshot.TryReadHistoricalIdtras(rate.IdtraNumber, out var idtras) ||
                            string.IsNullOrWhiteSpace(rate.QuoNumber))
                        {
                            await transaction.CommitAsync(ct);
                            return -1;
                        }
                        // Another worker or a manual link may have completed the binding.
                        if (!string.IsNullOrWhiteSpace(rate.ConfirmedOperationsIdtras) &&
                            !(rate.QuoNumber == "QUO-00000-000722" && idtras.Length == 1 && idtras[0] == "IDTRA999.12950"))
                        {
                            await transaction.CommitAsync(ct);
                            return 0;
                        }
                        var alternatives = await db.Database.SqlQueryRaw<Guid>(
                            """
                            SELECT parent_rate_id AS "Value" FROM pricing.rate_quote_alternatives
                            WHERE rate_id = {0} AND status = 'Selected'
                            """, rate.Id).ToArrayAsync(ct);
                        var groupMembership = await db.Database.SqlQueryRaw<Guid>(
                            """
                            SELECT parent_rate_id AS "Value" FROM pricing.rate_quote_alternatives WHERE rate_id = {0}
                            """, rate.Id).ToArrayAsync(ct);
                        if (groupMembership.Length > 0 && (groupMembership.Length != 1 || alternatives.Length != 1))
                        {
                            await transaction.CommitAsync(ct);
                            return -1;
                        }
                        var parent = alternatives.Length == 1 ? alternatives[0] : rate.Id;
                        var inserted = 0;
                        (string? Origin, string? Destination)? resolvedCountries = null;
                        Guid? verifiedActor = null;
                        var verifiedRevision = false;
                        foreach (var idtra in idtras)
                        {
                            // One explicitly identified reconciliation: read only the exact
                            // accepted option and its completed, pre-acceptance seller requests.
                            // Preserve the regular historical replay for all other quotations.
                            Guid[]? recoveredDocuments = null;
                            var recovery = idtras.Length == 1 && idtra == "IDTRA999.12950" &&
                                rate.QuoNumber == "QUO-00000-000722";
                            if (recovery)
                            {
                                var payloads = await db.RateRequests.AsNoTracking()
                                    .Where(x => x.RateId == rate.Id && x.Status == RateRequestStatus.Completed &&
                                        x.CompletedAtUtc != null && x.CompletedAtUtc <= rate.AcceptedAtUtc &&
                                        (x.PreparedRevisionNumber == null || x.PreparedRevisionNumber == rate.RevisionNumber))
                                    .Select(x => x.PayloadJson).ToArrayAsync(ct);
                                recoveredDocuments = AcceptedQuoteDocumentReferences.GatherReferences(
                                    rate.FinalBackupStorageIds, payloads).Select(x => x.Id).ToArray();
                            }
                            if (!recovery)
                            {
                                var originalKey = $"quote-accepted:{rate.Id:D}:{rate.RevisionNumber}:{idtra}";
                                var originalCandidates = await db.OutboxMessages.AsNoTracking()
                                    .Where(m => m.EventName == "pricing.quote.accepted.v1" && m.SourceService == "DholePricingService" &&
                                        m.CorrelationId == originalKey).ToArrayAsync(ct);
                                if (originalCandidates.Length > 0)
                                {
                                    if (originalCandidates.Length != 1)
                                    {
                                        logger.LogWarning("Assigned IDTRA recovery requires unique original evidence for rate {RateId}, IDTRA {Idtra}", rate.Id, idtra);
                                        continue;
                                    }
                                    var original = originalCandidates[0];
                                    if (original.Status == OutboxMessageStatus.Pending) continue;
                                    using var payload = JsonDocument.Parse(original.PayloadJson);
                                    var mismatch = AcceptanceRecoveryEvidence.Mismatch(payload.RootElement, rate.Id, parent,
                                        rate.QuoNumber, rate.RevisionNumber, rate.AcceptedAtUtc.Value, rate.ClientAccountId);
                                    if (mismatch is not null ||
                                        !payload.RootElement.TryGetProperty("historicalIdtra", out var assigned) ||
                                        assigned.ValueKind != JsonValueKind.String || assigned.GetString() != idtra)
                                    {
                                        logger.LogWarning("Assigned IDTRA recovery evidence mismatch for QUO {QuoteNumber}, rate {RateId}, event {EventId}, field {Field}",
                                            rate.QuoNumber, rate.Id, original.EventId, mismatch ?? "historicalIdtra");
                                        continue;
                                    }
                                    if (await QueueOriginalAcceptanceAsync(original, ct)) inserted++;
                                    continue;
                                }
                            }
                            if (!verifiedRevision)
                            {
                                verifiedActor = await FindAuditedAcceptanceActorAsync(rate, ct);
                                verifiedRevision = true;
                            }
                            if (verifiedActor is not Guid actor)
                            {
                                logger.LogWarning("Historical IDTRA review required for rate {RateId}: no unique acceptance audit matches revision {Revision}",
                                    rate.Id, rate.RevisionNumber);
                                continue;
                            }
                            var eventKey = (recovery ? "historical-idtra-document-recovery-v3:" : "historical-idtra-reconciliation-v2:")
                                + rate.Id.ToString("N") + ":" + idtra;
                            if (await db.OutboxMessages.AnyAsync(x => x.EventName == "pricing.quote.accepted.v1" &&
                                x.CorrelationId == eventKey, ct)) continue;
                            resolvedCountries ??= await AcceptedQuoteSnapshot.ResolveRoadCountriesAsync(rate, catalog, ct);
                            var countries = resolvedCountries.Value;
                            await outbox.WriteAsync("pricing.quote.accepted.v1", "pricing.quote.accepted.v1",
                                AcceptedQuoteSnapshot.Build(rate, parent, null, actor, idtra, idtras,
                                     recoveredDocumentStorageIds: recoveredDocuments,
                                     originCountryCode: countries.Origin, destinationCountryCode: countries.Destination,
                            costReferences: await AcceptedQuoteSnapshot.LoadCostReferencesAsync(rate, new CostRepository(db), ct)), eventKey, ct);
                            inserted++;
                        }
                        await db.SaveChangesAsync(ct);
                        await transaction.CommitAsync(ct);
                        return inserted;
                    });
                    if (result > 0) queued += result;
                    else if (result == 0) alreadyQueued++;
                    else
                    {
                        skipped++;
                        logger.LogWarning("Historical IDTRA review required for invalid or ambiguous acceptance evidence {RateId}", rateId);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception error)
                {
                    skipped++;
                    logger.LogError(error, "Historical IDTRA enqueue failed for rate {RateId}; next scan will retry", rateId);
                }
                finally { db.ChangeTracker.Clear(); }
            }
            if (rates.Count < batch) break;
        }
        logger.LogInformation("Historical IDTRA scan: queued={Queued}; already queued={Existing}; review={Review}", queued, alreadyQueued, skipped);
    }

    // Reconcile accepted quotations with no Operations confirmation from the
    // original durable acceptance payload, not the last editor/current quote.
    // Intentional operational unlinks/overrides are never automatically revived.
    private async Task RecoverMissingAcceptanceAsync(CancellationToken ct)
    {
        const string eventName = "pricing.quote.accepted.v1";
        const int batch = 100;
        for (var offset = 0; ; offset += batch)
        {
            var ids = await db.RateHeaders.AsNoTracking().Where(r => !r.IsDeleted &&
                r.Status == RateStatus.AcceptedByClient && r.AcceptedAtUtc != null &&
                !r.OperationalIdtraOverride && (r.IdtraNumber == null || r.IdtraNumber == "") &&
                (r.ConfirmedOperationsIdtras == null || r.ConfirmedOperationsIdtras == ""))
                .OrderBy(r => r.Id).Skip(offset).Take(batch).Select(r => r.Id).ToArrayAsync(ct);
            if (ids.Length == 0) break;
            foreach (var rateId in ids)
            {
                try
                {
                    await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                    {
                        db.ChangeTracker.Clear();
                        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                        var key = "acceptance-recovery:" + rateId.ToString("N");
                        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
                        // Serialize with explicit reservation/link changes on the same rate.
                        await db.Database.SqlQueryRaw<Guid>("SELECT id AS \"Value\" FROM pricing.\"RateHeaders\" WHERE id = {0} FOR UPDATE", rateId).ToArrayAsync(ct);
                        var rate = await db.RateHeaders.AsNoTracking().SingleOrDefaultAsync(r => r.Id == rateId && !r.IsDeleted &&
                            r.Status == RateStatus.AcceptedByClient && r.AcceptedAtUtc != null && !r.OperationalIdtraOverride &&
                            (r.IdtraNumber == null || r.IdtraNumber == "") &&
                            (r.ConfirmedOperationsIdtras == null || r.ConfirmedOperationsIdtras == ""), ct);
                        if (rate is null) { await tx.CommitAsync(ct); return; }
                        var memberships = await db.Database.SqlQueryRaw<Guid>(
                            """SELECT parent_rate_id AS "Value" FROM pricing.rate_quote_alternatives WHERE rate_id = {0}""",
                            rateId).ToArrayAsync(ct);
                        var selected = await db.Database.SqlQueryRaw<Guid>(
                            """SELECT parent_rate_id AS "Value" FROM pricing.rate_quote_alternatives WHERE rate_id = {0} AND status = 'Selected'""",
                            rateId).ToArrayAsync(ct);
                        if (memberships.Length > 0 && (memberships.Length != 1 || selected.Length != 1))
                        {
                            logger.LogWarning("Acceptance recovery rejected unselected/ambiguous alternative for QUO {QuoteNumber}, rate {RateId}", rate.QuoNumber, rateId);
                            await tx.CommitAsync(ct); return;
                        }
                        var quoteId = selected.Length == 1 ? selected[0] : rateId;
                        // Earlier revisions can share the immutable first acceptance
                        // date. Only the current revision's evidence may be replayed.
                        var originalKey = $"quote-accepted:{rateId:D}:{rate.RevisionNumber}";
                        var candidates = await db.OutboxMessages.AsNoTracking().Where(m => m.EventName == eventName &&
                            m.SourceService == "DholePricingService" && m.CorrelationId == originalKey)
                            .ToArrayAsync(ct);
                        if (candidates.Length == 0)
                        {
                            // An accepted rate can predate the durable opening contract.
                            // Rebuild only from a unique committed acceptance audit whose
                            // snapshot still matches this exact persisted commercial revision.
                            await RebuildMissingAcceptanceAsync(rateId, quoteId, originalKey, ct);
                            await tx.CommitAsync(ct);
                            return;
                        }
                        if (candidates.Length != 1)
                        {
                            logger.LogWarning("Acceptance recovery requires unique original evidence for QUO {QuoteNumber}, rate {RateId}, revision {Revision}; candidates={Count}", rate.QuoNumber, rateId, rate.RevisionNumber, candidates.Length);
                            await tx.CommitAsync(ct); return;
                        }
                        var original = candidates[0];
                        if (original.Status == OutboxMessageStatus.Pending) { await tx.CommitAsync(ct); return; }
                        using var payload = JsonDocument.Parse(original.PayloadJson);
                        var mismatch = AcceptanceRecoveryEvidence.Mismatch(payload.RootElement, rateId, quoteId,
                            rate.QuoNumber, rate.RevisionNumber, rate.AcceptedAtUtc.Value, rate.ClientAccountId);
                        if (mismatch is not null)
                        {
                            logger.LogWarning("Acceptance recovery evidence mismatch for QUO {QuoteNumber}, rate {RateId}, event {EventId}, field {Field}",
                                rate.QuoNumber, rateId, original.EventId, mismatch);
                            await tx.CommitAsync(ct); return;
                        }
                        // Legacy revisions can contain a reservation that is absent
                        // from the current header. Never publish a new-allocation
                        // event if any prior persisted revision has an IDTRA.
                        var priorAssignments = await db.Set<RateRevision>().AsNoTracking()
                            .Where(r => r.RateHeaderId == rateId && r.IdtraNumber != null && r.IdtraNumber != "")
                            .Select(r => new { r.QuoNumber, r.IdtraNumber }).ToArrayAsync(ct);
                        if (priorAssignments.Length > 0)
                        {
                            string[]? reserved = null;
                            foreach (var prior in priorAssignments)
                            {
                                if (prior.QuoNumber != rate.QuoNumber ||
                                    !AcceptedQuoteSnapshot.TryReadHistoricalIdtras(prior.IdtraNumber, out var previous) ||
                                    (reserved is not null && !reserved.SequenceEqual(previous)))
                                {
                                    logger.LogWarning("Acceptance recovery reservation conflict for QUO {QuoteNumber}, rate {RateId}; automatic allocation suppressed",
                                        rate.QuoNumber, rateId);
                                    await tx.CommitAsync(ct); return;
                                }
                                reserved = previous;
                            }
                            foreach (var idtra in reserved!)
                            {
                                var reservedPayload = JsonNode.Parse(original.PayloadJson)!.AsObject();
                                reservedPayload["historicalIdtra"] = idtra;
                                reservedPayload["historicalIdtras"] = JsonSerializer.SerializeToNode(reserved);
                                await QueueOriginalAcceptanceAsync(original, ct, reservedPayload.ToJsonString(), idtra);
                            }
                        }
                        else if (!await QueueOriginalAcceptanceAsync(original, ct))
                        { await tx.CommitAsync(ct); return; }
                        await db.SaveChangesAsync(ct);
                        await tx.CommitAsync(ct);
                        logger.LogInformation("Recovery queued for QUO {QuoteNumber} from acceptance event {OriginalEventId}", rate.QuoNumber, original.EventId);
                    });
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                { logger.LogError(ex, "Acceptance recovery failed for {RateId}; next scan will retry", rateId); }
                finally { db.ChangeTracker.Clear(); }
            }
            if (ids.Length < batch) break;
        }
    }

    private async Task RebuildMissingAcceptanceAsync(Guid rateId, Guid quoteId, string correlation, CancellationToken ct)
    {
        if (await db.Set<RateRevision>().AsNoTracking().AnyAsync(r => r.RateHeaderId == rateId &&
            r.IdtraNumber != null && r.IdtraNumber.Trim() != "", ct))
            return; // Never allocate over a historical reservation.
        var rate = await db.RateHeaders.AsNoTracking()
            .Include(r => r.RateDetails).Include(r => r.RateContainers).Include(r => r.RateServices)
            .AsSplitQuery().SingleAsync(r => r.Id == rateId, ct);
        var actor = await FindAuditedAcceptanceActorAsync(rate, ct);
        if (actor is null || string.IsNullOrWhiteSpace(rate.QuoNumber))
        {
            logger.LogWarning("Cannot reconstruct missing acceptance for {RateId}: unique matching acceptance audit required", rateId);
            return;
        }
        var countries = await AcceptedQuoteSnapshot.ResolveRoadCountriesAsync(rate, catalog, ct);
        await outbox.WriteAsync("pricing.quote.accepted.v1", "pricing.quote.accepted.v1",
            AcceptedQuoteSnapshot.Build(rate, quoteId, actor,
                originCountryCode: countries.Origin, destinationCountryCode: countries.Destination,
                            costReferences: await AcceptedQuoteSnapshot.LoadCostReferencesAsync(rate, new CostRepository(db), ct)),
            correlation, ct);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Reconstructed missing acceptance from committed audit for QUO {QuoteNumber}", rate.QuoNumber);
    }

    private async Task<Guid?> FindAuditedAcceptanceActorAsync(RateHeader rate, CancellationToken ct)
    {
        var audits = await db.Database.SqlQueryRaw<string>(
            """
            SELECT payload_json::text AS "Value" FROM pricing.outbox_messages
            WHERE event_name = 'audit.event.registered' AND source_service = 'DholePricingService'
              AND payload_json ->> 'entityId' = {0}
            """, rate.Id.ToString("D")).ToArrayAsync(ct);
        var current = JsonSerializer.SerializeToNode(
            Dhole.Pricing.Application.Auditing.PricingAuditSnapshots.From(rate),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var actors = audits.Select(a => AcceptanceRecoveryEvidence.ReconstructionActor(a, current))
            .Where(a => a.HasValue).ToArray();
        return actors is [var actor] ? actor : null;
    }

    private async Task RecoverLinkedRevisionsAsync(CancellationToken ct)
    {
        const string eventName = "pricing.quote.accepted.v1";
        const string prefix = "linked-acceptance-recovery-v2:";
        const int batch = 100;
        for (var offset = 0; ; offset += batch)
        {
            var ids = await db.RateHeaders.AsNoTracking().Where(rate => !rate.IsDeleted &&
                (rate.Status == RateStatus.AcceptedByClient && !rate.PendingReapproval && !rate.RequiredApproval || rate.PendingReapproval) &&
                rate.AcceptedAtUtc != null && rate.RevisionNumber > 1 &&
                (rate.OperationalIdtraOverride ? rate.OperationalIdtraNumber != null && rate.OperationalIdtraNumber != "" :
                    (rate.ConfirmedOperationsIdtras != null && rate.ConfirmedOperationsIdtras != "") ||
                    (rate.IdtraNumber != null && rate.IdtraNumber != "")))
                .OrderBy(rate => rate.Id).Skip(offset).Take(batch).Select(rate => rate.Id).ToArrayAsync(ct);
            if (ids.Length == 0) return;
            foreach (var id in ids)
            {
                try
                {
                    await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                    {
                        db.ChangeTracker.Clear();
                        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                        await db.Database.SqlQueryRaw<Guid>("""SELECT id AS "Value" FROM pricing."RateHeaders" WHERE id = {0} FOR UPDATE""", id).ToArrayAsync(ct);
                        var rate = await db.RateHeaders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted &&
                            (x.Status == RateStatus.AcceptedByClient && !x.PendingReapproval && !x.RequiredApproval || x.PendingReapproval), ct);
                        var binding = rate?.OperationalIdtraOverride == true ? rate.OperationalIdtraNumber :
                            !string.IsNullOrWhiteSpace(rate?.ConfirmedOperationsIdtras) ? rate!.ConfirmedOperationsIdtras : rate?.IdtraNumber;
                        if (rate?.AcceptedAtUtc is not DateTime acceptedAt ||
                            !AcceptedQuoteSnapshot.TryReadHistoricalIdtras(binding, out var idtras)) return;
                        var revision = rate.PendingReapproval
                            ? await db.Set<RateRevision>().AsNoTracking().Where(r => r.RateHeaderId == id &&
                                r.RevisionNumber < rate.RevisionNumber && r.Status == nameof(RateStatus.AcceptedByClient))
                                .MaxAsync(r => (int?)r.RevisionNumber, ct) : rate.RevisionNumber;
                        if (revision is null or < 2) return;
                        var originalKey = $"quote-accepted:{id:D}:{revision}";
                        var originalPrefix = originalKey + ":";
                        var originals = await db.OutboxMessages.AsNoTracking().Where(x => x.EventName == eventName &&
                            x.SourceService == "DholePricingService" && x.CorrelationId != null &&
                            (x.CorrelationId == originalKey || x.CorrelationId.StartsWith(originalPrefix))).ToArrayAsync(ct);
                        if (originals.Length == 0 || originals.Any(x => x.Status == OutboxMessageStatus.Pending)) return;
                        var parents = await db.Database.SqlQueryRaw<Guid>(
                            """
                            SELECT parent_rate_id AS "Value" FROM pricing.rate_quote_alternatives
                            WHERE rate_id = {0} AND status = 'Selected'
                            """, id).ToArrayAsync(ct);
                        if (parents.Length > 1) return;
                        var parent = parents.Length == 1 ? parents[0] : id;
                        foreach (var idtra in idtras)
                        {
                            var key = $"{prefix}{id:D}:{revision}:{idtra}";
                            if (await db.OutboxMessages.AnyAsync(x => x.EventName == eventName && x.CorrelationId == key, ct)) continue;
                            var sources = originals.Where(x => x.CorrelationId == originalKey + ":" + idtra).ToArray();
                            if (sources.Length == 0) sources = originals.Where(x => x.CorrelationId == originalKey).ToArray();
                            if (sources.Length != 1) continue;
                            using var evidence = JsonDocument.Parse(sources[0].PayloadJson);
                            if (AcceptanceRecoveryEvidence.Mismatch(evidence.RootElement, id, parent, rate.QuoNumber,
                                revision.Value, acceptedAt, rate.ClientAccountId) is not null) continue;
                            var payload = JsonNode.Parse(sources[0].PayloadJson)!.AsObject();
                            payload["historicalIdtra"] = idtra;
                            payload["historicalIdtras"] = JsonSerializer.SerializeToNode(idtras);
                            payload["existingBindingOnly"] = true;
                            db.OutboxMessages.Add(new OutboxMessage
                            {
                                EventId = Guid.NewGuid(), EventType = eventName, EventName = eventName,
                                SourceService = "DholePricingService", PayloadJson = payload.ToJsonString(),
                                CorrelationId = key, Status = OutboxMessageStatus.Pending, CreatedAtUtc = DateTime.UtcNow
                            });
                        }
                        await db.SaveChangesAsync(ct);
                        await tx.CommitAsync(ct);
                    });
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    logger.LogWarning(error, "Could not replay accepted commercial revision for rate {RateId}", id);
                }
            }
        }
    }

    private async Task<bool> QueueOriginalAcceptanceAsync(OutboxMessage original, CancellationToken ct,
        string? reservedPayload = null, string? reservedIdtra = null)
    {
        var correlation = reservedIdtra is null
            ? $"acceptance-recovery:{original.EventId:N}"
            : $"acceptance-reserved-recovery:{original.EventId:N}:{reservedIdtra}";
        // A published/rejected replay is not a confirmed Operations binding.
        // Keep retrying until the authoritative Pricing projection is confirmed.
        // The caller holds the rate row lock across this check and the insert.
        var prefix = correlation + ":";
        var previous = await db.OutboxMessages.AsNoTracking()
            .Where(m => m.EventName == original.EventName && m.SourceService == original.SourceService &&
                (m.CorrelationId == correlation || (m.CorrelationId != null && m.CorrelationId.StartsWith(prefix))))
            .Select(m => new { m.Status, m.CreatedAtUtc, m.ProcessedAtUtc })
            .ToArrayAsync(ct);
        var now = DateTime.UtcNow;
        var lastAttempt = previous.Select(m => m.ProcessedAtUtc ?? m.CreatedAtUtc)
            .DefaultIfEmpty(original.ProcessedAtUtc ?? original.CreatedAtUtc).Max();
        if (!AcceptanceRecoveryRetry.ShouldReplay(previous.Any(m => m.Status == OutboxMessageStatus.Pending),
                previous.Length, lastAttempt, now))
            return false;
        // Preserve the legacy first replay key; subsequent attempts get a unique,
        // bounded correlation and a fresh transport ID (Operations dedupes by QUO).
        if (previous.Length > 0)
            correlation = prefix + new DateTimeOffset(now).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        // Fresh event identity lets Operations re-emit a lost binding confirmation.
        // The original actor, accepted revision and all business data stay immutable.
        db.OutboxMessages.Add(new OutboxMessage
        {
            EventId = Guid.NewGuid(), EventType = original.EventType, EventName = original.EventName,
            SourceService = original.SourceService, PayloadJson = reservedPayload ?? original.PayloadJson,
            CorrelationId = correlation, Status = OutboxMessageStatus.Pending,
            RetryCount = 0, CreatedAtUtc = DateTime.UtcNow
        });
        return true;
    }

}
