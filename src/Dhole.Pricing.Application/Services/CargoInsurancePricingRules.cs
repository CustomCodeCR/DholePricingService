using System.Globalization;
using System.Text.RegularExpressions;

namespace Dhole.Pricing.Application.Services;

public sealed record CargoInsuranceSettings(decimal CostPercentage, decimal CostMinimumAmount,
    decimal SalePercentage, decimal SaleMinimumAmount);

public static class CargoInsurancePricingRules
{
    private const string NumberPattern = @"[0-9]+(?:[.,][0-9]+)?";
    private const string Prefix = @"Seguro de carga · valor (?:carga|FOB) USD\s+";
    // Match the complete generated legacy/current description, never arbitrary user notes.
    private const string DescriptionPattern = Prefix + NumberPattern
        + @"(?: · flete USD " + NumberPattern + @" · valor asegurado 110% USD " + NumberPattern + @")?"
        + @" · (?:venta |tasa )?" + NumberPattern + @"% · mínimo USD " + NumberPattern
        + @"(?: · costo " + NumberPattern + @"% · mínimo costo USD " + NumberPattern + @")?"
        + @"(?: · (?:porcentaje manual|mínimo manual|tarifa manual))*";

    public static bool IsGenerated(string? notes) =>
        Regex.IsMatch(notes ?? "", DescriptionPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static CargoInsurancePricingResult Calculate(decimal cargoValue, CargoInsuranceSettings settings) =>
        new(RoundCurrency(Math.Max(cargoValue * settings.CostPercentage / 100m, settings.CostMinimumAmount)),
            RoundCurrency(Math.Max(cargoValue * settings.SalePercentage / 100m, settings.SaleMinimumAmount)));

    public static CargoInsuranceSettings ResolveSettings(string? notes, CargoInsuranceSettings configured)
    {
        var generated = Regex.Match(notes ?? "", DescriptionPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Value;
        // Only explicit legacy manual percentage/minimum selections override configured sale settings.
        return configured with
        {
            SalePercentage = generated.Contains("porcentaje manual", StringComparison.OrdinalIgnoreCase)
                ? ReadDecimal(generated, @" · (?:venta |tasa )?(" + NumberPattern + @")%") ?? configured.SalePercentage
                : configured.SalePercentage,
            SaleMinimumAmount = generated.Contains("mínimo manual", StringComparison.OrdinalIgnoreCase)
                ? ReadDecimal(generated, @"mínimo USD (" + NumberPattern + ")") ?? configured.SaleMinimumAmount
                : configured.SaleMinimumAmount
        };
    }

    public static string ReplaceDescription(string? notes, decimal cargoValue, CargoInsuranceSettings settings)
    {
        var remaining = ManualObservations(notes);
        var overrides = Regex.Matches(notes ?? "", @" · (?:porcentaje manual|mínimo manual)", RegexOptions.IgnoreCase)
            .Select(x => x.Value).Distinct(StringComparer.OrdinalIgnoreCase);
        var generated = FormattableString.Invariant($"Seguro de carga · valor carga USD {cargoValue:F2} · venta {settings.SalePercentage:G}% · mínimo USD {settings.SaleMinimumAmount:F2} · costo {settings.CostPercentage:G}% · mínimo costo USD {settings.CostMinimumAmount:F2}")
            + string.Concat(overrides);
        return string.IsNullOrWhiteSpace(remaining) ? generated : generated + " · " + remaining;
    }

    public static string MergeObservations(string? primary, string? duplicate)
    {
        var manual = ManualObservations(duplicate);
        if (string.IsNullOrWhiteSpace(manual) || ManualObservations(primary).Contains(manual, StringComparison.Ordinal))
            return primary ?? string.Empty;
        return string.IsNullOrWhiteSpace(primary) ? manual : primary + " · " + manual;
    }

    private static string ManualObservations(string? notes)
    {
        var remaining = Regex.Replace(notes ?? "", DescriptionPattern, "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return Regex.Replace(remaining, @"(?:\s*·\s*){2,}", " · ").Trim(' ', '·', '\r', '\n');
    }

    private static decimal? ReadDecimal(string source, string pattern)
    {
        var match = Regex.Match(source, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success && decimal.TryParse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? value : null;
    }

    private static decimal RoundCurrency(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}

public sealed record CargoInsurancePricingResult(decimal CostAmount, decimal SaleAmount);
