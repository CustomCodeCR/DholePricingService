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

    // Retry the existing reconciliation once with the corrected cost identity rules.
    private static readonly Guid AffectedRequest = new("35450607-2922-4ab3-b490-ba362a8f8cc4");
    private static readonly Guid AffectedCase = new("103f7f20-b92c-4f89-acfd-d9030032819f");
    private static readonly Guid AffectedRate = new("749b311c-f5d1-442a-b985-c8b9015ce142");
    private const string RevisionSavedEvent = "pricing.operations-review.revision-saved.v1";

    private sealed record PublishedAcceptance(Guid PricingReviewId, Guid OperationsRequestId, Guid CaseId,
        Guid? AcceptedOptionId, int SavedRevision, bool CommerciallyAccepted);

    private static async Task RecoverAffectedReviewAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<ServiceDbContext>();
        var review = await db.OperationsReviewRequests.SingleOrDefaultAsync(x =>
            (x.Id == AffectedRequest || x.OperationsRequestId == AffectedRequest) &&
            x.CaseId == AffectedCase && x.AcceptedOptionId == AffectedRate && x.ServiceCode == "QUOTE_DISCREPANCY", ct);
        if (review is null || !review.IsOpen || review.DecidedBy is not Guid actor ||
            review.WorkStatus is "AwaitingOperations" or "CorrectionRequested" ||
            review.LockExpiresAtUtc > DateTimeOffset.UtcNow) return;

        var rate = await db.RateHeaders.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == AffectedRate && !x.IsDeleted && x.RevisionNumber == 4 && x.Status == RateStatus.AcceptedByClient &&
            !x.PendingReapproval && !x.RequiredApproval && x.AcceptedAtUtc.HasValue, ct);
        if (rate is null) return;

        var correlation = $"pricing-review:{review.OperationsRequestId:D}:close-r4-74510";
        if (await db.OutboxMessages.AsNoTracking().AnyAsync(x => x.EventName == RevisionSavedEvent &&
            x.CorrelationId == correlation, ct)) return;
        var prefix = $"pricing-review:{review.OperationsRequestId:D}:";
        var published = await db.OutboxMessages.AsNoTracking().Where(x => x.EventName == RevisionSavedEvent &&
            x.CorrelationId != null && x.CorrelationId.StartsWith(prefix)).Select(x => x.PayloadJson).ToArrayAsync(ct);
        var accepted = published.Any(json => JsonSerializer.Deserialize<PublishedAcceptance>(json, JsonSerializerOptions.Web) is
            { CommerciallyAccepted: true, SavedRevision: 4 } exact && exact.PricingReviewId == review.Id &&
            exact.OperationsRequestId == review.OperationsRequestId && exact.CaseId == AffectedCase && exact.AcceptedOptionId == AffectedRate);
        if (!accepted) return;

        await OperationsPricingReviewEndpoints.EnqueueSavedRevisionAsync(review,
            new OperationsPricingReviewEndpoints.SavedRevisionRequest(AffectedRate, 4), actor, db,
            services.GetRequiredService<IIntegrationEventOutboxWriter>(),
            services.GetRequiredService<IPricingConfigCatalogClient>(), ct, replayCorrelation: correlation);
    }

    private async Task RecoverAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        await RecoverAffectedReviewAsync(scope.ServiceProvider, ct);
        var db = scope.ServiceProvider.GetRequiredService<ServiceDbContext>();
        var now = DateTimeOffset.UtcNow;
        // Only a recorded prior save by an identified Pricing reviewer is eligible.
        // Skip records already sent in the new format: the durable Outbox handles
        // delivery, and a genuine mismatch must remain available for correction.
        var candidates = await (
            from review in db.OperationsReviewRequests.AsNoTracking()
            join rate in db.RateHeaders.AsNoTracking() on review.AcceptedOptionId equals (Guid?)rate.Id
            where review.Status == "REVISION_REQUIRED" && review.ServiceCode == "QUOTE_DISCREPANCY" &&
                review.DecidedBy.HasValue && review.DecisionReason != null &&
                (review.DecisionReason.StartsWith("Revisión ") && (
                    (review.PreparedRevisionNumber == rate.RevisionNumber && rate.Status == RateStatus.AcceptedByClient && !rate.PendingReapproval &&
                        (review.DecisionReason.EndsWith("pendiente de envío y reaprobación.") || review.DecisionReason.EndsWith("reaprobada; conciliación operativa pendiente."))) ||
                    (review.PreparedRevisionNumber == null && rate.PendingReapproval && rate.ReapprovalReason == "Solicitado por operativo" &&
                        review.DecisionReason.EndsWith("guardada; conciliación operativa pendiente.")))) &&
                (review.PreparedRevisionNumber.HasValue || review.LockExpiresAtUtc == null || review.LockExpiresAtUtc <= now) &&
                !rate.IsDeleted && rate.RevisionNumber >= 2
            orderby review.RequestedAtUtc
            select new { review.Id, RateId = rate.Id, Revision = rate.RevisionNumber, Actor = review.DecidedBy!.Value })
            .Take(100).ToListAsync(ct);
        foreach (var candidate in candidates)
        {
            try
            {
                // Separate scopes isolate a concurrency conflict from later candidates.
                await using var attempt = scopeFactory.CreateAsyncScope();
                var services = attempt.ServiceProvider;
                var context = services.GetRequiredService<ServiceDbContext>();
                var review = await context.OperationsReviewRequests.SingleOrDefaultAsync(x => x.Id == candidate.Id, ct);
                if (review is null || review.Status != "REVISION_REQUIRED" ||
                    review.DecidedBy != candidate.Actor ||
                    (!review.PreparedRevisionNumber.HasValue && review.LockExpiresAtUtc > DateTimeOffset.UtcNow)) continue;
                await OperationsPricingReviewEndpoints.EnqueueSavedRevisionAsync(review,
                    new OperationsPricingReviewEndpoints.SavedRevisionRequest(candidate.RateId, candidate.Revision),
                    candidate.Actor, context, services.GetRequiredService<IIntegrationEventOutboxWriter>(),
                    services.GetRequiredService<IPricingConfigCatalogClient>(), ct);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(error, "Could not recover saved Operations review {ReviewId}.", candidate.Id);
            }
        }
    }
}
