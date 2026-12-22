namespace Dhole.Pricing.Domain.Rates;

/// <summary>Uses the active operational projection for newly rendered quotations;
/// historical references are retained in storage and never used after an explicit unlink.</summary>
public static class QuoteIdtraPresentation
{
    public static string? Resolve(bool operationalOverride, string? operationalNumber, string? confirmed, string? registered)
    {
        var source = operationalOverride ? operationalNumber : !string.IsNullOrWhiteSpace(confirmed) ? confirmed : registered;
        try { return IdtraNumberNormalizer.NormalizeCsvOrNull(source); }
        catch (InvalidOperationException) { return null; }
    }
}
