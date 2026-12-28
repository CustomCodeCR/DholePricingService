using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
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
    public async Task ReviewDecisionsPersistWithOutboxAndRejectAStaleVersion()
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
        var fieldReview = NewReview("IDTRA12981");
        var closed = NewReview("IDTRA12982");
        closed.Status = "RESOLVED_MODIFIED";
        var pending = NewReview("IDTRA12983");
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ServiceDbContext>();
            await db.Database.EnsureCreatedAsync();
            db.OperationsReviewRequests.AddRange(returned, cancelled, fieldReview, closed, pending);
            await db.SaveChangesAsync();
        }

        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        async Task<HttpStatusCode> Submit(PricingOperationsReviewRequest review, string outcome, long version, string[]? fields = null)
        {
            using var response = await client.PostAsJsonAsync($"/api/pricing/operations-reviews/{review.Id:D}/decision",
                new OperationsPricingReviewEndpoints.DecisionRequest(outcome, "Aclarar el cambio con el equipo responsable.", version, Fields: fields, LeaseToken: token));
            return response.StatusCode;
        }

        Assert.AreEqual(HttpStatusCode.OK, await Submit(returned, "RETURN_REQUEST", returned.Version));
        Assert.AreEqual(HttpStatusCode.Conflict, await Submit(returned, "CANCEL_REQUEST", returned.Version));
        Assert.AreEqual(HttpStatusCode.OK, await Submit(cancelled, "CANCEL_REQUEST", cancelled.Version));
        Assert.AreEqual(HttpStatusCode.OK, await Submit(fieldReview, "APPLY", fieldReview.Version, ["incoterm"]));
        Assert.AreEqual(HttpStatusCode.OK, await Submit(fieldReview, "APPLY", fieldReview.Version + 1, ["incoterm"]));
        Assert.AreEqual(HttpStatusCode.Conflict, await Submit(fieldReview, "DOES_NOT_APPLY", fieldReview.Version, ["incoterm"]));
        Assert.AreEqual(HttpStatusCode.OK, await Submit(fieldReview, "DOES_NOT_APPLY", fieldReview.Version + 1, ["incoterm"]));
        await using var verify = app.Services.CreateAsyncScope();
        var database = verify.ServiceProvider.GetRequiredService<ServiceDbContext>();
        var persistedReturn = await database.OperationsReviewRequests.SingleAsync(x => x.Id == returned.Id);
        var persistedCancel = await database.OperationsReviewRequests.SingleAsync(x => x.Id == cancelled.Id);
        var persistedField = await database.OperationsReviewRequests.SingleAsync(x => x.Id == fieldReview.Id);
        using var fieldEvidence = JsonDocument.Parse(persistedField.EvidenceJson!);
        Assert.AreEqual(fieldReview.Version + 2, persistedField.Version);
        Assert.AreEqual(1, fieldEvidence.RootElement.GetProperty("pricingDecisions").GetArrayLength());
        Assert.AreEqual("incoterm", fieldEvidence.RootElement.GetProperty("pricingPendingNoApply")[0].GetString());
        Assert.AreEqual("AwaitingOperations", persistedField.WorkStatus);
        Assert.IsTrue(await database.OutboxMessages.AnyAsync(x =>
            x.CorrelationId == $"pricing-review:{fieldReview.OperationsRequestId:D}:{persistedField.Version}"));
        Assert.AreEqual("CorrectionRequested", persistedReturn.WorkStatus);
        Assert.AreEqual("REJECTED", persistedCancel.Status);
        async Task<int> CountReview(Guid id, bool dashboard)
        {
            var suffix = dashboard ? "&pendingWorkOnly=true" : "";
            using var response = await client.GetAsync($"/api/pricing/operations-reviews/?reviewId={id:D}{suffix}");
            response.EnsureSuccessStatusCode();
            if (dashboard) Assert.IsTrue(response.Headers.CacheControl?.NoStore == true);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return body.RootElement.GetProperty("total").GetInt32();
        }

        Assert.AreEqual(0, await CountReview(cancelled.Id, dashboard: true));
        Assert.AreEqual(0, await CountReview(returned.Id, dashboard: true));
        Assert.AreEqual(0, await CountReview(fieldReview.Id, dashboard: true));
        Assert.AreEqual(0, await CountReview(closed.Id, dashboard: true));
        Assert.AreEqual(1, await CountReview(closed.Id, dashboard: false));
        Assert.AreEqual(1, await CountReview(pending.Id, dashboard: true));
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
