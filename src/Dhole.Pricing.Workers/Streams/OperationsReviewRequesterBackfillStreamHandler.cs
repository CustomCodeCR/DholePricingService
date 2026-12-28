using CustomCodeFramework.Redis.Streams.Abstractions;
using CustomCodeFramework.Redis.Streams.Messages;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Worker.Streams;

internal sealed class OperationsReviewRequesterBackfillStreamHandler(ServiceDbContext db) : IRedisStreamMessageHandler
{
    public string MessageType => "operations.pricing-review.requester-backfilled.v1";

    private sealed record Backfill(Guid OperationsRequestId, Guid CaseId, Guid CompanyId, Guid QuoteId,
        Guid AcceptedOptionId, Guid SubmittedBy, string? SubmittedByName, string? SubmittedByTeam,
        DateTimeOffset SubmittedAtUtc);

    public async Task HandleAsync(RedisStreamEnvelope envelope, CancellationToken cancellationToken = default)
    {
        var data = PricingExtractionStreamPayloadReader.Read<Backfill>(envelope);
        var review = await db.OperationsReviewRequests.SingleOrDefaultAsync(x =>
            x.OperationsRequestId == data.OperationsRequestId && x.CaseId == data.CaseId &&
            x.CompanyId == data.CompanyId && x.QuoteId == data.QuoteId && x.AcceptedOptionId == data.AcceptedOptionId &&
            x.ServiceCode == "QUOTE_DISCREPANCY", cancellationToken);
        if (review is null)
            throw new InvalidOperationException("The original Operations review has not arrived.");

        if (review.RecordRequester(data.SubmittedBy, data.SubmittedByName, data.SubmittedByTeam, data.SubmittedAtUtc))
            await db.SaveChangesAsync(cancellationToken);
    }
}
