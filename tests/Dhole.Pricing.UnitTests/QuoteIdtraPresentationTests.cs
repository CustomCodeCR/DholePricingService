using Dhole.Pricing.Domain.Rates;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class QuoteIdtraPresentationTests
{
    [TestMethod]
    [DataRow(false, null, "IDTRA13044", "IDTRA999.13114", "IDTRA999.13044")]
    [DataRow(true, "IDTRA13114", "IDTRA13044", "IDTRA999.13044", "IDTRA999.13114")]
    [DataRow(true, null, null, "IDTRA999.13044", null)]
    [DataRow(false, null, null, "IDTRA13112", "IDTRA999.13112")]
    [DataRow(false, null, "IDTRA13112, IDTRA999.13112, 13044", null, "IDTRA999.13112, IDTRA999.13044")]
    [DataRow(false, null, null, "Pendiente", null)]
    public void UsesCurrentOperationalIdentityWithoutDuplicatingAliases(bool overridden, string? current, string? confirmed, string? historical, string? expected)
        => Assert.AreEqual(expected, QuoteIdtraPresentation.Resolve(overridden, current, confirmed, historical));
}
