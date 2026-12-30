using System.Text.Json;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Application.Features.Rates.CreateRate;
using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Domain.Rates;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Infrastructure.Reports;
using Microsoft.Extensions.Configuration;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class RateCommercialQuoteSnapshotTests
{
    // Every transport mode and price basis consumes one persisted snapshot.
    // Neither the PDF nor the API should apply its own quantity algorithm.
    [DataTestMethod]
    [DataRow(ShipmentMode.Fcl, ChargeBasis.PerContainer)]
    [DataRow(ShipmentMode.Fcl, ChargeBasis.PerTeu)]
    [DataRow(ShipmentMode.Ftl, ChargeBasis.PerTruck)]
    [DataRow(ShipmentMode.Ltl, ChargeBasis.PerChargeableCbm)]
    [DataRow(ShipmentMode.Lcl, ChargeBasis.PerChargeableCft)]
    [DataRow(ShipmentMode.Lcl, ChargeBasis.PerKg)]
    [DataRow(ShipmentMode.Lcl, ChargeBasis.Per100Kg)]
    [DataRow(ShipmentMode.Lcl, ChargeBasis.PerLb)]
    [DataRow(ShipmentMode.Lcl, ChargeBasis.PerCbm)]
    [DataRow(ShipmentMode.Lcl, ChargeBasis.PerCft)]
    [DataRow(ShipmentMode.Fcl, ChargeBasis.PerShipment)]
    [DataRow(ShipmentMode.Ftl, ChargeBasis.PerService)]
    [DataRow(ShipmentMode.Fcl, ChargeBasis.PerDocument)]
    [DataRow(ShipmentMode.Ltl, ChargeBasis.PerPallet)]
    [DataRow(ShipmentMode.Lcl, ChargeBasis.PerPackage)]
    public void SavedLine_FinancialSnapshot_IsIdenticalToPdfForAnyChargeBasis(
        ShipmentMode mode, ChargeBasis basis)
    {
        var rate = CreateRate();
        rate.ConfigureShipment(mode, 3, 2, 54.885m, 0.248m, 500m, null, null);
        var line = rate.AddRateDetail(rate.Id, null, "Cargo calculado",
            CostDetailType.Other, CostType.Variable, basis,
            rate.CurrencyId, "USD", "USD", 3.50m, 7.25m, null, 2m, null);
        line.ConfigureDestinationTax(true, 13m);

        var quote = RateCommercialQuoteSnapshot.Create(rate);
        var expected = quote.For(line);
        Assert.AreEqual(expected.UnitSale * expected.Quantity, expected.SaleSubtotal);
        Assert.AreEqual(expected.SaleSubtotal + expected.TaxAmount, expected.SaleTotal);
        Assert.AreEqual(expected.SaleSubtotal - expected.CostSubtotal, expected.UtilitySubtotal);

        using var doc = JsonDocument.Parse(
            new RateReportDataFactory(new ConfigurationBuilder().Build()).CreateDataJson(rate));
        var printed = doc.RootElement.GetProperty("items").EnumerateArray().Single();
        Assert.AreEqual(expected.Quantity, printed.GetProperty("quantity").GetDecimal());
        Assert.AreEqual(expected.UnitSale, printed.GetProperty("unitSaleAmount").GetDecimal());
        Assert.AreEqual(expected.SaleSubtotal, printed.GetProperty("lineTotalAmount").GetDecimal());
        Assert.AreEqual(expected.TaxAmount, printed.GetProperty("lineTaxAmount").GetDecimal());
        Assert.AreEqual(expected.SaleTotal, printed.GetProperty("lineTotalWithTaxAmount").GetDecimal());
        Assert.AreEqual(expected.SaleTotal,
            doc.RootElement.GetProperty("currencyTotals")[0].GetProperty("amount").GetDecimal());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ReconciledLclDraftUsesConfirmedVolumeInCommercialCosts(bool enrichedEvidence)
    {
        var rate = CreateRate();
        const string historicalLines = """[{"volumeCbm":1.280}]""";
        rate.ConfigureShipment(ShipmentMode.Lcl, 1, 1, 560m, 1.280m, 500m, historicalLines, null);
        var line = rate.AddRateDetail(rate.Id, null, "Flete internacional", CostDetailType.Freight,
            CostType.Variable, ChargeBasis.PerChargeableCbm, rate.CurrencyId, "USD", "USD", 100m, 140m, null, 1.280m, null);
        const string enriched = """
            {"rows":[{"Field":"volumeValue","Status":"CHANGED","Quoted":"1.28 CBM","Current":"1.35 CBM",
            "MeasurementValue":1.350,"CargoVolumes":{"PhysicalCbm":1.350,"ChargeableCbm":1.280,"PhysicalWeightKg":560,"ReservedExtraCbm":0}}],
            "pricingApplications":{"volumeValue":{"Quoted":"1.28 CBM","Current":"1.35 CBM","MeasurementValue":1.350}}}
            """;
        const string legacy = """
            {"rows":[{"Field":"volumeValue","Status":"CHANGED","Quoted":"1,28 CBM","Current":"1,35 CBM",
            "CargoVolumes":{"PhysicalCbm":1.350,"ChargeableCbm":1.280}}],
            "pricingApplications":{"volumeValue":{"Quoted":"1,28 CBM","Current":"1,35 CBM"}}}
            """;
        var evidence = OperationsLclVolume.Read(enrichedEvidence ? enriched : legacy);
        Assert.IsNotNull(evidence);
        var measures = evidence!.Calculate(rate.TotalWeightKg, rate.KgPerCbm);
        rate.ConfigureShipment(rate.ShipmentMode, rate.TotalPackages, rate.TotalPallets, measures.PhysicalWeightKg,
            measures.PhysicalVolumeCbm, rate.KgPerCbm, measures.Store(rate.GetCargoLinesJson()), null);
        rate.RefreshAmendmentCargoQuantities();
        rate.SetAmounts(null);

        Assert.AreEqual(1.350m, rate.GetCargoMeasurements()!.ChargeableVolumeCbm);
        Assert.AreEqual(1.350m, line.Quantity);
        Assert.AreEqual(135m, RateCommercialQuoteSnapshot.Create(rate).For(line).CostSubtotal);
    }

    [TestMethod]
    public void HblFreightUsesPersistedQuoteSaleAndBusinessIsoOnly()
    {
        var rate = CreateRate();
        rate.ConfigureShipment(ShipmentMode.Fcl, 2, 1, 33234m, 119.408m, 500m, null, null);
        rate.AddRateDetail(rate.Id, null, "Flete internacional", CostDetailType.Freight,
            CostType.Variable, ChargeBasis.PerContainer, rate.CurrencyId, "USD", "CUR-2026-000001", 600m, 850m, null, 2m, null);
        rate.AddRateDetail(rate.Id, null, "Documentación", CostDetailType.Documentation,
            CostType.Fixed, ChargeBasis.PerDocument, rate.CurrencyId, "USD", "CUR-2026-000001", 30m, 80m, null, 1m, null);
        var amount = RateCommercialQuoteSnapshot.InternationalDocumentFreight(rate,
            line => RateCommercialQuoteSnapshot.DocumentFreightCurrency(line.CurrencyCode, line.CurrencyName));
        Assert.AreEqual(("USD", 1700m), amount!.Value);
        Assert.IsNull(RateCommercialQuoteSnapshot.DocumentFreightCurrency("EUR", "USD"));
        Assert.IsNull(RateCommercialQuoteSnapshot.DocumentFreightCurrency("CUR-2026-000001", null));
    }

    [TestMethod]
    public void AcceptedOperationsSnapshotKeepsOriginalAndCanonicalCommercialAmounts()
    {
        var rate = CreateRate();
        rate.ConfigureShipment(ShipmentMode.Lcl, 1, 1, 20m, 0.118m, 500m, null, null);
        var detail = rate.AddRateDetail(rate.Id, null, "CFS",
            CostDetailType.OriginCharge, CostType.Fixed, ChargeBasis.PerCbm,
            rate.CurrencyId, "USD", "USD", 8m, 8m,
            "LCL PROPIO · Consolidado: #56", 0.118m, null);
        var canonical = RateCommercialQuoteSnapshot.Create(rate).For(detail);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(
            Dhole.Pricing.Application.Features.Rates.SetRateStatus.AcceptedQuoteSnapshot.Build(rate, rate.Id, Guid.NewGuid())));
        var row = json.RootElement.GetProperty("costLines")[0];
        Assert.AreEqual(0.118m, row.GetProperty("quantity").GetDecimal());
        Assert.AreEqual(canonical.Quantity, row.GetProperty("commercialQuantity").GetDecimal());
        Assert.AreEqual(canonical.CostSubtotal, row.GetProperty("commercialCostSubtotal").GetDecimal());
        Assert.AreEqual(canonical.SaleSubtotal, row.GetProperty("commercialSaleSubtotal").GetDecimal());
        Assert.AreEqual(detail.Quantity, 0.118m);
    }

    [TestMethod]
    public void ZeroSale_CannotAppearInPdf_ButRemainsInPersistedExcelProjection()
    {
        var rate = CreateRate();
        rate.AddRateDetail(rate.Id, null, "BL sin venta",
            CostDetailType.Documentation, CostType.Fixed, ChargeBasis.PerDocument,
            rate.CurrencyId, "USD", "USD", 10m, 0m, null, 1m, null);
        rate.AddRateDetail(rate.Id, null, "Trámite",
            CostDetailType.CustomsCharge, CostType.Variable, ChargeBasis.PerShipment,
            rate.CurrencyId, "USD", "USD", 5m, 90m, null, 1m, null);

        using var doc = JsonDocument.Parse(
            new RateReportDataFactory(new ConfigurationBuilder().Build()).CreateDataJson(rate));
        var items = doc.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.AreEqual(1, items.Length);
        Assert.AreEqual("Trámite", items[0].GetProperty("description").GetString());
        Assert.AreEqual(2, doc.RootElement.GetProperty("rows").GetArrayLength());
        Assert.AreEqual(90m, doc.RootElement.GetProperty("currencyTotals")[0]
            .GetProperty("amount").GetDecimal());
    }

    [TestMethod]
    public void Ftl_OnlyFreightLine_SelectedInPricing_HasExactSavedTotals()
    {
        // Regression QUO-00000-000518: POST included only freight 1100/1195,
        // but a backend synchronizer incorrectly appended four catalog charges.
        var rate = CreateRate();
        rate.ConfigureShipment(ShipmentMode.Ftl, 0, 0, 15000m, 0m, 500m, null, null);
        rate.AddRateDetail(rate.Id, null, "Flete Internacional",
            CostDetailType.Freight, CostType.Variable, ChargeBasis.PerTruck,
            rate.CurrencyId, "USD", "USD", 1100m, 1195m, null, 1m, null);

        rate.SetAmounts(null);

        Assert.AreEqual(1, rate.RateDetails.Count);
        Assert.AreEqual("Flete Internacional", rate.RateDetails.Single().Name);
        Assert.AreEqual(1100m, rate.TotalCostAmount);
        Assert.AreEqual(1195m, rate.TotalSaleAmount);
        Assert.AreEqual(95m, rate.TotalUtilityAmount);

        using var document = JsonDocument.Parse(
            new RateReportDataFactory(new ConfigurationBuilder().Build()).CreateDataJson(rate));
        var rows = document.RootElement.GetProperty("rows").EnumerateArray().ToArray();
        Assert.AreEqual(1, rows.Length);
    }

    [TestMethod]
    public void CreateRateHandler_CannotAppendCatalogChargesThroughFixedCostSynchronizer()
    {
        // Creation must persist only the explicit detail snapshot, regardless of
        // shipment mode. Partial legacy update synchronization remains separate.
        var parameters = typeof(CreateRateCommandHandler).GetConstructors()
            .Single().GetParameters();
        Assert.IsFalse(parameters.Any(parameter =>
            parameter.ParameterType == typeof(IRateFixedCostSynchronizer)),
            "CreateRateCommandHandler must not inject automatic fixed costs.");
    }


    [TestMethod]
    public void LegacyOwnLclCfs_ProjectsOneChargeableCbmInApiPdfAndTotals()
    {
        // Consolidado #56: 0.118 physical CBM is billed at the minimum of 1 CBM.
        var rate = CreateRate();
        rate.ConfigureShipment(ShipmentMode.Lcl, 1, 1, 20m, 0.118m, 500m, null, null);
        var cfs = rate.AddRateDetail(rate.Id, null, "CFS",
            CostDetailType.OriginCharge, CostType.Fixed, ChargeBasis.PerCbm,
            rate.CurrencyId, "USD", "USD", 8m, 8m,
            "LCL PROPIO · ConsolidadoId: 1727285d-5b87-4740-b975-3ff022d66a9f · Consolidado: #56",
            0.118m, null);

        var snapshot = RateCommercialQuoteSnapshot.Create(rate);
        Assert.AreEqual(0.118m, cfs.Quantity, "Read projection must leave the published detail unchanged.");
        Assert.AreEqual(1m, snapshot.For(cfs).Quantity);
        Assert.AreEqual(8m, snapshot.For(cfs).CostSubtotal);
        Assert.AreEqual(8m, snapshot.For(cfs).SaleSubtotal);
        Assert.AreEqual(8m, snapshot.CurrencyTotals.Single().Amount);

        rate.SetAmounts(null);
        Assert.AreEqual(8m, rate.TotalSaleAmount);
        Assert.AreEqual(8m, rate.TotalCostAmount);

        using var document = JsonDocument.Parse(
            new RateReportDataFactory(new ConfigurationBuilder().Build()).CreateDataJson(rate));
        var item = document.RootElement.GetProperty("items").EnumerateArray().Single();
        Assert.AreEqual(1m, item.GetProperty("quantity").GetDecimal());
        Assert.AreEqual(8m, item.GetProperty("lineTotalAmount").GetDecimal());
    }

    [TestMethod]
    public void ColoaderAndUnmarkedLclCfs_KeepOriginalPhysicalCbmQuantity()
    {
        var rate = CreateRate();
        rate.ConfigureShipment(ShipmentMode.Lcl, 1, 1, 20m, 0.118m, 500m, null, null);
        var coloader = rate.AddRateDetail(rate.Id, null, "CFS",
            CostDetailType.OriginCharge, CostType.Fixed, ChargeBasis.PerCbm,
            rate.CurrencyId, "USD", "USD", 8m, 8m, "Fuente LCL: Coloader", 0.118m, null);
        var snapshot = RateCommercialQuoteSnapshot.Create(rate);
        Assert.AreEqual(0.118m, snapshot.For(coloader).Quantity);
        Assert.AreEqual(0.944m, snapshot.For(coloader).SaleSubtotal);
    }

    [TestMethod]
    public void CreateAndUpdateHandlers_PreserveOwnLclCfsChargeableQuantity()
    {
        const string notes = "LCL PROPIO · ConsolidadoId: 1727285d-5b87-4740-b975-3ff022d66a9f";
        foreach (var handler in new[] { typeof(CreateRateCommandHandler),
                 typeof(Dhole.Pricing.Application.Features.Rates.UpdateRate.UpdateRateCommandHandler) })
        {
            const System.Reflection.BindingFlags flags =
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            var normalizeBasis = handler.GetMethod("NormalizeLclChargeBasis", flags)!;
            var normalizeQuantity = handler.GetMethod("NormalizeLclDetailQuantity", flags)!;

            Assert.AreEqual(ChargeBasis.PerChargeableCbm,
                normalizeBasis.Invoke(null, [ShipmentMode.Lcl, "CFS", ChargeBasis.PerCbm, notes]),
                handler.Name);
            Assert.AreEqual(1m,
                normalizeQuantity.Invoke(null, [ShipmentMode.Lcl, "CFS", 0.118m, 0.118m, notes, 20m, 500m]),
                handler.Name);
            Assert.AreEqual(2.4m,
                normalizeQuantity.Invoke(null, [ShipmentMode.Lcl, "CFS", 2.4m, 0.118m, notes, 20m, 500m]),
                handler.Name);
            Assert.AreEqual(ChargeBasis.PerCbm,
                normalizeBasis.Invoke(null, [ShipmentMode.Lcl, "CFS", ChargeBasis.PerCbm, "Fuente LCL: Coloader"]),
                handler.Name);
            Assert.AreEqual(0.118m,
                normalizeQuantity.Invoke(null, [ShipmentMode.Lcl, "CFS", 0.118m, 0.118m, "Fuente LCL: Coloader", 20m, 500m]),
                handler.Name);
        }
    }

    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void DuplicatedQuote_PreservesCrmIdentity(bool isLead, bool identical)
    {
        var source = CreateRate();
        var target = CreateRate();
        var id = Guid.NewGuid();
        if (isLead) source.ConfigureClientLead(id);
        else source.ConfigureClientAccount(id);
        var command = new Dhole.Pricing.Application.Features.Rates.DuplicateRate.DuplicateRateCommand(
            source.Id, null, null, null, IdenticalCopy: identical);
        Dhole.Pricing.Application.Features.Rates.DuplicateRate.DuplicateRateCrmIdentity.Copy(source, target, command);
        Assert.AreEqual(isLead ? (Guid?)null : id, target.ClientAccountId);
        Assert.AreEqual(isLead ? id : (Guid?)null, target.ClientLeadId);
    }

    [TestMethod]
    public void AppliedTariff_UsesSelectedClientInsteadOfMasterIdentity()
    {
        var source = CreateRate();
        var target = CreateRate();
        source.ConfigureClientAccount(Guid.NewGuid());
        var lead = Guid.NewGuid();
        var command = new Dhole.Pricing.Application.Features.Rates.DuplicateRate.DuplicateRateCommand(
            source.Id, null, null, null, ApplyTariff: true) { ClientLeadId = lead };
        Dhole.Pricing.Application.Features.Rates.DuplicateRate.DuplicateRateCrmIdentity.Copy(source, target, command);
        Assert.IsNull(target.ClientAccountId);
        Assert.AreEqual((Guid?)lead, target.ClientLeadId);
    }

    [TestMethod]
    public void NewDraftAmounts_KeepInitialRevisionAndEvaluateMargin()
    {
        var rate = CreateRate();
        rate.SetAmounts(null, asDraft: true);

        Assert.AreEqual(RateStatus.Draft, rate.Status);
        Assert.AreEqual(1, rate.RevisionNumber);
        Assert.IsTrue(rate.RequiredApproval);
        Assert.IsNull(rate.IdtraNumber);
    }

    [TestMethod]
    public void DuplicatedUnlinkedQuote_DoesNotInventCrmIdentity()
    {
        var source = CreateRate();
        var target = CreateRate();
        var command = new Dhole.Pricing.Application.Features.Rates.DuplicateRate.DuplicateRateCommand(source.Id, null, null, null);
        Dhole.Pricing.Application.Features.Rates.DuplicateRate.DuplicateRateCrmIdentity.Copy(source, target, command);
        Assert.IsNull(target.ClientAccountId);
        Assert.IsNull(target.ClientLeadId);
    }

    [TestMethod]
    public void ExistingMultimodalHondurasQuote_GroupsVisibleSalesWithoutChangingStoredLines()
    {
        var rate = CreateRate("HNPCR", "Puerto Cortés, Honduras", "MULTIMODAL_VIA_PANAMA", "Multimodal Vía Panamá");
        Assert.IsFalse(rate.UseAllInPresentation);
        rate.AddRateDetail(rate.Id, null, "Flete", CostDetailType.Freight, CostType.Fixed,
            ChargeBasis.PerShipment, rate.CurrencyId, "USD", "USD", 80m, 100m, null, 1m, null);
        rate.AddRateDetail(rate.Id, null, "Documentación", CostDetailType.Documentation, CostType.Fixed,
            ChargeBasis.PerShipment, rate.CurrencyId, "USD", "USD", 20m, 30m, null, 1m, null);
        var snapshot = RateCommercialQuoteSnapshot.Create(rate);
        Assert.IsTrue(snapshot.UseAllIn);
        Assert.AreEqual(130m, snapshot.AllInSubtotal);
        Assert.AreEqual(2, rate.RateDetails.Count);
        using var document = JsonDocument.Parse(
            new RateReportDataFactory(new ConfigurationBuilder().Build()).CreateDataJson(rate));
        Assert.AreEqual(1, document.RootElement.GetProperty("items").GetArrayLength());
    }

    [TestMethod]
    public void DirectFclWithHistoricalAllInFlag_RemainsItemizedInPdf()
    {
        var rate = CreateRate("CRSJO", "San José, Costa Rica", "CRCAL", "Caldera, Costa Rica");
        typeof(RateHeader).GetProperty(nameof(RateHeader.UseAllInPresentation))!.SetValue(rate, true);
        rate.AddRateDetail(rate.Id, null, "Flete", CostDetailType.Freight, CostType.Fixed,
            ChargeBasis.PerShipment, rate.CurrencyId, "USD", "USD", 80m, 100m, null, 1m, null);
        rate.AddRateDetail(rate.Id, null, "Documentación", CostDetailType.Documentation, CostType.Fixed,
            ChargeBasis.PerShipment, rate.CurrencyId, "USD", "USD", 20m, 30m, null, 1m, null);
        Assert.IsFalse(rate.IsAllInPresentationEffective());
        Assert.IsFalse(RateCommercialQuoteSnapshot.Create(rate).UseAllIn);
        using var doc = JsonDocument.Parse(
            new RateReportDataFactory(new ConfigurationBuilder().Build()).CreateDataJson(rate));
        Assert.AreEqual(2, doc.RootElement.GetProperty("items").GetArrayLength());
        rate.ConfigureCommercialPresentation(true);
        Assert.IsFalse(rate.UseAllInPresentation);
    }

    [DataTestMethod]
    [DataRow(ShipmentMode.Lcl)]
    [DataRow(ShipmentMode.Ftl)]
    [DataRow(ShipmentMode.Ltl)]
    [DataRow(ShipmentMode.Air)]
    [DataRow(ShipmentMode.AirConsol)]
    public void NonFclWithHistoricalAllInFlag_RemainsItemized(ShipmentMode mode)
    {
        var rate = CreateRate("CRSJO", "San José, Costa Rica");
        rate.ConfigureCommercialPresentation(true);
        rate.ConfigureShipment(mode, 1, 1, 20m, 1m, 500m, null, null);
        rate.AddRateDetail(rate.Id, null, "Flete", CostDetailType.Freight, CostType.Fixed,
            ChargeBasis.PerShipment, rate.CurrencyId, "USD", "USD", 80m, 100m, null, 1m, null);
        rate.AddRateDetail(rate.Id, null, "Documentación", CostDetailType.Documentation, CostType.Fixed,
            ChargeBasis.PerShipment, rate.CurrencyId, "USD", "USD", 20m, 30m, null, 1m, null);
        Assert.IsFalse(rate.IsAllInPresentationEffective());
        Assert.IsFalse(RateCommercialQuoteSnapshot.Create(rate).UseAllIn);
        using var doc = JsonDocument.Parse(
            new RateReportDataFactory(new ConfigurationBuilder().Build()).CreateDataJson(rate));
        Assert.AreEqual(2, doc.RootElement.GetProperty("items").GetArrayLength());
        rate.ConfigureCommercialPresentation(true);
        Assert.IsFalse(rate.UseAllInPresentation);
    }

    [DataTestMethod]
    [DataRow(ShipmentMode.Ltl)]
    [DataRow(ShipmentMode.Ftl)]
    [DataRow(ShipmentMode.Lcl)]
    [DataRow(ShipmentMode.Fcl)]
    [DataRow(ShipmentMode.Air)]
    public void ManualAllIn_GroupsVisibleSalesAndCanBeDisabled(ShipmentMode mode)
    {
        var rate = CreateRate("CRSJO", "San José, Costa Rica");
        rate.ConfigureShipment(mode, 1, 1, 20m, 1m, 500m, null, null);
        rate.AddRateDetail(rate.Id, null, "Flete", CostDetailType.Freight, CostType.Fixed,
            ChargeBasis.PerShipment, rate.CurrencyId, "USD", "USD", 80m, 100m, null, 1m, null);
        rate.AddRateDetail(rate.Id, null, "Documentación", CostDetailType.Documentation, CostType.Fixed,
            ChargeBasis.PerShipment, rate.CurrencyId, "USD", "USD", 20m, 30m, null, 1m, null);
        rate.ConfigureManualCommercialPresentation(true);
        rate.ConfigureCommercialPresentation(false);
        Assert.IsTrue(rate.IsAllInPresentationEffective());
        var grouped = RateCommercialQuoteSnapshot.Create(rate);
        Assert.IsTrue(grouped.UseAllIn);
        Assert.AreEqual(130m, grouped.AllInSubtotal);
        Assert.AreEqual(2, rate.RateDetails.Count);
        using var document = JsonDocument.Parse(
            new RateReportDataFactory(new ConfigurationBuilder().Build()).CreateDataJson(rate));
        Assert.AreEqual(1, document.RootElement.GetProperty("items").GetArrayLength());
        rate.ConfigureManualCommercialPresentation(null);
        Assert.IsTrue(rate.IsAllInPresentationEffective());
        rate.ConfigureManualCommercialPresentation(false);
        rate.ConfigureCommercialPresentation(true);
        Assert.IsFalse(rate.IsAllInPresentationEffective());
        Assert.IsFalse(RateCommercialQuoteSnapshot.Create(rate).UseAllIn);
        Assert.AreEqual(2, rate.RateDetails.Count);
    }

    [TestMethod]
    public void ManualFalse_OverridesAutomaticRouteWithoutChangingLegacyDefault()
    {
        var rate = CreateRate("CRSJO", "San José, Costa Rica", "PABLB", "Balboa, Panamá");
        Assert.IsTrue(rate.IsAllInPresentationEffective());
        rate.ConfigureManualCommercialPresentation(false);
        Assert.IsFalse(rate.IsAllInPresentationEffective());
        rate.ConfigureManualCommercialPresentation(null);
        Assert.IsFalse(rate.IsAllInPresentationEffective());
    }

    [TestMethod]
    public void ConfirmedOperationalProjectionKeepsAllIdentitiesAndRejectsStaleUpdates()
    {
        var rate = CreateRate();
        var actor = Guid.NewGuid();
        rate.SetIdtraNumber("IDTRA12964", actor);
        rate.SetOperationalIdtra(Guid.NewGuid(), "IDTRA12964", actor);
        var idtras = string.Join(", ", Enumerable.Range(12964, 250).Select(number => $"IDTRA{number}"));
        Assert.IsTrue(rate.ApplyConfirmedOperationsBinding(12, idtras, actor, individual: true));
        Assert.AreEqual(idtras, rate.ConfirmedOperationsIdtras);
        Assert.IsFalse(rate.OperationalIdtraOverride);
        Assert.AreEqual("IDTRA999.12964", rate.IdtraNumber);
        Assert.IsFalse(rate.ApplyConfirmedOperationsBinding(11, null, actor));
        Assert.AreEqual(idtras, rate.ConfirmedOperationsIdtras);
        Assert.IsTrue(rate.ApplyConfirmedOperationsBinding(13, null, actor, individual: true));
        Assert.IsNull(rate.ConfirmedOperationsIdtras);
        Assert.IsTrue(rate.OperationalIdtraOverride);
    }

    private static RateHeader CreateRate(string? podCode = null, string? podName = null, string poeCode = "DST", string poeName = "Destino") => RateHeader.Create(
        rateCode: "QUO-TEST1-PARITY", sourceImportFclRateId: null,
        agentId: Guid.NewGuid(), agentName: "Agente", agentCode: "AG",
        carrierId: Guid.NewGuid(), carrierName: "Proveedor", carrierCode: "PR",
        polId: Guid.NewGuid(), polName: "Origen", polCode: "ORG",
        poeId: Guid.NewGuid(), poeName: poeName, poeCode: poeCode,
        podId: podCode is null && podName is null ? null : Guid.NewGuid(), podName: podName, podCode: podCode,
        containerTypeId: Guid.NewGuid(), containerTypeName: "40HC", containerTypeCode: "40HC",
        incotermId: Guid.NewGuid(), incotermName: "FOB", incotermCode: "FOB",
        currencyId: Guid.NewGuid(), currencyName: "USD", currencyCode: "USD",
        freeDays: 0, validFrom: DateTime.UtcNow.Date, validTo: DateTime.UtcNow.Date.AddDays(1),
        containerQuantity: 1, clientName: "Prueba de todas las bases", idtraNumber: null, quoNumber: null,
        includes: null, subjectTo: null, excludes: null, transitTime: null,
        rateType: RateType.Spot, createdBy: null);
    [TestMethod]
    public void HblSeparatesMaritimeOriginAndOnlyBaseInternationalLandFreight()
    {
        var rate = CreateRate();
        rate.ConfigureShipment(ShipmentMode.Fcl, 2, 1, 33234m, 119.408m, 500m, null, null);
        void Add(string name, CostDetailType type, decimal sale, decimal qty) =>
            rate.AddRateDetail(rate.Id, null, name, type, CostType.Variable, qty > 1m ? ChargeBasis.PerContainer : ChargeBasis.PerShipment,
                rate.CurrencyId, "USD", "USD", 0m, sale, null, qty, null);
        Add("Flete internacional marítimo", CostDetailType.Freight, 850m, 2m);
        Add("Cargos en origen", CostDetailType.OriginCharge, 100m, 2m);
        Add("Trámite de exportación", CostDetailType.CustomsCharge, 80m, 1m);
        Add("Recolección terrestre", CostDetailType.InlandTransport, 40m, 1m);
        Add("Flete Internacional Terrestre PTY - CRC", CostDetailType.InlandTransport, 300m, 2m);
        Add("Bunker Flete Internacional Terrestre", CostDetailType.Freight, 99m, 1m);
        Add("Manejos en destino", CostDetailType.DestinationCharge, 50m, 1m);
        Assert.AreEqual(("USD", 1700m), RateCommercialQuoteSnapshot.InternationalDocumentFreight(rate, _ => "USD")!.Value);
        Assert.AreEqual(("USD", 320m), RateCommercialQuoteSnapshot.SumDocumentCharges(rate,
            rate.RateDetails.Where(x => RateCommercialQuoteSnapshot.IsDocumentOriginCharge(x, RateOperationType.Import)), _ => "USD")!.Value);
        Assert.AreEqual(("USD", 600m), RateCommercialQuoteSnapshot.SumDocumentCharges(rate,
            rate.RateDetails.Where(RateCommercialQuoteSnapshot.IsDocumentLandFreight), _ => "USD")!.Value);
        Assert.IsTrue(RateCommercialQuoteSnapshot.IsDocumentCountryCode("PAPTY", "PA"));
        Assert.IsFalse(RateCommercialQuoteSnapshot.IsDocumentCountryCode("PAPANAMA", "PA"));
        Assert.IsTrue(RateCommercialQuoteSnapshot.IsDocumentCountryCode("CRSJO", "CR"));
    }

}
