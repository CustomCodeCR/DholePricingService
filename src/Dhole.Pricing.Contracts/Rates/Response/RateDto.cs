namespace Dhole.Pricing.Contracts.Rates.Response;

public sealed record RateDto(
    Guid Id,
    string RateCode,
    string RateName,
    int RevisionNumber,
    Guid? SourceImportFclRateId,
    Guid? SourceTariffRateId,
    int? SourceTariffRevisionNumber,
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
    Guid? WarehouseId,
    string? PickupAddress,
    decimal? PickupLatitude,
    decimal? PickupLongitude,
    int ContainerQuantity,
    Guid CurrencyId,
    string CurrencyName,
    string CurrencyCode,
    decimal? ExchangeRatePurchase,
    decimal? ExchangeRateSale,
    decimal? ExchangeRateApplied,
    DateTime? ExchangeRateDate,
    DateTime? ExchangeRateCapturedAtUtc,
    string? ExchangeRateSource,
    bool ExchangeRateManualOverride,
    int FreeDays,
    DateTime ValidFrom,
    DateTime ValidTo,
    string? ClientName,
    string? ExecutiveName,
    string? IdtraNumber,
    string? QuoNumber,
    string? Includes,
    string? SubjectTo,
    string? Excludes,
    string? TransitTime,
    bool UseAllInPresentation,
    string RateType,
    string ShipmentMode,
    string OperationType,
    int TotalPackages,
    int TotalPallets,
    decimal TotalWeightKg,
    decimal TotalVolumeCbm,
    decimal KgPerCbm,
    decimal ChargeableQuantity,
    IReadOnlyCollection<RateCargoLineDto> CargoLines,
    decimal TotalCostAmount,
    decimal TotalSaleAmount,
    decimal TotalUtilityAmount,
    decimal TotalCostUsd,
    decimal TotalSaleUsd,
    decimal TotalUtilityUsd,
    decimal TotalCostCrc,
    decimal TotalSaleCrc,
    decimal TotalUtilityCrc,
    decimal MarginPercentage,
    bool RequiredApproval,
    string Status,
    string? ClosedReason,
    DateTime? ClosedAtUtc,
    Guid? ClosedBy,
    IReadOnlyCollection<RateContainerDto> Containers,
    IReadOnlyCollection<RateDetailDto> RateDetails,
    IReadOnlyCollection<RateServiceDto> Services
)
{
    public string? GroupQuoteNumber { get; init; }
    public Guid? CommercialGroupId { get; init; }
    public DateTime? CreatedAtUtc { get; init; }
    public int? GroupAlternativeCount { get; init; }
    public bool? ManualAllInPresentation { get; init; }
    public Guid? ClientAccountId { get; init; }
    public Guid? ClientLeadId { get; init; }
    public Guid? LinkedAcceptedRateId { get; init; }
    public string? OtherReferences { get; init; }
    public bool OperationalIdtraOverride { get; init; }
    public Guid? OperationalIdtraCaseId { get; init; }
    public string? OperationalIdtraNumber { get; init; }
    public string? ConfirmedOperationsIdtras { get; init; }
    public Guid? OperationsLinkAccountId { get; init; }
    public string? OperationsLinkReason { get; init; }
    public string? OperationsLinkModality { get; init; }
    public long OperationsBindingVersion { get; init; }
    public string? CarrierRoute { get; init; }
    public string? CarrierComments { get; init; }
    public Dhole.Pricing.Contracts.Rates.RateInlandServiceLocation? InlandPickupLocation { get; init; }
    public Dhole.Pricing.Contracts.Rates.RateInlandServiceLocation? InlandDeliveryLocation { get; init; }
    public IReadOnlyCollection<Dhole.Pricing.Contracts.Rates.RateInlandServiceLocation> InlandPickupLocations { get; init; } = [];
    public IReadOnlyCollection<Dhole.Pricing.Contracts.Rates.RateInlandServiceLocation> InlandDeliveryLocations { get; init; } = [];
    public DateTime? AcceptedAtUtc { get; init; }
    public DateTime? CommercialStatusChangedAtUtc { get; init; }
    public DateTime? SentAtUtc { get; init; }
    public DateTime? ReapprovalRequestedAtUtc { get; init; }
    public bool PendingReapproval { get; init; }
    public string? ReapprovalReason { get; init; }
    public DateTime? SellerReceivedAtUtc { get; init; }
    public Guid? SellerReceivedBy { get; init; }
    public int? StorageDays { get; init; }
    public Dhole.Pricing.Contracts.Rates.RateCargoMeasurementDto? CargoMeasurements { get; init; }
    public decimal CargoValue { get; init; }
    public Guid? LclGroupAgentId { get; init; }
    public string? LclGroupAgentName { get; init; }
    public string? LclGroupAgentCode { get; init; }

    public string? CreatedByUserId { get; init; }
    public string? CreatedByUserName { get; init; }
    public string? CreatedByDisplayName { get; init; }
    public string? ReviewedByUserId { get; init; }
    public string? ReviewedByUserName { get; init; }
    public string? ReviewedByDisplayName { get; init; }
    public string? LastModifiedByUserId { get; init; }
    public string? LastModifiedByUserName { get; init; }
    public string? LastModifiedByDisplayName { get; init; }
    public IReadOnlyCollection<Guid> FinalBackupStorageIds { get; init; } = [];
    public IReadOnlyCollection<RatePickupLocationDto> PickupLocations { get; init; } = [];

    public int? TransitDays
    {
        get
        {
            if (string.IsNullOrWhiteSpace(TransitTime)) return null;

            var match = System.Text.RegularExpressions.Regex.Match(TransitTime, @"\d+");
            return match.Success && int.TryParse(match.Value, out var days) ? days : null;
        }
    }

    public decimal TotalTaxUsd => CalculateTaxTotals().TaxUsd;
    public decimal TotalTaxCrc => CalculateTaxTotals().TaxCrc;
    public decimal TotalSaleWithTaxUsd => TotalSaleUsd + TotalTaxUsd;
    public decimal TotalSaleWithTaxCrc => TotalSaleCrc + TotalTaxCrc;

    // Config may persist an opaque catalog code (CUR-2026-001) while its
    // business currency name is USD/CRC. Match the PDF commercial snapshot.
    private static string CommercialCurrencyIso(string? currencyCode, string? currencyName)
    {
        var code = (currencyCode ?? string.Empty).Trim().ToUpperInvariant();
        var name = (currencyName ?? string.Empty).Trim().ToUpperInvariant();
        if (code is "USD" or "CRC") return code;
        if (name.Contains("USD", StringComparison.Ordinal)) return "USD";
        if (name.Contains("CRC", StringComparison.Ordinal)
            || name.Contains("COLON", StringComparison.Ordinal)
            || name.Contains("COLÓN", StringComparison.Ordinal)) return "CRC";
        return code;
    }

    private (decimal TaxUsd, decimal TaxCrc) CalculateTaxTotals()
    {
        decimal taxUsd = 0m;
        decimal taxCrc = 0m;
        var exchangeRate = ExchangeRateApplied is > 0m ? ExchangeRateApplied : ExchangeRateSale;

        foreach (var detail in RateDetails)
        {
            var tax = detail.CommercialQuantity > 0m
                ? detail.CommercialTaxAmount : detail.DestinationTaxAmount;
            if (tax <= 0m) continue;

            var code = CommercialCurrencyIso(detail.CurrencyCode, detail.CurrencyName);
            if (code == "USD")
            {
                taxUsd += tax;
                if (exchangeRate is > 0m) taxCrc += tax * exchangeRate.Value;
            }
            else if (code == "CRC")
            {
                taxCrc += tax;
                if (exchangeRate is > 0m) taxUsd += tax / exchangeRate.Value;
            }
        }

        return (
            decimal.Round(taxUsd, 2, MidpointRounding.AwayFromZero),
            decimal.Round(taxCrc, 2, MidpointRounding.AwayFromZero)
        );
    }
}
