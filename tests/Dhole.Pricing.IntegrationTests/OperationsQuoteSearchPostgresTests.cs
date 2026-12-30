using CustomCodeFramework.Redis.Abstractions;
using CustomCodeFramework.Redis.Caching;
using CustomCodeFramework.Redis.Streams.Messages;
using Dhole.Pricing.Infrastructure.Cache;
using Dhole.Pricing.Persistence.Auditing;
using Dhole.Pricing.Persistence.Messaging;
using Dhole.Pricing.Worker.Streams;
using Microsoft.Extensions.Logging.Abstractions;
using Dhole.Pricing.Infrastructure.Crm;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dhole.Pricing.Api.Endpoints;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
[DoNotParallelize]
public sealed class OperationsQuoteSearchPostgresTests
{
    private const string SearchScope = "dhole.pricing.operations-quotes.search";

    private sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            Claim[] claims = Request.Headers.ContainsKey("X-Test-Search") ? [new("scope", SearchScope)] : [];
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(
                new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }

    private sealed class CrmIdentity(Guid account, Guid alias) : HttpMessageHandler
    {
        public bool Unavailable { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Unavailable) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri!.Query);
            var reference = Guid.Parse(query["referenceId"].ToString());
            var lead = Guid.Parse(query["leadId"].ToString());
            var canonical = reference == alias || lead == alias ? account : reference;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { accountId = canonical, aliases = canonical == account ? new[] { alias } : [] })
            });
        }
    }

    private sealed class CacheProbe : ICacheService
    {
        public int Invalidations { get; private set; }
        public Task<T?> GetAsync<T>(string key, CancellationToken ct = default) => Task.FromResult(default(T));
        public Task SetAsync<T>(string key, T value, CacheEntryOptions? options = null, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task<T?> GetOrSetAsync<T>(string key, Func<CancellationToken, Task<T?>> factory,
            CacheEntryOptions? options = null, CancellationToken ct = default) => factory(ct);
        public Task RemoveAsync(string key, CancellationToken ct = default)
        {
            Invalidations++;
            return Task.CompletedTask;
        }
        public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => Task.FromResult(false);
    }

    [TestMethod]
    public async Task ResolvesCommercialNumberRevisionAndEligibilityWithoutExposingOtherAccounts()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_PRICING_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("Set DHOLE_TEST_PRICING_POSTGRES to a dedicated test database.");

        var account = Guid.NewGuid();
        var lead = Guid.NewGuid();
        var crm = new CrmIdentity(account, lead);
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Crm:OperationsAcceptance:ProjectionKey"] = "test";
        builder.Services.AddSingleton(new OperationsAccountIdentityClient(
            new HttpClient(crm) { BaseAddress = new Uri("http://crm.test") }, builder.Configuration));
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<ServiceDbContext>(options => options.UseNpgsql(connection));
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuth>("test", _ => { });
        builder.Services.AddAuthorization(options => options.AddPolicy("Scope:" + SearchScope,
            policy => policy.RequireAuthenticatedUser().RequireClaim("scope", SearchScope)));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        RateEndpoints.MapOperationsQuoteSearch(app.MapGroup("/api/pricing/operations-quotes").RequireAuthorization());

        var date = DateTime.UtcNow.Date.AddDays(-10);
        RateHeader CreateRate(string number, Guid customer, ShipmentMode mode = ShipmentMode.Fcl)
        {
            var rate = RateHeader.Create(number, null, Guid.NewGuid(), "Agente", "AGT",
                Guid.NewGuid(), "Naviera", "SEA", Guid.NewGuid(), "Shanghai", "CNSHA",
                Guid.NewGuid(), "Puerto Caldera", "CRCAL", Guid.NewGuid(), "San José", "CRSJO",
                Guid.NewGuid(), "Contenedor", "40HC", Guid.NewGuid(), "FOB", "FOB", Guid.NewGuid(),
                "Dólar", "USD", 0, date, date.AddDays(1), 1, "DEQUIPOS (fixture)", "IDTRA999.12964",
                number, null, null, null, null, RateType.Spot, null);
            if (customer == lead) rate.ConfigureClientLead(customer);
            else rate.ConfigureClientAccount(customer);
            rate.ConfigureShipment(mode, 1, 1, 100m, 1m, 167m, null, null);
            return rate;
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ServiceDbContext>();
        await db.Database.EnsureCreatedAsync();
        // This service owns the alternatives table via a SQL migration outside the EF model.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS pricing.rate_quote_alternatives (
                rate_id uuid PRIMARY KEY, parent_rate_id uuid NOT NULL, status text NOT NULL
            )
            """);
        var quote = CreateRate("QUO-00000-000727", lead);
        var otherSeries = CreateRate("QUO-00001-000727", account);
        var excludedPartial = CreateRate("QUO-00000-072727", account);
        var missingDate = CreateRate("QUO-00000-000731", account);
        var unselected = CreateRate("QUO-00000-000732-B", account);
        var parent = CreateRate("QUO-00000-000733-A", account);
        var selected = CreateRate("QUO-00000-000733-B", account);
        var wrongCustomer = CreateRate("QUO-00000-000734", Guid.NewGuid());
        var homonym = CreateRate("QUO-00000-000736", Guid.NewGuid());
        var air = CreateRate("QUO-00000-000735", account, ShipmentMode.AirConsol);
        for (var revision = 1; revision < 10; revision++)
            quote.AdvanceRevision(null);
        missingDate.AdvanceRevision(null);
        db.RateHeaders.AddRange(quote, otherSeries, excludedPartial, missingDate, unselected, parent, selected, wrongCustomer, homonym, air);
        foreach (var rate in new[] { quote, otherSeries, excludedPartial, missingDate, unselected, selected, homonym, air })
        {
            db.Entry(rate).Property(row => row.Status).CurrentValue = RateStatus.AcceptedByClient;
            db.Entry(rate).Property(row => row.AcceptedAtUtc).CurrentValue = rate == missingDate ? null : date;
        }
        db.Set<RateRevision>().AddRange(
            RateRevision.Create(quote.Id, 9, "AcceptedByClient", "Fixture", "IDTRA999.12964", quote.QuoNumber, 0, 0, 0, "{}", null),
            RateRevision.Create(missingDate.Id, 1, "AcceptedByClient", "Fixture", null, missingDate.QuoNumber, 0, 0, 0,
                JsonSerializer.Serialize(new { acceptedAtUtc = date }), null));
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO pricing.rate_quote_alternatives (rate_id, parent_rate_id, status)
            VALUES ({unselected.Id}, {unselected.Id}, 'NotSelected'), ({parent.Id}, {parent.Id}, 'NotSelected'),
                   ({selected.Id}, {parent.Id}, 'Selected')
            """);
        selected.BeginRevision(account, "Nueva revisión de la opción seleccionada");
        if (selected.Status == RateStatus.PendingApproval)
            selected.SetCommercialStatus(RateStatus.RequestedByClient, null, account);
        selected.SetCommercialStatus(RateStatus.AcceptedByClient, null, account, allowDirectClientDecision: true);
        await db.SaveChangesAsync();

        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        string Path(string term, string mode = "FCL", Guid? customer = null) =>
            $"/api/pricing/operations-quotes?search={Uri.EscapeDataString(term)}&accountId={customer ?? account}&modality={mode}";
        using var denied = await client.GetAsync(Path("727"));
        Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-Search", "1");

        async Task<JsonElement> Search(string term, string mode = "FCL", Guid? customer = null)
        {
            using var response = await client.GetAsync(Path(term, mode, customer));
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.IsFalse(string.IsNullOrWhiteSpace(body.GetProperty("traceId").GetString()));
            return body;
        }
        static JsonElement Items(JsonElement result) => result.GetProperty("items");
        static string? Reason(JsonElement result) => result.GetProperty("reason").GetString();

        foreach (var term in new[] { "727", "000727", "QUO-00000-000727", quote.Id.ToString() })
        {
            var result = await Search(term);
            Assert.IsNull(Reason(result));
            Assert.AreEqual(term.Length <= 6 ? 2 : 1, Items(result).GetArrayLength());
            var row = Items(result)[0];
            Assert.AreEqual(quote.Id, row.GetProperty("id").GetGuid());
            Assert.AreEqual(account, row.GetProperty("clientAccountId").GetGuid());
            Assert.AreEqual(10, row.GetProperty("revisionNumber").GetInt32());
            Assert.AreEqual("IDTRA999.12964", row.GetProperty("idtraNumber").GetString());
            Console.WriteLine($"GET {Path(term)} HTTP 200: {result.GetRawText()}");
        }
        Assert.AreEqual(selected.Id, Items(await Search("QUO-00000-000733"))[0].GetProperty("id").GetGuid());
        Assert.AreEqual(selected.Id, Items(await Search(parent.Id.ToString()))[0].GetProperty("id").GetGuid());
        Assert.AreEqual("QUOTE_OPTION_NOT_SELECTED", Reason(await Search(unselected.Id.ToString())));
        Assert.AreEqual("QUOTE_ACCEPTANCE_DATE_MISSING", Reason(await Search(missingDate.Id.ToString())));
        Assert.AreEqual("QUOTE_NOT_ACCEPTED", Reason(await Search(wrongCustomer.Id.ToString(), customer: wrongCustomer.ClientAccountId)));
        var protectedResult = await Search(wrongCustomer.Id.ToString());
        Assert.AreEqual("QUOTE_NOT_AVAILABLE_FOR_ACCOUNT", Reason(protectedResult));
        Assert.AreEqual(0, Items(protectedResult).GetArrayLength());
        Assert.AreEqual("QUOTE_NOT_AVAILABLE_FOR_ACCOUNT", Reason(await Search(Guid.NewGuid().ToString())));
        Assert.AreEqual("QUOTE_NOT_AVAILABLE_FOR_ACCOUNT", Reason(await Search(quote.Id.ToString(), customer: Guid.NewGuid())));
        Assert.AreEqual("QUOTE_NOT_AVAILABLE_FOR_ACCOUNT", Reason(await Search(homonym.Id.ToString())));
        Assert.AreEqual(quote.Id, Items(await Search(quote.Id.ToString(), customer: lead))[0].GetProperty("id").GetGuid());
        crm.Unavailable = true;
        using (var offline = await client.GetAsync(Path("727")))
        {
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, offline.StatusCode);
            Assert.AreEqual("CRM_IDENTITY_UNAVAILABLE",
                (await offline.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        crm.Unavailable = false;
        Assert.AreEqual("QUOTE_MODALITY_MISMATCH", Reason(await Search("727", "LCL")));
        Assert.AreEqual(air.Id, Items(await Search(air.Id.ToString(), "AIR"))[0].GetProperty("id").GetGuid());

        var rateId = quote.Id;
        var companyId = Guid.NewGuid();
        var confirmedOnlyNumber = Random.Shared.NextInt64(100_000_000_000, 999_999_999_999);
        var firstCase = new { caseId = Guid.NewGuid(), idtra = $"IDTRA{confirmedOnlyNumber}" };
        var secondCase = new { caseId = Guid.NewGuid(), idtra = "IDTRA12992" };
        var identity = app.Services.GetRequiredService<OperationsAccountIdentityClient>();
        var cache = new CacheProbe();
        var rateCache = new RateHeaderCacheService(cache);
        var worker = new OperationsQuoteLinkRequestedStreamHandler(db, new IntegrationEventOutboxWriter(db),
            new PricingAuditService(db), rateCache, NullLogger<OperationsQuoteLinkRequestedStreamHandler>.Instance, identity);

        async Task Request(Guid caseId, string idtra, Guid customer, string expectedEvent, string? expectedReason = null, bool reconcile = false)
        {
            var requestId = Guid.NewGuid();
            var message = new RedisStreamEnvelope
            {
                MessageType = worker.MessageType,
                PayloadJson = JsonSerializer.Serialize(new
                {
                    requestId, caseId, accountId = customer, companyId, rateId, requestedBy = account, idtra,
                    modalityCode = "FCL", existingIdtras = Array.Empty<string>(), individual = true, reconcile
                })
            };
            await worker.HandleAsync(message);
            await worker.HandleAsync(message);
            var correlation = "operations-quote-link:" + requestId.ToString("N");
            var result = await db.OutboxMessages.AsNoTracking().SingleAsync(row => row.CorrelationId == correlation);
            Assert.AreEqual(expectedEvent, result.EventName, result.PayloadJson);
            using var payload = JsonDocument.Parse(result.PayloadJson);
            if (expectedReason is not null)
                Assert.AreEqual(expectedReason, payload.RootElement.GetProperty("reason").GetString());
            if (reconcile && expectedEvent == "pricing.quote.linked.v1")
            {
                var replayId = Guid.NewGuid();
                var replay = new RedisStreamEnvelope
                {
                    MessageType = worker.MessageType,
                    PayloadJson = JsonSerializer.Serialize(new
                    {
                        requestId, caseId, accountId = customer, companyId, rateId, requestedBy = account, idtra,
                        modalityCode = "FCL", existingIdtras = Array.Empty<string>(), individual = true,
                        reconcile, confirmationReplayId = replayId
                    })
                };
                await worker.HandleAsync(replay);
                await worker.HandleAsync(replay);
                var replayKey = correlation + ":replay:" + replayId.ToString("N");
                var confirmation = await db.OutboxMessages.AsNoTracking().SingleAsync(row => row.CorrelationId == replayKey);
                Assert.AreEqual("pricing.quote.linked.v1", confirmation.EventName);
                Assert.AreNotEqual(result.EventId, confirmation.EventId);
                using var replayPayload = JsonDocument.Parse(confirmation.PayloadJson);
                Assert.AreEqual(requestId, replayPayload.RootElement.GetProperty("quoteLinkRequestId").GetGuid());
                Assert.AreEqual(caseId, replayPayload.RootElement.GetProperty("manualCaseId").GetGuid());
                Assert.AreEqual(10, replayPayload.RootElement.GetProperty("commercialRevision").GetInt32());
                Assert.IsTrue(replayPayload.RootElement.GetProperty("confirmationReplay").GetBoolean());
            }
        }
        await Request(firstCase.caseId, firstCase.idtra, account, "pricing.quote.linked.v1");
        await Request(secondCase.caseId, secondCase.idtra, lead, "pricing.quote.linked.v1");
        await Request(Guid.NewGuid(), "IDTRA13000", homonym.ClientAccountId!.Value,
            "pricing.quote-link.rejected.v1", "QUOTE_CUSTOMER_MISMATCH");
        crm.Unavailable = true;
        await Request(Guid.NewGuid(), "IDTRA13001", account, "pricing.quote-link.rejected.v1", "CRM_IDENTITY_UNAVAILABLE");
        crm.Unavailable = false;

        var projection = new OperationsQuoteBindingConfirmedStreamHandler(db, new PricingAuditService(db),
            rateCache, NullLogger<OperationsQuoteBindingConfirmedStreamHandler>.Instance, identity);
        async Task Confirm(int version, object links, string expectedIds)
        {
            await projection.HandleAsync(new RedisStreamEnvelope
            {
                MessageType = projection.MessageType,
                PayloadJson = JsonSerializer.Serialize(new
                {
                    rateId, companyId, accountId = account, actorId = account, version, complete = true,
                    allowAutoEnqueue = false, links, individual = true
                })
            });
            Assert.AreEqual(expectedIds, Items(await Search(rateId.ToString()))[0].GetProperty("confirmedOperationsIdtras").GetString());
        }
        await Confirm(1, new[] { firstCase }, firstCase.idtra);
        await Request(firstCase.caseId, $"IDTRA999.{confirmedOnlyNumber}", account, "pricing.quote.linked.v1", reconcile: true);
        await Confirm(2, new[] { firstCase, secondCase }, firstCase.idtra + ", " + secondCase.idtra);
        await Confirm(3, new[] { secondCase }, secondCase.idtra);
        await Confirm(2, new[] { firstCase, secondCase }, secondCase.idtra);
        Assert.IsGreaterThan(0, cache.Invalidations);
        quote = await db.RateHeaders.SingleAsync(row => row.Id == rateId);
        quote.BeginRevision(account, "Revisión posterior por aprobar");
        await db.SaveChangesAsync();
        Assert.AreEqual(11, quote.RevisionNumber);
        Assert.AreEqual("QUOTE_NOT_ACCEPTED", Reason(await Search(quote.Id.ToString())));
    }
}
