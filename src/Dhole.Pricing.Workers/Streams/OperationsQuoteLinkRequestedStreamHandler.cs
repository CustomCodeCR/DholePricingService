using Dhole.Pricing.Infrastructure.Crm;
using System.Diagnostics;
using Dhole.Pricing.Persistence.Repositories;
using Dhole.Pricing.Application.Abstractions.Services;
using System.Data;
using CustomCodeFramework.Redis.Streams.Abstractions;
using CustomCodeFramework.Redis.Streams.Messages;
using Dhole.Pricing.Application.Abstractions.Auditing;
using Dhole.Pricing.Application.Abstractions.Messaging;
using Dhole.Pricing.Application.Abstractions.Cache;
using Dhole.Pricing.Application.Auditing;
using Dhole.Pricing.Application.Features.Rates.SetRateStatus;
using Dhole.Pricing.Domain.Rates;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Worker.Streams;

/// <summary>Reserve an existing IDTRA before acceptance, or link an already accepted QUO without changing commercial terms.</summary>
internal sealed class OperationsQuoteLinkRequestedStreamHandler(
    ServiceDbContext db, IIntegrationEventOutboxWriter outbox, IPricingAuditService audit,
    IRateHeaderCacheService cache, ILogger<OperationsQuoteLinkRequestedStreamHandler> logger,
    OperationsAccountIdentityClient crm, IPricingConfigCatalogClient? catalog = null) : IRedisStreamMessageHandler
{
    public string MessageType => "operations.quote-link.requested.v1";
    private sealed record Request(Guid RequestId, Guid CaseId, Guid AccountId, Guid CompanyId,
        Guid RateId, Guid RequestedBy, string Idtra, string ModalityCode, string[] ExistingIdtras, string? ExpectedPreviousIdtra = null, bool OperationalChange = false, Guid? ExpectedPreviousCaseId = null, bool Unlink = false, bool Individual = false, bool Reconcile = false, string? TraceId = null, Guid? ConfirmationReplayId = null);

    private static bool HasLegacyReference(string? references, string number) =>
        references?.Split(',').Any(value =>
            System.Text.RegularExpressions.Regex.IsMatch(value.Trim(),
                $@"^(?:IDTRA)?(?:999\.)?0*{number}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) == true;

    public async Task HandleAsync(RedisStreamEnvelope envelope, CancellationToken cancellationToken = default)
    {
        var request = PricingExtractionStreamPayloadReader.Read<Request>(envelope);
        if (new[] { request.RequestId, request.CaseId, request.CompanyId, request.RateId, request.RequestedBy }.Any(x => x == Guid.Empty) ||
            !AcceptedQuoteSnapshot.TryReadHistoricalIdtras(request.Idtra, out var target) || target.Length != 1 ||
            request.ExistingIdtras is null || request.ExistingIdtras.Length > 30)
            throw new InvalidOperationException("Invalid Operations link request.");
        var replay = request.ConfirmationReplayId.HasValue;
        if (replay && (!request.Individual || request.Unlink || request.OperationalChange))
            throw new InvalidOperationException("Invalid Operations confirmation replay.");
        var correlation = "operations-quote-link:" + request.RequestId.ToString("N");
        if (request.ConfirmationReplayId is { } replayId)
            correlation += ":replay:" + replayId.ToString("N");
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({correlation}, 0));", cancellationToken);
            if (await db.OutboxMessages.AnyAsync(x => x.CorrelationId == correlation &&
                (x.EventName == "pricing.quote.linked.v1" || x.EventName == "pricing.quote-link.reserved.v1" || x.EventName == "pricing.quote-link.rejected.v1" || x.EventName == "pricing.quote-link.unlinked.v1"), cancellationToken))
            {
                await tx.CommitAsync(cancellationToken);
                return;
            }
            await db.Database.SqlQueryRaw<Guid>("SELECT id AS \"Value\" FROM pricing.\"RateHeaders\" WHERE id = {0} FOR UPDATE", request.RateId).ToArrayAsync(cancellationToken);
            var rate = await db.RateHeaders.Include(x => x.RateDetails).Include(x => x.RateContainers)
                .Include(x => x.RateServices).AsSplitQuery().SingleOrDefaultAsync(x => x.Id == request.RateId && !x.IsDeleted, cancellationToken);
            var memberships = await db.Database.SqlQueryRaw<Guid>("SELECT parent_rate_id AS \"Value\" FROM pricing.rate_quote_alternatives WHERE rate_id = {0}", request.RateId).ToArrayAsync(cancellationToken);
            var selected = await db.Database.SqlQueryRaw<Guid>("SELECT parent_rate_id AS \"Value\" FROM pricing.rate_quote_alternatives WHERE rate_id = {0} AND status = 'Selected'", request.RateId).ToArrayAsync(cancellationToken);
            var accepted = rate is { Status: RateStatus.AcceptedByClient, AcceptedAtUtc: not null };
            var reservable = IdtraReservationStatusPolicy.CanReserve(rate?.Status);
            var reason = rate is null || string.IsNullOrWhiteSpace(rate.QuoNumber) ? "QUOTE_NOT_ACCEPTED" :
                rate.Status == RateStatus.AcceptedByClient && rate.AcceptedAtUtc is null ? "QUOTE_ACCEPTANCE_DATE_MISSING" :
                (!request.OperationalChange && !accepted && !reservable) || (request.Individual && !accepted && !request.Unlink)
                    ? "QUOTE_NOT_ACCEPTED" :
                !AcceptedQuoteSnapshot.MatchesOperationalModality(rate, request.ModalityCode) ? "QUOTE_MODALITY_MISMATCH" :
                memberships.Length > 0 && selected.Length != 1 ? "QUOTE_OPTION_NOT_SELECTED" : null;
            OperationsAccountIdentityClient.Resolution? pricing = null;
            OperationsAccountIdentityClient.Resolution? operations = null;
            if (reason is null)
            {
                pricing = await crm.ResolveAsync(rate!.ClientAccountId, rate.ClientLeadId, cancellationToken);
                operations = rate.ClientAccountId == request.AccountId && !rate.ClientLeadId.HasValue
                    ? pricing : await crm.ResolveAsync(request.AccountId, null, cancellationToken);
                reason = !pricing.Available || !operations.Available ? "CRM_IDENTITY_UNAVAILABLE" :
                    pricing.Reason ?? operations.Reason ??
                    (pricing.AccountId != operations.AccountId ? "QUOTE_CUSTOMER_MISMATCH" : null);
            }
            if (reason is null && request.Reconcile)
            {
                var id = IdtraNumberNormalizer.Parse(request.Idtra).Single();
                var digits = id[IdtraNumberNormalizer.Prefix.Length..].TrimStart('0');
                var legacy = await db.RateHeaders.AsNoTracking().Where(x => !x.IsDeleted &&
                    (x.Status == RateStatus.AcceptedByClient || x.Id == request.RateId) &&
                    ((x.IdtraNumber != null && x.IdtraNumber.Contains(digits)) ||
                     (x.OperationalIdtraNumber != null && x.OperationalIdtraNumber.Contains(digits)) ||
                     (x.ConfirmedOperationsIdtras != null && x.ConfirmedOperationsIdtras.Contains(digits))))
                    .Select(x => new { x.Id, x.IdtraNumber, x.OperationalIdtraNumber, x.ConfirmedOperationsIdtras }).ToArrayAsync(cancellationToken);
                var evidence = legacy.Where(x => HasLegacyReference(x.IdtraNumber, digits) ||
                    HasLegacyReference(x.OperationalIdtraNumber, digits) ||
                    HasLegacyReference(x.ConfirmedOperationsIdtras, digits)).Select(x => x.Id).ToArray();
                if (!evidence.Contains(request.RateId))
                    reason = "IDTRA_REFERENCE_NOT_REGISTERED";
                else if (evidence.Length > 1)
                    reason = "IDTRA_REFERENCE_AMBIGUOUS";
            }
            string[] ids = [];
            if (reason is null && request.Individual)
                ids = target;
            else if (reason is null && request.OperationalChange)
            {
                if (rate!.OperationalIdtraOverride && rate.OperationalIdtraCaseId != request.ExpectedPreviousCaseId ||
                    request.Unlink && request.ExpectedPreviousCaseId != request.CaseId)
                    reason = "QUOTE_IDTRA_REPLACEMENT_CONFLICT";
                else
                    ids = request.Unlink ? [] : target;
            }
            else if (reason is null && rate!.OperationalIdtraOverride)
                reason = "QUOTE_OPERATIONAL_IDTRA_MANAGED";
            else if (reason is null && request.ExpectedPreviousIdtra is not null)
            {
                // Replacement is a compare-and-set of a single historical/pre-acceptance
                // reservation, never an implicit append or a rewrite of an accepted snapshot.
                if (accepted || !reservable || request.ExistingIdtras.Length != 0 ||
                    !IdtraReservationStatusPolicy.CanReplace(rate!.IdtraNumber, request.ExpectedPreviousIdtra))
                    reason = "QUOTE_IDTRA_REPLACEMENT_CONFLICT";
                else
                    ids = target;
            }
            else if (reason is null)
            {
                // An accepted link is an Operations-owned relationship. Do not append obsolete legacy references.
                var previous = accepted ? rate!.ConfirmedOperationsIdtras : rate!.IdtraNumber;
                var csv = string.Join(", ", new[] { previous, request.Idtra }.Concat(request.ExistingIdtras).Where(x => !string.IsNullOrWhiteSpace(x)));
                if (!AcceptedQuoteSnapshot.TryReadHistoricalIdtras(csv, out ids) || ids.Length > 30)
                    reason = "QUOTE_IDTRA_LIST_CONFLICT";
            }
            logger.LogInformation("Quote link {TraceId}: RateId {RateId}, CaseId {CaseId}, PricingAccountId {PricingAccountId}, OperationsAccountId {OperationsAccountId}, PricingCanonical {PricingCanonical}, OperationsCanonical {OperationsCanonical}, result {Reason}",
                request.TraceId ?? Activity.Current?.TraceId.ToString() ?? correlation, request.RateId, request.CaseId,
                rate?.ClientAccountId, request.AccountId, pricing?.AccountId, operations?.AccountId, reason ?? "ELIGIBLE");
            if (reason is not null)
            {
                // A replay must not close a reservation while an earlier valid confirmation may still arrive.
                if (replay)
                {
                    if (reason == "CRM_IDENTITY_UNAVAILABLE")
                        throw new HttpRequestException(reason);
                    await tx.CommitAsync(cancellationToken);
                    return;
                }
                await outbox.WriteAsync("pricing.quote-link.rejected.v1", "pricing.quote-link.rejected.v1",
                    new { caseId = request.CaseId, quoteLinkRequestId = request.RequestId, rateId = request.RateId, reason }, correlation, cancellationToken);
            }
            else
            {
                var before = PricingAuditSnapshots.From(rate!);
                if (!request.Individual)
                {
                    if (request.OperationalChange)
                        rate!.SetOperationalIdtra(request.Unlink ? null : request.CaseId, request.Unlink ? null : request.Idtra, request.RequestedBy);
                    else
                        rate!.SetIdtraNumber(string.Join(", ", ids), request.RequestedBy);
                }
                if (!replay) await audit.PublishAsync(new PricingAuditEvent(
                    EventType: PricingAuditEventTypes.RateHeaderUpdated, Action: PricingAuditActions.Updated,
                    EntityType: PricingAuditEntityTypes.RateHeader, EntityId: rate!.Id,
                    ActorUserId: request.RequestedBy, Before: before, After: PricingAuditSnapshots.From(rate),
                    Payload: new { rate!.Id, rate.IdtraNumber, request.CaseId, request.RequestId, request.ExpectedPreviousIdtra, request.ExpectedPreviousCaseId, request.OperationalChange, request.Unlink, rate.OperationalIdtraCaseId, rate.OperationalIdtraNumber, Source = request.ExpectedPreviousIdtra is null ? "ManualOperationsQuoteLink" : "ManualOperationsQuoteReplacement" }), cancellationToken);
                var parent = selected.Length == 1 ? selected[0] : rate.Id;
                if (request.Unlink)
                    await outbox.WriteAsync("pricing.quote-link.unlinked.v1", "pricing.quote-link.unlinked.v1",
                        new { caseId = request.CaseId, quoteLinkRequestId = request.RequestId, rateId = request.RateId, individual = request.Individual }, correlation, cancellationToken);
                else if (accepted)
                {
                    var countries = await AcceptedQuoteSnapshot.ResolveRoadCountriesAsync(rate, catalog, cancellationToken);
                    await outbox.WriteAsync("pricing.quote.linked.v1", "pricing.quote.linked.v1",
                        AcceptedQuoteSnapshot.Build(rate, parent, null, request.RequestedBy, request.Idtra, ids, request.CaseId, request.RequestId,
                            originCountryCode: countries.Origin, destinationCountryCode: countries.Destination,
                            costReferences: await AcceptedQuoteSnapshot.LoadCostReferencesAsync(rate, new CostRepository(db), cancellationToken),
                            confirmationReplay: replay),
                        correlation, cancellationToken);
                }
                else
                    await outbox.WriteAsync("pricing.quote-link.reserved.v1", "pricing.quote-link.reserved.v1",
                        new { caseId = request.CaseId, quoteLinkRequestId = request.RequestId, rateId = request.RateId, request.Idtra },
                        correlation, cancellationToken);
            }
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        });
        try { await cache.RemoveRateHeaderCacheAsync(request.RateId, cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Linked QUO cache refresh will retry through realtime."); }
    }
}
