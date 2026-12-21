using Dhole.Pricing.Application.Abstractions.Repositories;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Domain.Shared;
using CustomCodeFramework.Core.Results;
using CustomCodeFramework.Cqrs.Queries;
using Dhole.Pricing.Application.Features.Costs.GetCostsForSelect;
using Dhole.Pricing.Contracts.Costs.Response;
using Dhole.Pricing.Domain.Costs.Entities;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Dhole.Pricing.Application.Services;

public sealed class RateExtraDetailResolver(
    ICostRepository costs,
    IPricingConfigCatalogClient configCatalog,
    IQueryHandler<GetWizardCostsQuery, Result<CostWizardBundleDto>> wizardCosts
) : IRateExtraDetailResolver
{
    private readonly Dictionary<GetWizardCostsQuery, CostWizardBundleDto> _freshCatalogs = [];

    public async Task<RateExtraDetailResolution> ResolveAsync(
        RateExtraDetailInput input,
        CancellationToken cancellationToken = default
    )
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
            // El wizard puede convertir el seguro de USD a CRC antes de persistirlo. Las notas
            // conservan la base de cálculo en USD, por lo que volver a ejecutar la fórmula aquí
            // sobreescribía los montos ya convertidos (por ejemplo CRC 73 404,50 -> 162,50).
            // Solo recalculamos automáticamente cuando la moneda real del detalle sigue siendo USD.
            var (costAmount, saleAmount) = ResolveGeneratedInsuranceAmounts(input, currency.Code);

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

    private static (decimal CostAmount, decimal SaleAmount) ResolveGeneratedInsuranceAmounts(
        RateExtraDetailInput input,
        string? resolvedCurrencyCode
    )
    {
        if (!string.Equals(resolvedCurrencyCode?.Trim(), "USD", StringComparison.OrdinalIgnoreCase))
        {
            return (input.CostAmount, input.SaleAmount);
        }

        if (
            input.CostDetailType != CostDetailType.Insurance
            || string.IsNullOrWhiteSpace(input.Notes)
            || !(
                input.Notes.StartsWith(
                    "Seguro de carga · valor FOB USD",
                    StringComparison.OrdinalIgnoreCase
                )
                || input.Notes.StartsWith(
                    "Seguro de carga · valor carga USD",
                    StringComparison.OrdinalIgnoreCase
                )
            )
        )
        {
            return (input.CostAmount, input.SaleAmount);
        }

        var cargoValue =
            ReadDecimal(input.Notes, @"valor FOB USD\s+([0-9]+(?:[.,][0-9]+)?)")
            ?? ReadDecimal(input.Notes, @"valor carga USD\s+([0-9]+(?:[.,][0-9]+)?)");
        if (!cargoValue.HasValue || cargoValue.Value <= 0m)
        {
            return (input.CostAmount, input.SaleAmount);
        }

        var freightAmount =
            ReadDecimal(input.Notes, @"flete USD\s+([0-9]+(?:[.,][0-9]+)?)") ?? 0m;
        var salePercentage =
            ReadDecimal(input.Notes, @"tasa\s+([0-9]+(?:[.,][0-9]+)?)%")
            ?? ReadDecimal(input.Notes, @"·\s*([0-9]+(?:[.,][0-9]+)?)%")
            ?? CargoInsurancePricingRules.DefaultSalePercentage;
        var saleMinimum =
            ReadDecimal(input.Notes, @"mínimo USD\s+([0-9]+(?:[.,][0-9]+)?)")
            ?? CargoInsurancePricingRules.DefaultSaleMinimumAmount;
        decimal? manualSaleAmount = input.Notes.Contains(
            "tarifa manual",
            StringComparison.OrdinalIgnoreCase
        )
            ? input.SaleAmount
            : null;

        var calculated = CargoInsurancePricingRules.Calculate(
            cargoValue.Value,
            freightAmount,
            salePercentage,
            saleMinimum,
            manualSaleAmount
        );

        return (calculated.CostAmount, calculated.SaleAmount);
    }

    private static decimal? ReadDecimal(string source, string pattern)
    {
        var match = Regex.Match(
            source,
            pattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
        if (!match.Success || match.Groups.Count < 2) return null;

        var raw = match.Groups[1].Value.Replace(',', '.');
        return decimal.TryParse(
            raw,
            NumberStyles.Number,
            CultureInfo.InvariantCulture,
            out var value
        )
            ? value
            : null;
    }

    private static string? Normalize(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
