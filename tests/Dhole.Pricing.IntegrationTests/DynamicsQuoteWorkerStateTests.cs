using Dhole.Pricing.Api.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class DynamicsQuoteWorkerStateTests
{
    [TestMethod]
    public void DefaultRouteUsesEnvironmentLocalGatewayNotPublicProduction()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        Assert.AreEqual("http://api-gateway:8080/api/dynamics-connector/keyed/templates/crear_oferta",
            DynamicsQuoteEndpoint.Template(config));
    }

    [TestMethod]
    public void ExplicitConnectorRoutePreservesPrefix()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationManager();
        config["DynamicsQuoteSync:BaseUrl"] = "http://dynamics-api:8080/api/v1/";
        Assert.AreEqual("http://dynamics-api:8080/api/v1/keyed/templates/crear_oferta",
            DynamicsQuoteEndpoint.Template(config));
    }

    [TestMethod]
    public void InvalidConnectorRouteCannotSendCredentials()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationManager();
        config["DynamicsQuoteSync:BaseUrl"] = "http://user:secret@host/api?key=bad";
        Assert.ThrowsExactly<InvalidOperationException>(() => DynamicsQuoteEndpoint.Template(config));
    }

    [TestMethod]
    public void OnlyExactAdminRecoveryMarkerCanAuthorizeSingleLineAdoption()
    {
        var rateId = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
        var json = System.Text.Json.JsonSerializer.Serialize(new {
            adoptSingleUnmanagedLine = true,
            rateId = rateId.ToString("D"),
            revisionNumber = 3
        });
        Assert.IsTrue(DynamicsQuoteDeliveryWorker.IsAuthorizedSingleLineAdoption(json, rateId, 3));
        Assert.IsFalse(DynamicsQuoteDeliveryWorker.IsAuthorizedSingleLineAdoption(json, rateId, 4));
        Assert.IsFalse(DynamicsQuoteDeliveryWorker.IsAuthorizedSingleLineAdoption(json, Guid.NewGuid(), 3));
        Assert.IsFalse(DynamicsQuoteDeliveryWorker.IsAuthorizedSingleLineAdoption("{}", rateId, 3));
        Assert.IsFalse(DynamicsQuoteDeliveryWorker.IsAuthorizedSingleLineAdoption("{invalid", rateId, 3));
        Assert.IsFalse(DynamicsQuoteDeliveryWorker.IsAuthorizedSingleLineAdoption(null, rateId, 3));
    }

    [TestMethod]
    public void StartsUnreadyAndNeverAssumesTheWorkerIsRunning()
    {
        var state = new DynamicsQuoteWorkerState();
        var snapshot = state.Snapshot();
        Assert.IsFalse(snapshot.Ready);
        Assert.AreEqual("DYNAMICS_WORKER_NOT_STARTED", snapshot.Code);
        Assert.IsNull(snapshot.LastHeartbeatUtc);
    }

    [TestMethod]
    public void PreservesTheBlockReasonAndResumesOnlyAfterReadyProbe()
    {
        var state = new DynamicsQuoteWorkerState();
        state.Report(false, "quote_grants_incomplete");
        Assert.IsFalse(state.Snapshot().Ready);
        Assert.AreEqual("quote_grants_incomplete", state.Snapshot().Code);

        state.Heartbeat();
        state.Report(true, "DYNAMICS_QUOTE_WRITES_READY");
        Assert.IsTrue(state.Snapshot().Ready);
        Assert.AreEqual("DYNAMICS_QUOTE_WRITES_READY", state.Snapshot().Code);
        Assert.IsNotNull(state.Snapshot().LastHeartbeatUtc);
    }

    [TestMethod]
    public void MissingKeyIsReportedWithoutMarkingJobsAsAttempted()
    {
        var state = new DynamicsQuoteWorkerState();
        state.Report(false, "DYNAMICS_API_KEY_MISSING");
        Assert.IsFalse(state.Snapshot().Ready);
        Assert.AreEqual("DYNAMICS_API_KEY_MISSING", state.Snapshot().Code);
    }
}
