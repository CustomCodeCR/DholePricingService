using Dhole.Pricing.Api.Authorization;
using Dhole.Pricing.Api.Extensions;
using Dhole.Pricing.Domain.Imports.Services;
using Dhole.Pricing.Domain.Imports.Entities;
using Dhole.Pricing.Domain.Imports.Enums;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Domain.Shared;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Api.Endpoints;

public static class LclRateSourceEndpoints
{
    public static IEndpointRouteBuilder MapLclRateSourceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app
            .MapGroup("/api/pricing/lcl-rate-sources")
            .WithTags("LCL Rate Sources")
            .RequireAuthorization();

        group
            .MapGet("/coloaders", BrowseColoaderTariffsAsync)
            .RequireScope("dhole.pricing.lcl-rate-sources.view-coloaders");

        return app;
    }

    private static async Task<IResult> BrowseColoaderTariffsAsync(
        Guid? polId,
        Guid? poeId,
        Guid? podId,
        Guid? incotermId,
        string? modality,
        string? pol,
        string? poe,
        string? pod,
        DateTime? quoteDate,
        ServiceDbContext db,
        CancellationToken cancellationToken)
    {
        var effectiveDate = (quoteDate ?? DateTime.UtcNow).Date;
        // Air is a legacy request alias of the canonical AirConsol modality.
        var isAir = ShipmentModeNormalization.IsAir(modality);
        var expectedImportedMode = isAir
            ? ImportedShipmentMode.AirLclColoader
            : ImportedShipmentMode.LclColoader;

        // La fecha de carga funciona como límite inferior de vencimiento: se muestran
        // tarifas que venzan ese día o después, incluso si su vigencia inicia después.
        // Luego se resuelve la ruta con ids de catálogo o snapshots textuales.
        var candidates = await db.RateHeaders
            .AsNoTracking()
            .Where(rate =>
                (isAir
                    ? rate.ShipmentMode == ShipmentMode.Air
                        || rate.ShipmentMode == ShipmentMode.AirConsol
                        || (rate.ShipmentMode == ShipmentMode.Lcl
                            && (rate.ContainerTypeCode == "AIR" || rate.ContainerTypeName == "AIR"))
                    : rate.ShipmentMode == ShipmentMode.Lcl
                        && rate.ContainerTypeCode != "AIR"
                        && rate.ContainerTypeName != "AIR")
                && rate.RateType == RateType.Tariff
                && rate.ValidTo >= effectiveDate
                && (rate.Status == RateStatus.Open || rate.Status == RateStatus.ApprovedByManagement))
            .OrderBy(rate => rate.ValidFrom)
            .ThenBy(rate => rate.ValidTo)
            .ThenBy(rate => rate.TotalSaleAmount)
            .Take(250)
            .Select(rate => new
            {
                rate.Id,
                rate.RateCode,
                rate.RateName,
                rate.AgentId,
                rate.AgentName,
                rate.AgentCode,
                rate.CarrierId,
                rate.CarrierName,
                rate.CarrierCode,
                rate.PolId,
                rate.PolName,
                rate.PolCode,
                rate.PoeId,
                rate.PoeName,
                rate.PoeCode,
                rate.PodId,
                rate.PodName,
                rate.PodCode,
                rate.IncotermId,
                rate.IncotermName,
                rate.IncotermCode,
                rate.CurrencyId,
                rate.CurrencyName,
                rate.CurrencyCode,
                rate.FreeDays,
                rate.TransitTime,
                rate.ValidFrom,
                rate.ValidTo,
                rate.ChargeableQuantity,
                rate.TotalCostAmount,
                rate.TotalSaleAmount,
                rate.TotalUtilityAmount,
                rate.MarginPercentage,
                rate.Includes,
                rate.SubjectTo,
                rate.Excludes,
                rate.Status,
            })
            .ToListAsync(cancellationToken);

        var routeMatches = candidates
            .Where(header => LocationMatches(polId, pol, header.PolId, header.PolName, header.PolCode))
            .Where(header => LocationMatches(poeId, poe, header.PoeId, header.PoeName, header.PoeCode))
            .Where(header => PodMatchesOrIsUnassigned(podId, pod, header.PodId, header.PodName, header.PodCode))
            .ToList();

        // Incoterm is a soft filter for coloaders: prefer the same Incoterm (or a
        // generic tariff with no Incoterm). If none exists, keep the same route
        // available just like the FCL pre-approved fallback does.
        var incotermMatches = incotermId.HasValue
            ? routeMatches.Where(header => header.IncotermId == incotermId || header.IncotermId == null).ToList()
            : routeMatches;

        var headers = (incotermMatches.Count > 0 ? incotermMatches : routeMatches)
            .Take(100)
            .ToList();

        var ids = headers.Select(header => header.Id).ToArray();
        List<ColoaderLine> details;

        if (ids.Length == 0)
        {
            details = [];
        }
        else
        {
            details = await db.RateDetails
                .AsNoTracking()
                .Where(detail => ids.Contains(detail.RateHeaderId))
                .OrderBy(detail => detail.Name)
                .Select(detail => new ColoaderLine(
                    detail.RateHeaderId,
                    detail.Id,
                    detail.CostId,
                    detail.Name,
                    detail.CostDetailType.ToString(),
                    detail.CostType.ToString(),
                    detail.ChargeBasis.ToString(),
                    detail.CurrencyId,
                    detail.CurrencyName,
                    detail.CurrencyCode,
                    detail.CostAmount,
                    detail.SaleAmount,
                    detail.Quantity,
                    detail.UtilityAmount,
                    detail.Notes,
                    detail.ApplyDestinationTax,
                    detail.DestinationTaxRate))
                .ToListAsync(cancellationToken);
        }

        var linesByRate = details
            .GroupBy(detail => detail.RateHeaderId)
            .ToDictionary(group => group.Key, group => group.ToArray());

        // FCL and LCL imports share ImportFclRates. Classify every still-valid
        // imported row by its equipment snapshot before applying the route filter.
        // Do not truncate the mixed table before classification: an LCL row can be
        // physically located after hundreds of FCL rows in the same source table.
        var importedLclCandidates = await db.ImportFclRates
            .AsNoTracking()
            .Where(rate =>
                !rate.IsDeleted
                && (rate.Status == ImportStatus.Approved
                    || rate.Status == ImportStatus.PreAuthorized)
                && rate.ValidTo >= effectiveDate)
            .ToListAsync(cancellationToken);

        var importedLclRates = importedLclCandidates
            .Where(rate => ImportedMode(rate) == expectedImportedMode)
            .Where(rate => LocationMatches(polId, pol, rate.PolId, rate.PolName, rate.PolCode))
            .Where(rate => LocationMatches(poeId, poe, rate.PoeId, rate.PoeName, rate.PoeCode))
            .Where(rate => PodMatchesOrIsUnassigned(
                podId,
                pod,
                rate.PodId,
                rate.PodName,
                rate.PodCode))
            .OrderBy(rate => rate.ValidFrom)
            .ThenBy(rate => rate.ValidTo)
            .ThenBy(rate => rate.TotalSale)
            .Take(100)
            .ToList();

        var tariffItems = headers.Select(header =>
        {
            var lines = linesByRate.TryGetValue(header.Id, out var rateLines)
                ? rateLines
                : Array.Empty<ColoaderLine>();

            return new
            {
                sourceType = "Coloader",
                id = header.Id,
                header.RateCode,
                header.RateName,
                providerId = header.AgentId,
                providerName = header.AgentName,
                providerCode = header.AgentCode,
                header.CarrierId,
                header.CarrierName,
                header.CarrierCode,
                header.PolId,
                header.PolName,
                header.PolCode,
                header.PoeId,
                header.PoeName,
                header.PoeCode,
                header.PodId,
                header.PodName,
                header.PodCode,
                header.IncotermId,
                header.IncotermName,
                header.IncotermCode,
                header.CurrencyId,
                header.CurrencyName,
                header.CurrencyCode,
                header.FreeDays,
                header.TransitTime,
                header.ValidFrom,
                header.ValidTo,
                header.ChargeableQuantity,
                header.TotalCostAmount,
                header.TotalSaleAmount,
                header.TotalUtilityAmount,
                header.MarginPercentage,
                header.Includes,
                header.SubjectTo,
                header.Excludes,
                status = header.Status.ToString(),
                lines,
            };
        }).Cast<object>();

        var importedItems = importedLclRates.Select(rate =>
        {
            var totalCost = ResolveImportedLclTotalCost(rate);
            var totalSale = Math.Max(0m, rate.TotalSale ?? totalCost);
            var profit = totalSale - totalCost;
            var margin = totalSale > 0m
                ? decimal.Round((profit / totalSale) * 100m, 4)
                : 0m;
            var hasAssignedPod = !IsUnassignedLocation(rate.PodName, rate.PodCode, rate.PodSlug);
            var lines = BuildImportedLclLines(rate, totalCost, totalSale, isAir);

            return new
            {
                sourceType = "Coloader",
                id = rate.Id,
                rateCode = isAir
                    ? $"IMP-AIR-{rate.Id.ToString("N")[..8].ToUpperInvariant()}"
                    : $"IMP-LCL-{rate.Id.ToString("N")[..8].ToUpperInvariant()}",
                rateName = isAir
                    ? $"{rate.AgentName} AÉREO · {rate.PolName} → {(hasAssignedPod ? rate.PodName : rate.PoeName)}"
                    : $"{rate.AgentName} LCL · {rate.PolName} → {(hasAssignedPod ? rate.PodName : rate.PoeName)}",
                providerId = (Guid?)rate.AgentId,
                providerName = rate.AgentName,
                providerCode = rate.AgentCode,
                carrierId = (Guid?)rate.CarrierId,
                carrierName = rate.CarrierName,
                carrierCode = rate.CarrierCode,
                polId = rate.PolId,
                polName = rate.PolName,
                polCode = rate.PolCode,
                poeId = rate.PoeId,
                poeName = rate.PoeName,
                poeCode = rate.PoeCode,
                podId = hasAssignedPod ? rate.PodId : (Guid?)null,
                podName = hasAssignedPod ? rate.PodName : null,
                podCode = hasAssignedPod ? rate.PodCode : null,
                incotermId = (Guid?)null,
                incotermName = (string?)null,
                incotermCode = (string?)null,
                currencyId = rate.CurrencyId,
                currencyName = rate.CurrencyName,
                currencyCode = rate.CurrencyCode,
                freeDays = rate.FreeDays,
                transitTime = rate.TransitDays?.ToString(),
                validFrom = rate.ValidFrom,
                validTo = rate.ValidTo,
                chargeableQuantity = 1m,
                totalCostAmount = totalCost,
                totalSaleAmount = totalSale,
                totalUtilityAmount = profit,
                marginPercentage = margin,
                includes = (string?)null,
                subjectTo = (string?)null,
                excludes = (string?)null,
                status = rate.Status.ToString(),
                lines,
            };
        }).Cast<object>();

        var items = tariffItems.Concat(importedItems).ToArray();
        return Results.Ok(new { items });
    }

    private static ImportedShipmentMode ImportedMode(ImportFclRates rate) =>
        ImportShipmentModeClassifier.Classify(
            rate.ContainerType,
            rate.ContainerTypeName,
            rate.ContainerTypeCode,
            rate.ContainerTypeSlug,
            rate.RawDataJson);

    private static decimal ResolveImportedLclTotalCost(ImportFclRates rate)
    {
        return Math.Max(
            0m,
            rate.TotalCost
                ?? (rate.OceanFreight ?? rate.Freight)
                    + (rate.OriginCharges ?? 0m)
                    + (rate.DestinationCharges ?? 0m)
                    + (rate.Surcharges ?? 0m));
    }

    private static ColoaderLine[] BuildImportedLclLines(
        ImportFclRates rate,
        decimal totalCost,
        decimal totalSale,
        bool isAir)
    {
        var lines = new List<ColoaderLine>();
        var freight = Math.Max(0m, rate.OceanFreight ?? rate.Freight);

        void AddLine(
            byte discriminator,
            string name,
            string detailType,
            string chargeBasis,
            decimal amount)
        {
            if (amount <= 0m) return;

            lines.Add(new ColoaderLine(
                rate.Id,
                SyntheticLineId(rate.Id, discriminator),
                null,
                name,
                detailType,
                "Fixed",
                chargeBasis,
                rate.CurrencyId,
                rate.CurrencyName,
                rate.CurrencyCode,
                amount,
                amount,
                1m,
                0m,
                isAir ? "Fuente aérea importada y preaprobada." : "Fuente LCL importada y preaprobada.",
                false,
                0m));
        }

        AddLine(
            1,
            isAir ? "Flete internacional aéreo" : "Flete internacional LCL",
            "Freight",
            isAir ? "PerKg" : "PerChargeableCbm",
            freight);
        AddLine(2, "Cargos de origen", "OriginCharge", "PerShipment", Math.Max(0m, rate.OriginCharges ?? 0m));
        AddLine(3, "Cargos de destino", "DestinationCharge", "PerShipment", Math.Max(0m, rate.DestinationCharges ?? 0m));
        AddLine(4, "Recargos", "Other", "PerShipment", Math.Max(0m, rate.Surcharges ?? 0m));

        if (lines.Count == 0 && totalSale > 0m)
        {
            lines.Add(new ColoaderLine(
                rate.Id,
                SyntheticLineId(rate.Id, 5),
                null,
                isAir ? "Flete internacional aéreo" : "Flete internacional LCL",
                "Freight",
                "Fixed",
                isAir ? "PerKg" : "PerChargeableCbm",
                rate.CurrencyId,
                rate.CurrencyName,
                rate.CurrencyCode,
                totalCost,
                totalSale,
                1m,
                totalSale - totalCost,
                "Fuente LCL importada y preaprobada.",
                false,
                0m));
            return lines.ToArray();
        }

        // The import format stores one optional commercial total instead of a
        // sale amount per concept. Keep every extracted cost intact and place
        // the commercial difference on the freight line (or first line).
        var commercialDelta = totalSale - totalCost;
        if (lines.Count > 0 && commercialDelta != 0m)
        {
            var index = lines.FindIndex(line => line.CostDetailType == "Freight");
            if (index < 0) index = 0;

            var current = lines[index];
            var adjustedSale = Math.Max(0m, current.SaleAmount + commercialDelta);
            lines[index] = current with
            {
                SaleAmount = adjustedSale,
                UtilityAmount = adjustedSale - current.CostAmount,
            };
        }

        return lines.ToArray();
    }

    private static Guid SyntheticLineId(Guid sourceId, byte discriminator)
    {
        var bytes = sourceId.ToByteArray();
        bytes[^1] ^= discriminator;
        return new Guid(bytes);
    }

    private static bool IsUnassignedLocation(string? name, string? code, string? slug)
    {
        var values = new[] { CanonicalText(name), CanonicalText(code), CanonicalText(slug) }
            .Where(value => !string.IsNullOrEmpty(value))
            .ToArray();

        return values.Length == 0
            || values.Any(value => value is "porasignar" or "unassigned" or "pending");
    }

    private static bool LocationMatches(
        Guid? requestedId,
        string? requestedText,
        Guid candidateId,
        string candidateName,
        string candidateCode)
    {
        if (!requestedId.HasValue && string.IsNullOrWhiteSpace(requestedText)) return true;
        if (requestedId.HasValue && requestedId.Value == candidateId) return true;
        if (string.IsNullOrWhiteSpace(requestedText)) return false;

        var requested = CanonicalText(requestedText);
        var name = CanonicalText(candidateName);
        var code = CanonicalText(candidateCode);
        if (string.IsNullOrEmpty(requested)) return false;

        return (!string.IsNullOrEmpty(name)
                && (requested.Contains(name, StringComparison.Ordinal)
                    || name.Contains(requested, StringComparison.Ordinal)))
            || (!string.IsNullOrEmpty(code)
                && (requested.Contains(code, StringComparison.Ordinal)
                    || code.Contains(requested, StringComparison.Ordinal)));
    }

    private static bool PodMatchesOrIsUnassigned(
        Guid? requestedId,
        string? requestedText,
        Guid? candidateId,
        string? candidateName,
        string? candidateCode)
    {
        if (!requestedId.HasValue && string.IsNullOrWhiteSpace(requestedText)) return true;
        if (!candidateId.HasValue && string.IsNullOrWhiteSpace(candidateName) && string.IsNullOrWhiteSpace(candidateCode)) return true;
        if (requestedId.HasValue && candidateId.HasValue && requestedId.Value == candidateId.Value) return true;
        if (string.IsNullOrWhiteSpace(requestedText)) return false;

        var requested = CanonicalText(requestedText);
        var name = CanonicalText(candidateName);
        var code = CanonicalText(candidateCode);
        if (string.IsNullOrEmpty(name) || name is "porasignar" or "unassigned" or "pending") return true;

        return requested.Contains(name, StringComparison.Ordinal)
            || name.Contains(requested, StringComparison.Ordinal)
            || (!string.IsNullOrEmpty(code)
                && (requested.Contains(code, StringComparison.Ordinal)
                    || code.Contains(requested, StringComparison.Ordinal)));
    }

    private static string CanonicalText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var normalized = value
            .Normalize(System.Text.NormalizationForm.FormD)
            .Where(character =>
                System.Globalization.CharUnicodeInfo.GetUnicodeCategory(character)
                != System.Globalization.UnicodeCategory.NonSpacingMark)
            .Where(char.IsLetterOrDigit)
            .Select(char.ToLowerInvariant)
            .ToArray();
        return new string(normalized);
    }

    private sealed record ColoaderLine(
        Guid RateHeaderId,
        Guid Id,
        Guid? CostId,
        string Name,
        string CostDetailType,
        string CostType,
        string ChargeBasis,
        Guid CurrencyId,
        string CurrencyName,
        string CurrencyCode,
        decimal CostAmount,
        decimal SaleAmount,
        decimal Quantity,
        decimal UtilityAmount,
        string? Notes,
        bool ApplyDestinationTax,
        decimal DestinationTaxRate);
}
