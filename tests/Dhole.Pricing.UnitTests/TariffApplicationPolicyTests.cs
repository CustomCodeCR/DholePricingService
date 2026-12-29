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
}
