using Dhole.Pricing.Domain.Rates.Entities;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class OperationsReviewAmendmentTests
{
    [TestMethod]
    public void AmendmentVersionIsExplicitAndLegacyEvidenceRemainsVersionZero()
    {
        var request = new PricingOperationsReviewRequest { EvidenceJson = """{"schemaVersion":1,"commercialRevision":1,"rows":[]}""" };
        Assert.AreEqual(0L, request.EvidenceAmendmentVersion());
        Assert.IsNull(request.EvidenceAmendedAtUtc());
        request.EvidenceJson = """{"schemaVersion":1,"commercialRevision":1,"amendmentVersion":2,"amendedAtUtc":"2026-12-02T21:00:00Z","rows":[]}""";
        Assert.AreEqual(2L, request.EvidenceAmendmentVersion());
        Assert.AreEqual(DateTimeOffset.Parse("2026-12-02T21:00:00Z"), request.EvidenceAmendedAtUtc()!.Value);
    }

    [TestMethod]
    public void SameRequestCanAmendReasonButCannotChangeBusinessIdentity()
    {
        var original = new PricingOperationsReviewRequest {
            OperationsRequestId = Guid.NewGuid(), CaseId = Guid.NewGuid(), CompanyId = Guid.NewGuid(),
            ServiceId = Guid.NewGuid(), QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(),
            RequestedBy = Guid.NewGuid(), Idtra = "IDTRA999.12957", ServiceCode = "QUOTE_DISCREPANCY", Reason = "Original cost changes"
        };
        var amended = new PricingOperationsReviewRequest {
            OperationsRequestId = original.OperationsRequestId, CaseId = original.CaseId, CompanyId = original.CompanyId,
            ServiceId = original.ServiceId, QuoteId = original.QuoteId, AcceptedOptionId = original.AcceptedOptionId,
            RequestedBy = original.RequestedBy, Idtra = original.Idtra, ServiceCode = original.ServiceCode, Reason = "New costs and weight"
        };
        Assert.IsFalse(original.MatchesRequest(amended));
        Assert.IsTrue(original.MatchesRequest(amended, includeReason: false));
        amended.CompanyId = Guid.NewGuid();
        Assert.IsFalse(original.MatchesRequest(amended, includeReason: false));
    }
    [TestMethod]
    public void PreparationAndApprovalHaveDifferentExplicitMarkers()
    {
        Assert.AreEqual("Revisión 2 guardada; pendiente de envío y reaprobación.", PricingOperationsReviewRequest.PreparedMarker(2));
        Assert.AreEqual("Revisión 2 reaprobada; conciliación operativa pendiente.", PricingOperationsReviewRequest.ApprovedMarker(2));
        Assert.AreNotEqual(PricingOperationsReviewRequest.PreparedMarker(2), PricingOperationsReviewRequest.ApprovedMarker(2));
    }
}
