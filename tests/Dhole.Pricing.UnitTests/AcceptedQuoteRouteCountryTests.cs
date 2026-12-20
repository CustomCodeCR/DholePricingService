using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Application.Features.Rates.SetRateStatus;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class AcceptedQuoteRouteCountryTests
{
    [TestMethod]
    public void UsesAuthoritativeMetadataOnlyForExactCatalogIdentityAndRole()
    {
        var id = Guid.NewGuid();
        var item = new PricingConfigCatalogItem(id, "land-pol", "ADMIN-123", "custom-terminal", "San José", null, """{"countryCode":"CR"}""");
        Assert.AreEqual("CR", AcceptedQuoteSnapshot.ReadCountry(item, id, "pol"));
        Assert.IsNull(AcceptedQuoteSnapshot.ReadCountry(item, Guid.NewGuid(), "pol"));
        Assert.IsNull(AcceptedQuoteSnapshot.ReadCountry(item, id, "poe"));
        Assert.IsNull(AcceptedQuoteSnapshot.ReadCountry(item with { MetadataJson = "{}" }, id, "pol"));
        Assert.IsNull(AcceptedQuoteSnapshot.ReadCountry(item with { MetadataJson = "{invalid" }, id, "pol"));
    }
    [TestMethod]
    public void AirWeightIsOnlyProjectedFromUnambiguousPersistedFreight()
    {
        Assert.AreEqual(400m,AcceptedQuoteSnapshot.ReadAirChargeableWeightKg([("PerKg",400m),("PerKg",400m)]));
        Assert.IsNull(AcceptedQuoteSnapshot.ReadAirChargeableWeightKg([("PerKg",400m),("PerKg",200m)]));
        Assert.IsNull(AcceptedQuoteSnapshot.ReadAirChargeableWeightKg([("PerShipment",1m)]));
        Assert.IsNull(AcceptedQuoteSnapshot.ReadAirChargeableWeightKg([]));
    }
}
