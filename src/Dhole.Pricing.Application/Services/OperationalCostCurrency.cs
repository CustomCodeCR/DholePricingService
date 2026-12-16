using Dhole.Pricing.Application.Abstractions.Services;

namespace Dhole.Pricing.Application.Services;

/// <summary>Resolve the financial value from Config, not the administrative code or a stale cost snapshot.</summary>
public static class OperationalCostCurrency
{
    public static string Resolve(Guid currencyId, IEnumerable<PricingConfigCatalogItem> currencies)
    {
        var matches = currencies.Where(item => item.Id == currencyId &&
            string.Equals(item.CatalogGroupSlug, "currencies", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1) return string.Empty;
        var value = matches[0].Value?.Trim().ToUpperInvariant();
        return value is { Length: 3 } && value.All(c => c is >= 'A' and <= 'Z') ? value : string.Empty;
    }
}
