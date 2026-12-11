using System.Globalization;
using System.Text.Json;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Domain.Rates.Entities;

namespace Dhole.Pricing.Api.Services;

/// <summary>One definition of a reportable commercial sale for API and Excel.</summary>
public static class CommercialReportSalePolicy
{
    public static string? ResolveStatus(RateStatus status, bool pendingReapproval, DateTime? acceptedAtUtc)
    {
        if (status is RateStatus.Cancelled or RateStatus.QUOVinculada)
            return null;
        if (status is RateStatus.RejectedByClient or RateStatus.Closed)
            return "RejectedByClient";
        if (RateHeader.HasActiveCommercialAcceptance(status, pendingReapproval, acceptedAtUtc))
            return "AcceptedByClient";
        return status is RateStatus.Sent or RateStatus.RequestedByClient ? "Sent" : null;
    }

    public static DateTime? ResolveDate(DateTime? persisted, DateTime? historical) =>
        historical.HasValue && (!persisted.HasValue || historical.Value < persisted.Value)
            ? historical : persisted;

    public const string ClientAcceptanceEvent = "pricing.rate.accepted_by_client";
    public const string QuoteAcceptanceEvent = "pricing.quote.accepted.v1";

    public static bool TryReadAcceptance(string payload, out Guid rateId, out DateTime acceptedAt) =>
        TryReadAcceptance(ClientAcceptanceEvent, payload, out rateId, out acceptedAt);

    public static bool TryReadAcceptance(string eventName, string payload, out Guid rateId, out DateTime acceptedAt)
    {
        rateId = Guid.Empty;
        acceptedAt = default;
        var dateProperty = eventName switch
        {
            ClientAcceptanceEvent => "occurredAt",
            QuoteAcceptanceEvent => "acceptedAtUtc",
            _ => null
        };
        if (dateProperty is null) return false;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("rateId", out var id) || id.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(id.GetString(), out rateId) || rateId == Guid.Empty ||
                !root.TryGetProperty(dateProperty, out var timestamp) || timestamp.ValueKind != JsonValueKind.String)
                return false;
            var value = timestamp.GetString()!;
            // Offset-less timestamps cannot establish a commercial date.
            if (!(value.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ||
                (value.Length >= 6 && (value[^6] == '+' || value[^6] == '-') && value[^3] == ':')))
                return false;
            if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var instant))
                return false;
            acceptedAt = instant.UtcDateTime;
            return acceptedAt <= DateTime.UtcNow;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
