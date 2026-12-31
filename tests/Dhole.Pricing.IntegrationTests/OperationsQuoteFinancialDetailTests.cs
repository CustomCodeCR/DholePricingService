using System.Net;
using System.Security.Claims;
using CustomCodeFramework.Auth.DependencyInjection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Dhole.Pricing.Api.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class OperationsQuoteFinancialDetailTests
{
    [DataTestMethod]
    [DataRow(HttpStatusCode.Unauthorized, 401)]
    [DataRow(HttpStatusCode.Forbidden, 403)]
    [DataRow(HttpStatusCode.NotFound, 404)]
    [DataRow(HttpStatusCode.Conflict, 409)]
    public async Task RejectsUnverifiedCaseBeforeReadingAnyRate(HttpStatusCode upstream, int status)
    {
        var caseId = Guid.NewGuid();
        var http = new DefaultHttpContext();
        http.Request.Headers.Authorization = "Bearer test-token";
        using var client = new HttpClient(new ReferenceHandler(upstream, caseId)) { BaseAddress = new Uri("http://operations/") };

        var result = await OperationsQuoteFinancialDetail.ReadAsync(caseId, 42, http, new ClientFactory(client),
            null!, null!, null!, CancellationToken.None);

        if (status == 403)
            Assert.IsInstanceOfType<ForbidHttpResult>(result);
        else
            Assert.AreEqual(status, ((IStatusCodeHttpResult)result).StatusCode);
    }

    [DataTestMethod]
    [DataRow("dhole.operations.quotes.view-financial-detail", true)]
    [DataRow("dhole.operations.costs.view operations.cost.read operations.finance.manage", true)]
    [DataRow("operations.cost.read", false)]
    [DataRow("operations.finance.manage", false)]
    [DataRow("dhole.operations.costs.view operations.cost.read", false)]
    [DataRow("", false)]
    public async Task FinancialBranchesUsePricingScopePolicies(string scopes, bool allowed)
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCustomCodeAuth(configuration);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("scope", scopes)], "test"));
        var result = await OperationsQuoteFinancialDetail.AuthorizeFinancialReadAsync(
            EndpointFilterInvocationContext.Create(http), _ => ValueTask.FromResult<object?>("authorized"));
        if (allowed) Assert.AreEqual("authorized", result);
        else Assert.IsInstanceOfType<ForbidHttpResult>(result);
    }

    [TestMethod]
    public void SubtotalsPreserveZeroSaleAndSeparateNativeCurrencies()
    {
        var amounts = OperationsQuoteFinancialDetail.Aggregate([
            new("USD", 20, 0, 0, -20), new("USD", 10, 50, 6.5m, 40), new("EUR", 1, 2, 0, 1)
        ]);

        Assert.HasCount(2, amounts);
        var usd = amounts.Single(amount => amount.Currency == "USD");
        Assert.AreEqual(30m, usd.Cost);
        Assert.AreEqual(56.5m, usd.Total);
        Assert.AreEqual(20m, usd.Utility);
        Assert.AreEqual(40m, usd.Margin);
    }

    [DataTestMethod]
    [DataRow("CUR-2026-001", "Dólar estadounidense (USD)", "USD")]
    [DataRow("CUR-2026-002", "Colón costarricense", "CRC")]
    [DataRow("EUR", "Euro", "EUR")]
    public void PreservesCommercialCurrency(string code, string name, string expected)
    {
        Assert.AreEqual(expected, OperationsQuoteFinancialDetail.Currency(code, name));
    }

    private sealed class ClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class ReferenceHandler(HttpStatusCode status, Guid caseId) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual($"/api/operations/cases/{caseId:D}/commercial/quote-reference?caseVersion=42",
                request.RequestUri!.PathAndQuery);
            Assert.AreEqual("test-token", request.Headers.Authorization?.Parameter);
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }
}
