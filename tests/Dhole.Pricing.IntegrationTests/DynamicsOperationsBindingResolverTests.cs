using System.Net;
using System.Net.Http.Json;
using Dhole.Pricing.Api.Services;
using Microsoft.Extensions.Configuration;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class DynamicsOperationsBindingResolverTests
{
    private sealed class Transport(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(respond(request));
    }
    private sealed class Factory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }
    private static DynamicsOperationsBindingResolver Resolver(HttpClient client)
        => new(new Factory(client), new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Operations:PricingDynamicsBinding:InternalServiceKey"] = new string('k', 40) }).Build());

    [TestMethod]
    public async Task StaleProjectionDoesNotReplaceAuthoritativeOperationalIdentifiers()
    {
        var rate = Guid.NewGuid();
        var account = Guid.NewGuid();
        using var http = new HttpClient(new Transport(request =>
        {
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.IsTrue(request.Headers.Contains("X-Dhole-Pricing-Binding-Key"));
            Assert.IsNull(request.Headers.Authorization);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                rateId = rate, accountId = account, state = "Confirmed",
                links = new[] { new { caseId = Guid.NewGuid(), idtra = "IDTRA13073" },
                    new { caseId = Guid.NewGuid(), idtra = "IDTRA999.13078" } } }) };
        })) { BaseAddress = new Uri("http://operations-api/") };
        var result = await Resolver(http).ResolveAsync(rate, account, null, 0, CancellationToken.None);
        Assert.AreEqual("IDTRA13073, IDTRA999.13078", result.Idtras);
        Assert.IsNull(result.BlockReason);
        CollectionAssert.AreEqual(new[] { "IDTRA999.13073", "IDTRA999.13078" },
            DynamicsQuotePayloadBuilder.ParseIdtraNumbers(result.Idtras));
    }

    [TestMethod]
    public async Task AuthorizationAndTransportFailureAreNotAnUnlink()
    {
        foreach (var status in new[] { HttpStatusCode.Forbidden, HttpStatusCode.ServiceUnavailable })
        {
            using var http = new HttpClient(new Transport(_ => new HttpResponseMessage(status)))
                { BaseAddress = new Uri("http://operations-api/") };
            var result = await Resolver(http).ResolveAsync(Guid.NewGuid(), Guid.NewGuid(), "IDTRA13073", 12, CancellationToken.None);
            Assert.AreEqual(status == HttpStatusCode.Forbidden ? "Forbidden" : "Unavailable", result.State);
            Assert.IsNull(result.Idtras);
            Assert.IsNotNull(result.BlockReason);
        }
    }

    [TestMethod]
    public async Task RefuseMismatchedAccountEvenWhenResponseClaimsConfirmation()
    {
        var rate = Guid.NewGuid();
        using var http = new HttpClient(new Transport(_ => new HttpResponseMessage(HttpStatusCode.OK) {
            Content = JsonContent.Create(new { rateId = rate, accountId = Guid.NewGuid(), state = "Confirmed",
                links = new[] { new { caseId = Guid.NewGuid(), idtra = "IDTRA13073" } } })
        })) { BaseAddress = new Uri("http://operations-api/") };
        var result = await Resolver(http).ResolveAsync(rate, Guid.NewGuid(), null, 0, CancellationToken.None);
        Assert.AreEqual("Inconsistent", result.State);
        Assert.IsNull(result.Idtras);
    }
}
