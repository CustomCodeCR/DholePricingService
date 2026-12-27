using System.Text.Json;
using Dhole.Pricing.Contracts.Rates.Response;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Domain.Rates;

namespace Dhole.Pricing.Application.Features.Rates;

internal sealed record RateCargoProfile(
    int TotalPackages,
    int TotalPallets,
    decimal TotalWeightKg,
    decimal TotalVolumeCbm,
    decimal ChargeableVolumeCbm,
    decimal KgPerCbm,
    string? CargoLinesJson
)
{
    public RateCargoProfile WithMeasurements(ShipmentMode mode, RateCargoOverrides? overrides)
    {
        if (overrides is null || !RateCargoMeasurements.Applies(mode)) return this;
        var measures = RateCargoMeasurements.Calculate(mode, overrides,
            TotalVolumeCbm, ChargeableVolumeCbm, TotalWeightKg, KgPerCbm);
        return this with { TotalVolumeCbm = measures.PhysicalVolumeCbm, TotalWeightKg = measures.PhysicalWeightKg,
            ChargeableVolumeCbm = measures.ChargeableVolumeCbm, CargoLinesJson = measures.Store(CargoLinesJson) };
    }
}

internal static class RateCargoProfileFactory
{
    internal const decimal ForcedNonStackableHeightCm = 177.8m;
    internal const decimal NonStackableBillableHeightCm = 266m;
    internal const decimal LandConsolidatedMaxHeightCm = 270m;
    internal const decimal MaritimeConsolidatedMaxHeightCm = 269m;

