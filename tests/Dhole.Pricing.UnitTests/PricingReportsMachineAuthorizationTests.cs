using Dhole.Pricing.Infrastructure.Reports;
using System.Net;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class PricingReportsMachineAuthorizationTests
{
    [TestMethod]
    public async Task SendsOnlyTheOperationCredential()
    {
        var options = new PricingReportsOptions
        {
            TemplateKey = new string('t', 40),
            QuoteGroupKey = new string('q', 40),
            TabularKey = new string('x', 40)
        };
        var handler = new CaptureHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://reports.example") };
        var client = new PricingReportsHttpClient(http, options);
        await client.GenerateAsync("test", "pdf", "{}", "test");
        await client.GenerateGroupedPricingQuoteAsync("QUO", []);
        await client.GenerateTabularAsync("pdf", "{}", "test");
        CollectionAssert.AreEqual(new[] { options.TemplateKey, options.QuoteGroupKey, options.TabularKey }, handler.Keys);
    }

    [TestMethod]
    public void MissingAndReusedKeysFailClosed()
    {
        var options = new PricingReportsOptions { TemplateKey = new string('t', 40), QuoteGroupKey = new string('t', 40) };
        Assert.ThrowsExactly<InvalidOperationException>(options.ValidateKeys);
        options.TabularKey = new string('x', 40);
        Assert.ThrowsExactly<InvalidOperationException>(options.ValidateKeys);
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public List<string> Keys { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Keys.Add(request.Headers.GetValues("X-Dhole-Service-Key").Single());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
        }
    }
}
