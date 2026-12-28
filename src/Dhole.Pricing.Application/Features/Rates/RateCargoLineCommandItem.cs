using Dhole.Pricing.Contracts.Rates.Request;

namespace Dhole.Pricing.Application.Features.Rates;

public sealed record RateCargoLineCommandItem(
    string? Description,
    int Packages,
    int Pallets,
    decimal WeightKg,
    decimal LengthCm,
    decimal WidthCm,
    decimal HeightCm,
    bool IsStackable = true,
    string? UnitType = null,
    decimal? RecordedVolumeCbm = null,
    RateOperationsCargo? OperationsCargo = null
);
