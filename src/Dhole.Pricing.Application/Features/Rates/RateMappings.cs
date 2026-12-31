using Dhole.Pricing.Contracts.Rates.Response;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.Application.Features.Rates;

internal static class RateMappings
{
    public static RateDto ToDto(this RateHeader rate)
    {
        var isLand = rate.ShipmentMode is ShipmentMode.Ftl or ShipmentMode.Ltl;
        var commercial = RateCommercialQuoteSnapshot.Create(rate);
        var agentName = isLand ? "Grupo Castro Fallas" : rate.AgentName;
        var agentCode = isLand ? "GCF" : rate.AgentCode;
        var carrierName = rate.ShipmentMode == ShipmentMode.Ftl ? "TIGSA" : rate.CarrierName;
        var carrierCode = rate.ShipmentMode == ShipmentMode.Ftl ? "TIGSA" : rate.CarrierCode;

        var airWithoutEquipment = AirCarrierPolicy.Applies(rate.ShipmentMode) && rate.ContainerTypeId == AirRateFields.NoEquipmentId;
        var dto = new RateDto(
            rate.Id,
            rate.RateCode,
            rate.RateName,
            rate.RevisionNumber,
            rate.SourceImportFclRateId,
            rate.SourceTariffRateId,
            rate.SourceTariffRevisionNumber,
            rate.AgentId,
            agentName,
            agentCode,
            rate.CarrierId,
            carrierName,
            carrierCode,
            rate.PolId,
            rate.PolName,
            rate.PolCode,
            rate.PoeId,
            rate.PoeName,
            rate.PoeCode,
            rate.PodId,
            rate.PodName,
            rate.PodCode,
            rate.ContainerTypeId,
            rate.ContainerTypeName,
            rate.ContainerTypeCode,
            rate.IncotermId,
            rate.IncotermName,
            rate.IncotermCode,
            rate.WarehouseId,
            rate.PickupAddress,
            rate.PickupLatitude,
            rate.PickupLongitude,
            airWithoutEquipment ? 0 : rate.ContainerQuantity,
            rate.CurrencyId,
            rate.CurrencyName,
            rate.CurrencyCode,
            rate.ExchangeRatePurchase,
            rate.ExchangeRateSale,
            rate.ExchangeRateApplied,
            rate.ExchangeRateDate,
            rate.ExchangeRateCapturedAtUtc,
            rate.ExchangeRateSource,
            rate.ExchangeRateManualOverride,
            rate.FreeDays,
            rate.ValidFrom,
            rate.ValidTo,
            rate.ClientName,
            rate.ExecutiveName,
            rate.IdtraNumber,
            rate.QuoNumber,
            rate.Includes,
            rate.SubjectTo,
            rate.Excludes,
            rate.TransitTime,
            rate.IsAllInPresentationEffective(),
            rate.RateType.ToString(),
            rate.ShipmentMode.ToString(),
            rate.OperationType.ToString(),
            rate.TotalPackages,
            rate.TotalPallets,
            rate.TotalWeightKg,
            rate.TotalVolumeCbm,
            rate.KgPerCbm,
            rate.ChargeableQuantity,
            RateCargoProfileFactory.Deserialize(rate.CargoLinesJson),
            rate.TotalCostAmount,
            rate.TotalSaleAmount,
            rate.TotalUtilityAmount,
            rate.TotalCostUsd,
            rate.TotalSaleUsd,
            rate.TotalUtilityUsd,
            rate.TotalCostCrc,
            rate.TotalSaleCrc,
            rate.TotalUtilityCrc,
            rate.MarginPercentage,
            rate.RequiredApproval,
            rate.Status.ToString(),
            rate.ClosedReason,
            rate.ClosedAtUtc,
            rate.ClosedBy,
            (rate.RateContainers.Count > 0
                ? rate.RateContainers
                    .OrderBy(x => x.ContainerTypeName)
                    .ThenBy(x => x.ContainerTypeCode)
                    .Select(x => new RateContainerDto(
                        x.Id,
                        x.RateHeaderId,
                        x.ContainerTypeId,
                        x.ContainerTypeName,
                        x.ContainerTypeCode,
                        x.Quantity,
                        x.UnitWeightsKg,
                        RateContainerOverweightPolicy.CountOverweight(rate.PoeName, x.UnitWeightsKg)
                    ))
                : airWithoutEquipment ? Enumerable.Empty<RateContainerDto>() : new[]
                {
                    new RateContainerDto(
                        Guid.Empty,
                        rate.Id,
                        rate.ContainerTypeId,
                        rate.ContainerTypeName,
                        rate.ContainerTypeCode,
                        rate.ContainerQuantity,
                        [],
                        0
                    )
                })
                .ToList(),
            rate.RateDetails.OrderBy(x => x.CostDetailType)
                .ThenBy(x => x.Name)
                .Select(x => new RateDetailDto(
                    x.Id,
                    x.RateHeaderId,
                    x.CostId,
                    x.Name,
                    x.CostDetailType.ToString(),
                    x.CostType.ToString(),
                    x.ChargeBasis.ToString(),
                    x.CurrencyId,
                    x.CurrencyName,
                    x.CurrencyCode,
                    x.CostAmount,
                    x.SaleAmount,
                    x.UtilityAmount,
                    x.Quantity,
                    x.Notes,
                    x.ApplyDestinationTax,
                    x.DestinationTaxRate,
                    x.DestinationTaxAmount,
                    x.BillToClient
                )
                {
                    CommercialQuantity = commercial.For(x).Quantity,
                    CommercialUnitCost = commercial.For(x).UnitCost,
                    CommercialUnitSale = commercial.For(x).UnitSale,
                    CommercialCostSubtotal = commercial.For(x).CostSubtotal,
                    CommercialSaleSubtotal = commercial.For(x).SaleSubtotal,
                    CommercialTaxAmount = commercial.For(x).TaxAmount,
                    CommercialSaleTotal = commercial.For(x).SaleTotal,
                    CommercialUtilitySubtotal = commercial.For(x).UtilitySubtotal,
                    ShowOnClientPdf = commercial.For(x).ShowOnClientPdf,
                })
                .ToList(),
            rate.RateServices
                .OrderBy(x => x.ServiceName)
                .Select(x => new RateServiceDto(x.ServiceId, x.ServiceName, x.ServiceCode))
                .ToList()
        )
        {
            ManualAllInPresentation = rate.ManualAllInPresentation,
            ClientAccountId = rate.ClientAccountId,
            ClientLeadId = rate.ClientLeadId,
            LinkedAcceptedRateId = rate.LinkedAcceptedRateId,
            OtherReferences = rate.OtherReferences,
            OperationalIdtraOverride = rate.OperationalIdtraOverride,
            OperationalIdtraCaseId = rate.OperationalIdtraCaseId,
            OperationalIdtraNumber = rate.OperationalIdtraNumber,
            ConfirmedOperationsIdtras = rate.ConfirmedOperationsIdtras,
            OperationsBindingVersion = rate.OperationsBindingVersion,
            CarrierRoute = rate.CarrierRoute,
            CarrierComments = rate.CarrierComments,
            AcceptedAtUtc = rate.AcceptedAtUtc,
            CreatedAtUtc = rate.CreatedAtUtc,
            CommercialStatusChangedAtUtc = rate.CommercialStatusChangedAtUtc,
            SentAtUtc = rate.SentAtUtc,
            ReapprovalRequestedAtUtc = rate.ReapprovalRequestedAtUtc,
            PendingReapproval = rate.PendingReapproval,
            ReapprovalReason = rate.ReapprovalReason,
            SellerReceivedAtUtc = rate.SellerReceivedAtUtc,
            SellerReceivedBy = rate.SellerReceivedBy,
            CargoMeasurements = rate.GetCargoMeasurements() is { } cargo
                ? new(new(cargo.Overrides.PhysicalVolumeCbm, cargo.Overrides.ChargeableVolumeCbm,
                    cargo.Overrides.PhysicalWeightKg, cargo.Overrides.ChargeableWeightKg, cargo.Overrides.AirFactor),
                    cargo.PhysicalVolumeCbm, cargo.ChargeableVolumeCbm, cargo.PhysicalWeightKg, cargo.ChargeableWeightKg)
                : null,
            CargoValue = rate.CargoValue,
            LclGroupAgentId = rate.LclGroupAgentId,
            LclGroupAgentName = rate.LclGroupAgentName,
            LclGroupAgentCode = rate.LclGroupAgentCode,
            FinalBackupStorageIds = rate.FinalBackupStorageIds,
            PickupLocations = DeserializePickupLocations(rate.PickupLocationsJson),
            InlandPickupLocation = DeserializeInlandServiceLocation(rate.InlandServiceLocationsJson, "pickup"),
            InlandDeliveryLocation = DeserializeInlandServiceLocation(rate.InlandServiceLocationsJson, "delivery"),
            InlandPickupLocations = DeserializeInlandServiceLocations(rate.InlandServiceLocationsJson, "pickups", "pickup"),
            InlandDeliveryLocations = DeserializeInlandServiceLocations(rate.InlandServiceLocationsJson, "deliveries", "delivery"),
            CreatedByUserId = rate.CreatedBy,
            LastModifiedByUserId = rate.UpdatedBy,
        };

        return dto.WithRecalculatedFinancials();
    }

