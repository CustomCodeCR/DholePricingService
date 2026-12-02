using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Dhole.Pricing.Domain.Rates;

/// <summary>
/// Mandatory FCL-only commercial/PDF grouping for multimodal routes. The underlying charge lines are unchanged.
/// The legacy type name is retained for existing callers.
/// </summary>
public static class PanamaCostaRicaAllInPolicy
{
    public static bool Applies(
        string? shipmentMode,
        string? poeCode,
        string? poeName,
        string? podCode,
        string? podName)
    {
        if (!string.Equals(shipmentMode, "Fcl", StringComparison.OrdinalIgnoreCase)) return false;

        var poe = Normalize($"{poeCode} {poeName}").Replace('_', ' ');
        if (Regex.IsMatch(poe, @"\bMULTIMODAL\b"))
            return true;

        // A foreign final POD is not evidence of multimodal transport by itself.
        // A real Panama POE followed by a non-Panama POD is the legacy multimodal route.
        if (!IsPanama(poeCode, poeName)) return false;
        var code = Normalize(podCode).Trim();
        var name = Normalize(podName).Trim();
        if (code.Length == 0 && name.Length == 0) return false;

        return !IsPanama(podCode, podName);
    }

    private static bool IsPanama(string? portCode, string? portName)
    {
        var code = Normalize(portCode).Trim();
        var name = Normalize(portName).Trim();
        // ISO/UNLOCODE values disambiguate Panama City, Florida and similar names.
        return Regex.IsMatch(code, @"^[A-Z]{2}[A-Z0-9]{3}$")
            ? code.StartsWith("PA", StringComparison.Ordinal)
            : Regex.IsMatch(name, @"\bPANAMA\b")
                || code is "PA" or "PAN" or "PANAMA"
                || code.StartsWith("PA-", StringComparison.Ordinal)
                || (code.Length >= 5 && code.StartsWith("PA", StringComparison.Ordinal)
                    && code.All(char.IsLetterOrDigit));
    }

    private static string Normalize(string? source)
    {
        if (string.IsNullOrEmpty(source)) return string.Empty;
        var decomposed = source.Normalize(NormalizationForm.FormD);
        var output = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                output.Append(char.ToUpperInvariant(character));
        return output.ToString().Normalize(NormalizationForm.FormC);
    }
}
