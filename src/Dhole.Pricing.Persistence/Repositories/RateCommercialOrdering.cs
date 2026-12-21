using Dhole.Pricing.Application.Abstractions.Repositories;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.Persistence.Repositories;

/// <summary>Commercial ordering before pagination. Historical missing dates use creation,
/// never mutable technical timestamps or IDTRA state.</summary>
public static class RateCommercialOrdering
{
    public static IOrderedQueryable<RateHeader> Apply(IQueryable<RateHeader> query,
        RateStatus? status, RateMultiSelectFilters? filters)
    {
        var descending = filters?.SortDescending == true;
        IOrderedQueryable<RateHeader>? order = filters?.SortBy switch
        {
            "quote" => descending ? query.OrderByDescending(x => x.QuoNumber ?? x.RateCode) : query.OrderBy(x => x.QuoNumber ?? x.RateCode),
            "client" => descending ? query.OrderByDescending(x => x.ClientName) : query.OrderBy(x => x.ClientName),
            "route" => descending ? query.OrderByDescending(x => x.PolName) : query.OrderBy(x => x.PolName),
            "sale" => descending ? query.OrderByDescending(x => x.TotalSaleUsd) : query.OrderBy(x => x.TotalSaleUsd),
            "validity" => descending ? query.OrderByDescending(x => x.ValidTo) : query.OrderBy(x => x.ValidTo),
            "status" => descending ? query.OrderByDescending(x => x.Status) : query.OrderBy(x => x.Status),
            _ => null
        };
        if (order is not null) return order.ThenBy(x => x.Id);

        var statuses = filters?.Statuses.Distinct().ToArray() ?? [];
        var category = statuses.Length == 1 ? statuses[0] : statuses.Length == 0 ? status : null;
        if (filters?.IncludePendingReapproval == true)
        {
            order = statuses.Length == 0 && status is null
                ? query.OrderBy(x => x.ReapprovalRequestedAtUtc ?? x.CreatedAtUtc)
                : query.OrderByDescending(x => x.CreatedAtUtc);
        }
        else
        {
            order = category switch
            {
                RateStatus.PendingApproval => query.OrderBy(x => x.CommercialStatusChangedAtUtc ?? x.CreatedAtUtc),
                RateStatus.Sent or RateStatus.RequestedByClient => query.OrderByDescending(x => x.SentAtUtc ?? x.CreatedAtUtc),
                RateStatus.Expired => query.OrderByDescending(x => x.ValidTo),
                RateStatus.AcceptedByClient => query.OrderByDescending(x => x.AcceptedAtUtc ?? x.CreatedAtUtc),
                RateStatus.RejectedByClient or RateStatus.Closed or RateStatus.Cancelled => query.OrderByDescending(x => x.ClosedAtUtc ?? x.CreatedAtUtc),
                RateStatus.QUOVinculada => query.OrderByDescending(x => x.CommercialStatusChangedAtUtc ?? x.CreatedAtUtc),
                _ => query.OrderByDescending(x => x.CreatedAtUtc)
            };
        }
        return order.ThenBy(x => x.Id);
    }
}
