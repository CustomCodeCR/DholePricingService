using System.Text.Json;

namespace Dhole.Pricing.Api.Endpoints;

// The payload discriminator keeps legacy requests and migrations intact.
internal static class RateModificationRequestPayload
{
    public static bool IsModification(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("kind", out var kind)
                && kind.ValueKind == JsonValueKind.String
                && kind.GetString() == "Modification";
        }
        catch (JsonException) { return false; }
    }

    public static int SourceRevisionNumber(string? json)
    {
        if (!IsModification(json)) return 0;
        try
        {
            using var document = JsonDocument.Parse(json!);
            return document.RootElement.TryGetProperty("modification", out var modification)
                && modification.ValueKind == JsonValueKind.Object
                && modification.TryGetProperty("sourceRevisionNumber", out var revision)
                && revision.ValueKind == JsonValueKind.Number
                && revision.TryGetInt32(out var number) && number > 0 ? number : int.MaxValue;
        }
        catch (JsonException) { return int.MaxValue; }
    }

    // Old requests can contain valid JSON scalars or arrays. Only object
    // contexts participate in the authoritative quote comparison.
    internal static JsonElement? ReadOriginalSellerContext(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || IsModification(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("sellerContext", out var context)
                && context.ValueKind == JsonValueKind.Object ? context.Clone() : null;
        }
        catch (JsonException) { return null; }
    }

    internal static bool HasApprovedExpiryRenewal(System.Text.Json.Nodes.JsonObject modification)
        => modification["expiryRenewal"] is System.Text.Json.Nodes.JsonValue value
            && value.TryGetValue<bool>(out var approved) && approved;
}
