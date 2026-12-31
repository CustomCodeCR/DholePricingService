using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Pricing.Application.Features.Rates.SetRateStatus;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class AcceptanceRecoveryRetryTests
{
    private static readonly DateTime Last = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    [TestMethod]
    public void FirstReplayIsImmediateButPendingReplayIsNeverDuplicated()
    {
        Assert.IsTrue(AcceptanceRecoveryRetry.ShouldReplay(false, 0, Last, Last));
        Assert.IsFalse(AcceptanceRecoveryRetry.ShouldReplay(true, 1, Last, Last.AddDays(1)));
    }

    [TestMethod]
    [DataRow(1, 5)]
    [DataRow(2, 10)]
    [DataRow(3, 20)]
    [DataRow(4, 40)]
    [DataRow(5, 60)]
    [DataRow(100, 60)]
    public void UnconfirmedCompletedOrFailedReplayRemainsRecoverable(int attempts, int minutes)
    {
        Assert.IsFalse(AcceptanceRecoveryRetry.ShouldReplay(false, attempts, Last, Last.AddMinutes(minutes).AddSeconds(-1)));
        Assert.IsTrue(AcceptanceRecoveryRetry.ShouldReplay(false, attempts, Last, Last.AddMinutes(minutes)));
    }
    [TestMethod]
    public void ReconstructionRequiresMatchingCommittedAcceptanceAudit()
    {
        var actor = Guid.NewGuid();
        var snapshot = JsonNode.Parse("""{"status":"AcceptedByClient","acceptedAtUtc":"2026-12-18T12:00:00.123456Z","revisionNumber":1,"poeCode":"PABLB"}""")!;
        string Audit(string prior, int revision, string entry = "PABLB") => JsonSerializer.Serialize(new
        {
            sourceService = "DholePricingService", userId = actor,
            beforeJson = JsonSerializer.Serialize(new { status = prior }),
            afterJson = JsonSerializer.Serialize(new { status = "AcceptedByClient", acceptedAtUtc = "2026-12-18T12:00:00.1234567Z", revisionNumber = revision, poeCode = entry })
        });
        Assert.AreEqual(actor, AcceptanceRecoveryEvidence.ReconstructionActor(Audit("Sent", 1), snapshot));
        Assert.IsNull(AcceptanceRecoveryEvidence.ReconstructionActor(Audit("Sent", 2), snapshot));
        Assert.IsNull(AcceptanceRecoveryEvidence.ReconstructionActor(Audit("Sent", 1, "PACTB"), snapshot));
        Assert.IsNull(AcceptanceRecoveryEvidence.ReconstructionActor(Audit("AcceptedByClient", 1), snapshot));
    }
}
