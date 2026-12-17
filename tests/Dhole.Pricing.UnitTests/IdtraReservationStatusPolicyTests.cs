using Dhole.Pricing.Application.Features.Rates.SetRateStatus;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class IdtraReservationStatusPolicyTests
{
    [TestMethod]
    public void NewlySavedQuotesCanReserveBeforeApproval()
    {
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
}
