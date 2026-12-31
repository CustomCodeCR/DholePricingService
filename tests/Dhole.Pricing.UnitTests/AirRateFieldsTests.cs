using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Application.Features.Rates;
using Dhole.Pricing.Domain.Rates.Entities;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class AirRateFieldsTests
{
    [DataRow("Carga suelta", null, true)]
    [DataRow("Pallet aéreo", """{"modalities":["Air"]}""", true)]
    [DataRow("ULD", """{"shipmentModes":["AirConsol"]}""", true)]
    [DataRow("Pallet terrestre", """{"shipmentModes":["Ltl"]}""", false)]
    [DataRow("40 HC", """{"shipmentModes":["FCL"]}""", false)]
    [TestMethod]
    public void AirEquipmentUsesItsOwnCatalogEntries(string name, string? metadata, bool expected)
    {
        var item = new PricingConfigCatalogItem(Guid.NewGuid(), "container-types", "CODE", "slug", name, null, metadata);
        Assert.AreEqual(expected, AirCarrierPolicy.IsAirEquipment(item));
    }

    [DataRow("Muellaje en destino", "PerShipment", null, true)]
    [DataRow("Cargo adicional", "PerShipment", "Anticipado", true)]
    [DataRow("Cargo adicional", "PerShipment", "Redestino", true)]
    [DataRow("Recargo", "PerContainer", null, true)]
    [DataRow("AWB", "PerDocument", null, false)]
    [DataRow("Flete aéreo", "PerKg", null, false)]
    [TestMethod]
    public void MaritimeCostsAreIncompatibleWithAir(string name, string basis, string? condition, bool expected) =>
        Assert.AreEqual(expected, AirRateFields.IsIncompatibleCost(name, basis, condition is null ? [] : [condition]));
}
