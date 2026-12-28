using System.Text.Json;
using CustomCodeFramework.Messaging.Outbox;
using CustomCodeFramework.Messaging.Outbox.Processing;
using CustomCodeFramework.Redis.Streams.Abstractions;
using CustomCodeFramework.Redis.Streams.Messages;
using Dhole.Pricing.Persistence.DbContexts;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Application.Features.Rates.SetRateStatus;
using Dhole.Pricing.Persistence.Messaging;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Worker.Outbox;

internal sealed class OutboxProcessor(
    ServiceDbContext dbContext,
    IRedisStreamPublisher redisStreamPublisher,
    IPricingNotificationRecipientProvider recipientProvider,
    IConfiguration configuration,
    ILogger<OutboxProcessor> logger
) : IOutboxProcessor
{
    public async Task<OutboxProcessingResult> ProcessAsync(
        int batchSize,
        CancellationToken cancellationToken = default
    )
    {
        var messages = await dbContext
            .OutboxMessages.Where(x => x.Status == OutboxMessageStatus.Pending && x.EventName != "pricing.opening.notification.prepare.v1")
            .OrderBy(x => x.CreatedAtUtc)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        if (messages.Count == 0)
        {
            return OutboxProcessingResult.Empty;
        }

        var processedCount = 0;
        var failedCount = 0;
        var maxRetryCount = ReadPositiveInt(
            configuration["Messaging:Outbox:MaxRetryCount"],
            3
        );

        foreach (var message in messages)
        {
            try
            {
                if (OpeningNotificationIdtraGuard.TryGetOpeningRateId(message.EventName, message.PayloadJson, out var rateId))
                {
                    logger.LogInformation("Opening outbox event {EventId} suppressed: obsolete manual-opening notification for RateId={RateId}.",
                        message.EventId, rateId);
                    message.Status = OutboxMessageStatus.Processed;
                    message.ProcessedAtUtc = DateTime.UtcNow;
                    message.ErrorMessage = null;
                    processedCount++;
                    continue;
                }

                // Older queued acceptance payloads omitted a single already assigned IDTRA.
                // Never publish a new allocation for a quote that now has an IDTRA.
                // The historical scanner publishes each authoritative explicit identifier.
                if (message.EventName == "pricing.quote.accepted.v1")
                {
                    using var acceptance = JsonDocument.Parse(message.PayloadJson);
                    var root = acceptance.RootElement;
                    var hasHistorical = root.TryGetProperty("historicalIdtra", out var historical)
                        && historical.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(historical.GetString());
                    if (root.TryGetProperty("rateId", out var rateElement)
                        && rateElement.ValueKind == JsonValueKind.String && rateElement.TryGetGuid(out var acceptedRateId))
                    {
                        var current = await dbContext.RateHeaders.AsNoTracking().Where(r => r.Id == acceptedRateId && !r.IsDeleted)
                            .Select(r => new { r.Status, r.RevisionNumber, r.PendingReapproval, r.AcceptedAtUtc }).SingleOrDefaultAsync(cancellationToken);
                        var revision = root.TryGetProperty("commercialRevision", out var version) &&
                            version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var parsed) ? parsed : 0;
                        var eligible = current is { Status: RateStatus.AcceptedByClient, PendingReapproval: false } &&
                            revision == current.RevisionNumber;
                        if (!eligible && hasHistorical && current is { PendingReapproval: true, AcceptedAtUtc: not null } &&
                            revision > 0 && revision < current.RevisionNumber)
                        {
                            // A draft may have superseded the accepted header before
                            // the Outbox ran. Only its exact archived acceptance and
                            // an explicit IDTRA can still be delivered in that window.
                            var acceptedRevision = await dbContext.Set<RateRevision>().AsNoTracking()
                                .Where(r => r.RateHeaderId == acceptedRateId && r.RevisionNumber < current.RevisionNumber &&
                                    r.Status == nameof(RateStatus.AcceptedByClient))
                                .MaxAsync(r => (int?)r.RevisionNumber, cancellationToken);
                            eligible = revision == acceptedRevision;
                        }
                        if (!eligible || (!hasHistorical && await OpeningNotificationIdtraGuard.HasAssignedIdtraAsync(dbContext, acceptedRateId, cancellationToken)))
                        {
                            logger.LogInformation("Stale acceptance {EventId} suppressed: no longer eligible or superseded by explicit IDTRA reconciliation.", message.EventId);
                            message.Status = OutboxMessageStatus.Processed;
                            message.ProcessedAtUtc = DateTime.UtcNow;
                            message.ErrorMessage = null;
                            processedCount++;
                            continue;
                        }
                    }
                }

                // An authorized withdrawal was committed with its audit/outbox entry.
                // Resolve exactly the two permitted directory users before publishing.
                // Failure follows the existing durable retry/Failed path; never publish an empty list.
                var preparedPayload = await SaleWithdrawalNotificationPolicy.PrepareAsync(
                    message.EventName, message.PayloadJson, recipientProvider, cancellationToken);
                var payload = JsonSerializer.Deserialize<object>(preparedPayload);
                var streamName = ResolveStreamName(message.EventName);

                await redisStreamPublisher.PublishAsync(
                    new RedisStreamMessage
                    {
                        StreamName = streamName,
                        MessageType = message.EventName,
                        Payload = payload ?? preparedPayload,
                        Headers = CreateHeaders(message),
                    },
                    cancellationToken
                );

                if (message.EventName == "pricing.consolidation-schedule.changed.v1" && PricingRealtimeInvalidation.IsEnabled(configuration))
                {
                    // Derived hint shares the durable source event; retry sends the same ID.
                    var hintId = new Guid(System.Security.Cryptography.SHA256.HashData(
                        System.Text.Encoding.UTF8.GetBytes(message.EventId.ToString("D") + ":rate-list")).AsSpan(0,16));
                    var hint = PricingRealtimeInvalidation.CollectionEnvelope(hintId,"rate-list",
                        new DateTimeOffset(message.CreatedAtUtc.ToUniversalTime()),message.CorrelationId ?? message.EventId.ToString("D"));
                    await redisStreamPublisher.PublishAsync(new RedisStreamMessage
                    {
                        StreamName = PricingRealtimeInvalidation.StreamName,
                        MessageType = "pricing.rate-list.changed.v1",
                        Payload = JsonSerializer.Deserialize<object>(hint)!,
                        Headers = new Dictionary<string,string> {
                            ["event_id"]=hintId.ToString("D"),["event_type"]="pricing.rate-list.changed.v1",
                            ["event_name"]="pricing.rate-list.changed.v1",["source_service"]="DholePricingService",
                            ["created_at_utc"]=message.CreatedAtUtc.ToString("O")
                        }
                    }, cancellationToken);
                }
                message.Status = OutboxMessageStatus.Processed;
                message.ProcessedAtUtc = DateTime.UtcNow;
                message.ErrorMessage = null;

                processedCount++;
            }
            catch (OperationCanceledException) when (
                cancellationToken.IsCancellationRequested
            )
            {
                throw;
            }
            catch (Exception exception)
            {
                message.RetryCount++;
                var exhausted = message.RetryCount >= maxRetryCount;
                message.Status = exhausted
                    ? OutboxMessageStatus.Failed
                    : OutboxMessageStatus.Pending;
                message.ErrorMessage = Limit(exception.Message, 4000);

                failedCount++;

                logger.Log(
                    exhausted ? LogLevel.Error : LogLevel.Warning,
                    exception,
                    "Failed to publish Pricing outbox message {EventId}. "
                        + "Attempt {RetryCount}/{MaxRetryCount}; terminal: {Exhausted}.",
                    message.EventId,
                    message.RetryCount,
                    maxRetryCount,
                    exhausted
                );
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        var hasMoreMessages = await dbContext.OutboxMessages.AnyAsync(
            x => x.Status == OutboxMessageStatus.Pending,
            cancellationToken
        );

        return new OutboxProcessingResult(processedCount, failedCount, hasMoreMessages);
    }

    private static int ReadPositiveInt(string? value, int fallback)
    {
        return int.TryParse(value, out var parsed) && parsed > 0
            ? parsed
            : fallback;
    }

    private static string Limit(string value, int maximumLength)
    {
        return value.Length <= maximumLength ? value : value[..maximumLength];
    }

    private string ResolveStreamName(string eventName)
    {
        // Isolate F6 invalidations from Pricing's existing commerce/cache streams.
        // The owner REST endpoint remains authoritative on every delivery.
        if (eventName is "pricing.operations-review.resolved.v1" or "pricing.operations-review.revision-saved.v1" or
            "pricing.operations-review.started.v1" or "pricing.operations-review.recovery-confirmed.v1" or
            "pricing.operations-review.received.v1")
            return configuration["Redis:Streams:OperationsStreamName"]
                ?? "dhole.operations.events";
        if (eventName is "pricing.consolidation-schedule.changed.v1" or "pricing.quote.accepted.v1" or
            "pricing.quote.linked.v1" or "pricing.quote-link.rejected.v1" or "pricing.quote-link.reserved.v1" or "pricing.quote-link.unlinked.v1")
            return configuration["Redis:PricingAcceptance:StreamName"] ?? configuration["Redis:Streams:DefaultStreamName"] ?? "dhole.pricing.events";
        if (PricingRealtimeInvalidation.IsRealtimeEvent(eventName))
            return PricingRealtimeInvalidation.StreamName;
        return configuration[$"Redis:Streams:Destinations:{eventName}"]
            ?? configuration["Redis:Streams:DefaultStreamName"]
            ?? "dhole.pricing.events";
    }

    private static Dictionary<string, string> CreateHeaders(OutboxMessage message)
    {
        var headers = new Dictionary<string, string>
        {
            ["event_id"] = message.EventId.ToString(),
            ["event_type"] = message.EventType,
            ["event_name"] = message.EventName,
            ["source_service"] = message.SourceService,
            ["created_at_utc"] = message.CreatedAtUtc.ToString("O"),
        };

        if (!string.IsNullOrWhiteSpace(message.CorrelationId))
        {
            headers["correlation_id"] = message.CorrelationId;
        }

        return headers;
    }
}
