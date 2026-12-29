using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.Application.Features.Rates.DuplicateRate;

public static class TariffApplicationPolicy
{
    public static bool IsMaster(RateType rateType, string? clientName) =>
        rateType == RateType.Tariff
        && clientName?.Contains("TARIFARIO", StringComparison.OrdinalIgnoreCase) == true;
}
