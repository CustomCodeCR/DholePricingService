using Dhole.Pricing.Domain.Rates;
using Dhole.Pricing.Application.Features.Rates;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class RateCargoProfileFactoryTests
{
    [TestMethod]
    [DataRow(1350, 0, 1350)]
    [DataRow(1100, 0, 1120)]
    [DataRow(1350, 200, 1550)]
    public void OperationsLclVolumeUsesConfirmedPhysicalVolumeAndCurrentCommercialBasis(int physical, int reserved, int expected)
    {
        var cargo = new OperationsLclVolume(physical / 1000m, reserved / 1000m, 560m, null, null);
        var measures = cargo.Calculate(640m, 500m);
        var persisted = RateCargoMeasurements.Read(measures.Store("""[{"volumeCbm":1.280}]""")).Measurements;
        Assert.AreEqual(physical / 1000m, persisted!.PhysicalVolumeCbm);
        Assert.AreEqual(expected / 1000m, persisted.ChargeableVolumeCbm);
        Assert.AreEqual(560m, persisted.PhysicalWeightKg);
    }

    [TestMethod]
    public void RecalculateUsesRecordedVolumeAndCommercialBasis()
    {
        var maritime = RateCargoMeasurements.Calculate(ShipmentMode.Lcl, new(1.350m, null, null, null),
            1.280m, 1.480m, 600m, 500m);
        var ground = RateCargoMeasurements.Calculate(ShipmentMode.Ltl, new(1.350m, null, null, null),
            1.280m, 1.480m, 660m, 330m);
        var air = RateCargoMeasurements.Calculate(ShipmentMode.Air, new(1.350m, null, null, null),
            1.280m, 1.480m, 100m, 500m);
        Assert.AreEqual(1.350m, maritime.PhysicalVolumeCbm);
        Assert.AreEqual(1.550m, maritime.ChargeableVolumeCbm);
        Assert.AreEqual(2m, ground.ChargeableVolumeCbm);
        Assert.AreEqual(225m, air.ChargeableWeightKg);
    }

    [TestMethod]
    [DataRow(ShipmentMode.Lcl)]
    [DataRow(ShipmentMode.Ltl)]
    [DataRow(ShipmentMode.Air)]
    [DataRow(ShipmentMode.AirConsol)]
    public void CommercialMeasurementOverridesPersistSeparatelyFromCargoLines(ShipmentMode mode)
    {
        var input = new RateCargoOverrides(2m, 3m, 100m, 650m);
        var target = RateCargoMeasurements.Calculate(mode, input, 1m, 1.5m, 200m, 500m);
        var persisted = RateCargoMeasurements.Read(target.Store("[]"));
        Assert.AreEqual("[]", persisted.Lines);
        Assert.AreEqual(target, persisted.Measurements);
        Assert.AreEqual(2m, target.PhysicalVolumeCbm);
        Assert.AreEqual(3m, target.ChargeableVolumeCbm);
        Assert.AreEqual(100m, target.PhysicalWeightKg);
        Assert.AreEqual(650m, target.ChargeableWeightKg);
    }

    [TestMethod]
    public void FclDescriptiveCargoLine_DoesNotClearContainerWeight()
    {
        var profile = RateCargoProfileFactory.Create(
            ShipmentMode.Fcl,
            500m,
            [new RateCargoLineCommandItem("Observaciones del embarque", 0, 0, 0m, 0m, 0m, 0m, true)],
            0, 0, 15000m, 0m,
            "40HC"
        );

        Assert.AreEqual(15000m, profile.TotalWeightKg);
        Assert.AreEqual(0m, RateCargoProfileFactory.Deserialize(profile.CargoLinesJson).Single().WeightKg);
    }

    [TestMethod]
    public void HeightAtSeventyInches_ForcesNonStackableAndBillsAt266Cm()
    {
        var profile = RateCargoProfileFactory.Create(
            ShipmentMode.Lcl,
            500m,
            [new RateCargoLineCommandItem("Caja alta", 1, 1, 0m, 100m, 100m, 177.8m, true)],
            0, 0, 0m, 0m);

        Assert.AreEqual(1.778m, profile.TotalVolumeCbm);
        Assert.AreEqual(2.66m, profile.ChargeableVolumeCbm);

        var line = RateCargoProfileFactory.Deserialize(profile.CargoLinesJson).Single();
        Assert.AreEqual(false, line.IsStackable);
        Assert.AreEqual(2.66m, line.BillableVolumeCbm);
        Assert.AreEqual(0.882m, line.DeadSpaceCbm);
    }

    [TestMethod]
    public void ManualNonStackableBelowThreshold_UsesMinimumBillableHeight()
    {
        var profile = RateCargoProfileFactory.Create(
            ShipmentMode.Lcl,
            500m,
            [new RateCargoLineCommandItem("Caja manual", 1, 1, 0m, 120m, 100m, 150m, false)],
            0, 0, 0m, 0m);

        Assert.AreEqual(1.8m, profile.TotalVolumeCbm);
        Assert.AreEqual(3.192m, profile.ChargeableVolumeCbm);

        var line = RateCargoProfileFactory.Deserialize(profile.CargoLinesJson).Single();
        Assert.AreEqual(false, line.IsStackable);
        Assert.AreEqual(1.392m, line.DeadSpaceCbm);
    }

    [TestMethod]
    public void MultipleCargoLines_SumPhysicalAndBillableVolumeIndependently()
    {
        var profile = RateCargoProfileFactory.Create(
            ShipmentMode.Lcl,
            500m,
            [
                new RateCargoLineCommandItem("2 cajas", 2, 2, 0m, 100m, 100m, 100m, true),
                new RateCargoLineCommandItem("1 tarima no estibable", 1, 1, 0m, 100m, 100m, 150m, false),
            ],
            0, 0, 0m, 0m);

        Assert.AreEqual(3.5m, profile.TotalVolumeCbm);
        Assert.AreEqual(4.66m, profile.ChargeableVolumeCbm);
        Assert.AreEqual(3, profile.TotalPackages);
    }

    [TestMethod]
    public void Ltl_HeightAbove270Cm_IsRejected()
    {
        var exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
            RateCargoProfileFactory.Create(
                ShipmentMode.Ltl,
                330m,
                [new RateCargoLineCommandItem("Carga terrestre alta", 1, 1, 0m, 100m, 100m, 270.01m, false)],
                0, 0, 0m, 0m,
                "53"
            ));

        StringAssert.Contains(exception.Message, "270 cm");
    }

    [TestMethod]
    public void MaritimeLcl_40HcHeightAbove269Cm_IsRejected()
    {
        var exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
            RateCargoProfileFactory.Create(
                ShipmentMode.Lcl,
                500m,
                [new RateCargoLineCommandItem("Carga marítima alta", 1, 1, 0m, 100m, 100m, 269.01m, false)],
                0, 0, 0m, 0m,
                "40HC"
            ));

        StringAssert.Contains(exception.Message, "269 cm");
        StringAssert.Contains(exception.Message, "40HC");
    }

    [TestMethod]
    public void AirLikeLclEquipment_DoesNotUseMaritimeHeightLimit()
    {
        var profile = RateCargoProfileFactory.Create(
            ShipmentMode.Lcl,
            500m,
            [new RateCargoLineCommandItem("ULD alto", 1, 1, 0m, 100m, 100m, 300m, false)],
            0, 0, 0m, 0m,
            "ULD"
        );

        Assert.AreEqual(3m, profile.TotalVolumeCbm);
    }

    [TestMethod]
    [DataRow("RORO")]
    [DataRow("BREAKBULK")]
    public void SpecialMaritime_UsesPhysicalVolumeWithoutLclDeadSpace(string equipment)
    {
        var profile = RateCargoProfileFactory.Create(ShipmentMode.Fcl, 500m,
            [new RateCargoLineCommandItem("Dos piezas", 2, 0, 7000m, 500m, 200m, 250m, false)],
            2, 0, 7000m, 0m, equipment);
        Assert.AreEqual(50m, profile.TotalVolumeCbm);
        Assert.AreEqual(50m, profile.ChargeableVolumeCbm);
    }

    [TestMethod]
    public void SpecialMaritime_RequiresDimensions()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => RateCargoProfileFactory.Create(
            ShipmentMode.Fcl, 500m, [], 1, 0, 500m, 10m, "RORO"));
    }

    [TestMethod]
    public void Ltl_DefaultWeightFactor_Is330KgPerCbm()
    {
        var profile = RateCargoProfileFactory.Create(
            ShipmentMode.Ltl,
            0m,
            [new RateCargoLineCommandItem("LTL", 1, 1, 330m, 100m, 100m, 100m, true)],
            0, 0, 0m, 0m);

        Assert.AreEqual(330m, profile.KgPerCbm);
    }
}
