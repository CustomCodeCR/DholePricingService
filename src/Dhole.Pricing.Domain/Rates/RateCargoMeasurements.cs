using System.Text.Json;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.Domain.Rates;

public sealed record RateCargoOverrides(decimal? PhysicalVolumeCbm, decimal? ChargeableVolumeCbm,
    decimal? PhysicalWeightKg, decimal? ChargeableWeightKg, decimal? AirFactor = null)
{
    public bool IsValid() => new[] { PhysicalVolumeCbm, ChargeableVolumeCbm, PhysicalWeightKg, ChargeableWeightKg }
        .All(value => value is null or (> 0 and <= 1_000_000_000m)) && AirFactor is null or (> 0 and <= 1_000_000m);
}

public sealed record RateCargoMeasurements(RateCargoOverrides Overrides, decimal PhysicalVolumeCbm,
    decimal ChargeableVolumeCbm, decimal PhysicalWeightKg, decimal ChargeableWeightKg)
{
    public static bool Applies(ShipmentMode mode) => mode is ShipmentMode.Lcl or ShipmentMode.Ltl or ShipmentMode.Air or ShipmentMode.AirConsol;

    public static RateCargoMeasurements Calculate(ShipmentMode mode, RateCargoOverrides overrides,
        decimal physicalVolume, decimal reservedVolume, decimal physicalWeight, decimal kgPerCbm)
    {
        if (!Applies(mode) || !overrides.IsValid())
            throw new InvalidOperationException("Medidas de carga fuera del rango o modalidad permitidos.");
        var air = mode is ShipmentMode.Air or ShipmentMode.AirConsol || overrides.AirFactor.HasValue && mode == ShipmentMode.Lcl;
        if (overrides.AirFactor.HasValue && !air)
            throw new InvalidOperationException("El factor aéreo requiere una modalidad aérea.");
        if (air) overrides = overrides with { AirFactor = overrides.AirFactor ?? 6000m };
        var volume = overrides.PhysicalVolumeCbm ?? physicalVolume;
        var weight = overrides.PhysicalWeightKg ?? physicalWeight;
        var billableWeight = overrides.ChargeableWeightKg ?? (air
            ? Math.Max(weight, volume * 1_000_000m / overrides.AirFactor!.Value) : weight);
        var billableVolume = overrides.ChargeableVolumeCbm ?? (air ? volume :
            Math.Max(volume + Math.Max(0m, reservedVolume - physicalVolume), billableWeight / kgPerCbm));
        return new(overrides, volume, billableVolume, weight, billableWeight);
    }

    public static (string? Lines, RateCargoMeasurements? Measurements) Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return (null, null);
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array) return (json, null);
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("lines", out var lines) &&
                root.TryGetProperty("measurements", out var measurements))
                return (lines.GetRawText(), measurements.Deserialize<RateCargoMeasurements>());
        }
        catch (JsonException) { }
        return (null, null);
    }

    public string Store(string? lines) =>
        JsonSerializer.Serialize(new { lines = JsonSerializer.Deserialize<JsonElement>(lines ?? "[]"), measurements = this });
}
