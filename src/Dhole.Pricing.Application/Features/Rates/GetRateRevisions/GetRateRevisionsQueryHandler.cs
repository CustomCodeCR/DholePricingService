using System.Text.Json;
using System.Text.RegularExpressions;
using CustomCodeFramework.Core.Results;
using Dhole.Pricing.Application.Abstractions.Services;
using CustomCodeFramework.Cqrs.Queries;
using Dhole.Pricing.Application.Abstractions.Repositories;
using Dhole.Pricing.Contracts.Rates.Response;
using Dhole.Pricing.Domain.Shared;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.Application.Features.Rates.GetRateRevisions;

public sealed class GetRateRevisionsQueryHandler(IRateHeaderRepository rates, IRateRevisionRepository revisions,
    IPricingConfigCatalogClient? catalog = null)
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
        // Expose a separate verified display/reference code only for the exact
        // requested Operations revision; immutable snapshot JSON stays untouched.
        if (query.AcceptedReferenceRevision is > 0)
        {
            var matching = result.Where(item => item.RevisionNumber == query.AcceptedReferenceRevision).ToArray();
            if (matching.Length == 1)
            {
                var item = matching[0];
                var code = await ResolveIncotermAsync(item, query.RateHeaderId, cancellationToken);
                if (code is not null)
                    result[result.IndexOf(item)] = item with { ResolvedIncotermCode = code };
            }
        }
        return Result.Success<IReadOnlyCollection<RateRevisionDto>>(result);
    }

    internal static string? NormalizeIncotermReference(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var codes = Regex.Matches(value.ToUpperInvariant(), @"\b(EXW|FCA|FAS|FOB|CFR|CIF|CPT|CIP|DAP|DPU|DDP)\b")
            .Select(match => match.Value).Distinct().ToArray();
        return codes.Length == 1 ? codes[0] : null;
    }

    private async Task<string?> ResolveIncotermAsync(RateRevisionDto item, Guid expectedRate, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(item.SnapshotJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Id", out var id) ||
                id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out var rateId) || rateId != expectedRate ||
                !root.TryGetProperty("RevisionNumber", out var revision) || revision.ValueKind != JsonValueKind.Number ||
                !revision.TryGetInt32(out var number) || number != item.RevisionNumber) return null;
            string? Read(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
            var raw = Read("IncotermCode");
            if (NormalizeIncotermReference(raw) is { } direct) return direct;
            PricingConfigCatalogItem? resolved = null;
            if (catalog is not null)
            {
                if (Guid.TryParse(Read("IncotermId"), out var catalogId) && catalogId != Guid.Empty)
                {
                    resolved = await catalog.GetActiveByIdAsync(catalogId, ct);
                    if (resolved?.Id != catalogId) resolved = null;
                }
                else if (!string.IsNullOrWhiteSpace(raw))
                {
                    resolved = await catalog.GetActiveByCodeAsync("incoterms", raw, ct);
                    if (!string.Equals(resolved?.Code, raw, StringComparison.OrdinalIgnoreCase)) resolved = null;
                }
            }
            if (resolved is not null && string.Equals(resolved.CatalogGroupSlug, "incoterms", StringComparison.OrdinalIgnoreCase))
            {
                var codes = new[] { resolved.Value, resolved.Name, resolved.Slug, resolved.Code }
                    .Select(NormalizeIncotermReference).Where(code => code is not null).Distinct().ToArray();
                if (codes.Length == 1) return codes[0];
                if (codes.Length > 1) return null;
            }
            return NormalizeIncotermReference(Read("IncotermName"));
        }
        catch (JsonException) { return null; }
    }

    internal static bool CanProjectAcceptedReference(int? requested, int actual, RateStatus status,
        bool pendingReapproval, bool acceptedAt, bool historyExists)
        => requested is > 0 && requested.Value == actual && status == RateStatus.AcceptedByClient &&
            !pendingReapproval && acceptedAt && !historyExists;
}
