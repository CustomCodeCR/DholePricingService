using System.Text.Json;
using CustomCodeFramework.Redis.Streams.Abstractions;
using CustomCodeFramework.Redis.Streams.Messages;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Worker.Streams;

/// <summary>
/// Operations requests become durable Pricing work items, not implicit
/// quotation price/cost changes. Idempotency is the Operations request UUID.
/// </summary>
internal sealed class OperationsPricingReviewRequestedStreamHandler(
    ServiceDbContext db,
    ILogger<OperationsPricingReviewRequestedStreamHandler> logger)
    : IRedisStreamMessageHandler
{
    public string MessageType => "operations.pricing-review.requested.v1";

    private sealed record Request(
        Guid CaseId, string Idtra, Guid CompanyId, Guid ReviewRequestId,
        Guid ServiceId, string ServiceCode, string Reason, Guid RequestedBy,
        Guid? QuoteId, Guid? AcceptedOptionId, DateTimeOffset? RequestedAtUtc, string? EvidenceJson = null,
        Guid? LegacyServiceId = null, string? LegacyServiceCode = null, long? RecoveryPricingVersion = null,
        int? PreferredPricingStep = null, Guid? SupersededPickupRequestId = null);

    internal static bool ResolvedInOperations(string? evidence)
    {
        if (evidence is null) return false;
        using var doc = JsonDocument.Parse(evidence);
        var root = doc.RootElement;
        return root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("resolvedInOperations", out var resolved) && resolved.ValueKind == JsonValueKind.True &&
            root.TryGetProperty("amendmentVersion", out var version) && version.TryGetInt64(out var amendment) && amendment > 0 &&
            root.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array && rows.GetArrayLength() == 0;
    }

    private static void ValidateEvidence(string? evidence)
    {
        if (evidence is null) return; // old producers remain compatible
        if (evidence.Length > 262144) throw new InvalidOperationException("Operations review evidence too large.");
        using var doc = JsonDocument.Parse(evidence);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("schemaVersion", out var schema) || !schema.TryGetInt32(out var version) || version != 1 ||
            !root.TryGetProperty("commercialRevision", out var revision) || !revision.TryGetInt32(out var revisionNumber) || revisionNumber < 1 ||
            !root.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Operations review evidence is invalid.");
        if (root.TryGetProperty("amendmentVersion", out var amendment) &&
            (!amendment.TryGetInt64(out var amendmentNumber) || amendmentNumber < 0 ||
            (amendmentNumber > 0 && (!root.TryGetProperty("amendedAtUtc", out var amendedAt) ||
                amendedAt.ValueKind != JsonValueKind.String || !amendedAt.TryGetDateTimeOffset(out _)))))
            throw new InvalidOperationException("Invalid Operations review amendment version.");
        foreach (var row in rows.EnumerateArray())
            if (row.ValueKind != JsonValueKind.Object ||
                !row.TryGetProperty("Field", out var field) || field.ValueKind != JsonValueKind.String ||
                !row.TryGetProperty("Label", out var label) || label.ValueKind != JsonValueKind.String ||
                !row.TryGetProperty("Status", out var status) || status.ValueKind != JsonValueKind.String || status.GetString() != "CHANGED")
                throw new InvalidOperationException("Operations review evidence row is invalid.");
    }

    public async Task HandleAsync(RedisStreamEnvelope envelope,
        CancellationToken cancellationToken = default)
    {
        var message = PricingExtractionStreamPayloadReader.Read<Request>(envelope);
        if (message.CaseId == Guid.Empty || message.CompanyId == Guid.Empty ||
            message.ReviewRequestId == Guid.Empty || message.ServiceId == Guid.Empty ||
            message.RequestedBy == Guid.Empty || string.IsNullOrWhiteSpace(message.Idtra) || !message.Idtra.StartsWith("IDTRA",
                StringComparison.Ordinal) || message.Idtra.Length > 32 ||
            string.IsNullOrWhiteSpace(message.ServiceCode) ||
            message.ServiceCode.Length > 60 ||
            string.IsNullOrWhiteSpace(message.Reason) ||
            message.Reason.Length is < 10 or > 2000)
            throw new InvalidOperationException("Operations commercial review event is invalid.");

        ValidateEvidence(message.EvidenceJson);
        // New producers include the routing hint; old events remain compatible.
        // Always validate it against the immutable commercial rows.
        if (message.PreferredPricingStep.HasValue &&
            message.PreferredPricingStep != PricingOperationsReviewRequest.PreferredPricingStepFor(
                message.ServiceCode.Trim().ToUpperInvariant(), message.EvidenceJson))
            throw new InvalidOperationException("Operations review step disagrees with the persisted evidence.");
        var isRecovery = message.LegacyServiceId.HasValue || message.LegacyServiceCode is not null || message.RecoveryPricingVersion.HasValue;
        if (isRecovery && (message.LegacyServiceId is null || message.LegacyServiceId == Guid.Empty ||
            message.LegacyServiceId == message.ReviewRequestId || string.IsNullOrWhiteSpace(message.LegacyServiceCode) ||
            message.LegacyServiceCode.Length > 60 || message.RecoveryPricingVersion is null or < 1 ||
            message.ServiceCode != "QUOTE_DISCREPANCY" || message.ServiceId != message.ReviewRequestId ||
            message.QuoteId is null || message.AcceptedOptionId is null || message.EvidenceJson is null))
            throw new InvalidOperationException("Invalid recovery identity.");
        var review = new PricingOperationsReviewRequest
        {
            OperationsRequestId = message.ReviewRequestId,
            CaseId = message.CaseId, Idtra = message.Idtra,
            CompanyId = message.CompanyId, ServiceId = message.ServiceId,
            ServiceCode = message.ServiceCode.Trim().ToUpperInvariant(),
            QuoteId = message.QuoteId,
            AcceptedOptionId = message.AcceptedOptionId,
            Reason = message.Reason.Trim(), EvidenceJson = message.EvidenceJson, RequestedBy = message.RequestedBy,
            RequestedAtUtc = message.RequestedAtUtc ?? DateTimeOffset.UtcNow
        };
        var amendmentVersion = review.EvidenceAmendmentVersion();
        if (amendmentVersion > 0 && (review.ServiceCode != "QUOTE_DISCREPANCY" || review.ServiceId != review.OperationsRequestId ||
            review.QuoteId is null || review.AcceptedOptionId is null))
            throw new InvalidOperationException("Only a linked quote discrepancy can be amended.");
        var previous = await db.OperationsReviewRequests
            .SingleOrDefaultAsync(x => x.OperationsRequestId == message.ReviewRequestId, cancellationToken);
        if (message.SupersededPickupRequestId is Guid pickupId)
        {
            if (previous is null || !previous.MatchesRequest(review, includeReason: false) || !previous.IsOpen ||
                previous.ServiceCode != "QUOTE_DISCREPANCY" || pickupId == previous.OperationsRequestId)
                throw new InvalidOperationException("Invalid canonical EXW consolidation identity.");
            var pickup = await db.OperationsReviewRequests.SingleOrDefaultAsync(x =>
                x.OperationsRequestId == pickupId && x.CompanyId == review.CompanyId && x.CaseId == review.CaseId &&
                x.QuoteId == review.QuoteId && x.AcceptedOptionId == review.AcceptedOptionId && x.Idtra == review.Idtra, cancellationToken);
            if (pickup is null) throw new InvalidOperationException("Legacy pickup review has not arrived.");
            var version = pickup.Version;
            if (!pickup.TrySupersedePickupWith(previous, DateTimeOffset.UtcNow))
                throw new InvalidOperationException("Legacy pickup contains independent commercial decisions.");
            if (pickup.Version != version) await db.SaveChangesAsync(cancellationToken);
            return;
        }
        if (previous is not null)
        {
            if (previous.IsRecoveredLegacyReplay(review)) return;
            if (isRecovery && previous.IsLegacyExwPickup)
            {
                if (!previous.TryRecoverLegacyExw(review, message.LegacyServiceId!.Value,
                    message.LegacyServiceCode!, message.RecoveryPricingVersion!.Value))
                    throw new InvalidOperationException("Legacy EXW review changed before verified recovery.");
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            previous.PreserveRecoveredLegacyIdentity(review);
            var persistedVersion = previous.EvidenceAmendmentVersion();
            if (!previous.MatchesRequest(review, includeReason: amendmentVersion == 0 && persistedVersion == 0))
                throw new InvalidOperationException("Conflicting Operations commercial review request identity.");
            // Ignore old deliveries and apply a newer explicit amendment exactly once.
            if (amendmentVersion < persistedVersion) return;
            if (amendmentVersion > persistedVersion)
            {
                var awaitingDecision = previous.WorkStatus == "AwaitingOperations" && previous.IsOpen && previous.PreparedRevisionNumber is null;
                previous.Reason = review.Reason;
                previous.PreservePricingDecisions(review);
                previous.EvidenceJson = review.EvidenceJson;
                if (previous.PreparedRevisionNumber is int prepared && await db.RateHeaders.AsNoTracking()
                    .AnyAsync(rate => rate.Id == previous.AcceptedOptionId && !rate.IsDeleted &&
                        rate.RevisionNumber == prepared && rate.Status == Dhole.Pricing.Domain.Rates.Enums.RateStatus.AcceptedByClient &&
                        !rate.PendingReapproval && !rate.RequiredApproval && rate.AcceptedAtUtc.HasValue, cancellationToken) &&
                    previous.ResetSupersededPreparation(prepared))
                {
                    await db.SaveChangesAsync(cancellationToken);
                    return;
                }
                if (ResolvedInOperations(review.EvidenceJson) && previous.PreparedRevisionNumber is null)
                {
                    previous.Status = "NO_PRICE_CHANGE_REQUIRED";
                    previous.PreparedRevisionNumber = null;
                    previous.DecisionReason = review.Reason;
                    previous.DecidedAtUtc = review.EvidenceAmendedAtUtc();
                    previous.DecidedBy = null;
                }
                else if (previous.PreparedRevisionNumber is null)
                {
                    previous.Status = "PENDING_REVIEW";
                    previous.DecidedBy = null;
                    previous.DecidedAtUtc = null;
                    previous.DecisionReason = null;
                }
                else
                {
                    previous.Status = "REVISION_REQUIRED";
                    if (previous.DecisionReason != PricingOperationsReviewRequest.ApprovedMarker(previous.PreparedRevisionNumber.Value))
                        previous.DecisionReason = PricingOperationsReviewRequest.PreparedMarker(previous.PreparedRevisionNumber.Value);
                }
                if (!previous.IsOpen || previous.PreparedRevisionNumber.HasValue || previous.WorkStatus == "CorrectionRequested")
                {
                    previous.ClearLease();
                    previous.WorkStatus = previous.PreparedRevisionNumber.HasValue && !previous.HasUndecidedFields()
                        ? "AwaitingCommercial" : null;
                    if (previous.EvidenceJson is not null) previous.SetPendingFieldDecision(null);
                }
                else if (awaitingDecision) previous.WorkStatus = "AwaitingOperations";
                previous.WorkVersion++;
                previous.Version++;
                // Existing DbContext enqueues the Pricing realtime collection invalidation atomically.
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            if (amendmentVersion > 0 && !previous.MatchesRequest(review))
                throw new InvalidOperationException("Conflicting evidence for the same amendment version.");
            if (review.EvidenceJson is not null)
            {
                if (!string.IsNullOrWhiteSpace(previous.EvidenceJson) && previous.IncomingEvidence() != review.IncomingEvidence())
                    throw new InvalidOperationException("Conflicting immutable Operations review evidence.");
                if (string.IsNullOrWhiteSpace(previous.EvidenceJson))
                {
                    var persisted = await db.OperationsReviewRequests.SingleAsync(x => x.Id == previous.Id, cancellationToken);
                    if (!string.IsNullOrWhiteSpace(persisted.EvidenceJson) && persisted.IncomingEvidence() != review.IncomingEvidence())
                        throw new InvalidOperationException("Conflicting immutable Operations review evidence.");
                    if (string.IsNullOrWhiteSpace(persisted.EvidenceJson))
                    {
                        persisted.EvidenceJson = review.EvidenceJson;
                        persisted.Version++;
                        await db.SaveChangesAsync(cancellationToken);
                    }
                }
            }
            return;
        }

        if (isRecovery) throw new InvalidOperationException("Cannot recover an unknown Pricing work item.");
        if (message.AcceptedOptionId.HasValue &&
            !await db.RateHeaders.AsNoTracking().AnyAsync(
                x => x.Id == message.AcceptedOptionId.Value && !x.IsDeleted,
                cancellationToken))
            throw new InvalidOperationException("Pricing cannot resolve accepted option for review.");

        db.OperationsReviewRequests.Add(review);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var concurrent = await db.OperationsReviewRequests.AsNoTracking()
                .SingleOrDefaultAsync(x => x.OperationsRequestId == message.ReviewRequestId, cancellationToken);
            if (concurrent is not null && concurrent.MatchesRequest(review, includeReason: false) &&
                (concurrent.EvidenceAmendmentVersion() > amendmentVersion ||
                (concurrent.MatchesRequest(review) && (review.EvidenceJson is null || concurrent.IncomingEvidence() == review.IncomingEvidence()))))
                return;
            throw;
        }
        logger.LogInformation(
            "Operations Pricing review request {RequestId} persisted for {Idtra}",
            message.ReviewRequestId, message.Idtra);
    }
}
