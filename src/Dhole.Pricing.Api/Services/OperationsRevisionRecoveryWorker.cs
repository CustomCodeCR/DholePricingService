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

    private async Task RecoverAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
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
                    services.GetRequiredService<IPricingConfigCatalogClient>(), ct, legacyRecovery: true);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(error, "Could not recover saved Operations review {ReviewId}.", candidate.Id);
            }
        }
    }
}
