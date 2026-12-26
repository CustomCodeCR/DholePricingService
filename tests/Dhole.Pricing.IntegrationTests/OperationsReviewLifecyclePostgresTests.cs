using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Dhole.Pricing.Api.Endpoints;
using Dhole.Pricing.Application.Abstractions.Messaging;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Persistence.DbContexts;
using Dhole.Pricing.Persistence.Messaging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class OperationsReviewLifecyclePostgresTests
{
    [TestMethod]
    public async Task ReturnAndCancelPersistWithOutboxAndRejectAStaleVersion()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_PRICING_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("Set DHOLE_TEST_PRICING_POSTGRES to a dedicated test database.");

        var reviewer = Guid.NewGuid();
        var token = Guid.NewGuid();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<ServiceDbContext>(options => options.UseNpgsql(connection));
        builder.Services.AddScoped<IIntegrationEventOutboxWriter, IntegrationEventOutboxWriter>();
        builder.Services.AddScoped<IPricingConfigCatalogClient>(_ => throw new InvalidOperationException("This request must not resolve catalog costs."));
        builder.Services.AddAuthentication();
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("sub", reviewer.ToString()), new Claim("scope", "pricing.rate.update")
            ], "integration-test"));
            await next(context);
        });
        app.UseAuthorization();
        app.MapOperationsPricingReviewEndpoints();

        const string evidence = """{"schemaVersion":1,"commercialRevision":1,"rows":[{"Field":"incoterm","Label":"Incoterm","Status":"CHANGED","Quoted":"FOB","Current":"EXW"}]}""";
        PricingOperationsReviewRequest NewReview(string idtra)
        {
            var id = Guid.NewGuid();
            return new PricingOperationsReviewRequest
            {
                Idtra = idtra, Reason = "Cambio operativo de Incoterm.", CaseId = Guid.NewGuid(), CompanyId = Guid.NewGuid(),
                OperationsRequestId = id, ServiceId = id, ServiceCode = "QUOTE_DISCREPANCY", EvidenceJson = evidence,
                QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(), RequestedBy = Guid.NewGuid(),
                LockedByUserId = reviewer, LockExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(5), LockToken = token
            };
        }
        var returned = NewReview("IDTRA12948");
        var cancelled = NewReview("IDTRA12957");
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ServiceDbContext>();
            await db.Database.EnsureCreatedAsync();
            db.OperationsReviewRequests.AddRange(returned, cancelled);
            await db.SaveChangesAsync();
        }

        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        async Task<HttpStatusCode> Submit(PricingOperationsReviewRequest review, string outcome, long version)
        {
            using var response = await client.PostAsJsonAsync($"/api/pricing/operations-reviews/{review.Id:D}/decision",
                new OperationsPricingReviewEndpoints.DecisionRequest(outcome, "Aclarar el cambio con el equipo responsable.", version, LeaseToken: token));
            return response.StatusCode;
        }

        Assert.AreEqual(HttpStatusCode.OK, await Submit(returned, "RETURN_REQUEST", returned.Version));
        Assert.AreEqual(HttpStatusCode.Conflict, await Submit(returned, "CANCEL_REQUEST", returned.Version));
        Assert.AreEqual(HttpStatusCode.OK, await Submit(cancelled, "CANCEL_REQUEST", cancelled.Version));
        await using var verify = app.Services.CreateAsyncScope();
        var database = verify.ServiceProvider.GetRequiredService<ServiceDbContext>();
        var persistedReturn = await database.OperationsReviewRequests.SingleAsync(x => x.Id == returned.Id);
        var persistedCancel = await database.OperationsReviewRequests.SingleAsync(x => x.Id == cancelled.Id);
        Assert.AreEqual("CorrectionRequested", persistedReturn.WorkStatus);
        Assert.AreEqual("REJECTED", persistedCancel.Status);
        foreach (var review in new[] { persistedReturn, persistedCancel })
        {
            Assert.IsNull(review.LockToken);
            Assert.AreEqual(reviewer, review.DecidedBy);
            Assert.AreEqual(evidence, review.EvidenceJson);
            var correlation = $"pricing-review:{review.OperationsRequestId:D}:{review.Version}";
            Assert.IsTrue(await database.OutboxMessages.AnyAsync(x => x.CorrelationId == correlation &&
                x.EventName == "pricing.operations-review.resolved.v1"));
        }
    }
}
