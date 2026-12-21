using Dhole.Pricing.Application.Abstractions.Repositories;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Persistence.DbContexts;
using Dhole.Pricing.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class RateCommercialOrderingTests
{
    [TestMethod]
    [DataRow(null, "created_at_utc", "DESC")]
    [DataRow(RateStatus.PendingApproval, "commercial_status_changed_at_utc", "")]
    [DataRow(RateStatus.Open, "created_at_utc", "DESC")]
    [DataRow(RateStatus.Sent, "sent_at_utc", "DESC")]
    [DataRow(RateStatus.Expired, "valid_to", "DESC")]
    [DataRow(RateStatus.AcceptedByClient, "accepted_at_utc", "DESC")]
    [DataRow(RateStatus.RejectedByClient, "closed_at_utc", "DESC")]
    [DataRow(RateStatus.QUOVinculada, "commercial_status_changed_at_utc", "DESC")]
    [DataRow(RateStatus.Cancelled, "closed_at_utc", "DESC")]
    public void DefaultOrderingTranslatesBeforePagination(RateStatus? status, string field, string direction)
    {
        using var db = new ServiceDbContext(new DbContextOptionsBuilder<ServiceDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused").Options);
        var sql = RateCommercialOrdering.Apply(db.RateHeaders, status, null).Skip(10).Take(10).ToQueryString();
        var order = sql[sql.IndexOf("ORDER BY", StringComparison.Ordinal)..];
        StringAssert.Contains(order, field);
        StringAssert.Contains(order, ".id");
        StringAssert.Contains(order, "LIMIT");
        if (direction.Length > 0) StringAssert.Contains(order, direction);
        Assert.IsFalse(order.Contains("idtra", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(order.Contains("updated_at_utc", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void ReapprovalAndManualSortAreExplicitAndStable()
    {
        using var db = new ServiceDbContext(new DbContextOptionsBuilder<ServiceDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused").Options);
        var filters = new RateMultiSelectFilters([], [], [], [], [], [], [], [], true);
        var reapproval = RateCommercialOrdering.Apply(db.RateHeaders, null, filters).ToQueryString().Split("ORDER BY")[1];
        StringAssert.Contains(reapproval, "reapproval_requested_at_utc");
        Assert.IsFalse(reapproval.Contains("DESC"));
        var manual = RateCommercialOrdering.Apply(db.RateHeaders, null, filters with { SortBy = "validity", SortDescending = true })
            .ToQueryString().Split("ORDER BY")[1];
        StringAssert.Contains(manual, "valid_to");
        StringAssert.Contains(manual, "DESC");
        StringAssert.Contains(manual, ".id");
    }
}
