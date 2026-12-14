using System.Text.Json;
using Dhole.Pricing.Domain.Costs.Entities;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class OperationalCostCatalogTests
{
    [TestMethod]
    public void MetadataMatchesEquipmentWithoutRequiringCommercialPrice()
    {
        var matching = Guid.NewGuid();
        var other = Guid.NewGuid();
        var rules = JsonSerializer.Serialize(new[] {
            new CostPricingRule("ContainerType", null, null, matching, 0, 0)
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.IsTrue(CostPricingRules.MatchesOperationalContext(rules, null, null, matching));
        Assert.IsFalse(CostPricingRules.MatchesOperationalContext(rules, null, null, other));
        Assert.IsFalse(CostPricingRules.MatchesOperationalContext(rules, null, null, null));
        Assert.IsTrue(CostPricingRules.MatchesOperationalContext(null, null, null, null));
    }

    [TestMethod]
    public void MetadataRespectsWeightBandsButDoesNotRequireStorageDays()
    {
        var rules = JsonSerializer.Serialize(new[] {
            new CostPricingRule("WeightKg", 1, 500, null, 0, 0, "PerExtraDay", 3)
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.IsTrue(CostPricingRules.MatchesOperationalContext(rules, 250, null, null));
        Assert.IsFalse(CostPricingRules.MatchesOperationalContext(rules, 501, null, null));
        Assert.IsFalse(CostPricingRules.MatchesOperationalContext(rules, null, null, null));
    }
}
