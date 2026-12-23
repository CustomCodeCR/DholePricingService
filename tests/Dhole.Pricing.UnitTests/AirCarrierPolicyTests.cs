using Dhole.Pricing.Application.Features.Rates;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class AirCarrierPolicyTests
{
    [TestMethod]
    [DataRow(ShipmentMode.Air, true)]
    [DataRow(ShipmentMode.AirConsol, true)]
    [DataRow(ShipmentMode.Fcl, false)]
    [DataRow(ShipmentMode.Lcl, false)]
    [DataRow(ShipmentMode.Ftl, false)]
    [DataRow(ShipmentMode.Ltl, false)]
    public void OnlyAirModesBypassMaritimeCarrier(ShipmentMode mode, bool expected)
    {
        Assert.AreEqual(expected, AirCarrierPolicy.Applies(mode));
        Assert.AreNotEqual(Guid.Empty, AirCarrierPolicy.Id);
        Assert.IsFalse(string.IsNullOrWhiteSpace(AirCarrierPolicy.Name));
        Assert.AreEqual("AIR", AirCarrierPolicy.Code);
    }
}
