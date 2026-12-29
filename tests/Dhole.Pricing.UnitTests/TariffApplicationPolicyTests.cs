using System.Text.Json;
using Dhole.Pricing.Contracts.Rates.Request;
using Dhole.Pricing.Application.Features.Rates.DuplicateRate;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class TariffApplicationPolicyTests
{
    [DataTestMethod]
    [DataRow(RateType.Tariff, "TARIFARIO MAESTRO", true)]
    [DataRow(RateType.Tariff, "Cliente normal", false)]
    [DataRow(RateType.Spot, "TARIFARIO MAESTRO", false)]
    public void OnlyMasterTariffCanBeApplied(RateType type, string clientName, bool expected)
    {
        Assert.AreEqual(expected, TariffApplicationPolicy.IsMaster(type, clientName));
    }

    [TestMethod]
    public void DuplicateDates_KeepCalendarDateAndExposeInvalidInputToValidation()
    {
        var request = JsonSerializer.Deserialize<DuplicateRateRequest>(
            """{"ValidFrom":"2026-12-04","ValidTo":"2026-02-30"}""");

        Assert.IsNotNull(request);
        Assert.AreEqual(new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc), request.ValidFrom);
        Assert.AreEqual(default(DateTime), request.ValidTo);
    }
}
