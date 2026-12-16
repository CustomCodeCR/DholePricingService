using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Dhole.Pricing.Persistence.Messaging;

/// <summary>
/// Typed and PII-free F6.02 invalidations. They are queued in Pricing's
/// existing EF Outbox in the same SaveChanges transaction as RateHeader.
/// </summary>
public static class PricingRealtimeInvalidation
{
    public const string ReleaseId = "rt-20261107-01";
    public const string StreamName = "dhole.pricing.realtime.v1";

    public static bool IsEnabled(IConfiguration? config) =>
        config?.GetValue<bool>("Features:UniversalRealtimeEnabled") == true &&
        config.GetValue<bool>("Realtime:Outbox:Enabled") &&
        config.GetValue<bool>("Realtime:BatchApproved") &&
        string.Equals(config["Realtime:ReleaseId"], ReleaseId, StringComparison.Ordinal);

    public static bool IsRealtimeEvent(string eventName) => eventName is
        "pricing.rate.created.v1" or "pricing.rate.updated.v1" or "pricing.rate.deleted.v1"
        or "pricing.rate-list.changed.v1" or "pricing.cost-list.changed.v1";

    public static string EventType(string action) => action switch
    {
        "created" => "pricing.rate.created.v1",
        "updated" => "pricing.rate.updated.v1",
        "deleted" => "pricing.rate.deleted.v1",
        _ => throw new ArgumentException("Unsupported Pricing rate action.", nameof(action))
    };


    public static string CollectionEnvelope(Guid eventId, string kind, DateTimeOffset occurredAt,
        string correlationId)
    {
        var id = kind switch
        {
            "rate-list" => Guid.Parse("00000000-0000-4000-8000-000000000044"),
            "cost-list" => Guid.Parse("00000000-0000-4000-8000-000000000043"),
            _ => throw new ArgumentException("Unsupported Pricing collection.", nameof(kind))
        };
        if (eventId == Guid.Empty || occurredAt.Offset != TimeSpan.Zero ||
            string.IsNullOrWhiteSpace(correlationId))
            throw new ArgumentException("Invalid collection invalidation.");
        return JsonSerializer.Serialize(new
        {
            eventId,
            eventType = "pricing." + kind + ".changed.v1",
            schemaVersion = 1,
            aggregateType = kind,
            aggregateId = id.ToString("D"),
            // A monotonic-ish notification hint, never the business row version.
            aggregateVersion = Math.Max(1L, occurredAt.ToUnixTimeMilliseconds()),
            occurredAtUtc = occurredAt,
            producer = "DholePricingService",
            correlationId,
            audienceRef = "pricing:" + kind + ":" + id.ToString("D"),
            payload = new { changedFields = new[] { "collection" } }
        });
    }

    public static string Envelope(
        Guid eventId, Guid rateId, int revision, string action,
        DateTimeOffset occurredAt, string correlationId)
    {
        if (eventId == Guid.Empty || rateId == Guid.Empty || revision < 1 ||
            occurredAt.Offset != TimeSpan.Zero ||
            string.IsNullOrWhiteSpace(correlationId))
            throw new ArgumentException("Invalid minimal Pricing realtime envelope.");
        var eventType = EventType(action);
        return JsonSerializer.Serialize(new
        {
            eventId,
            eventType,
            schemaVersion = 1,
            aggregateType = "rate",
            aggregateId = rateId.ToString("D"),
            aggregateVersion = revision,
            occurredAtUtc = occurredAt,
            producer = "DholePricingService",
            correlationId,
            audienceRef = $"pricing:rate:{rateId:D}",
            payload = new { changedFields = new[] { "rate" } }
        });
    }
}
