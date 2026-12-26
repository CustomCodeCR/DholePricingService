using Dhole.Pricing.Domain.Costs.Entities;
using System.Text.Json;
using Dhole.Pricing.Application.Features.Costs.GetCostsForSelect;
using Dhole.Pricing.Contracts.Costs.Response;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class CostPricingRulesTests
{
    [TestMethod]
    public void VolumeRulesMatchOnlyTheQuotedCbm()
    {
        var rules = CostPricingRules.Normalize(JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("VolumeCbm", 1m, 4m, null, 50m, 75m)
        }));
        Assert.IsTrue(CostPricingRules.MatchesOperationalContext(rules, null, null, null, 4m));
        Assert.IsFalse(CostPricingRules.MatchesOperationalContext(rules, null, null, null, 4.01m));
        Assert.IsTrue(CostPricingRules.TryResolve(rules, null, null, null, 0m, 0m, out var cost, out var sale, volumeCbm: 2m));
        Assert.AreEqual(50m, cost);
        Assert.AreEqual(75m, sale);
        Assert.IsFalse(CostPricingRules.TryResolve(rules, null, null, null, 0m, 0m, out _, out _));
    }

    [TestMethod]
    public void WeightBands_RespectInclusiveBoundaries_AndResolveIndependentAmount()
    {
        var rules = CostPricingRules.Normalize(JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("WeightKg", 1m, 500m, null, 50m, 70m),
            new CostPricingRule("WeightKg", 500.01m, 1500m, null, 90m, 125m),
        }));

        Assert.IsTrue(CostPricingRules.TryResolve(rules, 500m, null, null, 0m, 0m, out var cost, out var sale));
        Assert.AreEqual(50m, cost);
        Assert.AreEqual(70m, sale);
        Assert.IsTrue(CostPricingRules.TryResolve(rules, 500.01m, null, null, 0m, 0m, out cost, out sale));
        Assert.AreEqual(90m, cost);
        Assert.AreEqual(125m, sale);
        Assert.IsFalse(CostPricingRules.TryResolve(rules, 1501m, null, null, 0m, 0m, out _, out _));
    }

    [TestMethod]
    public void UserConfiguredFlatAndPerKgBands_AreResolvedWithoutSeededTariffs()
    {
        var rules = CostPricingRules.Normalize(JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("WeightKg", 1m, 10m, null, 9m, 12m),
            new CostPricingRule("WeightKg", 11m, 20m, null, 3m, 4m, "PerKg"),
            new CostPricingRule("WeightKg", 21m, null, null, 2m, 5m, "PerKg"),
        }));

        Assert.IsTrue(CostPricingRules.TryResolve(rules, 10m, null, null, 0m, 0m, out var cost, out var sale));
        Assert.AreEqual(9m, cost);
        Assert.AreEqual(12m, sale);
        Assert.IsTrue(CostPricingRules.TryResolve(rules, 15m, null, null, 0m, 0m, out cost, out sale));
        Assert.AreEqual(45m, cost);
        Assert.AreEqual(60m, sale);
    }

    [TestMethod]
    public void PerKgMode_WithPackagesDimensionIsRejected()
    {
        var json = JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("Packages", 1m, 10m, null, 1m, 2m, "PerKg")
        });
        Assert.ThrowsExactly<InvalidOperationException>(() => CostPricingRules.Normalize(json));
    }

    [TestMethod]
    public void FiscalStorage_ExtraDayChargeUsesOnlyUserProvidedDays()
    {
        var rules = CostPricingRules.Normalize(JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("Packages", 1m, 2m, null, 2m, 3m, "PerExtraDay", 3),
        }));

        Assert.IsFalse(CostPricingRules.TryResolve(rules, null, 2, null, 0m, 0m, out _, out _, storageDays: 3));
        Assert.IsFalse(CostPricingRules.TryResolve(rules, null, 2, null, 0m, 0m, out _, out _, storageDays: null));
        Assert.IsTrue(CostPricingRules.TryResolve(rules, null, 2, null, 0m, 0m, out var cost, out var sale, storageDays: 5));
        Assert.AreEqual(4m, cost);
        Assert.AreEqual(6m, sale);
    }

    [TestMethod]
    public void PackageBands_UseExactIntegerRanges()
    {
        var rules = CostPricingRules.Normalize(JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("Packages", 1m, 3m, null, 20m, 30m),
            new CostPricingRule("Packages", 4m, 15m, null, 45m, 65m),
        }));

        Assert.IsTrue(CostPricingRules.TryResolve(rules, null, 3, null, 0m, 0m, out var cost, out _));
        Assert.AreEqual(20m, cost);
        Assert.IsTrue(CostPricingRules.TryResolve(rules, null, 4, null, 0m, 0m, out cost, out _));
        Assert.AreEqual(45m, cost);
    }

    [TestMethod]
    public void ContainerType_ResolvesOnlyMatchingEquipment()
    {
        var container20 = Guid.NewGuid();
        var container40 = Guid.NewGuid();
        var rules = CostPricingRules.Normalize(JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("ContainerType", null, null, container20, 100m, 135m),
            new CostPricingRule("ContainerType", null, null, container40, 160m, 210m),
        }));
        Assert.IsTrue(CostPricingRules.TryResolve(rules, null, null, container40, 0m, 0m, out var cost, out var sale));
        Assert.AreEqual(160m, cost);
        Assert.AreEqual(210m, sale);
        Assert.IsFalse(CostPricingRules.TryResolve(rules, null, null, Guid.NewGuid(), 0m, 0m, out _, out _));
    }

    [TestMethod]
    public void OverlappingBands_AreRejected()
    {
        var json = JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("WeightKg", 1m, 500m, null, 1m, 1m),
            new CostPricingRule("WeightKg", 500m, 1000m, null, 2m, 2m),
        });
        Assert.ThrowsExactly<InvalidOperationException>(() => CostPricingRules.Normalize(json));
    }

    [TestMethod]
    public void ExistingFixedCost_RetainsLegacyPrices()
    {
        Assert.IsTrue(CostPricingRules.TryResolve(null, null, null, null, 25m, 40m, out var cost, out var sale));
        Assert.AreEqual(25m, cost);
        Assert.AreEqual(40m, sale);
    }

    [TestMethod]
    public void UnavailableCargoDimension_DoesNotSelectAnyBand()
    {
        var json = CostPricingRules.Normalize(JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("WeightKg", 1m, 500m, null, 50m, 70m)
        }));
        Assert.IsFalse(CostPricingRules.TryResolve(json, null, null, null, 0m, 0m, out _, out _));
    }
    private static CostSelectDto WizardMaster(string? json) => new(
        Id: Guid.NewGuid(), Name: "Servicio de agencia", CostType: "Fixed",
        CostDetailType: "DestinationCharge",
        CarrierId: null, CarrierName: null, CarrierCode: null,
        AgentId: null, AgentName: null, AgentCode: null,
        PortId: null, PortName: null, PortCode: null, PortRole: null,
        CurrencyId: Guid.NewGuid(), CurrencyName: "USD", CurrencyCode: "USD",
        CostAmount: 0m, SaleAmount: 0m, UtilityAmount: 0m,
        Notes: null, IsAccountant: false,
        Incoterms: Array.Empty<CostIncotermDto>(), PricingRulesJson: json);

    [TestMethod]
    public void WizardBundle_UsesConfiguredNorRuleAndDoesNotReuseDryVanTier()
    {
        var dv = Guid.Parse("c1300000-0000-4000-8000-000000000002");
        var nor = Guid.Parse("c1300000-0000-4000-8000-000000000015");
        var dryVan = new CostPricingRule("ContainerType", null, null, dv, 350m, 350m);
        var master = WizardMaster(CostPricingRules.Normalize(JsonSerializer.Serialize(new[] { dryVan })));
        Assert.AreEqual(0, CostWizardTierProjection.ResolveApplicable([master], 36000, 2506, nor, null).Count);
        var priced = CostWizardTierProjection.ResolveApplicable(
            [master with { PricingRulesJson = CostPricingRules.Normalize(JsonSerializer.Serialize(new[] {
                dryVan, new CostPricingRule("ContainerType", null, null, nor, 41m, 53m)
            })) }], 36000, 2506, nor, null).Single();
        Assert.AreEqual(master.Id, priced.Id);
        Assert.AreEqual(41m, priced.CostAmount);
        Assert.AreEqual(53m, priced.SaleAmount);
        Assert.IsTrue(priced.TierUnitResolved);
    }

    [TestMethod]
    [DataRow(500, 40000)]
    [DataRow(501, 60000)]
    public void WizardBundle_CrcAgencyUsesWeightBoundaryAndShipmentBasis(int kg, int expected)
    {
        var master = WizardMaster(CostPricingRules.Normalize(JsonSerializer.Serialize(new[] {
            new CostPricingRule("WeightKg", 1, 500, null, 40000, 40000),
            new CostPricingRule("WeightKg", 501, null, null, 60000, 60000)
        }))) with { CurrencyCode = "CRC", ChargeBasis = "PerShipment", ShipmentModes = ["Lcl", "Ltl", "AirConsol"] };
        var priced = CostWizardTierProjection.ResolveApplicable([master], kg, null, null, null).Single();
        Assert.AreEqual((decimal)expected, priced.CostAmount);
        Assert.AreEqual((decimal)expected, priced.SaleAmount);
        Assert.AreEqual("PerShipment", priced.ChargeBasis);
        Assert.AreEqual("CRC", priced.CurrencyCode);
    }

    [TestMethod]
    public void WizardBundle_PerUnitPricingDoesNotApplyWeightOrStorageTwice()
    {
        var weight = WizardMaster(CostPricingRules.Normalize(JsonSerializer.Serialize(new[] {
            new CostPricingRule("WeightKg", 1m, null, null, 4m, 5m, "PerKg")
        }))) with { ChargeBasis = "PerKg" };
        var storage = WizardMaster(CostPricingRules.Normalize(JsonSerializer.Serialize(new[] {
            new CostPricingRule("Packages", 1m, null, null, 8m, 12m, "PerExtraDay", 3)
        }))) with { ChargeBasis = "PerDay" };
        var priced = CostWizardTierProjection.ResolveApplicable([weight, storage], 15m, 3, null, 7).ToArray();
        Assert.AreEqual(60m, priced[0].CostAmount * 15);
        Assert.AreEqual(32m, decimal.Round(priced[1].CostAmount * 7, 6));
    }

    [TestMethod]
    public void WizardBundle_Uses40HcAmounts_AndPreservesRawCatalogSnapshot()
    {
        var dv20 = Guid.NewGuid();
        var hc40 = Guid.NewGuid();
        var master = WizardMaster(CostPricingRules.Normalize(JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("ContainerType", null, null, dv20, 175m, 175m),
            new CostPricingRule("ContainerType", null, null, hc40, 350m, 350m)
        })));
        var actual = CostWizardTierProjection.ResolveApplicable([master], null, null, hc40, null).Single();
        Assert.AreEqual(350m, actual.CostAmount);
        Assert.AreEqual(350m, actual.SaleAmount);
        Assert.AreEqual(0m, master.CostAmount);
        Assert.AreEqual(0, CostWizardTierProjection.ResolveApplicable(
            [master], null, null, Guid.NewGuid(), null).Count);
        Assert.AreEqual(0, CostWizardTierProjection.ResolveApplicable(
            [master], null, null, null, null).Count);
        // An absent cargo context is not a valid 0/0 tariff. The catalog
        // separately retains the full unpriced definition and its bands.
    }

    [TestMethod]
    public void WizardBundle_PackagesWeightAndExtraDays_ResolveFromConfiguredBands()
    {
        var weight = WizardMaster(CostPricingRules.Normalize(JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("WeightKg", 1m, 25m, null, 4m, 5m, "PerKg")
        })));
        var packages = WizardMaster(CostPricingRules.Normalize(JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("Packages", 1m, 3m, null, 20m, 30m),
            new CostPricingRule("Packages", 4m, 12m, null, 80m, 95m)
        })));
        var days = WizardMaster(CostPricingRules.Normalize(JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("Packages", 1m, 12m, null, 8m, 12m, "PerExtraDay", 3)
        })));
        Assert.AreEqual(60m, CostWizardTierProjection.ResolveApplicable(
            [weight], 15m, null, null, null).Single().CostAmount);
        Assert.AreEqual(80m, CostWizardTierProjection.ResolveApplicable(
            [packages], null, 4, null, null).Single().CostAmount);
        Assert.AreEqual(32m, CostWizardTierProjection.ResolveApplicable(
            [days], null, 3, null, 7).Single().CostAmount);
        Assert.AreEqual(0, CostWizardTierProjection.ResolveApplicable(
            [days], null, 3, null, 3).Count);
    }

    [TestMethod]
    public void WizardContext_MissingAgentOrCarrier_DoesNotLeakAnotherSupplier()
    {
        var requestedAgent = Guid.NewGuid();
        var requestedCarrier = Guid.NewGuid();
        var foreignAgent = WizardMaster(null) with {
            AgentId = Guid.NewGuid(), CostAmount = 285m, SaleAmount = 315m,
            ShipmentMode = "Fcl"
        };
        var foreignCarrier = WizardMaster(null) with {
            CarrierId = Guid.NewGuid(), CostAmount = 200m, SaleAmount = 250m,
            ShipmentMode = "Fcl"
        };
        var queryWithoutProviders = new GetCostsForSelectQuery(
            ApplicableToContext: true, ShipmentMode: Dhole.Pricing.Domain.Rates.Enums.ShipmentMode.Fcl);
        var queryWithProviders = queryWithoutProviders with {
            AgentId = requestedAgent, CarrierId = requestedCarrier
        };
        var generic = WizardMaster(null) with { CostAmount = 60m, SaleAmount = 70m, ShipmentMode = "Fcl" };
        // Invoke the exact internal handler predicate used by /wizard-bundle.
        var method = typeof(GetCostsForSelectQueryHandler).GetMethod(
            "IsApplicableToContext",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.IsNotNull(method);
        bool Matches(CostSelectDto cost, GetCostsForSelectQuery q) =>
            (bool)method.Invoke(null, new object?[] { cost, q, null })!;
        Assert.IsFalse(Matches(foreignAgent, queryWithoutProviders));
        Assert.IsFalse(Matches(foreignCarrier, queryWithoutProviders));
        Assert.IsFalse(Matches(foreignAgent, queryWithProviders));
        Assert.IsFalse(Matches(foreignCarrier, queryWithProviders));
        Assert.IsTrue(Matches(generic, queryWithProviders));
        Assert.IsTrue(Matches(foreignAgent, queryWithProviders with { AgentId = foreignAgent.AgentId }));
    }

    [TestMethod]
    public void WizardBundle_RealQuote40HcAnd28000Kg_ResolveTierPricesWithoutMutatingMaster()
    {
        var highCube40 = Guid.Parse("c1300000-0000-4000-8000-000000000003");
        var agencyCost = WizardMaster(CostPricingRules.Normalize(JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("ContainerType", null, null,
                Guid.Parse("c1300000-0000-4000-8000-000000000001"), 275m, 275m),
            new CostPricingRule("ContainerType", null, null, highCube40, 350m, 350m)
        })));
        var landCost = WizardMaster(CostPricingRules.Normalize(JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("WeightKg", 1m, 500m, null, 180m, 180m),
            new CostPricingRule("WeightKg", 501m, 3000m, null, 0.20m, 0.20m, "PerKg"),
            new CostPricingRule("WeightKg", 3001m, null, null, 0.18m, 0.18m, "PerKg")
        })));

        var priced = CostWizardTierProjection.ResolveApplicable(
            [agencyCost, landCost], 28000m, null, highCube40, null).ToArray();
        Assert.AreEqual(2, priced.Length);
        Assert.AreEqual(350m, priced.Single(x => x.Id == agencyCost.Id).CostAmount);
        Assert.AreEqual(5040m, priced.Single(x => x.Id == landCost.Id).CostAmount);
        Assert.AreEqual(0m, agencyCost.CostAmount, "Do not change master 0/0 tier template.");
        Assert.AreEqual(0m, landCost.SaleAmount, "Do not mutate master sales prices.");
    }

    [TestMethod]
    public void WizardBundle_AbsentTierInputs_NeverReturnsZeroTemplates()
    {
        var cost = WizardMaster(CostPricingRules.Normalize(JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("WeightKg", 1m, null, null, 0.18m, 0.18m, "PerKg")
        })));
        Assert.AreEqual(0, CostWizardTierProjection.ResolveApplicable(
            [cost], null, null, null, null).Count);
    }

    [TestMethod]
    public void WizardBundle_ZeroVariablePickupAndDeliveryAreEditableCatalogCharges()
    {
        var pickup = WizardMaster(null) with
        {
            Name = "Recolecta", CostType = "Variable", CostDetailType = "OriginCharge"
        };
        var delivery = WizardMaster(null) with
        {
            Name = "Entrega", CostType = "Variable", CostDetailType = "DestinationCharge"
        };
        var blankFixed = WizardMaster(null);
        var available = CostWizardTierProjection.ResolveApplicable(
            [pickup, delivery, blankFixed], null, null, null, null).ToArray();

        Assert.AreEqual(2, available.Length);
        CollectionAssert.AreEquivalent(
            new[] { pickup.Id, delivery.Id }, available.Select(item => item.Id).ToArray());
        Assert.IsTrue(available.All(item => item.CostAmount == 0m && item.SaleAmount == 0m));
    }

    [TestMethod]
    public void WizardBundle_ZeroPricedPanamaExpensesBandIsStillAnApplicableCharge()
    {
        var expenses = WizardMaster(CostPricingRules.Normalize(JsonSerializer.Serialize(new[]
        {
            new CostPricingRule("WeightKg", 1m, 500m, null, 0m, 0m),
            new CostPricingRule("WeightKg", 501m, null, null, 165m, 165m)
        }))) with { Name = "Gastos Panama a Costa Rica", CostType = "Optional" };

        var first = CostWizardTierProjection.ResolveApplicable(
            [expenses], 100m, null, null, null).Single();
        Assert.AreEqual(0m, first.CostAmount);
        Assert.AreEqual(0m, first.SaleAmount);
        Assert.AreEqual(expenses.Id, first.Id);

        var second = CostWizardTierProjection.ResolveApplicable(
            [expenses], 600m, null, null, null).Single();
        Assert.AreEqual(165m, second.CostAmount);
        Assert.AreEqual(165m, second.SaleAmount);

        // A missing weight is not a zero tier; keep that row catalog-only.
        Assert.AreEqual(0, CostWizardTierProjection.ResolveApplicable(
            [expenses], null, null, null, null).Count);
    }

}
