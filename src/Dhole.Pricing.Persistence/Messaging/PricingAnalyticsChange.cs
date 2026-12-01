using System.Text.Json;
using CustomCodeFramework.Messaging.Outbox;
using Microsoft.Extensions.Configuration;

namespace Dhole.Pricing.Persistence.Messaging;

/// <summary>Internal dirty-record signals, not financial snapshots or authorization grants.</summary>
public static class PricingAnalyticsChange
{
    public const string EventName = "pricing.analytics.record.changed.v1";
    public const string StreamName = "dhole.analytics.ingestion.events";
    public const string EnableKey = "Analytics:ChangeProducer:Enabled";

    public static bool IsEnabled(IConfiguration? config) =>
        string.Equals(config?[EnableKey], "true", StringComparison.OrdinalIgnoreCase);

    public static OutboxMessage Create(string entityKind, Guid recordId, string action,
        DateTimeOffset occurredAtUtc)
    {
        if (entityKind is not ("rate" or "cost") || action is not ("created" or "updated" or "deleted") ||
            recordId == Guid.Empty || occurredAtUtc.Offset != TimeSpan.Zero || occurredAtUtc == default)
            throw new ArgumentException("Invalid Pricing analytics change.");
        var eventId = Guid.NewGuid();
        return new OutboxMessage
        {
            EventId = eventId, EventType = EventName, EventName = EventName,
            SourceService = "DholePricingService", CorrelationId = eventId.ToString("D"),
            Status = OutboxMessageStatus.Pending, RetryCount = 0,
            CreatedAtUtc = occurredAtUtc.UtcDateTime,
            PayloadJson = JsonSerializer.Serialize(new
            {
                eventId, sourceService = "DholePricingService", eventName = EventName,
                schemaVersion = 1, occurredAtUtc, entityKind, recordId, action
            })
        };
    }

    public static string ResolveStream(IConfiguration config)
    {
        var target = config["Redis:AnalyticsIngestion:StreamName"] ?? StreamName;
        if (string.IsNullOrWhiteSpace(target) ||
            target == PricingRealtimeInvalidation.StreamName ||
            target == (config["Redis:Streams:DefaultStreamName"] ?? "dhole.pricing.events") ||
            target == (config["Redis:Streams:OperationsStreamName"] ?? "dhole.operations.events") ||
            target is "dhole.audit.events" or "dhole.notifications.events" or "dhole.pricing.events" or "dhole.operations.events")
            throw new InvalidOperationException("Analytics requires an isolated ingestion stream.");
        return target;
    }
}
