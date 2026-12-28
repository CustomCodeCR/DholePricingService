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
        if (!volume.TryGetProperty("CargoVolumes", out var values) || values.ValueKind != JsonValueKind.Object ||
            Number(values, "PhysicalCbm") is not decimal physical || physical is <= 0 or > 1_000_000_000m ||
            Number(values, "ReservedExtraCbm") is not decimal reserved || reserved is < 0 or > 1_000_000_000m ||
            Number(volume, "MeasurementValue") != physical) return null;

        bool UseWeight() => applied.Contains("weightValue") || !rows.Any(row => row.GetProperty("Field").GetString() == "weightValue");
        decimal? Manual(string field)
        {
            if (!applied.Contains(field)) return null;
            var row = rows.Single(item => item.GetProperty("Field").GetString() == field);
            return row.TryGetProperty("MeasurementManual", out var manual) && manual.ValueKind == JsonValueKind.True &&
                Number(row, "MeasurementValue") is > 0 and <= 1_000_000_000m and var value ? value : null;
        }
        return new(physical, reserved,
            UseWeight() && Number(values, "PhysicalWeightKg") is > 0 and <= 1_000_000_000m and var weight ? weight : null,
            Manual("cargoChargeableCbm"), Manual("cargoChargeableKg"));
    }

    public RateCargoMeasurements Calculate(decimal existingWeight, decimal kgPerCbm) =>
        RateCargoMeasurements.Calculate(ShipmentMode.Lcl,
            new(PhysicalCbm, ManualChargeableCbm, PhysicalWeightKg, ManualChargeableKg),
            PhysicalCbm, PhysicalCbm + ReservedExtraCbm, PhysicalWeightKg ?? existingWeight, kgPerCbm > 0m ? kgPerCbm : 500m);

    private static decimal? Number(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number)
            ? number : null;
}
