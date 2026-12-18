using System.Text.Json.Nodes;
using System.Text.Json;

namespace Dhole.Pricing.Application.Features.Rates.SetRateStatus;

/// <summary>Checks durable acceptance evidence without reconstructing it from mutable rate fields.</summary>
public static class AcceptanceRecoveryEvidence
{
    public static string? Mismatch(JsonElement payload, Guid rateId, Guid quoteId,
        string? quoteNumber, int revision, DateTime acceptedAtUtc, Guid? crmAccountId)
    {
        if (payload.ValueKind != JsonValueKind.Object)
            return "payload";
        if (!MatchesId("rateId", rateId))
            return "rateId";
        if (!MatchesId("quoteId", quoteId))
            return "quoteId";
        if (!MatchesId("acceptedOptionId", rateId))
            return "acceptedOptionId";
        if (!payload.TryGetProperty("acceptedByUserId", out var actor) || actor.ValueKind != JsonValueKind.String ||
            !actor.TryGetGuid(out var actorId) || actorId == Guid.Empty)
            return "acceptedByUserId";
        if (string.IsNullOrWhiteSpace(quoteNumber) || !payload.TryGetProperty("quoteNumber", out var quote) ||
            quote.ValueKind != JsonValueKind.String || quote.GetString() != quoteNumber)
            return "quoteNumber";
        if (!payload.TryGetProperty("commercialRevision", out var commercialRevision) ||
            commercialRevision.ValueKind != JsonValueKind.Number || !commercialRevision.TryGetInt32(out var savedRevision) ||
            savedRevision != revision)
            return "commercialRevision";
        if (crmAccountId.HasValue && !MatchesId("crmAccountId", crmAccountId.Value))
            return "crmAccountId";
        if (!payload.TryGetProperty("acceptedAtUtc", out var date) || date.ValueKind != JsonValueKind.String ||
            !date.TryGetDateTime(out var recorded) || recorded.Kind == DateTimeKind.Unspecified ||
            !SamePersistedTimestamp(recorded.ToUniversalTime(), acceptedAtUtc.ToUniversalTime()))
            return "acceptedAtUtc";
        return null;

        bool MatchesId(string name, Guid expected)
            => payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
               value.TryGetGuid(out var actual) && actual == expected && expected != Guid.Empty;
    }

    /// <summary>Only a committed, matching acceptance transition identifies the actor for reconstruction.</summary>
    public static Guid? ReconstructionActor(string auditJson, JsonNode currentSnapshot)
    {
        try
        {
            var audit = JsonNode.Parse(auditJson)?.AsObject();
            if (audit is null || audit["sourceService"]?.GetValue<string>() != "DholePricingService" ||
                !Guid.TryParse(audit["userId"]?.GetValue<string>(), out var actor) || actor == Guid.Empty)
                return null;
            var before = JsonNode.Parse(audit["beforeJson"]?.GetValue<string>() ?? "null") as JsonObject;
            var after = JsonNode.Parse(audit["afterJson"]?.GetValue<string>() ?? "null") as JsonObject;
            if (before?["status"] is null || before["status"]!.GetValue<string>() == "AcceptedByClient" ||
                after?["status"]?.GetValue<string>() != "AcceptedByClient" ||
                !DateTime.TryParse(after["acceptedAtUtc"]?.GetValue<string>(), null,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var originalDate) ||
                !DateTime.TryParse(currentSnapshot["acceptedAtUtc"]?.GetValue<string>(), null,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var persistedDate) ||
                originalDate.Kind == DateTimeKind.Unspecified || persistedDate.Kind == DateTimeKind.Unspecified ||
                !SamePersistedTimestamp(originalDate.ToUniversalTime(), persistedDate.ToUniversalTime()))
                return null;
            // Only timestamp precision loss is accepted, never an altered snapshot.
            after["acceptedAtUtc"] = currentSnapshot["acceptedAtUtc"]?.DeepClone();
            return JsonNode.DeepEquals(after, currentSnapshot) ? actor : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    // PostgreSQL timestamptz stores microseconds; .NET DateTime / JSON retain
    // 100-nanosecond ticks. Permit only loss/rounding of that sub-microsecond
    // precision, not a different acceptance timestamp.
    private static bool SamePersistedTimestamp(DateTime original, DateTime persisted)
        => original == persisted ||
           (persisted.Ticks % 10 == 0 && Math.Abs(original.Ticks - persisted.Ticks) < 10);
}
