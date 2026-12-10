using Dhole.Pricing.Domain.Rates;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Domain.Costs.Enums;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class RateFreightDistributionPolicyTests
{
    [TestMethod]
    [DataRow(ShipmentMode.Ltl)]
    [DataRow(ShipmentMode.Lcl)]
    [DataRow(ShipmentMode.Ftl)]
    [DataRow(ShipmentMode.Air)]
    [DataRow(ShipmentMode.AirConsol)]
    public void ConsolidatedAndLandModes_AcceptExplicitFreightWithoutFclAllocations(ShipmentMode mode)
    {
        Assert.IsTrue(RateFreightDistributionPolicy.IsValid(
            mode, Array.Empty<int>(), new decimal?[] { 1m }));
    }

    [TestMethod]
    public void CptLtl_OneCbmAndAnAdditionalTruckCharge_DoNotNeedContainers()
    {
        // Regression from the quoted Panama -> Nicaragua LTL payload:
        // Freight PerChargeableCbm (1) plus a separate TI / PerContainer charge.
        Assert.IsFalse(RateQuotedFreightPolicy.ExcludesQuotedFreight(
            ShipmentMode.Ltl, "INC-2026-007", "CPT"));
        Assert.IsTrue(RateFreightDistributionPolicy.IsValid(
            ShipmentMode.Ltl, Array.Empty<int>(), new decimal?[] { 1m }));
    }

    [TestMethod]
    public void FclWithoutFreight_AllowsOnlyDestinationOrCustomsCharges()
    {
        Assert.IsTrue(RateFreightDistributionPolicy.IsValid(
            ShipmentMode.Fcl, new[] { 2 }, Array.Empty<decimal?>()));
    }

    [TestMethod]
    public void FclWithExplicitFreight_RequiresMatchingEquipmentDistribution()
    {
        Assert.IsTrue(RateFreightDistributionPolicy.IsValid(
            ShipmentMode.Fcl, new[] { 2, 1 }, new decimal?[] { 2m, 1m }));
        Assert.IsFalse(RateFreightDistributionPolicy.IsValid(
            ShipmentMode.Fcl, new[] { 2, 1 }, new decimal?[] { 1m, 1m }));
        Assert.IsFalse(RateFreightDistributionPolicy.IsValid(
            ShipmentMode.Fcl, new[] { 2, 1 }, new decimal?[] { 3m }));
        Assert.IsFalse(RateFreightDistributionPolicy.IsValid(
            ShipmentMode.Fcl, new[] { 2, 1 }, new decimal?[] { null, 1m }));
    }

    [TestMethod]
    [DataRow("RORO")]
    [DataRow("BREAKBULK")]
    public void SpecialMaritime_AllowsPhysicalVolumeOrShipmentOnly(string equipment)
    {
        Assert.IsTrue(RateFreightDistributionPolicy.IsValidSpecialMaritime(ShipmentMode.Fcl,
            [equipment], [ChargeBasis.PerCbm], false));
        Assert.IsTrue(RateFreightDistributionPolicy.IsValidSpecialMaritime(ShipmentMode.Fcl,
            [equipment], [ChargeBasis.PerShipment], false));
        Assert.IsTrue(RateFreightDistributionPolicy.IsValidSpecialMaritime(ShipmentMode.Fcl,
            [equipment], [], false));
        Assert.IsFalse(RateFreightDistributionPolicy.IsValidSpecialMaritime(ShipmentMode.Fcl,
            [equipment], [ChargeBasis.PerContainer], false));
        Assert.IsFalse(RateFreightDistributionPolicy.IsValidSpecialMaritime(ShipmentMode.Fcl,
            [equipment, "40HC"], [ChargeBasis.PerCbm], false));
        Assert.IsFalse(RateFreightDistributionPolicy.IsValidSpecialMaritime(ShipmentMode.Fcl,
            [equipment], [ChargeBasis.PerCbm], true));
    }

    [TestMethod]
    public void FclSingleContainer_PreservesLegacyImplicitFreightQuantity()
    {
        Assert.IsTrue(RateFreightDistributionPolicy.IsValid(
            ShipmentMode.Fcl, new[] { 1 }, new decimal?[] { null }));
        Assert.IsTrue(RateFreightDistributionPolicy.IsValid(
            ShipmentMode.Fcl, new[] { 1 }, new decimal?[] { 0m }));
    }
}
