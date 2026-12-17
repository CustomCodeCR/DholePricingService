using Dhole.Pricing.Application.Abstractions.Services;
using System.Data;
using System.Text.Json;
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
        if (!configuration.GetValue("Pricing:HistoricalIdtra:Enabled", true)) return;
        // Do not fabricate a commercial acceptance date or associate an ambiguous
        // legacy identifier. Surface excluded records in the migration log.
        const int batch = 100;
        var queued = 0; var skipped = 0; var alreadyQueued = 0;
        for (var offset = 0; ; offset += batch)
        {
            var rates = await db.RateHeaders.AsNoTracking()
                .Where(r => !r.IsDeleted && !r.OperationalIdtraOverride && r.IdtraNumber != null && r.IdtraNumber != "")
                .OrderBy(r => r.Id).Skip(offset).Take(batch)
                .Include(r => r.RateDetails).Include(r => r.RateContainers).Include(r => r.RateServices)
                .AsSplitQuery().ToListAsync(ct);
            if (rates.Count == 0) break;
            foreach (var rate in rates)
            {
                ct.ThrowIfCancellationRequested();
                if (rate.Status != RateStatus.AcceptedByClient || rate.AcceptedAtUtc is null ||
                    rate.AcceptedAtUtc.Value.Year < 2000 ||
                    !AcceptedQuoteSnapshot.TryReadHistoricalIdtras(rate.IdtraNumber, out var idtras) ||
                    !Guid.TryParse(Convert.ToString(rate.UpdatedBy), out var actor) || actor == Guid.Empty ||
                    string.IsNullOrWhiteSpace(rate.QuoNumber))
                {
                    skipped++;
                    logger.LogWarning("Historical IDTRA review required for Pricing rate {RateId}: ambiguous identifier or missing definitive acceptance/source identity.", rate.Id);
                    continue;
                }
                try
                {
                    var result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                    {
                        db.ChangeTracker.Clear();
                        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                        var key = "historical-idtra:" + rate.Id.ToString("N");
                        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
                        var alternatives = await db.Database.SqlQueryRaw<Guid>(
                            """
                            SELECT parent_rate_id AS "Value" FROM pricing.rate_quote_alternatives
                            WHERE rate_id = {0} AND status = 'Selected'
                            """, rate.Id).ToArrayAsync(ct);
                        var groupMembership = await db.Database.SqlQueryRaw<Guid>(
                            """
                            SELECT parent_rate_id AS "Value" FROM pricing.rate_quote_alternatives WHERE rate_id = {0}
                            """, rate.Id).ToArrayAsync(ct);
                        if (groupMembership.Length > 0 && alternatives.Length != 1)
                        {
                            await transaction.CommitAsync(ct);
                            return -1;
                        }
                        var parent = alternatives.Length == 1 ? alternatives[0] : rate.Id;
                        var inserted = 0;
                        (string? Origin, string? Destination)? resolvedCountries = null;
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
                            var eventKey = (recovery ? "historical-idtra-document-recovery-v3:" : "historical-idtra-reconciliation-v2:")
                                + rate.Id.ToString("N") + ":" + idtra;
                            if (await db.OutboxMessages.AnyAsync(x => x.EventName == "pricing.quote.accepted.v1" &&
                                x.CorrelationId == eventKey, ct)) continue;
                            resolvedCountries ??= await AcceptedQuoteSnapshot.ResolveRoadCountriesAsync(rate, catalog, ct);
                            var countries = resolvedCountries.Value;
                            await outbox.WriteAsync("pricing.quote.accepted.v1", "pricing.quote.accepted.v1",
                                AcceptedQuoteSnapshot.Build(rate, parent, null, actor, idtra, idtras,
                                     recoveredDocumentStorageIds: recoveredDocuments,
                                     originCountryCode: countries.Origin, destinationCountryCode: countries.Destination), eventKey, ct);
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
                        logger.LogWarning("Historical IDTRA review required for unselected or ambiguous alternative {RateId}", rate.Id);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception error)
                {
                    skipped++;
                    logger.LogError(error, "Historical IDTRA enqueue failed for rate {RateId}; next scan will retry", rate.Id);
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
                        var rate = await db.RateHeaders.AsNoTracking().SingleOrDefaultAsync(r => r.Id == rateId && !r.IsDeleted &&
                            r.Status == RateStatus.AcceptedByClient && r.AcceptedAtUtc != null && !r.OperationalIdtraOverride &&
                            (r.IdtraNumber == null || r.IdtraNumber == "") &&
                            (r.ConfirmedOperationsIdtras == null || r.ConfirmedOperationsIdtras == ""), ct);
                        if (rate is null) { await tx.CommitAsync(ct); return; }
                        var prefix = $"quote-accepted:{rateId:D}:";
                        var candidates = await db.OutboxMessages.AsNoTracking().Where(m => m.EventName == eventName &&
                            m.SourceService == "DholePricingService" && m.CorrelationId != null && m.CorrelationId.StartsWith(prefix))
                            .OrderBy(m => m.CreatedAtUtc).ToArrayAsync(ct);
                        // Ambiguous multiple original acceptances need evidence; never reconstruct from UpdatedBy.
                        if (candidates.Length != 1)
                        {
                            logger.LogWarning("Acceptance recovery requires original evidence for QUO {QuoteNumber}, rate {RateId}; candidates={Count}", rate.QuoNumber, rateId, candidates.Length);
                            await tx.CommitAsync(ct); return;
                        }
                        var original = candidates[0];
                        if (original.Status == OutboxMessageStatus.Pending) { await tx.CommitAsync(ct); return; }
                        using var payload = JsonDocument.Parse(original.PayloadJson);
                        var root = payload.RootElement;
                        if (root.ValueKind != JsonValueKind.Object ||
                            !root.TryGetProperty("rateId", out var savedRate) || savedRate.ValueKind != JsonValueKind.String ||
                            !savedRate.TryGetGuid(out var savedId) || savedId != rateId ||
                            !root.TryGetProperty("acceptedByUserId", out var actor) || actor.ValueKind != JsonValueKind.String ||
                            !actor.TryGetGuid(out var actorId) || actorId == Guid.Empty ||
                            !root.TryGetProperty("quoteNumber", out var quote) || quote.ValueKind != JsonValueKind.String || quote.GetString() != rate.QuoNumber ||
                            !root.TryGetProperty("acceptedAtUtc", out var date) || date.ValueKind != JsonValueKind.String ||
                            !date.TryGetDateTime(out var acceptedAt) || acceptedAt.ToUniversalTime() != rate.AcceptedAtUtc.Value.ToUniversalTime())
                        {
                            logger.LogWarning("Acceptance recovery evidence mismatch for QUO {QuoteNumber}, rate {RateId}", rate.QuoNumber, rateId);
                            await tx.CommitAsync(ct); return;
                        }
                        var correlation = $"acceptance-recovery:{original.EventId:N}";
                        if (await db.OutboxMessages.AnyAsync(m => m.EventName == eventName && m.CorrelationId == correlation, ct))
                        { await tx.CommitAsync(ct); return; }
                        // A fresh event identity lets Operations re-emit a lost binding confirmation;
                        // its existing quote/option transaction lock prevents double allocation.
                        db.OutboxMessages.Add(new OutboxMessage
                        {
                            EventId = Guid.NewGuid(), EventType = original.EventType, EventName = eventName,
                            SourceService = original.SourceService, PayloadJson = original.PayloadJson,
                            CorrelationId = correlation, Status = OutboxMessageStatus.Pending,
                            RetryCount = 0, CreatedAtUtc = DateTime.UtcNow
                        });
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

}
