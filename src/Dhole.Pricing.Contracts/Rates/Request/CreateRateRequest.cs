namespace Dhole.Pricing.Contracts.Rates.Request;

public sealed record CreateRateRequest(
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
    Guid CurrencyId,
    string CurrencyName,
    string CurrencyCode,
    int FreeDays,
    DateTime ValidFrom,
    DateTime ValidTo,
    IReadOnlyCollection<CreateRateDetailRequest> Details,
    int ContainerQuantity = 1,
    string? ClientName = null,
    string? ExecutiveName = null,
    Guid? ExecutiveUserId = null,
    string? IdtraNumber = null,
    string? QuoNumber = null,
    string? Includes = null,
    string? SubjectTo = null,
    string? Excludes = null,
    string? TransitTime = null,
    Guid? IncotermId = null,
    string? IncotermName = null,
    string? IncotermCode = null,
    IReadOnlyCollection<RateContainerRequest>? Containers = null,
    string RateType = "Tariff",
    string ShipmentMode = "Fcl",
    int TotalPackages = 0,
    int TotalPallets = 0,
    decimal TotalWeightKg = 0m,
    decimal TotalVolumeCbm = 0m,
    decimal KgPerCbm = 500m,
    IReadOnlyCollection<RateCargoLineRequest>? CargoLines = null,
    Guid? WarehouseId = null,
    string? PickupAddress = null,
    decimal? PickupLatitude = null,
    decimal? PickupLongitude = null,
    decimal? ExchangeRatePurchase = null,
    decimal? ExchangeRateSale = null,
    decimal? ExchangeRateApplied = null,
    string OperationType = "TransitDomestic",
    IReadOnlyCollection<RateServiceRequest>? Services = null,
    bool UseAllInPresentation = false,
    IReadOnlyCollection<Guid>? FinalBackupStorageIds = null
)
{
    // Referencias internas de Dhole; no se exportan como IDTRA a Dynamics.
    public bool? ManualAllInPresentation { get; init; }
    public Guid? ClientAccountId { get; init; }
    public Guid? ClientLeadId { get; init; }
    public string? OtherReferences { get; init; }
    public string? CarrierRoute { get; init; }
    public string? CarrierComments { get; init; }
    public Dhole.Pricing.Contracts.Rates.RateInlandServiceLocation? InlandPickupLocation { get; init; }
    public Dhole.Pricing.Contracts.Rates.RateInlandServiceLocation? InlandDeliveryLocation { get; init; }
    public IReadOnlyCollection<Dhole.Pricing.Contracts.Rates.RateInlandServiceLocation>? InlandPickupLocations { get; init; }
    public IReadOnlyCollection<Dhole.Pricing.Contracts.Rates.RateInlandServiceLocation>? InlandDeliveryLocations { get; init; }
    public IReadOnlyCollection<RatePickupLocationRequest>? PickupLocations { get; init; }
    public IReadOnlyCollection<string>? OperationalConditions { get; init; }
    public int? StorageDays { get; init; }
    public decimal? CargoValue { get; init; }
    public int? TransitDays { get; init; }
    public Guid? LclGroupAgentId { get; init; }
    public Dhole.Pricing.Contracts.Rates.RateCargoOverrideDto? CargoMeasurements { get; init; }
}
