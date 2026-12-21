using Dhole.Pricing.Application.Abstractions.Repositories;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Domain.Shared;
using CustomCodeFramework.Core.Results;
using CustomCodeFramework.Cqrs.Queries;
using Dhole.Pricing.Application.Features.Costs.GetCostsForSelect;
using Dhole.Pricing.Contracts.Costs.Response;
using Dhole.Pricing.Domain.Costs.Entities;

namespace Dhole.Pricing.Application.Services;

public sealed class RateExtraDetailResolver(
    ICostRepository costs,
    IPricingConfigCatalogClient configCatalog,
    IQueryHandler<GetWizardCostsQuery, Result<CostWizardBundleDto>> wizardCosts,
    CargoInsuranceSettings? insuranceSettings = null
) : IRateExtraDetailResolver
{
    private readonly Dictionary<GetWizardCostsQuery, CostWizardBundleDto> _freshCatalogs = [];

    public async Task<RateExtraDetailResolution> ResolveAsync(
        RateExtraDetailInput input,
        CancellationToken cancellationToken = default
    )
    {
        var resolution = await ResolveCoreAsync(input, cancellationToken);
        if (!resolution.IsSuccess) return resolution;
        // Auto premiums always use the declared quote value and configured USD parameters.
        // Catalog identity and permissions have already been validated.
        if (input.CostDetailType == CostDetailType.Insurance
            && CargoInsurancePricingRules.IsGenerated(input.Notes)
            && input.CargoValue is > 0m && insuranceSettings is not null)
        {
            PricingConfigCatalogItem? usd;
            try
            {
                usd = await configCatalog.GetActiveByCodeAsync(PricingConstants.CatalogSlugs.Currencies, "USD", cancellationToken);
            }
            catch (InvalidOperationException)
            {
                return RateExtraDetailResolution.Failure(PricingErrors.ConfigServiceUnavailable);
            }
            if (usd is null)
                return RateExtraDetailResolution.Failure(PricingErrors.RateCostDetailCurrencyIsRequired);
            var settings = CargoInsurancePricingRules.ResolveSettings(input.Notes, insuranceSettings);
            var amount = CargoInsurancePricingRules.Calculate(input.CargoValue.Value, settings);
            return RateExtraDetailResolution.Success(new ResolvedRateExtraDetail(
                resolution.Detail!.Id, resolution.Detail.CostId, resolution.Detail.Name, input.CostDetailType, input.CostType,
                usd.Id, usd.SnapshotName(), usd.Code, amount.CostAmount, amount.SaleAmount,
                CargoInsurancePricingRules.ReplaceDescription(input.Notes, input.CargoValue.Value, settings),
                false, 1m, ChargeBasis.PerShipment, input.ApplyDestinationTax,
                input.DestinationTaxRate, Normalize(input.BillToClient)));
        }

        return resolution;
    }

    private async Task<RateExtraDetailResolution> ResolveCoreAsync(RateExtraDetailInput input, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(input.Name))
        {
            return RateExtraDetailResolution.Failure(PricingErrors.RateCostDetailNameIsRequired);
        }

        if (input.CostAmount < 0m || input.SaleAmount < 0m)
        {
            return RateExtraDetailResolution.Failure(
                PricingErrors.RateCostDetailAmountMustBeGreaterOrEqualThanZero
            );
        }

        if (input.Quantity is < 0)
        {
            return RateExtraDetailResolution.Failure(PricingErrors.RateInvalidDetailQuantity);
        }

        if (input.CurrencyId == Guid.Empty)
        {
            return RateExtraDetailResolution.Failure(
                PricingErrors.RateCostDetailCurrencyIsRequired
            );
        }

        // A history exception requires BOTH persistent row identity and the original
        // catalog identity. A replacement, copied ID or new row is a new catalog choice.
        var persisted = input.PersistedDetail;
        var isHistorical = persisted is not null && input.CostId.HasValue
            && input.Id == persisted.Id && input.CostId == persisted.CostId;

        if (isHistorical && input.CurrencyId == persisted!.CurrencyId)
        {
            // Use the persisted currency and descriptors even when Config or Costs
            // no longer expose them. User-entered commercial edits remain authoritative.
            return RateExtraDetailResolution.Success(ResolveHistorical(
                input, persisted, persisted.CurrencyName, persisted.CurrencyCode));
        }

        PricingConfigCatalogItem? currency;
        try
        {
            currency = await configCatalog.GetActiveInGroupAsync(
                input.CurrencyId,
                PricingConstants.CatalogSlugs.Currencies,
                cancellationToken
            );
        }
        catch (InvalidOperationException)
        {
            return RateExtraDetailResolution.Failure(PricingErrors.ConfigServiceUnavailable);
        }

        if (currency is null)
        {
            return RateExtraDetailResolution.Failure(
                PricingErrors.InvalidConfigCatalogReference(
                    "moneda del detalle",
                    PricingConstants.CatalogSlugs.Currencies
                )
            );
        }

        if (isHistorical)
        {
            return RateExtraDetailResolution.Success(ResolveHistorical(
                input, persisted!, currency.SnapshotName(), currency.Code));
        }

        // CostId puede ser null por dos motivos válidos: un cargo manual o un cargo/recargo
        // externo que viene de una matriz LCL/coloader y no existe en el maestro Costs.
        // Esos snapshots externos pueden ser Fixed (Manejos, HBL, etc.) y deben persistirse
        // tal como fueron calculados para que la tarifa guardada coincida con el PDF.
        if (!input.CostId.HasValue)
        {
            var (costAmount, saleAmount) = (input.CostAmount, input.SaleAmount);

            return RateExtraDetailResolution.Success(
                new ResolvedRateExtraDetail(
                    input.Id,
                    CostId: null,
                    input.Name.Trim(),
                    input.CostDetailType,
                    input.CostType,
                    currency.Id,
                    currency.SnapshotName(),
                    currency.Code,
                    costAmount,
                    saleAmount,
                    Normalize(input.Notes),
                    IsAccountant: false,
                    input.Quantity,
                    input.ChargeBasis,
                    input.ApplyDestinationTax,
                    input.DestinationTaxRate,
                    Normalize(input.BillToClient)
                )
            );
        }

        var cost = await costs.GetByIdAsync(input.CostId.Value, cancellationToken);

        if (cost is null)
        {
            return RateExtraDetailResolution.Failure(PricingErrors.CostNotFound);
        }

        if (cost.IsDeleted)
            return RateExtraDetailResolution.Failure(PricingErrors.CostNotFound);
        if (!cost.IsActive)
            return RateExtraDetailResolution.Failure(PricingErrors.CostIsInactive);

        if (input.CatalogContexts is { Count: > 0 } contexts)
        {
            var contextMatched = false;
            var ruleMatched = false;
            foreach (var context in contexts)
            {
                if (!_freshCatalogs.TryGetValue(context, out var bundle))
                {
                    var queried = await wizardCosts.HandleAsync(
                        context with { ValidateFreshCatalog = true }, cancellationToken);
                    if (queried.IsFailure)
                        return RateExtraDetailResolution.Failure(queried.Error);
                    bundle = queried.Value;
                    _freshCatalogs.Add(context, bundle);
                }

                var candidate = bundle.Applicable.FirstOrDefault(item => item.Id == cost.Id);
                if (candidate is null) continue;
                contextMatched = true;
                if (CostPricingRules.TryResolve(
                    candidate.PricingRulesJson, context.WeightKg, context.Packages,
                    context.ContainerTypeId, candidate.CostAmount, candidate.SaleAmount,
                    out _, out _, context.StorageDays, context.VolumeCbm))
                {
                    ruleMatched = true;
                    break;
                }
            }
            if (!contextMatched)
                return RateExtraDetailResolution.Failure(PricingErrors.CostNotApplicable);
            if (!ruleMatched)
                return RateExtraDetailResolution.Failure(PricingErrors.CostRuleNotMatched);
        }

        // A matrix-generated LCL own charge is an explicitly priced snapshot, even
        // when a catalog CostId is attached for traceability. Do not overwrite
        // the matrix's amounts, name, or basis with catalog defaults (for example
        // Manejos USD 65 on consolidated shipment #54).
        if ((input.Notes ?? string.Empty).Contains("LCL PROPIO", StringComparison.OrdinalIgnoreCase))
        {
            return RateExtraDetailResolution.Success(
                new ResolvedRateExtraDetail(
                    input.Id,
                    input.CostId,
                    input.Name.Trim(),
                    input.CostDetailType,
                    input.CostType,
                    currency.Id,
                    currency.SnapshotName(),
                    currency.Code,
                    input.CostAmount,
                    input.SaleAmount,
                    Normalize(input.Notes),
                    IsAccountant: false,
                    input.Quantity,
                    input.ChargeBasis,
                    input.ApplyDestinationTax,
                    input.DestinationTaxRate,
                    Normalize(input.BillToClient)
                )
            );
        }

        if (cost.CostType == CostType.Fixed)
        {
            var selectedCurrencyDiffers = currency.Id != cost.CurrencyId;
            // An operator-priced EXW origin pickup has an explicit marker in
            // its quoted notes. Preserve its negotiated amount on INSERT too;
            // ordinary fixed catalog costs still use the master amount.
            // The catalog's base amount is commonly zero for a tiered master.
            // When Screen 7 has already resolved a WeightKg/Packages/ContainerType/
            // extra-days band, its quoted snapshot is authoritative on CREATE too.
            // This also prevents destroying a tiered charge when modifying a quote.
            var hasConditionalPricing = !string.IsNullOrWhiteSpace(cost.PricingRulesJson);
            var costAmount = hasConditionalPricing
                ? input.CostAmount
                : ExwPickupPricePolicy.ResolveFixedCostAmount(
                    input.CostAmount,
                    cost.CostAmount,
                    false, // new catalog choice, including explicit replacement
                    selectedCurrencyDiffers,
                    input.Notes);
            var chargeBasis = hasConditionalPricing
                ? input.ChargeBasis ?? cost.ChargeBasis
                : cost.ChargeBasis;

            // Un costo puede pertenecer a un agente y aun así ser un OriginCharge vendible.
            // Solo los AgentCharge son costos internos del agente y conservan venta en cero.
            var saleAmount = cost.CostDetailType == CostDetailType.AgentCharge
                ? 0m
                : input.SaleAmount;

            return RateExtraDetailResolution.Success(
                new ResolvedRateExtraDetail(
                    input.Id,
                    cost.Id,
                    cost.Name,
                    cost.CostDetailType,
                    cost.CostType,
                    currency.Id,
                    currency.SnapshotName(),
                    currency.Code,
                    costAmount,
                    saleAmount,
                    Normalize(input.Notes) ?? cost.Notes,
                    cost.IsAccountant,
                    input.Quantity,
                    chargeBasis,
                    input.ApplyDestinationTax,
                    input.DestinationTaxRate,
                    Normalize(input.BillToClient)
                )
            );
        }

        return RateExtraDetailResolution.Success(
            new ResolvedRateExtraDetail(
                input.Id,
                cost.Id,
                cost.Name,
                cost.CostDetailType,
                cost.CostType,
                currency.Id,
                currency.SnapshotName(),
                currency.Code,
                input.CostAmount,
                input.SaleAmount,
                Normalize(input.Notes) ?? cost.Notes,
                cost.IsAccountant,
                input.Quantity,
                input.ChargeBasis,
                input.ApplyDestinationTax,
                input.DestinationTaxRate,
                Normalize(input.BillToClient)
            )
        );
    }

    private static ResolvedRateExtraDetail ResolveHistorical(
        RateExtraDetailInput input,
        Dhole.Pricing.Domain.Rates.Entities.RateDetail persisted,
        string currencyName,
        string currencyCode)
    {
        return new ResolvedRateExtraDetail(
            persisted.Id, persisted.CostId, persisted.Name, persisted.CostDetailType,
            persisted.CostType, input.CurrencyId, currencyName, currencyCode,
            input.CostAmount, input.SaleAmount, Normalize(input.Notes), false,
            input.Quantity ?? persisted.Quantity, input.ChargeBasis ?? persisted.ChargeBasis,
            input.ApplyDestinationTax, input.DestinationTaxRate, Normalize(input.BillToClient));
    }

    private static string? Normalize(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