    public static RateCargoProfile Create(
        ShipmentMode shipmentMode,
        decimal kgPerCbm,
        IReadOnlyCollection<RateCargoLineCommandItem> lines,
        int fallbackPackages,
        int fallbackPallets,
        decimal fallbackWeightKg,
        decimal fallbackVolumeCbm,
        string? equipmentCode = null
    )
    {
        var effectiveFactor = kgPerCbm > 0m
            ? kgPerCbm
            : shipmentMode == ShipmentMode.Ltl ? 330m : 500m;

        var specialMaritime = shipmentMode == ShipmentMode.Fcl
            && RateFreightDistributionPolicy.IsSpecialMaritimeEquipment(equipmentCode);
        if (specialMaritime && (!lines.Any(line => line.Packages > 0 && line.LengthCm > 0m
                && line.WidthCm > 0m && line.HeightCm > 0m)
            || lines.Any(line => (line.Packages > 0 || line.LengthCm > 0m || line.WidthCm > 0m || line.HeightCm > 0m)
                && (line.Packages <= 0 || line.LengthCm <= 0m || line.WidthCm <= 0m || line.HeightCm <= 0m))))
            throw new InvalidOperationException("RoRo y Break Bulk requieren cantidad de piezas y dimensiones positivas.");

        if (lines.Count == 0)
        {
            var fallbackVolume = Math.Max(fallbackVolumeCbm, 0m);
            return new RateCargoProfile(
                Math.Max(fallbackPackages, 0),
                Math.Max(fallbackPallets, 0),
                Math.Max(fallbackWeightKg, 0m),
                fallbackVolume,
                fallbackVolume,
                effectiveFactor,
                null
            );
        }

        var operational = lines.Where(line => line.OperationsCargo is not null).ToArray();
        var fullLoad = shipmentMode is ShipmentMode.Fcl or ShipmentMode.Ftl;
        if (operational.Select(line => line.OperationsCargo!.GoodsId).Distinct().Count() != operational.Length ||
            operational.Any(line => line.OperationsCargo is { } cargo &&
                (cargo.GoodsId == Guid.Empty || cargo.WeightUnit is not (null or "KG") ||
                 (cargo.EquipmentOnly
                    ? !fullLoad || cargo.Id != cargo.GoodsId || line.Packages != 0 || line.Pallets != 0 ||
                        line.WeightKg != (cargo.GrossKg ?? 0m) || cargo.GrossKg is <= 0 ||
                        line.LengthCm != 0 || line.WidthCm != 0 || line.HeightCm != 0
                    : line.Packages + line.Pallets <= 0 || line.WeightKg <= 0 || fullLoad && cargo.GrossKg is not > 0) ||
                 (fullLoad ? cargo.Id is null || cargo.Id == Guid.Empty || cargo.EquipmentTypeId is null ||
                    cargo.EquipmentTypeId == Guid.Empty || cargo.VolumeCbm is < 0
                    : cargo.Id is not null || cargo.EquipmentTypeId is not null))) ||
            fullLoad && operational.Length > 0 && (operational.Length != lines.Count ||
                operational.GroupBy(line => line.OperationsCargo!.Id).Any(group =>
                    group.Sum(line => line.WeightKg) != (group.First().OperationsCargo!.GrossKg ?? 0m) ||
                    group.Count() > 1 && group.Any(line => line.OperationsCargo!.EquipmentOnly) ||
                    group.Select(line => (line.OperationsCargo!.EquipmentTypeId, line.OperationsCargo.GrossKg, line.OperationsCargo.VolumeCbm))
                        .Distinct().Count() != 1)))
            throw new InvalidOperationException("Los datos de mercancía no coinciden con su equipo de Operations.");

        var maximumHeightCm = ResolveMaximumHeightCm(shipmentMode, equipmentCode);

        var snapshots = new List<RateCargoLineDto>(lines.Count);
        var packages = 0;
        var pallets = 0;
        var weight = 0m;
        var physicalVolume = 0m;
        var chargeableVolume = 0m;

        foreach (var line in lines)
        {
            if (
                line.Packages < 0
                || line.Pallets < 0
                || line.WeightKg < 0m
                || line.LengthCm < 0m
                || line.WidthCm < 0m
                || line.HeightCm < 0m
                || line.RecordedVolumeCbm is < 0m
            )
            {
                throw new InvalidOperationException("Los valores de las líneas de carga no pueden ser negativos.");
            }

            if (maximumHeightCm.HasValue && line.HeightCm > maximumHeightCm.Value)
            {
                var context = shipmentMode == ShipmentMode.Ltl
                    ? "consolidado terrestre"
                    : string.IsNullOrWhiteSpace(equipmentCode)
                        ? "consolidado marítimo"
                        : $"contenedor {equipmentCode.Trim()}";
                throw new InvalidOperationException(
                    $"La altura de la carga no puede superar {maximumHeightCm.Value:0.##} cm para {context}."
                );
            }

            // Las tarimas también son unidades físicas que multiplican el volumen; los bultos declarados no.
            var units = Math.Max(Math.Max(line.Packages, line.Pallets), 1);
            var forcedNonStackable = line.HeightCm >= ForcedNonStackableHeightCm;
            var isStackable = !forcedNonStackable && line.IsStackable;
            var billableHeightCm = isStackable || specialMaritime
                ? line.HeightCm
                : Math.Max(NonStackableBillableHeightCm, line.HeightCm);

            var linePhysicalVolume = line.RecordedVolumeCbm ??
                line.LengthCm * line.WidthCm * line.HeightCm * units / 1_000_000m;
            var lineBillableVolume = fullLoad && line.RecordedVolumeCbm.HasValue ||
                line.LengthCm <= 0 || line.WidthCm <= 0 || line.HeightCm <= 0
                ? linePhysicalVolume
                : line.LengthCm * line.WidthCm * billableHeightCm * units / 1_000_000m;
            var deadSpaceCbm = Math.Max(0m, lineBillableVolume - linePhysicalVolume);

            var unitType = line.UnitType is "Pallet" or "Loose" or "Box" or "Other"
                ? line.UnitType : line.Pallets > 0 ? "Pallet" : "Loose";
            packages += line.Packages;
            pallets += line.Pallets;
            weight += line.WeightKg;
            physicalVolume += linePhysicalVolume;
            chargeableVolume += lineBillableVolume;

            snapshots.Add(
                new RateCargoLineDto(
                    string.IsNullOrWhiteSpace(line.Description) ? null : line.Description.Trim(),
                    line.Packages,
                    line.Pallets,
                    line.WeightKg,
                    line.LengthCm,
                    line.WidthCm,
                    line.HeightCm,
                    Math.Round(linePhysicalVolume, 6, MidpointRounding.AwayFromZero),
                    isStackable,
                    Math.Round(lineBillableVolume, 6, MidpointRounding.AwayFromZero),
                    Math.Round(deadSpaceCbm, 6, MidpointRounding.AwayFromZero),
                    unitType,
                    line.RecordedVolumeCbm,
                    line.OperationsCargo
                )
            );
        }

        // A description-only full-load row must not erase its declared volume.
        if (shipmentMode is ShipmentMode.Fcl or ShipmentMode.Ftl && physicalVolume == 0m && fallbackVolumeCbm > 0m)
            physicalVolume = chargeableVolume = fallbackVolumeCbm;

        return new RateCargoProfile(
            // La cabecera conserva los bultos que declaró Ventas, incluso si viajan dentro de tarimas.
            fallbackPackages > 0 ? fallbackPackages : packages,
            pallets,
            // En FCL/FTL el peso declarado en el equipo no debe perderse cuando
            // la descripción de carga usa un peso faltante o desactualizado.
            Math.Round(
                shipmentMode is ShipmentMode.Fcl or ShipmentMode.Ftl && fallbackWeightKg > 0m
                    ? fallbackWeightKg
                    : weight,
                4, MidpointRounding.AwayFromZero),
            Math.Round(physicalVolume, 6, MidpointRounding.AwayFromZero),
            Math.Round(chargeableVolume, 6, MidpointRounding.AwayFromZero),
            effectiveFactor,
            JsonSerializer.Serialize(snapshots)
        );
    }

    private static decimal? ResolveMaximumHeightCm(ShipmentMode shipmentMode, string? equipmentCode)
    {
        if (shipmentMode == ShipmentMode.Ltl)
            return LandConsolidatedMaxHeightCm;

        if (shipmentMode != ShipmentMode.Lcl)
            return null;

        var normalizedEquipment = (equipmentCode ?? string.Empty)
            .Trim()
            .ToUpperInvariant()
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);

        // Aéreo se persiste históricamente como LCL en algunos flujos. No se le aplica
        // el límite físico del consolidado marítimo.
        if (
            normalizedEquipment.Contains("AIR", StringComparison.Ordinal)
            || normalizedEquipment.Contains("ULD", StringComparison.Ordinal)
            || normalizedEquipment.Contains("PALLET", StringComparison.Ordinal)
            || normalizedEquipment.Contains("LOOSE", StringComparison.Ordinal)
        )
        {
            return null;
        }

        return MaritimeConsolidatedMaxHeightCm;
    }

    public static IReadOnlyCollection<RateCargoLineDto> Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<RateCargoLineDto>();

        try
        {
            var lines = JsonSerializer.Deserialize<List<RateCargoLineDto>>(RateCargoMeasurements.Read(json).Lines ?? "[]");
            return lines is null ? Array.Empty<RateCargoLineDto>() : lines;
        }
        catch (JsonException)
        {
            return Array.Empty<RateCargoLineDto>();
        }
    }
}
