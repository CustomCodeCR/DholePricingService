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
}
