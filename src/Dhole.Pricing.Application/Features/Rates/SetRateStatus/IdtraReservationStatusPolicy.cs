using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.Application.Features.Rates.SetRateStatus;

/// <summary>Reservation is independent of approval or client acceptance.
/// It never creates an accepted Commercial snapshot for an unaccepted quote.</summary>
public static class IdtraReservationStatusPolicy
{
    public static bool CanReserve(RateStatus? status) => status is
        RateStatus.PendingApproval or RateStatus.ApprovedByManagement or
        RateStatus.Open or RateStatus.Sent or RateStatus.RequestedByClient or RateStatus.Expired;
}
