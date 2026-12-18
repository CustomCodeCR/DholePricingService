using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Dhole.Pricing.Api.Endpoints;
using Dhole.Pricing.Api.Services;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class DynamicsEnqueuePostgresTests
{
    private sealed class Factory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class BindingTransport(Guid account) : HttpMessageHandler
    {
        private int calls;
        public int Calls => calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref calls);
            await Task.Yield();
            var rateId = Guid.Parse(request.RequestUri!.Segments.Last());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { rateId, accountId = account, state = "Confirmed",
                    links = new[] { new { caseId = Guid.NewGuid(), idtra = "IDTRA13073" } } })
            };
        }
    }

    [TestMethod]
    public async Task EnqueueRetriesRealPostgresTransactionAndConcurrentRequestsDoNotDuplicate()
    {
        var cs = Environment.GetEnvironmentVariable("DHOLE_DYNAMICS_ENQUEUE_TEST_DB");
        if (string.IsNullOrWhiteSpace(cs))
        {
            Assert.Inconclusive("Dedicated PostgreSQL CI database is not configured.");
            return;
        }

        // Never run DDL against an application database.
        Assert.AreEqual("dynamics_enqueue_test", new NpgsqlConnectionStringBuilder(cs).Database);
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        var account = Guid.NewGuid();
        var good = Guid.NewGuid();
        var bad = Guid.NewGuid();
        await using (var setup = conn.CreateCommand())
        {
            setup.CommandText = """
                CREATE SCHEMA pricing;
                CREATE TABLE pricing."RateHeaders" (
                    id uuid PRIMARY KEY, client_account_id uuid, operations_binding_version bigint NOT NULL,
                    confirmed_operations_idtras text, revision_number int NOT NULL, is_deleted bool NOT NULL,
                    status text NOT NULL, rate_code text, total_cost_amount numeric, total_sale_amount numeric,
                    currency_code text, shipment_mode text, rate_type text, container_quantity int,
                    chargeable_quantity numeric, valid_from timestamp, valid_to timestamp
                );
                CREATE TABLE pricing."RateContainerAllocations" (
                    rate_header_id uuid, container_type_name text, container_type_code text, quantity int
                );
                CREATE TABLE pricing."DynamicsQuoteSyncJobs" (
                    "Id" uuid PRIMARY KEY, "EventId" uuid NOT NULL, "RateId" uuid NOT NULL,
                    "RevisionNumber" int NOT NULL, "PayloadJson" text NOT NULL, "Status" text NOT NULL,
                    "Attempts" int NOT NULL, "NextAttemptAtUtc" timestamptz, "CreatedAtUtc" timestamptz,
                    UNIQUE ("RateId", "RevisionNumber")
                );
                INSERT INTO pricing."RateHeaders" VALUES
                    (@good,@account,1,'IDTRA13073',1,false,'AcceptedByClient','QUO-TEST',10,12,'USD',
                     'Fcl','Spot',1,1,'2026-12-01','2026-12-31'),
                    (@bad,@account,1,'IDTRA13073',1,false,'AcceptedByClient','QUO-FAIL',10,12,'USD',
                     'Fcl','Spot',1,1,'2026-12-01','2026-12-31');
                CREATE SEQUENCE pricing.enqueue_attempt;
                CREATE FUNCTION pricing.inject_enqueue_failure() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM pricing."RateHeaders" WHERE id=NEW."RateId" AND rate_code='QUO-FAIL') THEN
                        RAISE EXCEPTION 'test permanent rejection' USING ERRCODE = '23514';
                    END IF;
                    IF nextval('pricing.enqueue_attempt') = 1 THEN
                        RAISE EXCEPTION 'test serialization retry' USING ERRCODE = '40001';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER enqueue_fault BEFORE INSERT ON pricing."DynamicsQuoteSyncJobs"
                    FOR EACH ROW EXECUTE FUNCTION pricing.inject_enqueue_failure();
                """;
            setup.Parameters.AddWithValue("good", good);
            setup.Parameters.AddWithValue("bad", bad);
            setup.Parameters.AddWithValue("account", account);
            await setup.ExecuteNonQueryAsync();
        }

        using var transport = new BindingTransport(account);
        using var client = new HttpClient(transport) { BaseAddress = new Uri("http://operations-api/") };
        var resolver = new DynamicsOperationsBindingResolver(new Factory(client),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Operations:PricingDynamicsBinding:InternalServiceKey"] = new string('k', 40) }).Build());
        var options = new DbContextOptionsBuilder<ServiceDbContext>()
            .UseNpgsql(cs, o => o.EnableRetryOnFailure()).Options;
        async Task<int?> Enqueue(Guid id)
        {
            await using var db = new ServiceDbContext(options);
            Assert.IsTrue(db.Database.CreateExecutionStrategy().RetriesOnFailure);
            var context = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("scope", "pricing.*") }, "test"))
            };
            var result = await DynamicsQuoteDiagnosticsEndpoints.EnqueueAcceptedAsync(id, context, db,
                resolver, NullLoggerFactory.Instance, CancellationToken.None);
            return ((IStatusCodeHttpResult)result).StatusCode;
        }

        var statuses = await Task.WhenAll(Enqueue(good), Enqueue(good));
        CollectionAssert.AreEquivalent(new int?[] { 202, 200 }, statuses);
        Assert.AreEqual(2, transport.Calls, "The remote binding check must not repeat with the DB transaction.");
        Assert.AreEqual(503, await Enqueue(bad));
        await using var verify = conn.CreateCommand();
        verify.CommandText = """
            SELECT count(*) FROM pricing."DynamicsQuoteSyncJobs" WHERE "RateId"=@id AND "Status"='Pending'
            """;
        verify.Parameters.AddWithValue("id", good);
        Assert.AreEqual(1L, (long)(await verify.ExecuteScalarAsync())!);
        verify.Parameters["id"].Value = bad;
        Assert.AreEqual(0L, (long)(await verify.ExecuteScalarAsync())!);
        verify.CommandText = "SELECT last_value FROM pricing.enqueue_attempt";
        Assert.AreEqual(2L, (long)(await verify.ExecuteScalarAsync())!);
        CollectionAssert.AreEqual(new[] { "IDTRA999.13073" },
            DynamicsQuotePayloadBuilder.ParseIdtraNumbers("IDTRA13073"));
    }
}
