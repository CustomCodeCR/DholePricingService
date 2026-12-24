using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Domain.Rates;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class RateCommercialRoutingScopeTests
{
    private static readonly CommercialRoutingPoint Pol = new(Guid.NewGuid(), "Origin, China", "", "CN");
    private static readonly CommercialRoutingPoint Poe = new(Guid.NewGuid(), "Entry, Costa Rica", "", "CR");

    [TestMethod]
    [DataRow("EXW")]
    [DataRow("FCA")]
    [DataRow("FAS")]
    [DataRow("FOB")]
    [DataRow("CFR")]
    [DataRow("CIF")]
    [DataRow("CPT")]
    [DataRow("CIP")]
    [DataRow("DAP")]
    [DataRow("DPU")]
    [DataRow("DDP")]
    public void ContractedEvidenceWinsOverCommercialDefaults(string term)
    {
        foreach (var direction in Enum.GetValues<RateOperationType>())
        foreach (var mode in Enum.GetValues<ShipmentMode>())
        {
            var transport = mode is ShipmentMode.Fcl or ShipmentMode.Lcl ? "MARITIME" :
                mode is ShipmentMode.Ftl or ShipmentMode.Ltl ? "ROAD" : "AIR";
            var external = RateCommercialRoutingScope.Resolve(direction, mode, transport, "INC-001", term,
                Pol, Poe, null, ["DELIVERY"], [CostDetailType.DestinationCharge]);
            Assert.AreEqual(term, external.Incoterm);
            Assert.IsFalse(external.International);
            Assert.IsFalse(external.Origin);
            Assert.IsFalse(external.Pickup);
            Assert.IsTrue(external.Destination);
            Assert.AreEqual(RateQuotedFreightPolicy.ExcludesQuotedFreight(direction, "INC-001", term), external.DefaultFreightExcluded);
            Assert.AreEqual(term is ("FAS" or "FOB" or "CFR" or "CIF") && transport != "MARITIME",
                external.ReviewReasons.Contains("INCOTERM_TRANSPORT_CONFLICT"));
            var explicitServices = RateCommercialRoutingScope.Resolve(direction, mode, transport, term, term,
                Pol, Poe, null, ["PICKUP", "INT_TRANSPORT", "DELIVERY"], [CostDetailType.Freight, CostDetailType.InlandTransport]);
            Assert.IsTrue(explicitServices.International);
            Assert.IsTrue(explicitServices.Pickup);
            Assert.IsTrue(explicitServices.Origin);
            Assert.IsTrue(explicitServices.Destination);
            Assert.IsTrue(explicitServices.Inland);
            Assert.AreEqual(Pol, explicitServices.Pol);
            Assert.AreEqual(Poe, explicitServices.Poe);
        }
    }

    [TestMethod]
    public void DefaultSelectedInternationalServiceDoesNotCreateUnquotedFreight()
    {
        var external = RateCommercialRoutingScope.Resolve(RateOperationType.Import, ShipmentMode.Fcl, "MARITIME",
            "CIF", null, Pol, Poe, null, ["INT_TRANSPORT", "CUSTOMS_CR"], []);
        Assert.IsFalse(external.International);
        Assert.IsTrue(external.Destination);
        Assert.IsFalse(external.Origin);
        var uncertain = RateCommercialRoutingScope.Resolve(RateOperationType.Import, ShipmentMode.Fcl, "MARITIME",
            "FOB", null, Pol, Poe, null, ["INT_TRANSPORT"], []);
        Assert.IsTrue(uncertain.ReviewReasons.Contains("INTERNATIONAL_SERVICE_WITHOUT_FREIGHT"));
    }

    [TestMethod]
    public void ExportCustomsDirectionAndUnknownServiceAreExplicit()
    {
        var scope = RateCommercialRoutingScope.Resolve(RateOperationType.Export, ShipmentMode.Air, "AIR",
            "CPT", null, Pol, Poe, null, ["CUSTOMS_CR", "RECEPTION", "NEW_CONFIG_SERVICE"], []);
        Assert.IsTrue(scope.Origin);
        Assert.IsFalse(scope.Destination);
        Assert.IsTrue(scope.ReviewReasons.Contains("SERVICE_LOCATION_UNRESOLVED"));
        Assert.IsTrue(scope.ReviewReasons.Contains("UNCLASSIFIED_SERVICE"));
    }
}
