using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Dhole.Pricing.Domain.Rates;

/// <summary>
/// Mandatory FCL-only commercial/PDF grouping for explicit multimodal routes or a
/// configured final POD outside Panama. The underlying charge lines are unchanged.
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

        var code = Normalize(podCode).Trim();
        var name = Normalize(podName).Trim();
        if (code.Length == 0 && name.Length == 0) return false;

        // ISO/UNLOCODE values disambiguate Panama City, Florida and similar names.
        var isPanama = Regex.IsMatch(code, @"^[A-Z]{2}[A-Z0-9]{3}$")
            ? code.StartsWith("PA", StringComparison.Ordinal)
            : Regex.IsMatch(name, @"\bPANAMA\b")
                || code is "PA" or "PAN" or "PANAMA"
                || code.StartsWith("PA-", StringComparison.Ordinal)
                || (code.Length >= 5 && code.StartsWith("PA", StringComparison.Ordinal)
                    && code.All(char.IsLetterOrDigit));

        return !isPanama;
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
