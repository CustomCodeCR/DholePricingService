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
        Guid? QuoteId, Guid? AcceptedOptionId, DateTimeOffset? RequestedAtUtc, string? EvidenceJson = null);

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
        var previous = await db.OperationsReviewRequests.AsNoTracking()
            .SingleOrDefaultAsync(x => x.OperationsRequestId == message.ReviewRequestId, cancellationToken);
        if (previous is not null)
        {
            if (!previous.MatchesRequest(review))
                throw new InvalidOperationException("Conflicting Operations commercial review request identity.");
            if (review.EvidenceJson is not null)
            {
                if (previous.EvidenceJson is not null && previous.EvidenceJson != review.EvidenceJson)
                    throw new InvalidOperationException("Conflicting immutable Operations review evidence.");
                if (previous.EvidenceJson is null)
                {
                    var persisted = await db.OperationsReviewRequests.SingleAsync(x => x.Id == previous.Id, cancellationToken);
                    if (persisted.EvidenceJson is not null && persisted.EvidenceJson != review.EvidenceJson)
                        throw new InvalidOperationException("Conflicting immutable Operations review evidence.");
                    if (persisted.EvidenceJson is null)
                    {
                        persisted.EvidenceJson = review.EvidenceJson;
                        persisted.Version++;
                        await db.SaveChangesAsync(cancellationToken);
                    }
                }
            }
            return;
        }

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
            if (concurrent is not null && concurrent.MatchesRequest(review) &&
                (review.EvidenceJson is null || concurrent.EvidenceJson == review.EvidenceJson))
                return;
            throw;
        }
        logger.LogInformation(
            "Operations Pricing review request {RequestId} persisted for {Idtra}",
            message.ReviewRequestId, message.Idtra);
    }
}
