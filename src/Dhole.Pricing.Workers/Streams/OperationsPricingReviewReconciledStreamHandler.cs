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
        JsonElement[]? Resolutions = null, long? AmendmentVersion = null, bool DirectFieldDecision = false);
    public async Task HandleAsync(RedisStreamEnvelope envelope, CancellationToken cancellationToken = default)
    {
        var result = PricingExtractionStreamPayloadReader.Read<Result>(envelope);
        if (result.PricingReviewId == Guid.Empty || result.Version < 2 ||
            (result.Outcome is null ? result.SavedRevision is null or < 2 :
                result.Outcome is not ("NO_PRICE_CHANGE_REQUIRED" or "PARTIAL_VALIDATION" or "CORRECTION_REQUESTED" or "RESOLVED_MODIFIED" or "APPLY")) ||
            string.IsNullOrWhiteSpace(result.Reason) || result.Reason.Length > 2000)
            throw new InvalidOperationException("Invalid Operations reconciliation acknowledgement.");
        var review = await db.OperationsReviewRequests.SingleOrDefaultAsync(x => x.Id == result.PricingReviewId
            && x.OperationsRequestId == result.OperationsRequestId && x.CaseId == result.CaseId
            && x.CompanyId == result.CompanyId && x.QuoteId == result.QuoteId
            && x.AcceptedOptionId == result.AcceptedOptionId, cancellationToken);
        if (review is null) throw new InvalidOperationException("Operations reconciliation identity mismatch.");
        var acceptedRevision = result.SavedRevision.HasValue;
        var applies = acceptedRevision
            ? review.Status == "REVISION_REQUIRED" &&
                review.PreparedRevisionNumber == result.SavedRevision &&
                (review.Version == result.Version || result.AmendmentVersion.HasValue && review.Version > result.Version)
            : (review.WorkStatus == "AwaitingOperations" &&
                (review.Version == result.Version || (result.DirectFieldDecision && review.AwaitsFieldDecision(result.Version)))) ||
                (result.DirectFieldDecision && review.IsOpen &&
                    review.WorkStatus != "AwaitingOperations" && result.Version == review.Version &&
                    result.AmendmentVersion > review.EvidenceAmendmentVersion() &&
                    result.EvidenceJson is not null);
        var newerEvidence = result.AmendmentVersion < review.EvidenceAmendmentVersion();
        var incoming = applies && !newerEvidence ? result.EvidenceJson : null;
        var next = incoming ?? review.EvidenceJson;
        if (next is not null)
        {
            var projection = new Dhole.Pricing.Domain.Rates.Entities.PricingOperationsReviewRequest {
                EvidenceJson = next, PreparedRevisionNumber = review.PreparedRevisionNumber
            };
            review.PreserveRecoveredLegacyIdentity(projection);
            review.PreservePricingDecisions(projection);
            if (applies && !acceptedRevision) projection.SetPendingFieldDecision(null);
            var evidence = JsonNode.Parse(projection.EvidenceJson!)!.AsObject();
            if (result.Resolutions is { Length: > 0 } && result.Version <= review.Version)
            {
                var previous = evidence["pricingDecisions"]?.AsArray();
                var decisions = previous ?? new JsonArray();
                foreach (var item in result.Resolutions)
                {
                    var resolution = JsonNode.Parse(item.GetRawText())!.AsObject();
                    if (decisions.Any(x => x?["pricingDecisionVersion"]?.GetValue<long>() == result.Version &&
                        JsonNode.DeepEquals(x?["Field"], resolution["Field"]) &&
                        JsonNode.DeepEquals(x?["outcome"], resolution["outcome"]))) continue;
                    resolution["pricingDecisionVersion"] = result.Version;
                    decisions.Add(resolution);
                }
                if (previous is null) evidence["pricingDecisions"] = decisions;
            }
            projection.EvidenceJson = evidence.ToJsonString();
            if (applies && result.Resolutions is { Length: > 0 })
            {
                if (result.Outcome == "APPLY")
                {
                    foreach (var item in result.Resolutions)
                    {
                        if (!item.TryGetProperty("row", out var row)) continue;
                        projection.SetApplication(row);
                        if (!newerEvidence) continue;
                        var field = row.GetProperty("Field").GetString()!;
                        using var current = JsonDocument.Parse(projection.EvidenceJson!);
                        if (!current.RootElement.TryGetProperty("rows", out var rows) ||
                            !rows.EnumerateArray().Any(active => active.GetProperty("Field").GetString() == field &&
                                projection.HasApplication(active)))
                            projection.RemoveApplications([field]);
                    }
                }
                else if (result.DirectFieldDecision)
                {
                    review.RequireRevisionUpdateForRemovedApplications(projection);
                    projection.RemoveApplications(result.Resolutions
                        .Where(item => !newerEvidence || item.TryGetProperty("row", out var row) && projection.HasApplication(row))
                        .Select(item => item.GetProperty("Field").GetString()!));
                }
            }
            next = projection.EvidenceJson;
        }
        if (!applies)
        {
            // An amendment may arrive before the acknowledgement. Keep its
            // decisions without replacing the newer pending evidence or lease.
            if (result.Resolutions is not { Length: > 0 } || next == review.EvidenceJson) return;
            review.EvidenceJson = next;
            review.WorkVersion++;
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        var matched = result.Matched && !newerEvidence;
        if (matched && result.SavedRevision is int revision)
        {
            var evidence = next is null ? new JsonObject() : JsonNode.Parse(next)!.AsObject();
            evidence["resolvedRevisionNumber"] = revision;
            next = evidence.ToJsonString();
        }
        review.EvidenceJson = next;
        if (!acceptedRevision && !matched && result.DirectFieldDecision && review.PreparedRevisionNumber.HasValue)
        {
            review.WorkStatus = review.LockToken.HasValue ? "Working" : review.HasUndecidedFields() ? null : "AwaitingCommercial";
            review.WorkVersion++;
            review.Version++;
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        review.Status = matched
            ? (result.SavedRevision.HasValue ? "RESOLVED_MODIFIED" : "NO_PRICE_CHANGE_REQUIRED")
            : (acceptedRevision && result.EvidenceJson is null ? "REVISION_REQUIRED" : "PENDING_REVIEW");
        if (matched || review.Status == "PENDING_REVIEW")
        {
            if (matched || acceptedRevision || result.Outcome == "CORRECTION_REQUESTED") review.ClearLease();
            review.WorkStatus = !matched && result.Outcome == "CORRECTION_REQUESTED" &&
                result.Resolutions is { Length: > 0 } ? "CorrectionRequested" :
                !matched && review.LockToken.HasValue ? "Working" : null;
            review.WorkVersion++;
            review.PreparedRevisionNumber = null;
        }
        review.DecisionReason = newerEvidence ? "El trámite cambió después de la conciliación. Revise las diferencias vigentes." : result.Reason;
        review.DecidedAtUtc = DateTimeOffset.UtcNow;
        review.Version++;
        await db.SaveChangesAsync(cancellationToken);
    }
}
