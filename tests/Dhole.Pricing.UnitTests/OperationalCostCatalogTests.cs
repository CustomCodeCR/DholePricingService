using System.Text.Json;
using Dhole.Pricing.Domain.Costs.Entities;
using Xunit;

namespace Dhole.Pricing.UnitTests;

public sealed class OperationalCostCatalogTests
{
    [Fact]
    public void MetadataMatchesEquipmentWithoutRequiringCommercialPrice()
    {
        var matching = Guid.NewGuid();
        var other = Guid.NewGuid();
        var rules = JsonSerializer.Serialize(new[] {
            new CostPricingRule("ContainerType", null, null, matching, 0, 0)
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.True(CostPricingRules.MatchesOperationalContext(rules, null, null, matching));
        Assert.False(CostPricingRules.MatchesOperationalContext(rules, null, null, other));
        Assert.False(CostPricingRules.MatchesOperationalContext(rules, null, null, null));
        Assert.True(CostPricingRules.MatchesOperationalContext(null, null, null, null));
    }

    [Fact]
    public void MetadataRespectsWeightBandsButDoesNotRequireStorageDays()
    {
        var rules = JsonSerializer.Serialize(new[] {
            new CostPricingRule("WeightKg", 1, 500, null, 0, 0, "PerExtraDay", 3)
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.True(CostPricingRules.MatchesOperationalContext(rules, 250, null, null));
        Assert.False(CostPricingRules.MatchesOperationalContext(rules, 501, null, null));
        Assert.False(CostPricingRules.MatchesOperationalContext(rules, null, null, null));
    }
}
