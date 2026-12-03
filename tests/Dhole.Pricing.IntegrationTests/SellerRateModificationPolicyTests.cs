using Dhole.Pricing.Api.Endpoints;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class SellerRateModificationPolicyTests
{
    [TestMethod]
    public void AcceptedQuotation_AlwaysRequiresPricing_EvenIfSellerReceivedIt()
    {
        Assert.IsTrue(SellerRateModificationPolicy.RequiresPricing(RateStatus.AcceptedByClient, false));
        Assert.IsFalse(SellerRateModificationPolicy.CanSellerRequest(
            RateStatus.AcceptedByClient, sellerReceived: true, previouslyAccepted: true, isDeleted: false));
        Assert.IsFalse(SellerRateModificationPolicy.CanSellerRequest(
            RateStatus.AcceptedByClient, sellerReceived: true, previouslyAccepted: false, isDeleted: false));
    }

    [TestMethod]
    public void PricingRevision_DoesNotReopenSellerRequestsAfterAcceptance()
    {
        Assert.IsTrue(SellerRateModificationPolicy.RequiresPricing(RateStatus.Sent, previouslyAccepted: true));
        Assert.IsFalse(SellerRateModificationPolicy.CanSellerRequest(
            RateStatus.Open, sellerReceived: true, previouslyAccepted: true, isDeleted: false));
        Assert.IsFalse(SellerRateModificationPolicy.CanSellerRequest(
            RateStatus.Sent, sellerReceived: true, previouslyAccepted: true, isDeleted: false));
    }

    [TestMethod]
    public void UnacceptedCommercialStatuses_RetainExistingSellerFlow()
    {
        foreach (var status in new[] { RateStatus.Sent, RateStatus.RequestedByClient,
            RateStatus.RejectedByClient, RateStatus.Expired })
            Assert.IsTrue(SellerRateModificationPolicy.CanSellerRequest(
                status, sellerReceived: false, previouslyAccepted: false, isDeleted: false));

        Assert.IsTrue(SellerRateModificationPolicy.CanSellerRequest(
            RateStatus.Open, sellerReceived: true, previouslyAccepted: false, isDeleted: false));
        Assert.IsFalse(SellerRateModificationPolicy.CanSellerRequest(
            RateStatus.Open, sellerReceived: false, previouslyAccepted: false, isDeleted: false));
        Assert.IsFalse(SellerRateModificationPolicy.CanSellerRequest(
            RateStatus.Closed, sellerReceived: true, previouslyAccepted: false, isDeleted: false));
        Assert.IsFalse(SellerRateModificationPolicy.CanSellerRequest(
            RateStatus.Cancelled, sellerReceived: true, previouslyAccepted: false, isDeleted: false));
        Assert.IsFalse(SellerRateModificationPolicy.CanSellerRequest(
            RateStatus.Sent, sellerReceived: true, previouslyAccepted: false, isDeleted: true));
    }

    [TestMethod]
    public void HistoricalSellerSnapshot_RecoversCaseInsensitiveCargoAndPhysicalWeights()
    {
        using var document = System.Text.Json.JsonDocument.Parse("""
            {"incotermName":"FOB","containers":[{"unitWeightsKg":[7900,7900,7900,7900,7900,7996]}],
             "cargoLinesJson":"[{\"weightKg\":47496,\"description\":\"Maquinaria\"}]",
             "TotalWeightKg":0}
            """);
        var root = document.RootElement;
        // These helpers are intentionally internal to the API. Exercise them without
        // broadening the production API surface merely for this test.
        object? Invoke(string name, params object[] args) =>
            typeof(SellerRateEndpoints).GetMethod(name, System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic)!.Invoke(null, args);
        var containers = (System.Text.Json.JsonElement)Invoke("SellerField", root, "Containers")!;
        var cargo = (System.Text.Json.JsonElement)Invoke("SellerField", root, "CargoLinesJson")!;
        Assert.AreEqual("FOB", Invoke("SellerText", root, "IncotermName"));
        Assert.AreEqual(47496m, Invoke("SellerEquipmentWeight", containers));
        var line = ((System.Text.Json.JsonElement[])Invoke("SellerCargoLines", cargo)!).Single();
        Assert.AreEqual(47496m, Invoke("SellerNumber", line, "WeightKg"));
        Assert.AreEqual("Maquinaria", Invoke("SellerText", line, "Description"));
        Assert.IsNull(Invoke("SellerEquipmentWeight", default(System.Text.Json.JsonElement)));
    }

    [TestMethod]
    public void HistoricalSellerCargo_ReadsCaseInsensitiveJsonAndNumericStrings()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""{"cargoLinesJson":"[{\"weightKg\":\"7900\"},{\"WeightKg\":8000}]","incotermName":"FOB"}""");
        Assert.AreEqual("FOB", SellerRateEndpoints.SellerText(doc.RootElement, "IncotermName"));
        var rows = SellerRateEndpoints.SellerCargoLines(SellerRateEndpoints.SellerField(doc.RootElement, "CargoLinesJson"));
        Assert.AreEqual(2, rows.Length);
        Assert.AreEqual(15900m, rows.Sum(row => SellerRateEndpoints.SellerNumber(row, "weightKg") ?? 0m));
    }

    [TestMethod]
    public void SellerModification_WeightRedistributionWithSameTotalIsDetected()
    {
        using var before = System.Text.Json.JsonDocument.Parse("""[{"containerTypeId":"A","unitWeightsKg":[7000,9000]}]""");
        using var after = System.Text.Json.JsonDocument.Parse("""[{"containerTypeId":"A","unitWeightsKg":[8000,8000]}]""");
        Assert.AreNotEqual(RateModificationWizardSnapshot.EquipmentWeights(before.RootElement),
            RateModificationWizardSnapshot.EquipmentWeights(after.RootElement));
    }

    [TestMethod]
    public void HistoricalModificationMetadata_RejectsInvalidJsonTypesWithoutThrowing()
    {
        foreach (var payload in new[]
        {
            """{"kind":"Modification","modification":[]}""",
            """{"kind":"Modification","modification":{"sourceRevisionNumber":"invalid"}}""",
            """{"kind":"Modification","modification":{"sourceRevisionNumber":null}}"""
        })
            Assert.AreEqual(int.MaxValue, RateModificationRequestPayload.SourceRevisionNumber(payload));

        Assert.AreEqual(7, RateModificationRequestPayload.SourceRevisionNumber(
            """{"kind":"Modification","modification":{"sourceRevisionNumber":7}}"""));
    }

    [TestMethod]
    public void HistoricalSellerContext_SkipsScalarMalformedAndModificationPayloads()
    {
        foreach (var payload in new[] { "null", "[]", "42", "{", """{"sellerContext":[]}""",
            """{"kind":"Modification","sellerContext":{"cargoWeightKg":1}}""" })
            Assert.IsNull(RateModificationRequestPayload.ReadOriginalSellerContext(payload));
        var original = RateModificationRequestPayload.ReadOriginalSellerContext(
            """{"sellerContext":{"cargoWeightKg":47502}}""");
        Assert.IsTrue(original.HasValue);
        Assert.AreEqual(47502, original.Value.GetProperty("cargoWeightKg").GetInt32());
    }

    [TestMethod]
    public void HistoricalExpiryRenewal_OnlyAcceptsServerStoredBoolean()
    {
        foreach (var payload in new[] { "{}", """{"expiryRenewal":null}""", """{"expiryRenewal":"true"}""",
            """{"expiryRenewal":[]}""", """{"expiryRenewal":false}""" })
            Assert.IsFalse(RateModificationRequestPayload.HasApprovedExpiryRenewal(
                System.Text.Json.Nodes.JsonNode.Parse(payload)!.AsObject()));
        Assert.IsTrue(RateModificationRequestPayload.HasApprovedExpiryRenewal(
            System.Text.Json.Nodes.JsonNode.Parse("""{"expiryRenewal":true}""")!.AsObject()));
    }
}