    private static Dhole.Pricing.Contracts.Rates.RateInlandServiceLocation? DeserializeInlandServiceLocation(string? json, string key)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty(key, out var location)
                || location.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
            return System.Text.Json.JsonSerializer.Deserialize<Dhole.Pricing.Contracts.Rates.RateInlandServiceLocation>(
                location.GetRawText(),
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static IReadOnlyCollection<Dhole.Pricing.Contracts.Rates.RateInlandServiceLocation>
        DeserializeInlandServiceLocations(string? json, string pluralKey, string legacyKey)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            var root = document.RootElement;
            var options = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            if (root.TryGetProperty(pluralKey, out var points)
                && points.ValueKind == System.Text.Json.JsonValueKind.Array)
                return System.Text.Json.JsonSerializer.Deserialize<Dhole.Pricing.Contracts.Rates.RateInlandServiceLocation[]>(
                    points.GetRawText(), options) ?? [];
            if (root.TryGetProperty(legacyKey, out var point)
                && point.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                var legacy = System.Text.Json.JsonSerializer.Deserialize<Dhole.Pricing.Contracts.Rates.RateInlandServiceLocation>(
                    point.GetRawText(), options);
                return legacy is null ? [] : [legacy];
            }
        }
        catch (System.Text.Json.JsonException) { }
        return [];
    }

    private static IReadOnlyCollection<RatePickupLocationDto> DeserializePickupLocations(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<RatePickupLocationDto[]>(json) ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }
}
