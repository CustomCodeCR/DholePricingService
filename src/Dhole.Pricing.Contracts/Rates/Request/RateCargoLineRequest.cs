namespace Dhole.Pricing.Contracts.Rates.Request;

public sealed record RateCargoLineRequest(
    string? Description,
    int Packages,
    int Pallets,
    decimal WeightKg,
    decimal LengthCm,
    decimal WidthCm,
    decimal HeightCm,
    bool? IsStackable = null,
    string? UnitType = null,
    decimal? RecordedVolumeCbm = null,
    RateOperationsCargo? OperationsCargo = null
);

public sealed record RateOperationsCargo(Guid? Id, Guid? EquipmentTypeId, Guid GoodsId,
    string? Type, string? Number, string? Seal, bool? Imo, bool? Overweight,
    decimal? GrossKg, decimal? VolumeCbm, string? CabysCode, Guid? PackageTypeId,
    string? PackageCode, string? PackageName, string? Size = null, string? WeightUnit = null, bool EquipmentOnly = false, Guid? OperationsCaseId = null);
