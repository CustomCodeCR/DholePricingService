using Dhole.Pricing.Application.Abstractions.Repositories;
using Dhole.Pricing.Domain.Costs.Entities;
using Dhole.Pricing.Domain.Costs.Enums;
using System.Text.Json;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Domain.Rates;
using Dhole.Pricing.Domain.Rates.Entities;

namespace Dhole.Pricing.Application.Features.Rates.SetRateStatus;

/// <summary>Same persisted commercial data for live acceptance and historical recovery.</summary>
public static class AcceptedQuoteSnapshot
{
    public static bool TryReadHistoricalIdtras(string? source, out string[] identifiers)
    {
        identifiers = [];
        if (string.IsNullOrWhiteSpace(source)) return false;
        var values = source.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (values.Length == 0) return false;
        var result = new List<string>();
        var numbers = new Dictionary<long, string>();
        foreach (var value in values)
        {
            var match = System.Text.RegularExpressions.Regex.Match(value, @"^IDTRA(?:999\.)?([0-9]+)$",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            if (value.Length > 32 || !match.Success ||
                !long.TryParse(match.Groups[1].Value, out var number) || number is < 1 or > 999999999999L)
                return false;
            if (numbers.TryGetValue(number, out var previous))
            {
                if (previous != value) return false;
                continue;
            }
            numbers.Add(number, value);
            result.Add(value);
        }
        identifiers = result.ToArray();
        return true;
    }

    // Existing contract remains compatible; authoritative country codes are additive.
    // A catalog outage must not undo a definitive commercial acceptance.
    public static async Task<(string? Origin, string? Destination)> ResolveRoadCountriesAsync(
        RateHeader rate, IPricingConfigCatalogClient? catalog, CancellationToken ct)
    {
        if (catalog is null || rate.ShipmentMode.ToString().ToUpperInvariant() is not ("FTL" or "LTL"))
            return (null, null);
        async Task<string?> Resolve(Guid id, string role)
        {
            if (id == Guid.Empty) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var item = await catalog.GetActiveByIdAsync(id, timeout.Token);
                return ReadCountry(item, id, role);
            }
            catch (InvalidOperationException) { ct.ThrowIfCancellationRequested(); return null; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        }
        var origin = await Resolve(rate.PolId, "pol");
        var destination = rate.PodId is Guid pod && pod != Guid.Empty
            ? await Resolve(pod, "pod")
            : await Resolve(rate.PoeId, "poe");
        return (origin, destination);
    }

    public static string? ReadCountry(PricingConfigCatalogItem? item, Guid id, string role)
    {
        if (item is null || item.Id != id || id == Guid.Empty || role is not ("pol" or "poe" or "pod") ||
            !(string.Equals(item.CatalogGroupSlug, role, StringComparison.OrdinalIgnoreCase) ||
              string.Equals(item.CatalogGroupSlug, "land-" + role, StringComparison.OrdinalIgnoreCase)) ||
            string.IsNullOrWhiteSpace(item.MetadataJson)) return null;
        try
        {
            using var metadata = JsonDocument.Parse(item.MetadataJson);
            if (metadata.RootElement.ValueKind != JsonValueKind.Object ||
                !metadata.RootElement.TryGetProperty("countryCode", out var node) ||
                node.ValueKind != JsonValueKind.String) return null;
            var code = node.GetString()?.Trim().ToUpperInvariant();
            return code is { Length: 2 } && code.All(c => c is >= 'A' and <= 'Z') ? code : null;
        }
        catch (JsonException) { return null; }
    }

    public static decimal? ReadAirChargeableWeightKg(IEnumerable<(string Basis, decimal Quantity)> freight)
    {
        var quantities = freight.Select(row => row.Quantity <= 0 ? (decimal?)null : row.Basis switch
        {
            "PerKg" => row.Quantity,
            "PerLb" => row.Quantity * 0.45359237m,
            "Per100Kg" => row.Quantity * 100m,
            "PerTon" => row.Quantity * 1000m,
            _ => null
        }).ToArray();
        if (quantities.Length == 0 || quantities.Any(q => !q.HasValue)) return null;
        var normalized = quantities.Select(q => Math.Round(q!.Value,4,MidpointRounding.AwayFromZero)).Distinct().ToArray();
        return normalized.Length == 1 ? normalized[0] : null;
    }

    public static string AcceptedTransport(string mode, string? pol, string? poe,
        bool ownMaritime, IEnumerable<(string Basis, decimal Quantity)> freight, string? polCode = null, string? poeCode = null)
    {
        if (mode is "Air" or "AirConsol") return "AIR";
        if (mode is "Ftl" or "Ltl") return "ROAD";
        if (mode == "Fcl") return "MARITIME";
        if (mode != "Lcl") throw new InvalidOperationException("Unsupported accepted shipment mode.");
        // Persisted Config terminal codes are stronger evidence than a display label.
        static bool AirportCode(string? code) => (code ?? "").Split('_').Contains("APT", StringComparer.OrdinalIgnoreCase);
        if (!ownMaritime && AirportCode(polCode) && AirportCode(poeCode)) return "AIR";
        var rows = freight.ToArray();
        bool Airport(string? name) => System.Text.RegularExpressions.Regex.IsMatch(name ?? "", @"\([A-Z]{3}\)\s*$");
        return !ownMaritime && Airport(pol) && Airport(poe) && rows.Length > 0 &&
            rows.All(row => row.Basis is ("PerKg" or "PerLb" or "Per100Kg") && row.Quantity > 0)
            ? "AIR" : "MARITIME";
    }

    public static string OperationalModality(RateHeader rate)
    {
        var mode = rate.ShipmentMode.ToString();
        var consolidation = OwnConsolidationReference.Read(rate.RateDetails.Select(detail => detail.Notes));
        var ownMaritime = consolidation.Id.HasValue || consolidation.Number.HasValue ||
            rate.RateDetails.Any(detail => System.Text.RegularExpressions.Regex.IsMatch(detail.Notes ?? "",
                @"LCL\s*PROPIO|ConsolidadoId:|Fuente LCL:\s*Propio", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        var freight = rate.RateDetails.Where(item => item.CostDetailType.ToString() == "Freight")
            .Select(item => (item.ChargeBasis.ToString(), item.Quantity));
        var transport = AcceptedTransport(mode, rate.PolName, rate.PoeName, ownMaritime, freight, rate.PolCode, rate.PoeCode);
        return transport == "AIR" ? "AIR" : mode.ToUpperInvariant();
    }

    public static bool MatchesOperationalModality(RateHeader rate, string operationMode)
    {
        var actual = operationMode.Trim().ToUpperInvariant();
        return OperationalModality(rate) == (actual == "AIRCONSOL" ? "AIR" : actual);
    }

    public static async Task<IReadOnlyDictionary<Guid, Cost>?> LoadCostReferencesAsync(
        RateHeader rate, ICostRepository? costs, CancellationToken ct) =>
        costs is null ? null : await costs.GetOperationalReferencesAsync(
            rate.RateDetails.Select(x => x.CostId).OfType<Guid>().Distinct().ToArray(), ct);

    public static object Build(RateHeader rate, Guid quoteId, Guid? acceptedActor, Guid? historicalActor = null, string? historicalIdtra = null, IReadOnlyList<string>? historicalIdtras = null, Guid? manualCaseId = null, Guid? quoteLinkRequestId = null, IReadOnlyList<Guid>? recoveredDocumentStorageIds = null, string? originCountryCode = null, string? destinationCountryCode = null, IReadOnlyDictionary<Guid, Cost>? costReferences = null, bool confirmationReplay = false)
    {
        var commercial = RateCommercialQuoteSnapshot.Create(rate);
        // Snapshot only persisted commercial evidence. No tariff or amount is recomputed here.
        var applicableOverweight = rate.ShipmentMode == Dhole.Pricing.Domain.Rates.Enums.ShipmentMode.Fcl &&
            RateContainerOverweightPolicy.IsEligiblePoe(rate.PoeName);
        var weightsComplete = applicableOverweight && rate.RateContainers.Count > 0 &&
            rate.RateContainers.All(item => item.UnitWeightsKg.Count == item.Quantity && item.UnitWeightsKg.All(w => w > 0));
        int? overweightUnits = weightsComplete
            ? rate.RateContainers.Sum(item => RateContainerOverweightPolicy.CountOverweight(rate.PoeName,item.UnitWeightsKg)) : null;
        var consolidation = rate.ShipmentMode.ToString().Equals("Lcl", StringComparison.OrdinalIgnoreCase)
            ? OwnConsolidationReference.Read(rate.RateDetails.Select(detail => detail.Notes)) : ((Guid? Id, int? Number))(null, null);
        var freight = rate.RateDetails.Where(item => item.CostDetailType.ToString() == "Freight")
            .Select(item => (item.ChargeBasis.ToString(), item.Quantity)).ToArray();
        var ownMaritime = consolidation.Id.HasValue || consolidation.Number.HasValue ||
            rate.RateDetails.Any(detail => System.Text.RegularExpressions.Regex.IsMatch(detail.Notes ?? "",
                @"LCL\s*PROPIO|ConsolidadoId:|Fuente LCL:\s*Propio", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        var transport = AcceptedTransport(rate.ShipmentMode.ToString(), rate.PolName, rate.PoeName, ownMaritime, freight, rate.PolCode, rate.PoeCode);
        var measurements = rate.GetCargoMeasurements();
        var airChargeableWeightKg = transport == "AIR" ? measurements?.ChargeableWeightKg ?? ReadAirChargeableWeightKg(freight) : null;
        return new
                {
                    schemaVersion = 1,
                    rateId = rate.Id,
                    quoteId = quoteId,
                    acceptedOptionId = rate.Id,
                    acceptedByUserId = acceptedActor,
                    historicalSourceActorId = historicalActor,
                    historicalIdtra = historicalIdtra,
                    historicalIdtras = historicalIdtras,
                    manualCaseId,
                    quoteLinkRequestId,
                    confirmationReplay,
                    quoteNumber = rate.QuoNumber,
                    commercialRevision = rate.RevisionNumber,
                    acceptedAtUtc = rate.AcceptedAtUtc,
                    crmAccountId = rate.ClientAccountId,
                    crmLeadId = rate.ClientLeadId,
                    clientName = rate.ClientName,
                    commercialExecutiveName = rate.ExecutiveName,
                    shipmentMode = rate.ShipmentMode.ToString(),
                    transportType = transport,
                    commercialRoutingScope = JsonSerializer.SerializeToElement(
                        RateCommercialRoutingScope.Create(rate, transport, originCountryCode, destinationCountryCode),
                        new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                    operationType = rate.OperationType.ToString(),
                    incoterm = rate.IncotermCode,
                    incotermName = rate.IncotermName,
                    consolidationId = consolidation.Id,
                    consolidationNumber = consolidation.Number,
                    pickupAddress = rate.PickupAddress,
                    warehouseId = rate.WarehouseId,
                    pickupLocationsJson = rate.PickupLocationsJson,
                    inlandServiceLocationsJson = rate.InlandServiceLocationsJson,
                    includes = rate.Includes,
                    excludes = rate.Excludes,
                    subjectTo = rate.SubjectTo,
                    carrierRoute = rate.CarrierRoute,
                    carrierComments = rate.CarrierComments,
                    otherReferences = rate.OtherReferences,
                    transitTime = rate.TransitTime,
                    validFrom = rate.ValidFrom,
                    validTo = rate.ValidTo,
                    freeDays = rate.FreeDays,
                    route = new {
                        polId = rate.PolId, polName = rate.PolName, polCode = rate.PolCode,
                        poeId = rate.PoeId, poeName = rate.PoeName, poeCode = rate.PoeCode,
                        podId = rate.PodId, podName = rate.PodName, podCode = rate.PodCode,
                        originCountryCode, destinationCountryCode
                    },
                    cargo = new {
                        weightKg = measurements?.PhysicalWeightKg ?? rate.TotalWeightKg,
                        volumeCbm = measurements?.PhysicalVolumeCbm ?? rate.TotalVolumeCbm,
                        packages = rate.TotalPackages,
                        pallets = rate.TotalPallets,
                        chargeableQuantity = rate.ChargeableQuantity,
                        cargoValue = rate.CargoValue,
                        cargoLinesJson = rate.GetCargoLinesJson(),
                        kgPerCbm = rate.KgPerCbm,
                        chargeableVolumeCbm = measurements?.ChargeableVolumeCbm,
                        chargeableWeightKg = measurements?.ChargeableWeightKg ?? airChargeableWeightKg,
                        measurementOverrides = measurements?.Overrides,
                        overweight = overweightUnits.HasValue ? overweightUnits.Value > 0 :
                            rate.RateContainers.Any(item => RateContainerOverweightPolicy.CountOverweight(rate.PoeName, item.UnitWeightsKg) > 0) ? (bool?)true : null,
                        overweightThresholdKg = applicableOverweight ? (decimal?)RateContainerOverweightPolicy.ThresholdKg : null,
                        overweightUnits,
                        airChargeableWeightKg
                    },
                    providers = new {
                        carrierId = rate.CarrierId, carrierName = rate.CarrierName,
                        agentId = rate.AgentId, agentName = rate.AgentName,
                        carrierCode = rate.CarrierCode, agentCode = rate.AgentCode,
                        lclGroupAgentId = rate.LclGroupAgentId, lclGroupAgentName = rate.LclGroupAgentName,
                        lclGroupAgentCode = rate.LclGroupAgentCode
                    },
                    services = rate.RateServices.Select(service => new {
                        serviceId = service.ServiceId,
                        serviceCode = service.ServiceCode,
                        serviceName = service.ServiceName
                    }).ToArray(),
                    equipment = rate.RateContainers.Select(item => new {
                        equipmentId = item.ContainerTypeId,
                        equipmentCode = item.ContainerTypeCode,
                        equipmentName = item.ContainerTypeName,
                        quantity = item.Quantity,
                        unitWeightsKg = item.UnitWeightsKg
                    }).ToArray(),
                    costLines = rate.RateDetails.Select(item => {
                        var line = commercial.For(item);
                        var source = item.CostId is Guid costId ? costReferences?.GetValueOrDefault(costId) : null;
                        var services = source?.Services.Where(x => rate.RateServices.Any(y => y.ServiceId == x.ServiceId))
                            .Select(x => new { x.ServiceId, x.ServiceCode, x.ServiceName }).ToArray();
                        var service = services is [var match] ? match : null;
                        return new {
                        rateDetailId = item.Id,
                        sourceCostId = item.CostId,
                        serviceId = service?.ServiceId,
                        serviceCode = service?.ServiceCode,
                        serviceName = service?.ServiceName,
                        portRole = source?.PortRole?.ToString(),
                        locationId = source?.PortId,
                        fromLocationId = source?.PolId,
                        toLocationId = source?.PodId ?? source?.PoeId,
                        description = item.Name,
                        supplierId = item.CostDetailType == CostDetailType.AgentCharge ? source?.AgentId : null,
                        supplierName = item.CostDetailType == CostDetailType.AgentCharge ? source?.AgentName : null,
                        costType = item.CostType.ToString(),
                        costDetailType = item.CostDetailType.ToString(),
                        commercialCategory = item.CostDetailType == CostDetailType.InlandTransport
                            ? source?.PortRole switch
                            {
                                CostPortRole.Pol => "pickup_origin",
                                CostPortRole.Poe or CostPortRole.Pod => "delivery_destination",
                                _ => null
                            }
                            : item.CostDetailType.ToString(),
                        chargeBasis = item.ChargeBasis.ToString(),
                        quantity = item.Quantity,
                        currencyCode = item.CurrencyCode,
                        currencyName = item.CurrencyName,
                        unitCost = item.CostAmount,
                        unitSale = item.SaleAmount,
                        applyDestinationTax = item.ApplyDestinationTax,
                        destinationTaxRate = item.DestinationTaxRate,
                        notes = item.Notes,
                        commercialQuantity = line.Quantity,
                        commercialUnitCost = line.UnitCost,
                        commercialUnitSale = line.UnitSale,
                        commercialCostSubtotal = line.CostSubtotal,
                        commercialSaleSubtotal = line.SaleSubtotal,
                        commercialTaxAmount = line.TaxAmount,
                        commercialSaleTotal = line.SaleTotal
                        };
                    }).ToArray(),
                    documentStorageIds = recoveredDocumentStorageIds is null ? rate.FinalBackupStorageIds.ToArray() : recoveredDocumentStorageIds.Concat(rate.FinalBackupStorageIds).Where(x => x != Guid.Empty).Distinct().ToArray()
                };
    }
}
