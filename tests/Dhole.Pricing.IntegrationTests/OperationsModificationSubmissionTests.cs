using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Dhole.Pricing.Api.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class OperationsModificationSubmissionTests
{
    [TestMethod]
    public void CommercialApplicationsSurviveEquivalentEvidenceButExpireAfterRealChanges()
    {
        const string first = """{"rows":[{"Field":"cost:40NOR","Status":"CHANGED","CostValue":{"CurrencyCode":"USD","Quoted":9100,"Actual":9250}}]}""";
        const string formatted = """{"rows":[{"Status":"CHANGED","Field":"cost:40NOR","CostValue":{"Actual":9250.00,"Quoted":9100.0,"CurrencyCode":"usd"}}]}""";
        var review = new Dhole.Pricing.Domain.Rates.Entities.PricingOperationsReviewRequest { EvidenceJson = first };
        using var evidence = System.Text.Json.JsonDocument.Parse(first);
        review.SetApplication(evidence.RootElement.GetProperty("rows")[0]);

        var refreshed = new Dhole.Pricing.Domain.Rates.Entities.PricingOperationsReviewRequest { EvidenceJson = formatted };
        review.PreservePricingDecisions(refreshed);
        Assert.IsFalse(refreshed.HasUndecidedFields());

        refreshed.EvidenceJson = formatted.Replace("9250.00", "9251.00", StringComparison.Ordinal);
        review.PreservePricingDecisions(refreshed);
        Assert.IsTrue(refreshed.HasUndecidedFields());
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? Path { get; private set; }
        public string? Authorization { get; private set; }
        public string? Body { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Path = request.RequestUri!.AbsolutePath;
            Authorization = request.Headers.Authorization?.ToString();
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"reviewId\":\"example\",\"duplicate\":false}", System.Text.Encoding.UTF8, "application/json")
            };
        }
    }

    private static ServiceProvider Services(CaptureHandler handler)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(options =>
        {
            options.AddPolicy("Scope:operations.case.read",
                policy => policy.RequireAuthenticatedUser().RequireClaim("scope", "operations.case.read"));
            options.AddPolicy("Scope:dhole.pricing.operations-reviews.claim",
                policy => policy.RequireAuthenticatedUser().RequireClaim("scope", "dhole.pricing.operations-reviews.claim"));
        });
        services.AddHttpClient("DholeOperationsModification", client =>
            client.BaseAddress = new Uri("http://operations-api:8080/"))
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider();
    }

    private static DefaultHttpContext Context(IServiceProvider services, bool allowed)
    {
        var context = new DefaultHttpContext { RequestServices = services };
        context.User = new ClaimsPrincipal(new ClaimsIdentity(new[] {
            new Claim("sub", Guid.NewGuid().ToString()),
            new Claim("scope", allowed ? "operations.case.read" : "dhole.pricing.seller-rates.create-modification")
        }, "test"));
        context.Request.Headers.Authorization = "Bearer original-user-token";
        return context;
    }

    [TestMethod]
    public async Task DelegationUsesSameActorExactQuoteAndVerifiedCaseCommand()
    {
        var handler = new CaptureHandler();
        using var services = Services(handler);
        var rate = Guid.NewGuid();
        var caseId = Guid.NewGuid();
        var reviewId = Guid.NewGuid();
        var input = new SellerRateRequestEndpoints.CreateSellerRateModificationRequest("Green",
            JsonSerializer.SerializeToElement(new { }),
            new(caseId, 12, new string('A', 64), "Costo real", reviewId, true));
        var result = await SellerRateRequestEndpoints.SubmitOperationsModificationAsync(rate, input,
            Context(services, true), CancellationToken.None);
        Assert.AreEqual(200, ((IStatusCodeHttpResult)result).StatusCode);
        Assert.AreEqual(1, handler.Calls);
        Assert.AreEqual($"/api/operations/cases/{caseId:D}/commercial/comparison/review", handler.Path);
        Assert.AreEqual("Bearer original-user-token", handler.Authorization);
        using var doc = JsonDocument.Parse(handler.Body!);
        Assert.AreEqual(rate, doc.RootElement.GetProperty("expectedRateId").GetGuid());
        Assert.AreEqual(reviewId, doc.RootElement.GetProperty("reviewId").GetGuid());
        Assert.IsTrue(doc.RootElement.GetProperty("costOnly").GetBoolean());
    }

    [TestMethod]
    public async Task ConsolidatedSubmissionDelegatesOneCommandWithoutGeneralComment()
    {
        var handler = new CaptureHandler();
        using var services = Services(handler);
        var input = new SellerRateRequestEndpoints.CreateSellerRateModificationRequest("Green",
            JsonSerializer.SerializeToElement(new { }), new(Guid.NewGuid(), 17, new string('B', 64), null));
        var result = await SellerRateRequestEndpoints.SubmitOperationsModificationAsync(
            Guid.NewGuid(), input, Context(services, true), CancellationToken.None);
        Assert.AreEqual(200, ((IStatusCodeHttpResult)result).StatusCode);
        Assert.AreEqual(1, handler.Calls);
        using var doc = JsonDocument.Parse(handler.Body!);
        Assert.IsFalse(doc.RootElement.GetProperty("costOnly").GetBoolean());
        Assert.AreEqual(JsonValueKind.Null, doc.RootElement.GetProperty("comment").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, doc.RootElement.GetProperty("reviewId").ValueKind);
    }

    [TestMethod]
    public async Task LegacyRecoveryCannotDelegateWithoutCompleteReservationAndPricingClaimScope()
    {
        var handler = new CaptureHandler();
        using var services = Services(handler);
        var rate = Guid.NewGuid();
        var operations = new SellerRateRequestEndpoints.OperationsModification(Guid.NewGuid(), 1,
            new string('A', 64), "Recuperación", Guid.NewGuid(), false, Guid.NewGuid());
        var input = new SellerRateRequestEndpoints.CreateSellerRateModificationRequest("Green",
            JsonSerializer.SerializeToElement(new { }), operations);
        var malformed = await SellerRateRequestEndpoints.SubmitOperationsModificationAsync(rate, input,
            Context(services, true), CancellationToken.None);
        Assert.AreEqual(400, ((IStatusCodeHttpResult)malformed).StatusCode);
        var denied = await SellerRateRequestEndpoints.SubmitOperationsModificationAsync(rate,
            input with { Operations = operations with { LegacyLeaseToken = Guid.NewGuid() } },
            Context(services, true), CancellationToken.None);
        Assert.IsInstanceOfType<Microsoft.AspNetCore.Http.HttpResults.ForbidHttpResult>(denied);
        Assert.AreEqual(0, handler.Calls);
    }

    [TestMethod]
    public async Task SellerOnlyScopeCannotDelegateAndOperationsCannotSmuggleSaleEdits()
    {
        var handler = new CaptureHandler();
        using var services = Services(handler);
        var rate = Guid.NewGuid();
        var operations = new SellerRateRequestEndpoints.OperationsModification(Guid.NewGuid(), 1,
            new string('A', 64), "Cambio");
        var input = new SellerRateRequestEndpoints.CreateSellerRateModificationRequest("Green",
            JsonSerializer.SerializeToElement(new { }), operations);
        var denied = await SellerRateRequestEndpoints.SubmitOperationsModificationAsync(rate, input,
            Context(services, false), CancellationToken.None);
        // Forbid is represented by its result type, not an exception.
        Assert.IsInstanceOfType<Microsoft.AspNetCore.Http.HttpResults.ForbidHttpResult>(denied);
        var malformed = await SellerRateRequestEndpoints.SubmitOperationsModificationAsync(rate,
            input with { Payload = JsonSerializer.SerializeToElement(new { saleAmount = 1 }) },
            Context(services, true), CancellationToken.None);
        Assert.AreEqual(400, ((IStatusCodeHttpResult)malformed).StatusCode);
        Assert.AreEqual(0, handler.Calls);
    }
}
