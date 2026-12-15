using CustomCodeFramework.Core.Results;
using CustomCodeFramework.Cqrs.Queries;
using Dhole.Pricing.Application.Abstractions.Repositories;
using Dhole.Pricing.Contracts.Rates.Response;
using Dhole.Pricing.Domain.Shared;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.Application.Features.Rates.GetRateRevisions;

public sealed class GetRateRevisionsQueryHandler(IRateHeaderRepository rates, IRateRevisionRepository revisions)
    : IQueryHandler<GetRateRevisionsQuery, Result<IReadOnlyCollection<RateRevisionDto>>>
{
    public async Task<Result<IReadOnlyCollection<RateRevisionDto>>> HandleAsync(GetRateRevisionsQuery query, CancellationToken cancellationToken = default)
    {
        var rate = await rates.GetByIdWithDetailsAsync(query.RateHeaderId, cancellationToken);
        if (rate is null || rate.IsDeleted)
            return Result.Failure<IReadOnlyCollection<RateRevisionDto>>(PricingErrors.RateHeaderNotFound);

        var items = await revisions.GetByRateHeaderIdAsync(query.RateHeaderId, cancellationToken);
        var result = items.Select(x => new RateRevisionDto(
            x.Id, x.RateHeaderId, x.RevisionNumber, x.Status, x.RateName, x.IdtraNumber, x.QuoNumber,
            x.TotalSaleUsd, x.TotalSaleCrc, x.MarginPercentage, x.CreatedAtUtc, x.CreatedBy, x.SnapshotJson)).ToList();
        // Revision history stores the superseded revision on edit, NOT the current
        // accepted QUO. Operations needs that exact revision before the first edit.
        // Opt-in reference only: do not insert a history row or substitute a newer
        // revision. Reuse the same snapshot format as historical revisions.
        if (CanProjectAcceptedReference(query.AcceptedReferenceRevision, rate.RevisionNumber, rate.Status,
            rate.PendingReapproval, rate.AcceptedAtUtc.HasValue,
            result.Any(x => x.RevisionNumber == rate.RevisionNumber)))
        {
            var reference = RateRevisionSnapshotFactory.Capture(rate);
            result.Insert(0, new RateRevisionDto(rate.Id, rate.Id, rate.RevisionNumber,
                reference.Status, reference.RateName, reference.IdtraNumber, reference.QuoNumber,
                reference.TotalSaleUsd, reference.TotalSaleCrc, reference.MarginPercentage,
                rate.AcceptedAtUtc.GetValueOrDefault(), null, reference.Json));
        }
        return Result.Success<IReadOnlyCollection<RateRevisionDto>>(result);
    }

    internal static bool CanProjectAcceptedReference(int? requested, int actual, RateStatus status,
        bool pendingReapproval, bool acceptedAt, bool historyExists)
        => requested is > 0 && requested.Value == actual && status == RateStatus.AcceptedByClient &&
            !pendingReapproval && acceptedAt && !historyExists;
}
