using CustomCodeFramework.Redis.Streams.Abstractions;
using CustomCodeFramework.Redis.Streams.Messages;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Worker.Streams;

// Versioned acknowledgement: a retry or stale result cannot close a newer review.
internal sealed class OperationsPricingReviewReconciledStreamHandler(ServiceDbContext db) : IRedisStreamMessageHandler
{
    public string MessageType => "operations.pricing-review.reconciled.v1";
    private sealed record Result(Guid PricingReviewId, Guid OperationsRequestId, Guid CaseId,
        Guid CompanyId, Guid QuoteId, Guid AcceptedOptionId, long Version, int SavedRevision,
        bool Matched, string Reason);
    public async Task HandleAsync(RedisStreamEnvelope envelope, CancellationToken cancellationToken = default)
    {
        var result = PricingExtractionStreamPayloadReader.Read<Result>(envelope);
        if (result.PricingReviewId == Guid.Empty || result.Version < 2 || result.SavedRevision < 2 ||
            string.IsNullOrWhiteSpace(result.Reason) || result.Reason.Length > 2000)
            throw new InvalidOperationException("Invalid Operations reconciliation acknowledgement.");
        var review = await db.OperationsReviewRequests.SingleOrDefaultAsync(x => x.Id == result.PricingReviewId
            && x.OperationsRequestId == result.OperationsRequestId && x.CaseId == result.CaseId
            && x.CompanyId == result.CompanyId && x.QuoteId == result.QuoteId
            && x.AcceptedOptionId == result.AcceptedOptionId, cancellationToken);
        if (review is null) throw new InvalidOperationException("Operations reconciliation identity mismatch.");
        if (review.Version != result.Version || review.Status != "REVISION_REQUIRED") return;
        review.Status = result.Matched ? "RESOLVED_MODIFIED" : "REVISION_REQUIRED";
        if (result.Matched)
        {
            review.ClearLease();
            review.WorkStatus = null;
            review.WorkVersion++;
        }
        review.DecisionReason = result.Reason;
        review.DecidedAtUtc = DateTimeOffset.UtcNow;
        review.Version++;
        await db.SaveChangesAsync(cancellationToken);
    }
}
