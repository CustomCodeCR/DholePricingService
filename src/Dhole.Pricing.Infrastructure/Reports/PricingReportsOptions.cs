namespace Dhole.Pricing.Infrastructure.Reports;

public sealed class PricingReportsOptions
{
    public string BaseAddress { get; set; } = "http://localhost:5208";
    public string InternalServiceKeyHeader { get; set; } = "X-Dhole-Service-Key";
    public string TemplateKey { get; set; } = string.Empty;
    public string QuoteGroupKey { get; set; } = string.Empty;
    public string TabularKey { get; set; } = string.Empty;

    public void ValidateKeys()
    {
        var keys = new[] { TemplateKey, QuoteGroupKey, TabularKey };
        if (keys.Any(key => string.IsNullOrWhiteSpace(key) || key.Length < 32)
            || keys.Distinct(StringComparer.Ordinal).Count() != keys.Length)
            throw new InvalidOperationException("Reports requires three independent machine credentials.");
    }
    public int TimeoutSeconds { get; set; } = 120;
}
