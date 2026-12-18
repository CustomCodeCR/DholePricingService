using System.Text.Json;
using Dhole.Pricing.Application.Features.Rates.SetRateStatus;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class AcceptanceRecoveryEvidenceTests
{
    private static readonly Guid RateId = Guid.NewGuid();
    private static readonly Guid QuoteId = Guid.NewGuid();
    private static readonly Guid ActorId = Guid.NewGuid();
    private static readonly Guid AccountId = Guid.NewGuid();
    private const string Quo = "QUO-00000-000979";
    private static readonly DateTime PersistedAt = new DateTime(2026, 12, 17, 18, 0, 0, DateTimeKind.Utc).AddTicks(1234560);

    private static JsonElement Evidence(DateTime date, int revision = 2,
        Guid? actor = null, string number = Quo, Guid? quote = null, Guid? account = null)
        => JsonSerializer.SerializeToElement(new
        {
            rateId = RateId,
            quoteId = quote ?? QuoteId,
            acceptedOptionId = RateId,
            acceptedByUserId = actor ?? ActorId,
            quoteNumber = number,
            commercialRevision = revision,
            acceptedAtUtc = date,
            crmAccountId = account ?? AccountId,
        });

    private static string? Validate(JsonElement evidence)
        => AcceptanceRecoveryEvidence.Mismatch(evidence, RateId, QuoteId, Quo, 2, PersistedAt, AccountId);

    [TestMethod]
    [DataRow(0)]
    [DataRow(7)]
    [DataRow(-4)]
    public void DurableTimestampMatchesPostgresMicrosecondPrecision(int ticks)
        => Assert.IsNull(Validate(Evidence(PersistedAt.AddTicks(ticks))));

    [TestMethod]
    [DataRow(10)]
    [DataRow(-10)]
    [DataRow(10_000_000)]
    public void DifferentActualAcceptanceTimestampRemainsRejected(int ticks)
        => Assert.AreEqual("acceptedAtUtc", Validate(Evidence(PersistedAt.AddTicks(ticks))));

    [TestMethod]
    public void RevisionActorQuoteAndAccountMustRemainVerified()
    {
        Assert.AreEqual("commercialRevision", Validate(Evidence(PersistedAt, revision: 1)));
        Assert.AreEqual("acceptedByUserId", Validate(Evidence(PersistedAt, actor: Guid.Empty)));
        Assert.AreEqual("quoteNumber", Validate(Evidence(PersistedAt, number: "OTHER")));
        Assert.AreEqual("quoteId", Validate(Evidence(PersistedAt, quote: Guid.NewGuid())));
        Assert.AreEqual("crmAccountId", Validate(Evidence(PersistedAt, account: Guid.NewGuid())));
    }

    [TestMethod]
    public void MissingTimezoneCannotBeUsedForReplay()
        => Assert.AreEqual("acceptedAtUtc", Validate(Evidence(DateTime.SpecifyKind(PersistedAt, DateTimeKind.Unspecified))));
}
