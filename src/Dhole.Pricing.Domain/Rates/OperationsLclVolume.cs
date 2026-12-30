using System.Globalization;
using System.Text.Json;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.Domain.Rates;

public sealed record OperationsLclVolume(decimal PhysicalCbm, decimal ReservedExtraCbm,
    decimal? PhysicalWeightKg, decimal? ManualChargeableCbm, decimal? ManualChargeableKg)
{
    public static OperationsLclVolume? Read(string? evidenceJson)
    {
        if (string.IsNullOrWhiteSpace(evidenceJson)) return null;
        using var evidence = JsonDocument.Parse(evidenceJson);
        if (evidence.RootElement.ValueKind != JsonValueKind.Object) return null;
        var rows = PricingOperationsReviewRequest.ActiveDiscrepancies(evidence.RootElement);
        var applied = PricingOperationsReviewRequest.CurrentDecisions(evidenceJson)
            .Where(row => row.Outcome == "APPLY").Select(row => row.Field).ToHashSet();
        if (!applied.Contains("volumeValue")) return null;
        var volume = rows.Single(row => row.GetProperty("Field").GetString() == "volumeValue");
        var physical = Measurement(volume, "CBM");
        if (physical is not > 0 or > 1_000_000_000m) return null;

        // Legacy reviews recorded the confirmed total without the reserved-space breakdown.
        var values = volume.TryGetProperty("CargoVolumes", out var cargo) && cargo.ValueKind == JsonValueKind.Object &&
            Number(cargo, "PhysicalCbm") == physical ? cargo : default;
        var reserved = Number(values, "ReservedExtraCbm") is >= 0 and <= 1_000_000_000m and var extra ? extra : 0m;
        var weightRow = rows.SingleOrDefault(row => row.GetProperty("Field").GetString() == "weightValue");
        var weight = weightRow.ValueKind == JsonValueKind.Undefined ? Number(values, "PhysicalWeightKg") :
            applied.Contains("weightValue") ? Measurement(weightRow, "KG") : null;

        decimal? Manual(string field)
        {
            if (!applied.Contains(field)) return null;
            var row = rows.Single(item => item.GetProperty("Field").GetString() == field);
            return row.TryGetProperty("MeasurementManual", out var manual) && manual.ValueKind == JsonValueKind.True &&
                Number(row, "MeasurementValue") is > 0 and <= 1_000_000_000m and var value ? value : null;
        }
        return new(physical.Value, reserved,
            weight is > 0 and <= 1_000_000_000m ? weight : null,
            Manual("cargoChargeableCbm"), Manual("cargoChargeableKg"));
    }

    public RateCargoMeasurements Calculate(decimal existingWeight, decimal kgPerCbm) =>
        RateCargoMeasurements.Calculate(ShipmentMode.Lcl,
            new(PhysicalCbm, ManualChargeableCbm, PhysicalWeightKg, ManualChargeableKg),
            PhysicalCbm, PhysicalCbm + ReservedExtraCbm, PhysicalWeightKg ?? existingWeight, kgPerCbm > 0m ? kgPerCbm : 500m);

    private static decimal? Measurement(JsonElement row, string unit)
    {
        if (Number(row, "MeasurementValue") is decimal value) return value;
        if (!row.TryGetProperty("Current", out var current) || current.ValueKind != JsonValueKind.String) return null;
        var parts = current.GetString()?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts is not { Length: 2 } || !decimal.TryParse(parts[0].Replace(',', '.'),
            NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)) return null;
        if (parts[1].Equals(unit, StringComparison.OrdinalIgnoreCase)) return value;
        return (unit, parts[1].ToUpperInvariant()) switch
        {
            ("CBM", "M3" or "M³") => value,
            ("KG", "LB" or "LBS") => value * 0.45359237m,
            _ => null
        };
    }

    private static decimal? Number(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number)
            ? number : null;
}
