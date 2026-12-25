namespace Dhole.Pricing.Contracts.Rates;

public sealed record RateCargoOverrideDto(decimal? PhysicalVolumeCbm = null, decimal? ChargeableVolumeCbm = null,
    decimal? PhysicalWeightKg = null, decimal? ChargeableWeightKg = null, decimal? AirFactor = null);

public sealed record RateCargoMeasurementDto(RateCargoOverrideDto Overrides, decimal PhysicalVolumeCbm,
    decimal ChargeableVolumeCbm, decimal PhysicalWeightKg, decimal ChargeableWeightKg);
