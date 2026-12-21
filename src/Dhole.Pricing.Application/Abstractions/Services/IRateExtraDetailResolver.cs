using CustomCodeFramework.Core.Results;
using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Application.Features.Costs.GetCostsForSelect;

namespace Dhole.Pricing.Application.Abstractions.Services;

public sealed record RateExtraDetailInput(
    Guid? Id,
    Guid? CostId,
    string Name,
    CostDetailType CostDetailType,
    CostType CostType,
    Guid CurrencyId,
    string CurrencyName,
    string CurrencyCode,
    decimal CostAmount,
    decimal SaleAmount,
    string? Notes,
    decimal? Quantity,
    ChargeBasis? ChargeBasis,
    bool ApplyDestinationTax = false,
    decimal DestinationTaxRate = 0m,
    string? BillToClient = null
)
{
    // Set only by the update handler from the loaded aggregate, never from the HTTP payload.
    public decimal? CargoValue { get; init; }
    public RateDetail? PersistedDetail { get; init; }
    public IReadOnlyCollection<GetWizardCostsQuery>? CatalogContexts { get; init; }
}

public sealed record ResolvedRateExtraDetail(
    Guid? Id,
    Guid? CostId,
    string Name,
    CostDetailType CostDetailType,
    CostType CostType,
    Guid CurrencyId,
    string CurrencyName,
    string CurrencyCode,
    decimal CostAmount,
    decimal SaleAmount,
    string? Notes,
    bool IsAccountant,
    decimal? Quantity,
    ChargeBasis? ChargeBasis,
    bool ApplyDestinationTax = false,
    decimal DestinationTaxRate = 0m,
    string? BillToClient = null
);

public sealed record RateExtraDetailResolution(ResolvedRateExtraDetail? Detail, Error? Error)
{
    public bool IsSuccess => Error is null;

    public static RateExtraDetailResolution Success(ResolvedRateExtraDetail detail)
    {
        return new RateExtraDetailResolution(detail, null);
    }

    public static RateExtraDetailResolution Failure(Error error)
    {
        return new RateExtraDetailResolution(null, error);
    }
}

public interface IRateExtraDetailResolver
{
    Task<RateExtraDetailResolution> ResolveAsync(
        RateExtraDetailInput input,
        CancellationToken cancellationToken = default
    );
}
