using Dhole.Pricing.Api.Endpoints;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class DynamicsQuoteHistoricalReconciliationTests
{
    [TestMethod]
    public void ChangedOrUnknownOperationsBindingRequiresReconciliation()
    {
        Assert.IsTrue(DynamicsQuoteDiagnosticsEndpoints.BindingMatchesPayload("IDTRA13073", """{"idtraNumber":"IDTRA13073"}"""));
        Assert.IsTrue(DynamicsQuoteDiagnosticsEndpoints.BindingMatchesPayload("IDTRA13073", """{"idtraNumber":"IDTRA999.13073"}"""));
        Assert.IsFalse(DynamicsQuoteDiagnosticsEndpoints.BindingMatchesPayload("IDTRA13073, IDTRA13078", """{"idtraNumber":"IDTRA999.13078, IDTRA999.13073"}"""));
        Assert.IsFalse(DynamicsQuoteDiagnosticsEndpoints.BindingMatchesPayload("IDTRA13074", """{"idtraNumber":"IDTRA13073"}"""));
        Assert.IsFalse(DynamicsQuoteDiagnosticsEndpoints.BindingMatchesPayload("IDTRA13073", "{}"));
        Assert.IsFalse(DynamicsQuoteDiagnosticsEndpoints.BindingMatchesPayload(null, """{"idtraNumber":"IDTRA13073"}"""));
    }

    [TestMethod]
    public void DiscoveryDoesNotAdvertiseUnverifiedOperationalChangesAsPublishable()
    {
        Assert.IsNotNull(DynamicsQuoteDiagnosticsEndpoints.GetDiscoveryBindingBlockReason(null, true));
        Assert.IsNotNull(DynamicsQuoteDiagnosticsEndpoints.GetDiscoveryBindingBlockReason("  ", false));
        Assert.IsNotNull(DynamicsQuoteDiagnosticsEndpoints.GetDiscoveryBindingBlockReason("IDTRA13073", true));
        Assert.IsNull(DynamicsQuoteDiagnosticsEndpoints.GetDiscoveryBindingBlockReason("IDTRA999.12950", false));
    }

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
    [TestMethod]
    public void HistoricalClosureReadsOnlyAuthorityNotUnrelatedLegacyFields()
    {
        var rate = DynamicsQuoteDiagnosticsEndpoints.ParseHistoricalClosureRate(
            """{"revision_number":3,"status":"AcceptedByClient","is_deleted":false,"idtra_number":"IDTRA999.10000","total_sale_amount":null,"shipment_mode":"legacy-unknown"}""");
        Assert.AreEqual(3, rate.Revision);
        Assert.AreEqual("AcceptedByClient", rate.Status);
        Assert.IsFalse(rate.Deleted);
        Assert.AreEqual("IDTRA999.10000", rate.Idtra);
        Assert.AreEqual(rate, DynamicsQuoteDiagnosticsEndpoints.ParseHistoricalClosureRate(
            """{"RevisionNumber":3,"Status":"AcceptedByClient","IsDeleted":false,"IdtraNumber":"IDTRA999.10000"}"""));
    }

    [TestMethod]
    public void HistoricalClosureFailsClosedOnMissingAuthority()
    {
        Assert.ThrowsExactly<System.IO.InvalidDataException>(() =>
            DynamicsQuoteDiagnosticsEndpoints.ParseHistoricalClosureRate(
                """{"revision_number":3,"status":"AcceptedByClient"}"""));
        var rate = DynamicsQuoteDiagnosticsEndpoints.ParseHistoricalClosureRate(
            """{"revision_number":3,"status":"AcceptedByClient","is_deleted":true,"idtra_number":null}""");
        Assert.IsTrue(rate.Deleted);
        Assert.IsNull(rate.Idtra);
    }
}
