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
}
