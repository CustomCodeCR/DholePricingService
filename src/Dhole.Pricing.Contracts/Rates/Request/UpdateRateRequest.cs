namespace Dhole.Pricing.Contracts.Rates.Request;

public sealed record UpdateRateRequest(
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
    IReadOnlyCollection<UpsertRateExtraDetailRequest> ExtraDetails,
    IReadOnlyCollection<Guid> RemovedExtraDetailIds,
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
    string OperationType = "TransitDomestic",
    IReadOnlyCollection<RateServiceRequest>? Services = null,
    decimal? ExchangeRatePurchase = null,
    decimal? ExchangeRateSale = null,
    decimal? ExchangeRateApplied = null,
    bool UseAllInPresentation = false,
    string? UpdateReason = null,
    IReadOnlyCollection<Guid>? FinalBackupStorageIds = null,
    Guid? SourceImportFclRateId = null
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
    // True only when the caller sends the full editable detail snapshot.
    public bool ReplaceExtraDetails { get; init; }
    public Guid? LclGroupAgentId { get; init; }
    public int? ExpectedRevisionNumber { get; init; }
    public bool SaveAsDraft { get; init; }
    public long? ExpectedOperationsReviewVersion { get; init; }
    public Guid? ModificationRequestId { get; init; }
    public Dhole.Pricing.Contracts.Rates.RateCargoOverrideDto? CargoMeasurements { get; init; }
}
