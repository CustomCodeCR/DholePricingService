using Dhole.Pricing.Application.Features.Rates;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class AirCarrierPersistenceTests
{
    [TestMethod]
    public async Task BothAirAliasesPersistRequiredSnapshotWithZeroFreeDaysAndPreserveFreightOnEdit()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_PRICING_AIR_TEST_DB");
        if (string.IsNullOrWhiteSpace(connection))
        {
            Assert.Inconclusive("Dedicated Pricing PostgreSQL CI database is not configured.");
            return;
        }
        Assert.AreEqual("pricing_air_carrier_test", new NpgsqlConnectionStringBuilder(connection).Database);
        var options = new DbContextOptionsBuilder<ServiceDbContext>().UseNpgsql(connection).Options;
        await using var db = new ServiceDbContext(options);
        await db.Database.EnsureCreatedAsync();
        foreach (var mode in new[] { ShipmentMode.Air, ShipmentMode.AirConsol })
        foreach (var legacyCarrier in new[] { false, true })
        {
            var now = DateTime.UtcNow.Date;
            var code = Guid.NewGuid().ToString("N").ToUpperInvariant();
            var initialCarrierId = legacyCarrier ? Guid.NewGuid() : AirCarrierPolicy.Id;
            var rate = RateHeader.Create($"QUO-{code[..5]}-{code[5..11]}",
                null, Guid.NewGuid(), "Agente", "AGT",
                initialCarrierId, legacyCarrier ? "Legacy carrier" : AirCarrierPolicy.Name,
                legacyCarrier ? "OLD" : AirCarrierPolicy.Code,
                Guid.NewGuid(), "Miami", "MIA", Guid.NewGuid(), "Tocumen", "PTY",
                null, null, null, Guid.NewGuid(), "Aéreo", "AIR",
                null, null, null, Guid.NewGuid(), "Dólar", "USD",
                0, now, now.AddDays(7), 1, "Fixture aérea", null, null,
                null, null, null, null, RateType.Spot, null);
            rate.ConfigureShipment(mode, 1, 0, 100m, 1m, 167m, null, null);
            rate.AddRateDetail(rate.Id, null, "Flete internacional", CostDetailType.Freight,
                CostType.Variable, rate.CurrencyId, rate.CurrencyName, rate.CurrencyCode,
                100m, 125m, null, 1, null);
            rate.SetAmounts(updatedBy: null);
            db.RateHeaders.Add(rate);
            await db.SaveChangesAsync();
            var id = rate.Id;
            db.ChangeTracker.Clear();
            var saved = await db.RateHeaders.Include(r => r.RateDetails).SingleAsync(r => r.Id == id);
            Assert.AreEqual(initialCarrierId, saved.CarrierId);
            Assert.AreEqual(ShipmentMode.AirConsol, saved.ShipmentMode);
            Assert.AreEqual(0, saved.FreeDays);
            var freightId = saved.RateDetails.Single().Id;
            // Read, edit, save, then read from PostgreSQL again.
            saved.Update(saved.AgentId!.Value, saved.AgentName!, saved.AgentCode!,
                AirCarrierPolicy.Id, AirCarrierPolicy.Name, AirCarrierPolicy.Code,
                saved.PolId, saved.PolName, saved.PolCode, saved.PoeId, saved.PoeName, saved.PoeCode,
                saved.PodId, saved.PodName, saved.PodCode, saved.ContainerTypeId, saved.ContainerTypeName,
                saved.ContainerTypeCode, saved.IncotermId, saved.IncotermName, saved.IncotermCode,
                saved.CurrencyId, saved.CurrencyName, saved.CurrencyCode, 0, now, now.AddDays(14),
                saved.ContainerQuantity, saved.ClientName, saved.IdtraNumber, saved.QuoNumber,
                saved.Includes, saved.SubjectTo, saved.Excludes, saved.TransitTime, saved.RateType, null);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var reread = await db.RateHeaders.Include(r => r.RateDetails).SingleAsync(r => r.Id == id);
            Assert.AreEqual(AirCarrierPolicy.Id, reread.CarrierId);
            Assert.AreEqual(AirCarrierPolicy.Name, reread.CarrierName);
            Assert.AreEqual(AirCarrierPolicy.Code, reread.CarrierCode);
            Assert.AreEqual(0, reread.FreeDays);
            Assert.AreEqual(freightId, reread.RateDetails.Single().Id);
            Assert.AreEqual(100m, reread.RateDetails.Single().CostAmount);
            Assert.AreEqual(125m, reread.RateDetails.Single().SaleAmount);
            Assert.AreEqual(now.AddDays(14), reread.ValidTo);
        }
    }
}
