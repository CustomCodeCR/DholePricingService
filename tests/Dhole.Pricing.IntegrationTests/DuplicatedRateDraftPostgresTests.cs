using CustomCodeFramework.Core.Abstractions;
using CustomCodeFramework.Persistence.Abstractions;
using CustomCodeFramework.Redis.Abstractions;
using CustomCodeFramework.Redis.Caching;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Application.Features.Rates;
using Dhole.Pricing.Application.Features.Rates.ApproveRateMargin;
using Dhole.Pricing.Application.Features.Rates.CreateRate;
using Dhole.Pricing.Application.Features.Rates.DuplicateRate;
using Dhole.Pricing.Application.Features.Rates.SetRateStatus;
using Dhole.Pricing.Application.Features.Rates.UpdateRate;
using Dhole.Pricing.Application.Services;
using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Domain.Shared;
using Dhole.Pricing.Infrastructure.Cache;
using Dhole.Pricing.Infrastructure.Time;
using Dhole.Pricing.Persistence.Auditing;
using Dhole.Pricing.Persistence.DbContexts;
using Dhole.Pricing.Persistence.DependencyInjection;
using Dhole.Pricing.Persistence.Messaging;
using Dhole.Pricing.Persistence.Repositories;
using Dhole.Pricing.Persistence.Services;
using Dhole.Pricing.Workers.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Catalog = Dhole.Pricing.Domain.Shared.PricingConstants.CatalogSlugs;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
[DoNotParallelize]
public sealed class DuplicatedRateDraftPostgresTests
{
    [TestMethod]
    [DataRow(RateStatus.Open, 87, RateStatus.Open)]
    [DataRow(RateStatus.Sent, 88, RateStatus.Open)]
    [DataRow(RateStatus.AcceptedByClient, 89, RateStatus.PendingApproval)]
    [DataRow(RateStatus.Expired, 87, RateStatus.Open)]
    public async Task DuplicateCanBeEditedAndFinalizedAfterReload(
        RateStatus sourceStatus, int finalCost, RateStatus finalizedStatus)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_PRICING_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Inconclusive("Set DHOLE_TEST_PRICING_POSTGRES to a dedicated test database.");

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Postgres:ConnectionString"] = connection }).Build();
        await using var services = new ServiceCollection().AddLogging()
            .AddSingleton<IDateTimeProvider, SystemDateTimeProvider>()
            .AddScoped<ICurrentUser, WorkerCurrentUser>()
            .AddSingleton<IConfiguration>(configuration).AddPersistence(configuration).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ServiceDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS pricing.rate_quote_counter (id integer PRIMARY KEY, last_number bigint NOT NULL);
            INSERT INTO pricing.rate_quote_counter (id, last_number) VALUES (1, 0) ON CONFLICT DO NOTHING;
            """);

        var catalog = new TestCatalog();
        var agent = catalog.Add(Catalog.Agents, "AGT");
        var carrier = catalog.Add(Catalog.Carriers, "CAR");
        var pol = catalog.Add(Catalog.Pol, "CNSHA");
        var poe = catalog.Add(Catalog.Poe, "CRCAL");
        var equipment = catalog.Add(Catalog.ContainerTypes, "40HC");
        var incoterm = catalog.Add(Catalog.Incoterms, "FOB");
        var usd = catalog.Add(Catalog.Currencies, "USD");
        var today = DateTime.UtcNow.Date;
        var originalTo = sourceStatus == RateStatus.Expired ? today.AddDays(-1) : today.AddDays(30);
        var identifier = Guid.NewGuid().ToString("N").ToUpperInvariant();
        var originalCode = $"QUO-{identifier[..5]}-{identifier[5..11]}";
        var source = RateHeader.Create(originalCode, null, agent, "AGT", "AGT", carrier, "CAR", "CAR",
            pol, "CNSHA", "CNSHA", poe, "CRCAL", "CRCAL", null, null, null, equipment, "40HC", "40HC",
            incoterm, "FOB", "FOB", usd, "USD", "USD", 0, today.AddDays(-2), originalTo, 1,
            "Cliente", "IDTRA13099", originalCode, null, null, null, null, RateType.Spot, null);
        source.AddRateDetail(source.Id, null, "Flete", CostDetailType.Freight, CostType.Variable,
            ChargeBasis.PerContainer, usd, "USD", "USD", 80, 100, null, 1, null);
        source.SetAmounts(null);
        if (sourceStatus != RateStatus.Open)
            source.SetCommercialStatus(RateStatus.Sent, null, null);
        if (sourceStatus == RateStatus.AcceptedByClient)
            source.SetCommercialStatus(RateStatus.AcceptedByClient, null, null);
        if (sourceStatus == RateStatus.Expired)
            Assert.IsTrue(source.MarkExpired(today));

        db.RateHeaders.Add(source);
        await db.SaveChangesAsync();

        var rates = new RateHeaderRepository(db);
        var revisions = new RateRevisionRepository(db);
        var audit = new PricingAuditService(db);
        var cache = new RateHeaderCacheService(new EmptyCache());
        var duplicator = new DuplicateRateCommandHandler(rates, new RateCodeGenerator(db), audit, cache, unitOfWork);
        var duplicated = await db.Database.CreateExecutionStrategy().ExecuteAsync(() =>
            duplicator.HandleAsync(new(source.Id, today, today.AddDays(15), null)));
        Assert.IsTrue(duplicated.IsSuccess, duplicated.Error?.Message);
        db.ChangeTracker.Clear();

        var draft = (await rates.GetByIdWithDetailsAsync(duplicated.Value))!;
        Assert.AreNotEqual(source.Id, draft.Id);
        Assert.AreNotEqual(source.QuoNumber, draft.QuoNumber);
        Assert.AreEqual(1, draft.RevisionNumber);
        Assert.AreEqual(RateStatus.Draft, draft.Status);
        Assert.IsNull(draft.IdtraNumber);
        Assert.IsNull(draft.SentAtUtc);
        Assert.IsNull(draft.AcceptedAtUtc);
        var line = draft.RateDetails.Single();
        Assert.AreNotEqual(source.RateDetails.Single().Id, line.Id);

        var update = new UpdateRateCommand(draft.Id, agent, "AGT", "AGT", carrier, "CAR", "CAR",
            pol, "CNSHA", "CNSHA", poe, "CRCAL", "CRCAL", null, null, null, equipment, "40HC", "40HC",
            incoterm, "FOB", "FOB", usd, "USD", "USD", 0, today, today.AddDays(15), 1,
            "Cliente", null, null, draft.QuoNumber, null, null, null, null,
            [new(line.Id, null, line.Name, line.CostDetailType, line.CostType, usd, "USD", "USD",
                finalCost, 100, null, 1, line.ChargeBasis)],
            [], [new(equipment, "40HC", "40HC", 1)], RateType.Spot, ShipmentMode.Fcl,
            500, 1, 0, 100, 0, [], null, null, null, null, true,
            RateOperationType.TransitDomestic, [], 500, 500, 500, false, null)
            { ExpectedRevisionNumber = 1, UpdateReason = "Guardar borrador", ReplaceExtraDetails = true };
        var handler = new UpdateRateCommandHandler(rates, revisions, null!, null!,
            new RateExtraDetailResolver(new CostRepository(db), catalog, null!), new RateCostValidationErrors(),
            catalog, audit, cache, unitOfWork);

        var saved = await handler.HandleAsync(update with { SaveAsDraft = true });
        Assert.IsTrue(saved.IsSuccess, saved.Error?.Message);
        db.ChangeTracker.Clear();
        draft = (await rates.GetByIdWithDetailsAsync(draft.Id))!;
        Assert.AreEqual(RateStatus.Draft, draft.Status);
        Assert.AreEqual((decimal)finalCost, draft.RateDetails.Single().CostAmount);
        Assert.AreEqual(2, draft.RevisionNumber);
        Assert.IsFalse((await handler.HandleAsync(update)).IsSuccess);

        var finalize = update with { ExpectedRevisionNumber = 2, UpdateReason = "Finalizar cotización" };
        Assert.IsFalse((await handler.HandleAsync(finalize with { ClientName = "" })).IsSuccess);
        db.ChangeTracker.Clear();
        var finalized = await handler.HandleAsync(finalize);
        Assert.IsTrue(finalized.IsSuccess, finalized.Error?.Message);
        db.ChangeTracker.Clear();
        draft = (await rates.GetByIdWithDetailsAsync(draft.Id))!;
        Assert.AreEqual(finalizedStatus, draft.Status);
        Assert.AreEqual(3, draft.RevisionNumber);
        if (finalizedStatus == RateStatus.PendingApproval)
        {
            var approval = new ApproveRateMarginCommandHandler(rates, revisions, audit, cache, unitOfWork);
            Assert.IsFalse((await approval.HandleAsync(new(draft.Id, null, 2))).IsSuccess);
            Assert.IsTrue((await approval.HandleAsync(new(draft.Id, Guid.NewGuid(), 3))).IsSuccess);
            Assert.AreEqual(RateStatus.Open, draft.Status);
        }

        var status = new SetRateStatusCommandHandler(rates, audit, new IntegrationEventOutboxWriter(db), cache,
            unitOfWork, NullLogger<SetRateStatusCommandHandler>.Instance);
        Assert.IsTrue((await status.HandleAsync(new(draft.Id, RateStatus.Sent, null, null, null))).IsSuccess);
        Assert.IsTrue((await status.HandleAsync(new(draft.Id, RateStatus.AcceptedByClient, null, null, null))).IsSuccess);
        db.ChangeTracker.Clear();
        var persisted = (await rates.GetByIdWithDetailsAsync(draft.Id))!;
        Assert.AreEqual(RateStatus.AcceptedByClient, persisted.Status);
        Assert.IsNull(persisted.IdtraNumber);
        var original = (await rates.GetByIdWithDetailsAsync(source.Id))!;
        Assert.AreEqual(sourceStatus, original.Status);
        Assert.AreEqual(1, original.RevisionNumber);
        Assert.AreEqual(source.IdtraNumber, original.IdtraNumber);
        Assert.AreEqual(80m, original.TotalCostAmount);
    }

    [TestMethod]
    [DataRow(ShipmentMode.AirConsol, RateOperationType.Import)]
    [DataRow(ShipmentMode.Air, RateOperationType.Export)]
    public async Task AirRateCanBeCreatedDuplicatedAndEditedWithoutEquipment(
        ShipmentMode mode, RateOperationType operation)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_PRICING_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Inconclusive("Set DHOLE_TEST_PRICING_POSTGRES to a dedicated test database.");

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Postgres:ConnectionString"] = connection }).Build();
        await using var services = new ServiceCollection().AddLogging()
            .AddSingleton<IDateTimeProvider, SystemDateTimeProvider>()
            .AddScoped<ICurrentUser, WorkerCurrentUser>()
            .AddSingleton<IConfiguration>(configuration).AddPersistence(configuration).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ServiceDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS pricing.rate_quote_counter (id integer PRIMARY KEY, last_number bigint NOT NULL);
            INSERT INTO pricing.rate_quote_counter (id, last_number) VALUES (1, 0) ON CONFLICT DO NOTHING;
            """);

        var catalog = new TestCatalog();
        var agent = catalog.Add(Catalog.Agents, "AGT");
        var pol = catalog.Add(Catalog.Pol, operation == RateOperationType.Import ? "MIA" : "SJO");
        var poe = catalog.Add(Catalog.Poe, operation == RateOperationType.Import ? "SJO" : "MIA");
        var incoterm = catalog.Add(Catalog.Incoterms, "DAP");
        var usd = catalog.Add(Catalog.Currencies, "USD");
        var today = DateTime.UtcNow.Date;
        var rates = new RateHeaderRepository(db);
        var codes = new RateCodeGenerator(db);
        var audit = new PricingAuditService(db);
        var cache = new RateHeaderCacheService(new EmptyCache());
        var resolver = new RateExtraDetailResolver(new CostRepository(db), catalog, null!);
        var creator = new CreateRateCommandHandler(rates, null!, codes, resolver, new RateCostValidationErrors(),
            catalog, new LocalExchangeRate(), audit, cache, null!, unitOfWork);
        var command = new CreateRateCommand(null, agent, "AGT", "AGT", null, null, null,
            pol, "", "", poe, "", "", null, null, null, Guid.Empty, "", "",
            incoterm, "DAP", "DAP", usd, "USD", "USD", 8, today, today.AddDays(10), 0,
            "Cliente aéreo", null, null, null, null, null, null, "3 días",
            [new(null, "Flete aéreo", CostDetailType.Freight, CostType.Variable, usd, "USD", "USD",
                1, 2, null, 100, ChargeBasis.PerKg),
             new(null, "Muellaje en destino", CostDetailType.Freight, CostType.Variable, usd, "USD", "USD",
                10, 20, null, 1, ChargeBasis.PerShipment)],
            [], RateType.Spot, mode, 167, 2, 0, 100, 0.5m, [], null, null, null, null,
            500, 500, 500, false, operation, [], false, false, null)
            { CarrierRoute = "MIA – PTY – SJO", CarrierComments = "Conexión aérea" };
        var wrongEquipment = catalog.Add(Catalog.ContainerTypes, "40HC");
        var invalid = await creator.HandleAsync(command with { ContainerTypeId = wrongEquipment });
        Assert.IsFalse(invalid.IsSuccess);
        var created = await db.Database.CreateExecutionStrategy().ExecuteAsync(() => creator.HandleAsync(command));
        Assert.IsTrue(created.IsSuccess, created.Error?.Message);
        db.ChangeTracker.Clear();
        var original = (await rates.GetByIdWithDetailsAsync(created.Value))!;
        Assert.AreEqual(0, original.FreeDays);
        Assert.AreEqual(0, original.ToDto().ContainerQuantity);
        Assert.AreEqual(0, original.RateContainers.Count);
        Assert.AreEqual(100m, original.TotalCostAmount);
        Assert.AreEqual(200m, original.TotalSaleAmount);
        Assert.AreEqual(operation, original.OperationType);

        var duplicator = new DuplicateRateCommandHandler(rates, codes, audit, cache, unitOfWork);
        var duplicated = await db.Database.CreateExecutionStrategy().ExecuteAsync(() =>
            duplicator.HandleAsync(new(original.Id, today, today.AddDays(15), null)));
        Assert.IsTrue(duplicated.IsSuccess, duplicated.Error?.Message);
        db.ChangeTracker.Clear();
        var draft = (await rates.GetByIdWithDetailsAsync(duplicated.Value))!;
        var line = draft.RateDetails.Single();
        var update = new UpdateRateCommand(draft.Id, agent, "AGT", "AGT", Guid.NewGuid(), "Naviera", "OLD",
            pol, "", "", poe, "", "", null, null, null, Guid.Empty, "", "",
            incoterm, "DAP", "DAP", usd, "USD", "USD", 9, today, today.AddDays(15), 0,
            "Cliente aéreo", null, null, draft.QuoNumber, null, null, null, "4 días",
            [new(line.Id, null, line.Name, line.CostDetailType, line.CostType, usd, "USD", "USD",
                1, 3, null, 100, ChargeBasis.PerKg)], [], [], RateType.Spot, mode, 167, 2, 0, 100, 0.5m,
            [], null, null, null, null, true, operation, [], 500, 500, 500, false, null)
            { ExpectedRevisionNumber = 1, UpdateReason = "Editar tarifa aérea", ReplaceExtraDetails = true,
                CarrierRoute = "MIA – SJO", CarrierComments = "Vuelo directo" };
        var handler = new UpdateRateCommandHandler(rates, new RateRevisionRepository(db), null!, null!,
            resolver, new RateCostValidationErrors(), catalog, audit, cache, unitOfWork);
        var saved = await handler.HandleAsync(update with { SaveAsDraft = true });
        Assert.IsTrue(saved.IsSuccess, saved.Error?.Message);
        db.ChangeTracker.Clear();
        var persisted = (await rates.GetByIdWithDetailsAsync(draft.Id))!;
        Assert.AreEqual(2, persisted.RevisionNumber);
        Assert.AreEqual(ShipmentMode.AirConsol, persisted.ShipmentMode);
        Assert.AreEqual(AirCarrierPolicy.Id, persisted.CarrierId);
        Assert.AreEqual(0, persisted.FreeDays);
        Assert.AreEqual(0, persisted.ToDto().ContainerQuantity);
        Assert.AreEqual("MIA – SJO", persisted.CarrierRoute);
        Assert.AreEqual("Vuelo directo", persisted.CarrierComments);
        Assert.AreEqual(100m, persisted.TotalCostAmount);
        Assert.AreEqual(300m, persisted.TotalSaleAmount);
        Assert.AreEqual(200m, (await rates.GetByIdWithDetailsAsync(original.Id))!.TotalSaleAmount);
    }

    private sealed class LocalExchangeRate : IPricingExchangeRateProvider
    {
        public Task<PricingExchangeRateSnapshot?> GetUsdCrcAsync(CancellationToken token = default) =>
            Task.FromResult<PricingExchangeRateSnapshot?>(new(500, 500, DateTime.UtcNow.Date, DateTime.UtcNow, "Test"));

        public Task<PricingEuroExchangeRateSnapshot?> GetEurUsdAsync(CancellationToken token = default) =>
            Task.FromResult<PricingEuroExchangeRateSnapshot?>(null);
    }

    private sealed class TestCatalog : IPricingConfigCatalogClient
    {
        private readonly Dictionary<Guid, PricingConfigCatalogItem> items = [];

        public Guid Add(string group, string code)
        {
            var id = Guid.NewGuid();
            items.Add(id, new(id, group, code, code, code, null, null));
            return id;
        }

        public Task<PricingConfigCatalogItem?> GetActiveByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(items.GetValueOrDefault(id));
        public Task<PricingConfigCatalogItem?> GetActiveByCodeAsync(string group, string code, CancellationToken ct = default)
            => Task.FromResult(items.Values.FirstOrDefault(item => item.CatalogGroupSlug == group && item.Code == code));
        public Task<IReadOnlyCollection<PricingConfigCatalogItem>> GetActiveByGroupAsync(string group, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyCollection<PricingConfigCatalogItem>>(items.Values.Where(item => item.CatalogGroupSlug == group).ToArray());
    }

    private sealed class EmptyCache : ICacheService
    {
        public Task<T?> GetAsync<T>(string key, CancellationToken ct = default) => Task.FromResult(default(T));
        public Task SetAsync<T>(string key, T value, CacheEntryOptions? options = null, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<T?> GetOrSetAsync<T>(string key, Func<CancellationToken, Task<T?>> factory, CacheEntryOptions? options = null, CancellationToken ct = default)
            => factory(ct);
        public Task RemoveAsync(string key, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => Task.FromResult(false);
    }
}
