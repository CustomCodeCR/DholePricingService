using Dhole.Pricing.Application.Services;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class CargoInsurancePricingRulesTests
{
    private static readonly CargoInsuranceSettings Configured = new(.20m, 35m, .65m, 95m);

    [TestMethod]
    public void ReportedQuotationUsesDeclaredValueOnly()
    {
        var result = CargoInsurancePricingRules.Calculate(72258.27m, Configured);
        Assert.AreEqual(144.52m, result.CostAmount);
        Assert.AreEqual(469.68m, result.SaleAmount);
        Assert.AreEqual(325.16m, result.SaleAmount - result.CostAmount);
    }

    [TestMethod]
    public void MinimumAndPercentageAndChangedConfiguration()
    {
        Assert.AreEqual(new CargoInsurancePricingResult(35m, 95m), CargoInsurancePricingRules.Calculate(1000m, Configured));
        Assert.AreEqual(new CargoInsurancePricingResult(40m, 130m), CargoInsurancePricingRules.Calculate(20000m, Configured));
        Assert.AreEqual(new CargoInsurancePricingResult(50m, 175m), CargoInsurancePricingRules.Calculate(20000m, new(.25m, 35m, .75m, 175m)));
    }

    [TestMethod]
    public void RecalculationReplacesLegacyAndDuplicatedDescriptionsWithoutRemovingManualNotes()
    {
        const string old = "Seguro de carga · valor FOB USD 10000 · flete USD 500 · valor asegurado 110% USD 11550 · tasa 0.85% · mínimo USD 125";
        var notes = CargoInsurancePricingRules.ReplaceDescription(old + " · Observación manual · " + old, 72258.27m, Configured);
        Assert.AreEqual(notes, CargoInsurancePricingRules.ReplaceDescription(notes, 72258.27m, Configured));
        Assert.IsTrue(notes.Contains("Observación manual"));
        Assert.IsFalse(notes.Contains("110%"));
        Assert.AreEqual(1, notes.Split("Seguro de carga").Length - 1);
        Assert.AreEqual(Configured, CargoInsurancePricingRules.ResolveSettings(old, Configured));
    }
}
