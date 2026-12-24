using System.Text.RegularExpressions;
using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.Domain.Rates;

public sealed record CommercialRoutingPoint(Guid Id, string Name, string Code, string? Country);
public sealed record CommercialRoutingScope(
    int SchemaVersion, string? Incoterm, string? IncotermDescription, string OperationType,
    string ShipmentMode, string TransportType, CommercialRoutingPoint Pol, CommercialRoutingPoint Poe,
    CommercialRoutingPoint? Pod, string? CarrierRoute, string? PickupAddress, string? PickupLocationsJson, string? InlandLocationsJson,
    string[] ServiceCodes, string[] CostDetailTypes, bool Pickup, bool Origin, bool International,
    bool Destination, bool Delivery, bool Inland, bool DefaultFreightExcluded, string[] ReviewReasons);

/// <summary>Projection of accepted commercial selections, not a tariff calculator or an Incoterm workflow matrix.</summary>
public static class RateCommercialRoutingScope
{
    public static CommercialRoutingScope Create(RateHeader rate, string transport,
        string? originCountry, string? destinationCountry) =>
        Resolve(rate.OperationType, rate.ShipmentMode, transport, rate.IncotermCode, rate.IncotermName,
            new(rate.PolId, rate.PolName, rate.PolCode, originCountry),
            new(rate.PoeId, rate.PoeName, rate.PoeCode, rate.PodId is null || rate.PodId == rate.PoeId ? destinationCountry : null),
            rate.PodId is Guid pod && pod != Guid.Empty ? new(pod, rate.PodName ?? "", rate.PodCode ?? "", destinationCountry) : null,
            rate.RateServices.Select(x => x.ServiceCode),
            rate.RateDetails.Where(x => x.Quantity > 0).Select(x => x.CostDetailType),
            rate.CarrierRoute, rate.PickupAddress, rate.PickupLocationsJson, rate.InlandServiceLocationsJson);

    public static CommercialRoutingScope Resolve(RateOperationType direction, ShipmentMode shipment, string transport,
        string? incotermCode, string? incotermName, CommercialRoutingPoint pol, CommercialRoutingPoint poe,
        CommercialRoutingPoint? pod, IEnumerable<string> services, IEnumerable<CostDetailType> details,
        string? carrierRoute = null, string? pickupAddress = null, string? pickupLocationsJson = null, string? inlandLocationsJson = null)
    {
        var codes = services.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim().ToUpperInvariant())
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var types = details.Distinct().Order().ToArray();
        bool Has(string value) => codes.Contains(value, StringComparer.Ordinal);
        bool Detail(CostDetailType type) => types.Contains(type);
        var terms = Regex.Matches($"{incotermCode} {incotermName}".ToUpperInvariant(),
            @"(?<![A-Z])(?:EXW|FCA|FAS|FOB|CFR|CIF|CPT|CIP|DAP|DPU|DDP)(?![A-Z])")
            .Select(x => x.Value).Distinct().ToArray();
        var term = terms.Length == 1 ? terms[0] : null;
        var review = new List<string>();
        if (term is null) review.Add("INCOTERM_UNRESOLVED");
        if (term is ("FAS" or "FOB" or "CFR" or "CIF") && transport != "MARITIME")
            review.Add("INCOTERM_TRANSPORT_CONFLICT");
        if (direction is not (RateOperationType.Import or RateOperationType.Export or RateOperationType.TransitDomestic))
            review.Add("OPERATION_TYPE_UNRESOLVED");
        if (pol.Id == Guid.Empty || poe.Id == Guid.Empty) review.Add("COMMERCIAL_ROUTE_INCOMPLETE");

        // Same default policy as Pricing. It is NOT an exclusion of explicitly selected freight:
        // CreateRate/UpdateRate deliberately permit paid services under every Incoterm.
        var defaultExcluded = RateQuotedFreightPolicy.ExcludesQuotedFreight(direction, incotermCode, incotermName);
        var freight = Detail(CostDetailType.Freight);
        if (!freight && Has("INT_TRANSPORT") && !defaultExcluded)
            review.Add("INTERNATIONAL_SERVICE_WITHOUT_FREIGHT");
        var pickup = Has("PICKUP");
        var delivery = Has("DELIVERY");
        var origin = pickup || Has("PACKING") || Detail(CostDetailType.OriginCharge)
            || (direction == RateOperationType.Export ? Has("CUSTOMS_CR") : direction == RateOperationType.Import && Has("CUSTOMS_FOREIGN"));
        var destination = delivery || Has("STORAGE") || Has("INVENTORY_CONTROL") || Has("PICKING") || Has("EXONERATION")
            || Detail(CostDetailType.DestinationCharge)
            || (direction == RateOperationType.Export ? Has("CUSTOMS_FOREIGN") : direction == RateOperationType.Import && Has("CUSTOMS_CR"));
        var inland = Detail(CostDetailType.InlandTransport);
        // Config's RECEPTION belongs to either end; generic charge types do not identify a location.
        if (Has("RECEPTION") || (direction == RateOperationType.TransitDomestic && (Has("CUSTOMS_CR") || Has("CUSTOMS_FOREIGN")))
            || types.Any(x => x is CostDetailType.PortCharge or CostDetailType.CustomsCharge or CostDetailType.AgentCharge or CostDetailType.Other)
            || (inland && !pickup && !delivery))
            review.Add("SERVICE_LOCATION_UNRESOLVED");
        if (codes.Any(x => x is not ("INT_TRANSPORT" or "CUSTOMS_CR" or "CUSTOMS_FOREIGN" or "STORAGE" or "CARGO_INSURANCE"
            or "INVENTORY_CONTROL" or "PICKING" or "RECEPTION" or "PACKING" or "EXONERATION" or "DELIVERY" or "PICKUP")))
            review.Add("UNCLASSIFIED_SERVICE");
        if (!origin && !freight && !destination) review.Add("NO_LOCATED_OPERATIONAL_SERVICE");

        return new(1, term, incotermName, direction.ToString(), shipment.ToString(), transport,
            pol, poe, pod, carrierRoute, pickupAddress, pickupLocationsJson, inlandLocationsJson, codes, types.Select(x => x.ToString()).ToArray(),
            pickup, origin, freight, destination, delivery, inland, defaultExcluded, review.Distinct().ToArray());
    }
}
