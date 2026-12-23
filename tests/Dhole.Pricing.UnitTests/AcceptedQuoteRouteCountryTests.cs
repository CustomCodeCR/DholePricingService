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
    public void LegacyAirLclMiamiTocumenUsesIndependentFreightAndRouteEvidence()
    {
        Assert.AreEqual("AIR", AcceptedQuoteSnapshot.AcceptedTransport("Lcl", "Miami (MIA)", "Tocumen (PTY)", false, [("PerKg", 300m)]));
        Assert.AreEqual("MARITIME", AcceptedQuoteSnapshot.AcceptedTransport("Lcl", "Miami (MIA)", "Tocumen (PTY)", true, [("PerKg", 300m)]));
        Assert.AreEqual("MARITIME", AcceptedQuoteSnapshot.AcceptedTransport("Lcl", "Miami (MIA)", "Tocumen (PTY)", false, [("PerCbm", 1m)]));
        Assert.AreEqual("MARITIME", AcceptedQuoteSnapshot.AcceptedTransport("Lcl", "Miami", "Moin", false, [("PerKg", 300m)]));
        Assert.AreEqual("AIR", AcceptedQuoteSnapshot.AcceptedTransport("AirConsol", null, null, false, []));
        Assert.AreEqual("MARITIME", AcceptedQuoteSnapshot.AcceptedTransport("Fcl", null, null, false, []));
        Assert.AreEqual("ROAD", AcceptedQuoteSnapshot.AcceptedTransport("Ftl", null, null, false, []));
        Assert.AreEqual("ROAD", AcceptedQuoteSnapshot.AcceptedTransport("Ltl", null, null, false, []));
    }
    [TestMethod]
    public void AirportCatalogEvidenceDoesNotDependOnDisplayNames()
    {
        Assert.AreEqual("AIR", AcceptedQuoteSnapshot.AcceptedTransport("Lcl", "Miami", "Tocumen", false, [], "US_MIA_APT", "PA_PTY_APT"));
        Assert.AreEqual("MARITIME", AcceptedQuoteSnapshot.AcceptedTransport("Lcl", "Miami", "Tocumen", true, [], "US_MIA_APT", "PA_PTY_APT"));
        Assert.AreEqual("MARITIME", AcceptedQuoteSnapshot.AcceptedTransport("Lcl", "Miami", "Tocumen", false, [], "US_MIA_APT", "PA_PTY_PRT"));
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
