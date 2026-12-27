using CustomCodeFramework.Redis.Streams.Abstractions;
using CustomCodeFramework.Redis.Streams.Messages;
using Dhole.Pricing.Application.Abstractions.Messaging;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Worker.Streams;

internal sealed class OperationsAutomaticReviewRecoveryStreamHandler(
    ServiceDbContext db, IIntegrationEventOutboxWriter outbox) : IRedisStreamMessageHandler
{
    public string MessageType => "operations.pricing-review.recovery-candidate.v1";

    private sealed record Candidate(Guid OperationsRequestId, Guid CaseId, Guid CompanyId,
        string Idtra, Guid QuoteId, Guid AcceptedOptionId, Guid ServiceId, Guid RequestedBy);

    public async Task HandleAsync(RedisStreamEnvelope envelope, CancellationToken cancellationToken = default)
    {
        var candidate = PricingExtractionStreamPayloadReader.Read<Candidate>(envelope);
        var review = await db.OperationsReviewRequests.SingleOrDefaultAsync(x =>
            x.OperationsRequestId == candidate.OperationsRequestId && x.CaseId == candidate.CaseId &&
            x.CompanyId == candidate.CompanyId && x.Idtra == candidate.Idtra && x.QuoteId == candidate.QuoteId &&
            x.AcceptedOptionId == candidate.AcceptedOptionId && x.ServiceId == candidate.ServiceId &&
            x.RequestedBy == candidate.RequestedBy, cancellationToken);
        if (review is null) return;
        if (review.Status != "PENDING_REVIEW" || review.Version != 1 || review.WorkVersion != 0 ||
            review.DecidedAtUtc.HasValue || review.DecidedBy.HasValue || review.PreparedRevisionNumber.HasValue ||
            review.LockedByUserId.HasValue || review.WorkStatus is not null || review.DecisionReason is not null ||
            (review.ServiceId == review.OperationsRequestId ? review.ServiceCode != "QUOTE_DISCREPANCY" : !review.IsLegacyExwPickup))
            return;

        review.Status = "SUPERSEDED";
        review.DecisionReason = "Solicitud automática devuelta al borrador comercial del expediente.";
        review.DecidedAtUtc = DateTimeOffset.UtcNow;
        review.Version++;
        review.WorkVersion++;
        await outbox.WriteAsync("pricing.operations-review.recovery-confirmed.v1", "pricing.operations-review.recovery-confirmed.v1",
            new { pricingReviewId = review.Id, review.OperationsRequestId, review.CaseId, review.CompanyId,
                review.ServiceId, review.QuoteId, review.AcceptedOptionId, review.Status, review.Version,
                review.DecidedAtUtc, review.DecisionReason, decidedBy = review.RequestedBy },
            correlationId: $"automatic-review:{review.OperationsRequestId:D}", cancellationToken: cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }
}
