using System.Text.Json;
using Dhole.Pricing.Api.Endpoints;
using Dhole.Pricing.Application.Abstractions.Messaging;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Persistence.DbContexts;
using Dhole.Pricing.Domain.Rates.Enums;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Api.Services;

/// <summary>Upgrade previously saved and acknowledged-but-unmatched revisions to
/// the new reconciliation payload. Never create or edit a quotation here.</summary>
public sealed class OperationsRevisionRecoveryWorker(
    IServiceScopeFactory scopeFactory, ILogger<OperationsRevisionRecoveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RecoverAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Operations saved-revision recovery failed."); }
            try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    private const string RevisionSavedEvent = "pricing.operations-review.revision-saved.v1";
    internal const string ReconciliationGeneration = "-7469";

    private sealed record PublishedAcceptance(Guid PricingReviewId, Guid OperationsRequestId, Guid CaseId,
        Guid CompanyId, Guid? QuoteId, Guid? AcceptedOptionId, int SavedRevision, bool CommerciallyAccepted, Guid? DecidedBy);

    private static async Task<Guid?> PublishedAcceptanceActorAsync(ServiceDbContext db,
        Dhole.Pricing.Domain.Rates.Entities.PricingOperationsReviewRequest review, Guid rateId, int revision, CancellationToken ct)
    {
        var prefix = $"pricing-review:{review.OperationsRequestId:D}:";
        var published = await db.OutboxMessages.AsNoTracking().Where(x => x.EventName == RevisionSavedEvent &&
            x.CorrelationId != null && x.CorrelationId.StartsWith(prefix)).Select(x => x.PayloadJson).ToArrayAsync(ct);
        return published.Select(json => JsonSerializer.Deserialize<PublishedAcceptance>(json, JsonSerializerOptions.Web))
            .Where(item => item is { CommerciallyAccepted: true } && item.SavedRevision == revision &&
                item.PricingReviewId == review.Id && item.OperationsRequestId == review.OperationsRequestId &&
                item.CaseId == review.CaseId && item.CompanyId == review.CompanyId &&
                item.QuoteId == review.QuoteId && item.AcceptedOptionId == rateId)
            .Select(item => item!.DecidedBy).FirstOrDefault(actor => actor.HasValue && actor != Guid.Empty);
    }

    internal static async Task PublishAcceptanceAsync(IServiceProvider requestServices, Guid rateId, int revision, CancellationToken ct)
    {
        await using var scope = requestServices.CreateAsyncScope();
        var services = scope.ServiceProvider;
        try
        {
            var db = services.GetRequiredService<ServiceDbContext>();
            var reviews = await db.OperationsReviewRequests.AsNoTracking().Where(row =>
                row.ServiceCode == "QUOTE_DISCREPANCY" && row.AcceptedOptionId == rateId &&
                (row.Status == "REVISION_REQUIRED" || row.Status == "PENDING_REVIEW") &&
                row.PreparedRevisionNumber == revision && row.DecidedBy.HasValue)
                .Select(row => row.Id).ToArrayAsync(ct);
            foreach (var id in reviews)
            {
                await using var attempt = requestServices.CreateAsyncScope();
                var context = attempt.ServiceProvider.GetRequiredService<ServiceDbContext>();
                var review = await context.OperationsReviewRequests.SingleAsync(row => row.Id == id, ct);
                if (review.PreparedRevisionNumber != revision || review.DecidedBy is not Guid reviewer) continue;
                await OperationsPricingReviewEndpoints.EnqueueSavedRevisionAsync(review,
                    new OperationsPricingReviewEndpoints.SavedRevisionRequest(rateId, revision), reviewer, context,
                    attempt.ServiceProvider.GetRequiredService<IIntegrationEventOutboxWriter>(),
                    attempt.ServiceProvider.GetRequiredService<IPricingConfigCatalogClient>(), ct);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            services.GetRequiredService<ILogger<OperationsRevisionRecoveryWorker>>()
                .LogWarning(error, "The accepted Operations revision {RateId}/{Revision} remains available for recovery.", rateId, revision);
        }
    }

    private async Task RecoverAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ServiceDbContext>();
        var now = DateTimeOffset.UtcNow;
        // Only a recorded prior save by an identified Pricing reviewer is eligible.
        // Retry each verified revision once per request amendment and reconciliation schema. Outbox owns delivery.
        var candidates = await (
            from review in db.OperationsReviewRequests.AsNoTracking()
            join rate in db.RateHeaders.AsNoTracking() on review.AcceptedOptionId equals (Guid?)rate.Id
            let residual = review.Status == "PENDING_REVIEW" &&
                review.DecisionReason == "Revisión " + rate.RevisionNumber.ToString() + " sincronizada. Quedan diferencias por resolver."
            let lostPreparation = review.Status == "PENDING_REVIEW" && review.PreparedRevisionNumber == null &&
                db.OutboxMessages.Any(message => message.EventName == RevisionSavedEvent && message.CorrelationId != null &&
                    message.CorrelationId.StartsWith("pricing-review:" + review.OperationsRequestId.ToString() + ":"))
            let prepared = review.PreparedRevisionNumber == rate.RevisionNumber
            where (review.Status == "REVISION_REQUIRED" || residual || lostPreparation ||
                    review.Status == "PENDING_REVIEW" && prepared) && review.ServiceCode == "QUOTE_DISCREPANCY" &&
                review.WorkStatus != "AwaitingOperations" && review.WorkStatus != "CorrectionRequested" &&
                (review.DecidedBy.HasValue || lostPreparation) &&
                ((rate.Status == RateStatus.AcceptedByClient &&
                    !rate.PendingReapproval && !rate.RequiredApproval && rate.AcceptedAtUtc.HasValue &&
                    (residual || lostPreparation || prepared ||
                     review.PreparedRevisionNumber == null &&
                        (review.DecisionReason == "Revisión " + rate.RevisionNumber.ToString() + " guardada; pendiente de envío y reaprobación." ||
                         review.DecisionReason == "Revisión " + rate.RevisionNumber.ToString() + " reaprobada; conciliación operativa pendiente." ||
                         review.DecisionReason == "Revisión " + rate.RevisionNumber.ToString() + " guardada; conciliación operativa pendiente."))) ||
                 (review.PreparedRevisionNumber == null && rate.PendingReapproval &&
                    rate.ReapprovalReason == "Solicitado por operativo" &&
                    review.DecisionReason == "Revisión " + rate.RevisionNumber.ToString() + " guardada; conciliación operativa pendiente.")) &&
                (review.PreparedRevisionNumber.HasValue || review.LockExpiresAtUtc == null || review.LockExpiresAtUtc <= now) &&
                !rate.IsDeleted && rate.RevisionNumber >= 2
            orderby review.DecidedAtUtc descending
            select new { review.Id, review.Version, RateId = rate.Id, Revision = rate.RevisionNumber, Actor = review.DecidedBy, RequiresPublication = residual || lostPreparation })
            .ToListAsync(ct);
        foreach (var candidate in candidates)
        {
            try
            {
                // Separate scopes isolate a concurrency conflict from later candidates.
                await using var attempt = scopeFactory.CreateAsyncScope();
                var services = attempt.ServiceProvider;
                var context = services.GetRequiredService<ServiceDbContext>();
                var review = await context.OperationsReviewRequests.SingleOrDefaultAsync(x => x.Id == candidate.Id, ct);
                if (review is null || review.Version != candidate.Version ||
                    review.DecidedBy != candidate.Actor ||
                    (!review.PreparedRevisionNumber.HasValue && review.LockExpiresAtUtc > DateTimeOffset.UtcNow)) continue;
                var accepted = await context.RateHeaders.AsNoTracking().AnyAsync(rate => rate.Id == candidate.RateId &&
                    !rate.IsDeleted && rate.RevisionNumber == candidate.Revision && rate.Status == RateStatus.AcceptedByClient &&
                    !rate.PendingReapproval && !rate.RequiredApproval && rate.AcceptedAtUtc.HasValue, ct);
                var publishedActor = accepted
                    ? await PublishedAcceptanceActorAsync(context, review, candidate.RateId, candidate.Revision, ct)
                    : null;
                if ((candidate.RequiresPublication && !publishedActor.HasValue) ||
                    (publishedActor ?? candidate.Actor) is not Guid actor) continue;
                await OperationsPricingReviewEndpoints.EnqueueSavedRevisionAsync(review,
                    new OperationsPricingReviewEndpoints.SavedRevisionRequest(candidate.RateId, candidate.Revision),
                    actor, context, services.GetRequiredService<IIntegrationEventOutboxWriter>(),
                    services.GetRequiredService<IPricingConfigCatalogClient>(), ct, replayAcceptedReference: publishedActor.HasValue);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(error, "Could not recover saved Operations review {ReviewId}.", candidate.Id);
            }
        }
    }
}
