using System.Text.Json;
using Dhole.Pricing.Application.Features.Costs.GetCostsForSelect;
using Dhole.Pricing.Domain.Costs.Entities;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Application.Services;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class OperationalCostCatalogTests
{
    [TestMethod]
    public void ExplicitOperationalContextMustMatchConfiguredConditions()
    {
        Assert.IsTrue(GetWizardCostsQueryHandler.MatchesOperationalConditions([], []));
        Assert.IsFalse(GetWizardCostsQueryHandler.MatchesOperationalConditions(["Overweight"], []));
        Assert.IsFalse(GetWizardCostsQueryHandler.MatchesOperationalConditions(["Overweight", "MerchantHaulage"], ["Overweight"]));
        Assert.IsTrue(GetWizardCostsQueryHandler.MatchesOperationalConditions(["FiscalCargo", "NationalizedCargo"], ["FiscalCargo"]));
    }

    [TestMethod]
    public void InlandComparisonEvaluatesBothAlternativesWithoutRelaxingCargoOrFinancialRules()
    {
        string[] merchant = ["MerchantHaulage"];
        string[] carrier = ["CarrierHaulage"];
        string[] overweightCarrier = ["CarrierHaulage", "Overweight"];
        Assert.IsTrue(GetWizardCostsQueryHandler.MatchesWizardOperationalConditions(merchant, ["None"], true));
        Assert.IsTrue(GetWizardCostsQueryHandler.MatchesWizardOperationalConditions(carrier, ["None"], true));
        Assert.IsTrue(GetWizardCostsQueryHandler.MatchesWizardOperationalConditions(merchant, carrier, true));
        Assert.IsTrue(GetWizardCostsQueryHandler.MatchesWizardOperationalConditions(carrier, merchant, true));
        Assert.IsFalse(GetWizardCostsQueryHandler.MatchesWizardOperationalConditions(overweightCarrier, merchant, true));
        Assert.IsTrue(GetWizardCostsQueryHandler.MatchesWizardOperationalConditions(overweightCarrier, ["Overweight"], true));
        Assert.IsFalse(GetWizardCostsQueryHandler.MatchesWizardOperationalConditions(["CarrierHaulage", "MerchantHaulage"], [], true));
        Assert.IsFalse(GetWizardCostsQueryHandler.MatchesWizardOperationalConditions(["DangerousCargo"], [], true));
        Assert.IsFalse(GetWizardCostsQueryHandler.MatchesWizardOperationalConditions(merchant, carrier, false));
        Assert.IsFalse(GetWizardCostsQueryHandler.MatchesWizardOperationalConditions(carrier, ["None"], false));
        Assert.IsTrue(GetWizardCostsQueryHandler.MatchesWizardOperationalConditions(carrier, carrier, false));
    }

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
    [TestMethod]
    public void CurrencyUsesCatalogValueNotAdministrativeCode()
    {
        var usd = Guid.NewGuid();
        var eur = Guid.NewGuid();
        var invalid = Guid.NewGuid();
        var rows = new[] {
            new PricingConfigCatalogItem(usd, "currencies", "CUR-2026-001", "dollar", "Dollar", " usd ", null),
            new PricingConfigCatalogItem(eur, "currencies", "CUR-2026-002", "euro", "Euro", "EUR", null),
            new PricingConfigCatalogItem(invalid, "currencies", "USD", "invalid", "Invalid", "CUR-2026-001", null),
        };
        Assert.AreEqual("USD", OperationalCostCurrency.Resolve(usd, rows));
        Assert.AreEqual("EUR", OperationalCostCurrency.Resolve(eur, rows));
        Assert.AreEqual(string.Empty, OperationalCostCurrency.Resolve(invalid, rows));
        Assert.AreEqual(string.Empty, OperationalCostCurrency.Resolve(Guid.NewGuid(), rows));
        Assert.AreEqual(string.Empty, OperationalCostCurrency.Resolve(usd, rows.Concat(new[] { rows[0] })));
    }
}
