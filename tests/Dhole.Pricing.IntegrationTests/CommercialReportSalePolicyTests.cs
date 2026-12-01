using Dhole.Pricing.Api.Services;
using Dhole.Pricing.Domain.Rates.Enums;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class CommercialReportSalePolicyTests
{
    private static readonly DateTime Original = new(2026, 10, 20, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = Original.AddDays(20);

    [DataTestMethod]
    [DataRow(RateStatus.Open)]
    [DataRow(RateStatus.Expired)]
    [DataRow(RateStatus.Sent)]
    [DataRow(RateStatus.PendingApproval)]
    [DataRow(RateStatus.RequestedByClient)]
    [DataRow(RateStatus.RejectedByManagement)]
    public void HistoricalAcceptanceKeepsRevisionInSales(RateStatus status)
    {
        var date = CommercialReportSalePolicy.ResolveDate(null, Original);
        Assert.AreEqual("AcceptedByClient", CommercialReportSalePolicy.ResolveStatus(status, false, date));
        Assert.AreEqual(Original, date);
    }

    [DataTestMethod]
    [DataRow(RateStatus.Cancelled)]
    [DataRow(RateStatus.RejectedByClient)]
    [DataRow(RateStatus.Closed)]
    [DataRow(RateStatus.QUOVinculada)]
    public void HistoricalAcceptanceCannotResurrectWithdrawnOrLinkedSale(RateStatus status)
    {
        Assert.AreNotEqual("AcceptedByClient", CommercialReportSalePolicy.ResolveStatus(status, true, Original));
    }

    [TestMethod]
    public void OrdinaryQuoteWithoutAcceptanceIsNotASale()
    {
        Assert.IsNull(CommercialReportSalePolicy.ResolveStatus(RateStatus.Open, false, null));
        Assert.IsNull(CommercialReportSalePolicy.ResolveStatus(RateStatus.Expired, false, null));
        Assert.AreEqual("Sent", CommercialReportSalePolicy.ResolveStatus(RateStatus.Sent, false, null));
        Assert.AreEqual("AcceptedByClient", CommercialReportSalePolicy.ResolveStatus(RateStatus.AcceptedByClient, false, null));
        Assert.AreEqual("AcceptedByClient", CommercialReportSalePolicy.ResolveStatus(RateStatus.PendingApproval, true, null));
    }

    [TestMethod]
    public void OriginalDateWinsAndMissingDateIsNotInvented()
    {
        Assert.AreEqual(Original, CommercialReportSalePolicy.ResolveDate(Later, Original));
        Assert.AreEqual(Original, CommercialReportSalePolicy.ResolveDate(Original, Later));
        Assert.AreEqual(Original, CommercialReportSalePolicy.ResolveDate(null, Original));
        Assert.IsNull(CommercialReportSalePolicy.ResolveDate(null, null));
    }

    [TestMethod]
    public void ReadsOffsetAwareHistoricalEventAndRejectsInvalidPayloads()
    {
        var id = Guid.NewGuid();
        var payload = System.Text.Json.JsonSerializer.Serialize(new { rateId = id, occurredAt = "2020-10-20T06:00:00-06:00" });
        Assert.IsTrue(CommercialReportSalePolicy.TryReadAcceptance(payload, out var actualId, out var date));
        Assert.AreEqual(id, actualId);
        Assert.AreEqual(new DateTime(2020, 10, 20, 12, 0, 0, DateTimeKind.Utc), date);
        foreach (var invalid in new[] { "[]", "null", "{", "{\"rateId\":123}", "{\"rateId\":\"" + id + "\",\"occurredAt\":\"2020-10-20T06:00:00\"}" })
            Assert.IsFalse(CommercialReportSalePolicy.TryReadAcceptance(invalid, out _, out _));
    }

    [TestMethod]
    public void BothDurableAcceptanceContractsResolveTheSameSaleWithoutUsingReplayTime()
    {
        var id = Guid.NewGuid();
        var snapshot = System.Text.Json.JsonSerializer.Serialize(new
        {
            rateId = id, acceptedOptionId = id,
            acceptedAtUtc = "2020-10-20T06:00:00-06:00",
            occurredAt = "2020-11-21T00:00:00Z"
        });
        Assert.IsTrue(CommercialReportSalePolicy.TryReadAcceptance(
            CommercialReportSalePolicy.QuoteAcceptanceEvent, snapshot, out var actual, out var date));
        Assert.AreEqual(id, actual);
        Assert.AreEqual(new DateTime(2020, 10, 20, 12, 0, 0, DateTimeKind.Utc), date);
        Assert.IsFalse(CommercialReportSalePolicy.TryReadAcceptance(
            "pricing.quote.linked.v1", snapshot, out _, out _));
        var missing = System.Text.Json.JsonSerializer.Serialize(new { rateId = id, acceptedAtUtc = (string?)null });
        Assert.IsFalse(CommercialReportSalePolicy.TryReadAcceptance(
            CommercialReportSalePolicy.QuoteAcceptanceEvent, missing, out _, out _));
    }

    [TestMethod]
    public void CommercialReportKeepsAllEightRevisionsAlongside202AcceptedQuotes()
    {
        var active = Enumerable.Repeat(RateStatus.AcceptedByClient, 202);
        var revisions = new[] { RateStatus.Expired, RateStatus.Expired, RateStatus.Open,
            RateStatus.Sent, RateStatus.Expired, RateStatus.Open, RateStatus.Expired, RateStatus.PendingApproval };
        var report = active.Concat(revisions).Select(status =>
            CommercialReportSalePolicy.ResolveStatus(status, false,
                CommercialReportSalePolicy.ResolveDate(null, Original)));
        Assert.AreEqual(210, report.Count(status => status == "AcceptedByClient"));
        Assert.AreNotEqual("AcceptedByClient",
            CommercialReportSalePolicy.ResolveStatus(RateStatus.Cancelled, false, Original));
    }
}
