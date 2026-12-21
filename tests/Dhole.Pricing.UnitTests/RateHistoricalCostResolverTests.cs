using System.Reflection;
using Dhole.Pricing.Application.Abstractions.Repositories;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Application.Services;
using Dhole.Pricing.Domain.Costs.Entities;
using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class RateHistoricalCostResolverTests
{
    [TestMethod]
    [DataRow(CostType.Fixed)]
    [DataRow(CostType.Variable)]
    [DataRow(CostType.Optional)]
    public async Task HistoryWithMissingMaster_UsesPersistedIdentityAndEditedAmounts(CostType type)
    {
        var rate = CreateRate();
        var currency = Guid.NewGuid();
        var master = Guid.NewGuid();
        var saved = rate.AddRateDetail(rate.Id, master, "Cargo contratado",
            CostDetailType.DestinationCharge, type, ChargeBasis.PerShipment,
            currency, "Dólar histórico", "USD", 50m, 80m, "original", 1m, null);
        var resolver = new RateExtraDetailResolver(null!, null!, null!);
        var input = new RateExtraDetailInput(saved.Id, master, "Nombre del catálogo actual",
            CostDetailType.DestinationCharge, type, currency, "Moneda nueva", "USD",
            67m, 90m, "editado", 2m, null, true, 13m) { PersistedDetail = saved };

        var result = await resolver.ResolveAsync(input);

        Assert.IsTrue(result.IsSuccess);
        Assert.AreEqual(saved.Id, result.Detail!.Id);
        Assert.AreEqual(master, result.Detail.CostId);
        Assert.AreEqual("Cargo contratado", result.Detail.Name);
        Assert.AreEqual("Dólar histórico", result.Detail.CurrencyName);
        Assert.AreEqual(67m, result.Detail.CostAmount);
        Assert.AreEqual(90m, result.Detail.SaleAmount);
        Assert.AreEqual(2m, result.Detail.Quantity);
        Assert.AreEqual("editado", result.Detail.Notes);
        Assert.AreEqual(13m, result.Detail.DestinationTaxRate);
        Assert.AreEqual(50m, saved.CostAmount);
        Assert.AreEqual("original", saved.Notes);
    }

    [TestMethod]
    [DataRow(CostType.Fixed, false)]
    [DataRow(CostType.Variable, false)]
    [DataRow(CostType.Optional, false)]
    [DataRow(CostType.Fixed, true)]
    public async Task NewInactiveCostCannotBypassValidationWithPersistedIdOrMatrixNotes(CostType type, bool matrix)
    {
        var rate = CreateRate();
        var currency = Guid.NewGuid();
        var master = Cost.Create("Nuevo cargo", type, CostDetailType.DestinationCharge,
            carrierId: null, carrierName: null, carrierCode: null,
            agentId: null, agentName: null, agentCode: null,
            portId: null, portName: null, portCode: null, portRole: null,
            polId: null, polName: null, polCode: null,
            poeId: null, poeName: null, poeCode: null,
            podId: null, podName: null, podCode: null, incoterms: null,
            currencyId: currency, currencyName: "Dólar", currencyCode: "USD",
            costAmount: 100m, saleAmount: 120m, notes: null, isAccountant: false, createdBy: null);
        master.SetActive(false);
        var saved = rate.AddRateDetail(rate.Id, Guid.NewGuid(), "Otro cargo",
            CostDetailType.DestinationCharge, type, ChargeBasis.PerShipment,
            currency, "Dólar", "USD", 50m, 80m, null, 1m, null);
        var repository = DispatchProxy.Create<ICostRepository, CostRepoProxy>();
        ((CostRepoProxy)(object)repository).Master = master;
        var config = DispatchProxy.Create<IPricingConfigCatalogClient, ConfigProxy>();
        ((ConfigProxy)(object)config).Currency = currency;
        var resolver = new RateExtraDetailResolver(repository, config, null!);
        var input = new RateExtraDetailInput(saved.Id, master.Id, master.Name,
            CostDetailType.DestinationCharge, type, currency, "Dólar", "USD",
            50m, 80m, matrix ? "LCL PROPIO" : null, 1m, ChargeBasis.PerShipment)
            { PersistedDetail = saved };

        var result = await resolver.ResolveAsync(input);

        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual("Pricing.CostIsInactive", result.Error!.Code);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task GeneratedInsuranceUsesCanonicalUsdIdentityWithoutAdministrativeCodeLookup(bool missingCurrencyId)
    {
        var currency = Guid.NewGuid();
        var config = DispatchProxy.Create<IPricingConfigCatalogClient, ConfigProxy>();
        ((ConfigProxy)(object)config).Currency = currency;
        var settings = new CargoInsuranceSettings(0.20m, 35m, 0.65m, 95m);
        var resolver = new RateExtraDetailResolver(null!, config, null!, settings);
        var notes = CargoInsurancePricingRules.ReplaceDescription("Manual", 72258.27m, settings);
        var input = new RateExtraDetailInput(null, null, "Seguro de carga", CostDetailType.Insurance,
            CostType.Optional, missingCurrencyId ? Guid.Empty : currency, "Dólar", "USD",
            158.97m, 675.61m, notes, 3m, ChargeBasis.PerContainer) { CargoValue = 72258.27m };

        var result = await resolver.ResolveAsync(input);

        Assert.IsTrue(result.IsSuccess);
        Assert.AreEqual(currency, result.Detail!.CurrencyId);
        Assert.AreEqual("USD", result.Detail.CurrencyCode);
        Assert.AreEqual(144.52m, result.Detail.CostAmount);
        Assert.AreEqual(469.68m, result.Detail.SaleAmount);
        Assert.AreEqual(1m, result.Detail.Quantity);
        Assert.AreEqual(ChargeBasis.PerShipment, result.Detail.ChargeBasis);
        Assert.AreEqual(notes, result.Detail.Notes);
    }

    [TestMethod]
    public async Task MissingCurrencyForManualChargeIsStillRejected()
    {
        var resolver = new RateExtraDetailResolver(null!, null!, null!, new(0.20m, 35m, 0.65m, 95m));
        var input = new RateExtraDetailInput(null, null, "Cargo manual", CostDetailType.DestinationCharge,
            CostType.Optional, Guid.Empty, "Dólar", "USD", 10m, 20m, null, 1m, ChargeBasis.PerShipment);
        var result = await resolver.ResolveAsync(input);
        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual("Pricing.RateCostDetailCurrencyIsRequired", result.Error!.Code);
    }

    public class CostRepoProxy : DispatchProxy
    {
        public Cost? Master { get; set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
            => method?.Name == "GetByIdAsync" ? Task.FromResult(Master) : throw new NotSupportedException(method?.Name);
    }

    public class ConfigProxy : DispatchProxy
    {
        public Guid Currency { get; set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
            => method?.Name == "GetActiveByIdAsync"
            ? Task.FromResult<PricingConfigCatalogItem?>(new(Currency, "currencies", "USD", "usd", "Dólar", "USD", null))
            : method?.Name == "GetActiveByGroupAsync"
            ? Task.FromResult<IReadOnlyCollection<PricingConfigCatalogItem>>(
                [new(Currency, "currencies", "USD", "usd", "Dólar", "USD", null)])
            : method?.Name == "GetActiveByCodeAsync"
            ? Task.FromResult<PricingConfigCatalogItem?>(null)
            : throw new NotSupportedException(method?.Name);
    }

    private static RateHeader CreateRate()
    {
        return RateHeader.Create(
            rateCode: "QUO-A7K2P-9X4M8Q",
            sourceImportFclRateId: null,
            agentId: Guid.NewGuid(),
            agentName: "Agente",
            agentCode: "AGT",
            carrierId: Guid.NewGuid(),
            carrierName: "Naviera",
            carrierCode: "CAR",
            polId: Guid.NewGuid(),
            polName: "Shanghai",
            polCode: "CNSHA",
            poeId: Guid.NewGuid(),
            poeName: "Caldera, Costa Rica",
            poeCode: "CRCAL",
            podId: null,
            podName: null,
            podCode: null,
            containerTypeId: Guid.NewGuid(),
            containerTypeName: "40 HC",
            containerTypeCode: "40HC",
            incotermId: null,
            incotermName: null,
            incotermCode: null,
            currencyId: Guid.NewGuid(),
            currencyName: "USD",
            currencyCode: "USD",
            freeDays: 0,
            validFrom: DateTime.UtcNow.Date,
            validTo: DateTime.UtcNow.Date.AddDays(30),
            containerQuantity: 1,
            clientName: null,
            idtraNumber: null,
            quoNumber: null,
            includes: null,
            subjectTo: null,
            excludes: null,
            transitTime: null,
            rateType: RateType.Spot,
            createdBy: null
        );
    }
}
