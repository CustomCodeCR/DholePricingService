using Dhole.Pricing.Domain.Rates.Entities;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class OperationsReviewRequestIdentityTests
{
    private static PricingOperationsReviewRequest Copy(PricingOperationsReviewRequest source) => new()
    {
        OperationsRequestId = source.OperationsRequestId, CaseId = source.CaseId,
        CompanyId = source.CompanyId, Idtra = source.Idtra, ServiceId = source.ServiceId,
        ServiceCode = source.ServiceCode, QuoteId = source.QuoteId,
        AcceptedOptionId = source.AcceptedOptionId, RequestedBy = source.RequestedBy,
        Reason = source.Reason
    };

    private static PricingOperationsReviewRequest Original() => new()
    {
        OperationsRequestId = Guid.NewGuid(), CaseId = Guid.NewGuid(), CompanyId = Guid.NewGuid(),
        Idtra = "IDTRA12345", ServiceId = Guid.NewGuid(), ServiceCode = "QUOTE_DISCREPANCY",
        QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(),
        RequestedBy = Guid.NewGuid(), Reason = "Operational cost change"
    };

    [TestMethod]
    public void IdenticalReplayStillMatchesAfterCommercialDecision()
    {
        var stored = Original();
        var replay = Copy(stored);
        stored.Status = "REVISION_REQUIRED";
        stored.DecidedBy = Guid.NewGuid();
        stored.DecisionReason = "Request approved for review";
        stored.Version = 2;
        Assert.IsTrue(stored.MatchesRequest(replay));
    }

    [TestMethod]
    public void SameRequestIdWithDifferentImmutableContentIsNotReplay()
    {
        var original = Original();
        Action<PricingOperationsReviewRequest>[] conflicts = [
            x => x.CaseId = Guid.NewGuid(), x => x.CompanyId = Guid.NewGuid(),
            x => x.ServiceId = Guid.NewGuid(), x => x.QuoteId = Guid.NewGuid(),
            x => x.AcceptedOptionId = Guid.NewGuid(), x => x.RequestedBy = Guid.NewGuid(),
            x => x.Idtra = "IDTRA99999", x => x.ServiceCode = "AdditionalCost",
            x => x.Reason = "Different operational adjustment"
        ];
        foreach (var change in conflicts)
        {
            var replay = Copy(original);
            change(replay);
            Assert.IsFalse(original.MatchesRequest(replay));
        }
    }
}
