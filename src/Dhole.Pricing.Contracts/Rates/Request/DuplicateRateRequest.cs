using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dhole.Pricing.Contracts.Rates.Request;

public sealed record DuplicateRateRequest(
    [property: JsonConverter(typeof(DuplicateRateDateConverter))] DateTime ValidFrom,
    [property: JsonConverter(typeof(DuplicateRateDateConverter))] DateTime ValidTo,
    bool ApplyTariff = false,
    string? ClientName = null,
    string? ExecutiveName = null,
    string? IdtraNumber = null,
    bool IdenticalCopy = false
)
{
    // Optional CRM identities are resolved by the API.
    public Guid? ClientAccountId { get; init; }
    public Guid? ClientLeadId { get; init; }
}


internal sealed class DuplicateRateDateConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && reader.TryGetDateTimeOffset(out var value))
            return DateTime.SpecifyKind(value.DateTime, DateTimeKind.Utc);

        reader.Skip();
        return default;
    }

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);
}
