using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.Application.Features.Rates.SetRateStatus;

/// <summary>Reservation is independent of approval or client acceptance.
/// It never creates an accepted Commercial snapshot for an unaccepted quote.</summary>
public static class IdtraReservationStatusPolicy
{
    public static bool CanReserve(RateStatus? status) => status is
        RateStatus.Draft or RateStatus.PendingApproval or RateStatus.ApprovedByManagement or
        RateStatus.Open or RateStatus.Sent or RateStatus.RequestedByClient or RateStatus.Expired;

    public static bool CanReplace(string? current, string expected) =>
        AcceptedQuoteSnapshot.TryReadHistoricalIdtras(current, out var actual) && actual.Length == 1 &&
        AcceptedQuoteSnapshot.TryReadHistoricalIdtras(expected, out var prior) && prior.Length == 1 &&
        string.Equals(actual[0], prior[0], StringComparison.OrdinalIgnoreCase);
}
