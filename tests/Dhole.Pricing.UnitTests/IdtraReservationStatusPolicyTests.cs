using Dhole.Pricing.Application.Features.Rates.SetRateStatus;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class IdtraReservationStatusPolicyTests
{
    [TestMethod]
    public void NewlySavedQuotesCanReserveBeforeApproval()
    {
        Assert.IsTrue(IdtraReservationStatusPolicy.CanReserve(RateStatus.Draft));
        Assert.IsTrue(IdtraReservationStatusPolicy.CanReserve(RateStatus.PendingApproval));
        Assert.IsTrue(IdtraReservationStatusPolicy.CanReserve(RateStatus.ApprovedByManagement));
        Assert.IsTrue(IdtraReservationStatusPolicy.CanReserve(RateStatus.Open));
    }

    [TestMethod]
    public void TerminalStatusesCannotReserve()
    {
        Assert.IsFalse(IdtraReservationStatusPolicy.CanReserve(null));
        Assert.IsFalse(IdtraReservationStatusPolicy.CanReserve(RateStatus.AcceptedByClient));
        Assert.IsFalse(IdtraReservationStatusPolicy.CanReserve(RateStatus.RejectedByClient));
        Assert.IsFalse(IdtraReservationStatusPolicy.CanReserve(RateStatus.RejectedByManagement));
        Assert.IsFalse(IdtraReservationStatusPolicy.CanReserve(RateStatus.Cancelled));
        Assert.IsFalse(IdtraReservationStatusPolicy.CanReserve(RateStatus.Closed));
    }
    [TestMethod]
    [DataRow("IDTRA999.13060", "IDTRA999.13060", true)]
    [DataRow("IDTRA999.13060", "IDTRA999.13078", false)]
    [DataRow("IDTRA999.13060, IDTRA999.13078", "IDTRA999.13060", false)]
    [DataRow(null, "IDTRA999.13060", false)]
    public void ReplacementRequiresExactSinglePreviousReference(string? current, string expected, bool allowed)
        => Assert.AreEqual(allowed, IdtraReservationStatusPolicy.CanReplace(current, expected));
}
