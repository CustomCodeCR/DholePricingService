using System.Text.Json;
using System.Text.Json.Nodes;
using CustomCodeFramework.Redis.Streams.Abstractions;
using CustomCodeFramework.Redis.Streams.Messages;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Worker.Streams;

internal sealed class OperationsPricingReviewReconciledStreamHandler(ServiceDbContext db) : IRedisStreamMessageHandler
{
    public string MessageType => "operations.pricing-review.reconciled.v1";
    private sealed record Result(Guid PricingReviewId, Guid OperationsRequestId, Guid CaseId,
        Guid CompanyId, Guid QuoteId, Guid AcceptedOptionId, long Version, int? SavedRevision,
        bool Matched, string Reason, string? Outcome = null, string? EvidenceJson = null,
        JsonElement[]? Resolutions = null);
    public async Task HandleAsync(RedisStreamEnvelope envelope, CancellationToken cancellationToken = default)
    {
        var result = PricingExtractionStreamPayloadReader.Read<Result>(envelope);
        if (result.PricingReviewId == Guid.Empty || result.Version < 2 ||
            (result.Outcome is null ? result.SavedRevision is null or < 2 :
                result.Outcome is not ("NO_PRICE_CHANGE_REQUIRED" or "PARTIAL_VALIDATION" or "CORRECTION_REQUESTED" or "RESOLVED_MODIFIED")) ||
            string.IsNullOrWhiteSpace(result.Reason) || result.Reason.Length > 2000)
            throw new InvalidOperationException("Invalid Operations reconciliation acknowledgement.");
        var review = await db.OperationsReviewRequests.SingleOrDefaultAsync(x => x.Id == result.PricingReviewId
            && x.OperationsRequestId == result.OperationsRequestId && x.CaseId == result.CaseId
            && x.CompanyId == result.CompanyId && x.QuoteId == result.QuoteId
            && x.AcceptedOptionId == result.AcceptedOptionId, cancellationToken);
        if (review is null) throw new InvalidOperationException("Operations reconciliation identity mismatch.");
        if (review.Version != result.Version)
        {
            if (review.Version > result.Version && result.Outcome == "CORRECTION_REQUESTED" &&
                result.Resolutions is { Length: > 0 } && review.EvidenceJson is not null)
            {
                var evidence = JsonNode.Parse(review.EvidenceJson)!.AsObject();
                var previous = evidence["pricingDecisions"]?.AsArray();
                var decisions = previous ?? new JsonArray();
                if (decisions.Any(x => x?["pricingDecisionVersion"]?.GetValue<long>() == result.Version)) return;
                foreach (var item in result.Resolutions)
                {
                    var resolution = JsonNode.Parse(item.GetRawText())!.AsObject();
                    resolution["pricingDecisionVersion"] = result.Version;
                    decisions.Add(resolution);
                }
                if (previous is null) evidence["pricingDecisions"] = decisions;
                review.EvidenceJson = evidence.ToJsonString();
                await db.SaveChangesAsync(cancellationToken);
            }
            return;
        }
        if (result.SavedRevision.HasValue ? review.Status != "REVISION_REQUIRED" : review.WorkStatus != "AwaitingOperations") return;

        var next = result.EvidenceJson ?? review.EvidenceJson;
        if (next is not null && result.Resolutions is { Length: > 0 })
        {
            var evidence = JsonNode.Parse(next)!.AsObject();
            var previous = review.EvidenceJson is null ? null : JsonNode.Parse(review.EvidenceJson)?["pricingDecisions"];
            var decisions = previous?.DeepClone().AsArray() ?? new JsonArray();
            foreach (var item in result.Resolutions)
            {
                var resolution = JsonNode.Parse(item.GetRawText())!.AsObject();
                resolution["pricingDecisionVersion"] = result.Version;
                decisions.Add(resolution);
            }
            evidence["pricingDecisions"] = decisions;
            next = evidence.ToJsonString();
        }
        else if (result.EvidenceJson is not null && review.EvidenceJson is not null &&
                 JsonNode.Parse(review.EvidenceJson)?["pricingDecisions"] is JsonArray existingDecisions)
        {
            var evidence = JsonNode.Parse(result.EvidenceJson)!.AsObject();
            evidence["pricingDecisions"] = existingDecisions.DeepClone();
            next = evidence.ToJsonString();
        }
        review.EvidenceJson = next;
        review.Status = result.Matched
            ? (result.SavedRevision.HasValue ? "RESOLVED_MODIFIED" : "NO_PRICE_CHANGE_REQUIRED")
            : (result.SavedRevision.HasValue && result.EvidenceJson is null ? "REVISION_REQUIRED" : "PENDING_REVIEW");
        if (result.Matched || review.Status == "PENDING_REVIEW")
        {
            review.ClearLease();
            review.WorkStatus = !result.Matched && result.Outcome == "CORRECTION_REQUESTED" &&
                result.Resolutions is { Length: > 0 } ? "CorrectionRequested" : null;
            review.WorkVersion++;
            review.PreparedRevisionNumber = null;
        }
        review.DecisionReason = result.Reason;
        review.DecidedAtUtc = DateTimeOffset.UtcNow;
        review.Version++;
        await db.SaveChangesAsync(cancellationToken);
    }
}
