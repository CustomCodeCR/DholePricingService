using Dhole.Pricing.Api.Endpoints;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class DynamicsQuoteHistoricalReconciliationTests
{
    [TestMethod]
    public void ExplicitHistoricalRevisionKeepsItsOwnLedgerIdentity()
    {
        Assert.IsTrue(DynamicsQuoteDiagnosticsEndpoints.TrySelectReconciliationRevision(
            3, true, 1, "2", out var target));
        Assert.AreEqual(2, target);
    }

    [TestMethod]
    public void LegacyRouteStillTargetsCurrentRevision()
    {
        Assert.IsTrue(DynamicsQuoteDiagnosticsEndpoints.TrySelectReconciliationRevision(
            3, false, 1, "2", out var target));
        Assert.AreEqual(3, target);
    }

    [TestMethod]
    public void ExplicitRouteRejectsMissingInvalidFutureOrDuplicateRevision()
    {
        Assert.IsFalse(DynamicsQuoteDiagnosticsEndpoints.TrySelectReconciliationRevision(
            3, true, 0, null, out _));
        Assert.IsFalse(DynamicsQuoteDiagnosticsEndpoints.TrySelectReconciliationRevision(
            3, true, 1, "4", out _));
        Assert.IsFalse(DynamicsQuoteDiagnosticsEndpoints.TrySelectReconciliationRevision(
            3, true, 1, "0", out _));
        Assert.IsFalse(DynamicsQuoteDiagnosticsEndpoints.TrySelectReconciliationRevision(
            3, true, 1, "bad", out _));
        Assert.IsFalse(DynamicsQuoteDiagnosticsEndpoints.TrySelectReconciliationRevision(
            3, true, 2, "2", out _));
    }
    [TestMethod]
    public void OnlyOlderAcceptedAttentionJobCanClose()
    {
        Assert.IsTrue(DynamicsQuoteDiagnosticsEndpoints.CanCloseSuperseded(3, 2, "AcceptedByClient", "NeedsAttention", 0));
        Assert.IsFalse(DynamicsQuoteDiagnosticsEndpoints.CanCloseSuperseded(3, 3, "AcceptedByClient", "NeedsAttention", 0));
        Assert.IsFalse(DynamicsQuoteDiagnosticsEndpoints.CanCloseSuperseded(3, 2, "Open", "NeedsAttention", 0));
        Assert.IsFalse(DynamicsQuoteDiagnosticsEndpoints.CanCloseSuperseded(3, 2, "AcceptedByClient", "Processing", 0));
        Assert.IsFalse(DynamicsQuoteDiagnosticsEndpoints.CanCloseSuperseded(3, 2, "AcceptedByClient", "NeedsAttention", 3));
    }

    [TestMethod]
    public void ClosingRequiresExactReadOnlyConnectorProof()
    {
        using var confirmed = System.Text.Json.JsonDocument.Parse("""{"eligible":true,"noPostExecuted":true,"nextAttempt":1,"code":"confirmed_header_rejected"}""");
        Assert.IsTrue(DynamicsQuoteDiagnosticsEndpoints.IsNoEffectProof(confirmed.RootElement, 1));
        Assert.IsFalse(DynamicsQuoteDiagnosticsEndpoints.IsNoEffectProof(confirmed.RootElement, 2));
        using var uncertain = System.Text.Json.JsonDocument.Parse("""{"eligible":false,"noPostExecuted":true,"nextAttempt":1,"code":"recovery_not_safe"}""");
        Assert.IsFalse(DynamicsQuoteDiagnosticsEndpoints.IsNoEffectProof(uncertain.RootElement, 1));
        using var missing = System.Text.Json.JsonDocument.Parse("""{"eligible":true,"nextAttempt":1,"code":"confirmed_header_rejected"}""");
        Assert.IsFalse(DynamicsQuoteDiagnosticsEndpoints.IsNoEffectProof(missing.RootElement, 1));
    }
}
