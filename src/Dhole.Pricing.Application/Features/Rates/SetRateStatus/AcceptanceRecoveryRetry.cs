namespace Dhole.Pricing.Application.Features.Rates.SetRateStatus;

/// <summary>Retry unconfirmed commercial openings with bounded, durable backoff.</summary>
public static class AcceptanceRecoveryRetry
{
    public static bool ShouldReplay(bool pending, int previousAttempts, DateTime lastAttemptUtc, DateTime nowUtc)
    {
        if (pending) return false;
        // First reconciliation can run immediately; later retries are spaced
        // exponentially (5, 10, 20, 40, then at most 60 minutes).
        if (previousAttempts == 0) return true;
        var minutes = Math.Min(60, 5 * (1 << Math.Clamp(previousAttempts - 1, 0, 4)));
        return nowUtc - lastAttemptUtc >= TimeSpan.FromMinutes(minutes);
    }
}
