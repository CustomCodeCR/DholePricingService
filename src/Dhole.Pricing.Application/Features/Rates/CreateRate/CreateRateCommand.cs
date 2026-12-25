using CustomCodeFramework.Core.Results;
using CustomCodeFramework.Cqrs.Commands;
using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Domain.Rates.Entities;

namespace Dhole.Pricing.Application.Features.Rates.CreateRate;

public sealed record CreateRateDetailCommandItem(
    Guid? CostId,
    string Name,
    CostDetailType CostDetailType,
    CostType CostType,
    Guid CurrencyId,
    string CurrencyName,
    string CurrencyCode,
    decimal CostAmount,
    decimal SaleAmount,
    string? Notes,
    decimal? Quantity,
    ChargeBasis? ChargeBasis,
    bool ApplyDestinationTax = false,
    decimal DestinationTaxRate = 0m,
    string? BillToClient = null
);

public sealed record RateContainerCommandItem(
    Guid ContainerTypeId,
    string ContainerTypeName,
    string ContainerTypeCode,
    int Quantity,
    IReadOnlyList<decimal>? UnitWeightsKg = null
);

public sealed record CreateRateCommand(
    Guid? SourceImportFclRateId,
    Guid? AgentId,
    string? AgentName,
    string? AgentCode,
    Guid? CarrierId,
    string? CarrierName,
    string? CarrierCode,
    Guid PolId,
    string PolName,
    string PolCode,
    Guid PoeId,
    string PoeName,
    string PoeCode,
    Guid? PodId,
    string? PodName,
    string? PodCode,
    Guid ContainerTypeId,
    string ContainerTypeName,
    string ContainerTypeCode,
    Guid? IncotermId,
    string? IncotermName,
    string? IncotermCode,
    Guid CurrencyId,
    string CurrencyName,
    string CurrencyCode,
    int FreeDays,
    DateTime ValidFrom,
    DateTime ValidTo,
    int ContainerQuantity,
    string? ClientName,
    string? ExecutiveName,
    string? IdtraNumber,
    string? QuoNumber,
    string? Includes,
    string? SubjectTo,
    string? Excludes,
    string? TransitTime,
    IReadOnlyCollection<CreateRateDetailCommandItem> Details,
    IReadOnlyCollection<RateContainerCommandItem> Containers,
    RateType RateType,
    ShipmentMode ShipmentMode,
    decimal KgPerCbm,
    int TotalPackages,
    int TotalPallets,
    decimal TotalWeightKg,
    decimal TotalVolumeCbm,
    IReadOnlyCollection<RateCargoLineCommandItem> CargoLines,
    Guid? WarehouseId,
    string? PickupAddress,
    decimal? PickupLatitude,
    decimal? PickupLongitude,
    decimal? ExchangeRatePurchase,
    decimal? ExchangeRateSale,
    decimal? ExchangeRateApplied,
    bool CanApproveImportedRate,
    RateOperationType OperationType,
    IReadOnlyCollection<RateServiceSelection> Services,
    bool UseAllInPresentation,
    bool CanApproveLowMargin,
    Guid? CreatedBy
) : ICommand<Result<Guid>>
{
    // Trusted API-only allocation: one consecutive belongs to the entire grouped commercial QUO.
    // Never bind this value from CreateRateRequest or a browser payload.
    public string? ReservedGroupRateCode { get; init; }
    public IReadOnlyCollection<Guid> FinalBackupStorageIds { get; init; } = [];
    public string? PickupLocationsJson { get; init; }
    public string? InlandServiceLocationsJson { get; init; }
    public bool? ManualAllInPresentation { get; init; }
    public Guid? ClientAccountId { get; init; }
    public Guid? ClientLeadId { get; init; }
    public string? OtherReferences { get; init; }
    public string? CarrierRoute { get; init; }
    public string? CarrierComments { get; init; }
    public IReadOnlyCollection<string>? OperationalConditions { get; init; }
    public int? StorageDays { get; init; }
    public decimal? CargoValue { get; init; }
    public int? TransitDays { get; init; }
    public Guid? LclGroupAgentId { get; init; }
    public string? LclGroupAgentName { get; init; }
    public string? LclGroupAgentCode { get; init; }
    public Dhole.Pricing.Domain.Rates.RateCargoOverrides? CargoMeasurements { get; init; }
    public Guid? CargoTeamId { get; init; }
}
