using System.Net;
using Microsoft.AspNetCore.Authorization;
using System.Net.Http.Headers;
using System.Text.Json;
using CustomCodeFramework.Cqrs.Dispatching;
using Dhole.Pricing.Application.Abstractions.Repositories;
using Dhole.Pricing.Application.Features.Rates.GetRateById;
using Dhole.Pricing.Contracts.Rates.Response;
using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Domain.Rates;

namespace Dhole.Pricing.Api.Endpoints;

internal static class OperationsQuoteFinancialDetail
{
    private sealed record Conditions(string? Includes, string? Excludes, string? SubjectTo);

    private sealed record Binding(Guid CaseId, long CaseVersion, Guid QuoteId, Guid OptionId, int Revision,
        AcceptedLine[]? AcceptedLines, Conditions? Conditions);
    private sealed record AcceptedLine(Guid RateDetailId, string? CommercialCategory, string? SupplierName,
        decimal? CommercialQuantity, decimal? CommercialUnitCost, decimal? CommercialUnitSale,
        decimal? CommercialCostSubtotal, decimal? CommercialSaleSubtotal, decimal? CommercialTaxAmount,
        decimal? CommercialSaleTotal)
    {
        public RateDetailDto Apply(RateDetailDto detail) => detail with
        {
            CommercialQuantity = CommercialQuantity ?? detail.CommercialQuantity,
            CommercialUnitCost = CommercialUnitCost ?? detail.CommercialUnitCost,
            CommercialUnitSale = CommercialUnitSale ?? detail.CommercialUnitSale,
            CommercialCostSubtotal = CommercialCostSubtotal ?? detail.CommercialCostSubtotal,
            CommercialSaleSubtotal = CommercialSaleSubtotal ?? detail.CommercialSaleSubtotal,
            CommercialTaxAmount = CommercialTaxAmount ?? detail.CommercialTaxAmount,
            CommercialSaleTotal = CommercialSaleTotal ?? detail.CommercialSaleTotal
        };
    }
    private sealed record ArchivedQuote(Guid Id, int RevisionNumber, string? QuoNumber, string RateCode,
        string CurrencyCode, string CurrencyName, string? AgentName, string? CarrierName,
        decimal? ExchangeRateApplied, decimal? ExchangeRateSale,
        decimal TotalCostAmount, decimal TotalSaleAmount, decimal TotalUtilityAmount,
        decimal TotalCostUsd, decimal TotalSaleUsd, decimal TotalUtilityUsd,
        decimal TotalCostCrc, decimal TotalSaleCrc, decimal TotalUtilityCrc,
        decimal MarginPercentage, ArchivedLine[] Details, ArchivedTotals? FinancialTotals,
        string? Includes, string? Excludes, string? SubjectTo);
    private sealed record ArchivedTotals(decimal TotalCostAmount, decimal TotalSaleAmount,
        decimal TotalUtilityAmount, decimal MarginPercentage);
    private sealed record ArchivedLine(Guid Id, Guid? CostId, string Name, CostDetailType CostDetailType,
        CostType CostType, ChargeBasis ChargeBasis, Guid CurrencyId, string CurrencyName, string CurrencyCode,
        decimal CostAmount, decimal SaleAmount, decimal UtilityAmount, decimal Quantity, string? Notes,
        bool ApplyDestinationTax, decimal DestinationTaxRate, decimal DestinationTaxAmount, string? BillToClient,
        RateCommercialLineSnapshot? Commercial)
    {
        public RateDetailDto ToDetail(Guid rateId)
        {
            // Historical Pricing revisions use the saved charge basis and persisted tax.
            var quantity = Quantity > 0 ? Quantity : 1;
            return new(Id, rateId, CostId, Name, CostDetailType.ToString(), CostType.ToString(),
                ChargeBasis.ToString(), CurrencyId, CurrencyName, CurrencyCode, CostAmount, SaleAmount,
                UtilityAmount, Quantity, Notes, ApplyDestinationTax, DestinationTaxRate, DestinationTaxAmount, BillToClient)
            {
                CommercialQuantity = Commercial?.Quantity ?? quantity,
                CommercialUnitCost = Commercial?.UnitCost ?? CostAmount,
                CommercialUnitSale = Commercial?.UnitSale ?? SaleAmount,
                CommercialCostSubtotal = Commercial?.CostSubtotal ?? CostAmount * quantity,
                CommercialSaleSubtotal = Commercial?.SaleSubtotal ?? SaleAmount * quantity,
                CommercialTaxAmount = Commercial?.TaxAmount ?? DestinationTaxAmount,
                CommercialSaleTotal = Commercial?.SaleTotal ?? SaleAmount * quantity + DestinationTaxAmount
            };
        }
    }

    internal sealed record Amounts(string Currency, decimal Cost, decimal Sale, decimal Tax, decimal Utility)
    {
        public decimal Total => Sale + Tax;
        public decimal Margin => Sale > 0 ? Utility / Sale * 100 : 0;
    }

    internal static async ValueTask<object?> AuthorizeFinancialReadAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
        async Task<bool> HasScopeAsync(string scope) =>
            (await authorization.AuthorizeAsync(http.User, resource: null, policyName: $"Scope:{scope}")).Succeeded;

        if (await HasScopeAsync("dhole.operations.quotes.view-financial-detail") ||
            (await HasScopeAsync("dhole.operations.costs.view") &&
             await HasScopeAsync("operations.cost.read") &&
             await HasScopeAsync("operations.finance.manage")))
            return await next(context);

        return Results.Forbid();
    }

    internal static async Task<IResult> ReadAsync(Guid caseId, long caseVersion, HttpContext http,
        IHttpClientFactory clients, IQueryDispatcher dispatcher, IRateRevisionRepository revisions,
        ICostRepository costs, CancellationToken ct)
    {
        if (!AuthenticationHeaderValue.TryParse(http.Request.Headers.Authorization.ToString(), out var bearer)
            || !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
            return Results.Forbid();

        Binding? binding;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                FormattableString.Invariant($"api/operations/cases/{caseId:D}/commercial/quote-reference?caseVersion={caseVersion}"));
            request.Headers.Authorization = bearer;
            using var response = await clients.CreateClient("DholeOperationsModification")
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized) return Results.Unauthorized();
            if (response.StatusCode == HttpStatusCode.Forbidden) return Results.Forbid();
            if (response.StatusCode == HttpStatusCode.Conflict) return Results.Conflict();
            if (response.StatusCode == HttpStatusCode.NotFound) return Results.NotFound();
            if (!response.IsSuccessStatusCode) return Results.StatusCode(503);
            binding = await response.Content.ReadFromJsonAsync<Binding>(cancellationToken: ct);
        }
        catch (HttpRequestException) { return Results.StatusCode(503); }
        catch (JsonException) { return Results.StatusCode(503); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Results.StatusCode(503); }

        if (binding is null || binding.CaseId != caseId || binding.CaseVersion != caseVersion ||
            binding.QuoteId == Guid.Empty || binding.OptionId == Guid.Empty || binding.Revision < 1)
            return Results.NotFound();

        var captured = (binding.AcceptedLines ?? []).ToLookup(line => line.RateDetailId);
        var result = await dispatcher.DispatchAsync(new GetRateByIdQuery(binding.OptionId), ct);
        if (result.IsFailure) return Results.NotFound();
        var rate = result.Value;
        if (rate.RevisionNumber != binding.Revision)
        {
            var history = await revisions.GetByRateHeaderIdAsync(binding.OptionId, ct);
            if (history.Where(item => item.RevisionNumber == binding.Revision).ToArray() is not [var revision])
                return Results.NotFound();

            ArchivedQuote? snapshot;
            try { snapshot = JsonSerializer.Deserialize<ArchivedQuote>(revision.SnapshotJson); }
            catch (JsonException) { return Results.NotFound(); }
            if (snapshot?.Details is null || snapshot.Id != binding.OptionId || snapshot.RevisionNumber != binding.Revision)
                return Results.NotFound();

            rate = rate with
            {
                QuoNumber = snapshot.QuoNumber, RateCode = snapshot.RateCode, CurrencyCode = snapshot.CurrencyCode, CurrencyName = snapshot.CurrencyName,
                AgentName = snapshot.AgentName, CarrierName = snapshot.CarrierName,
                Includes = snapshot.Includes, Excludes = snapshot.Excludes, SubjectTo = snapshot.SubjectTo,
                ExchangeRateApplied = snapshot.ExchangeRateApplied, ExchangeRateSale = snapshot.ExchangeRateSale,
                TotalCostAmount = snapshot.FinancialTotals?.TotalCostAmount ?? snapshot.TotalCostAmount,
                TotalSaleAmount = snapshot.FinancialTotals?.TotalSaleAmount ?? snapshot.TotalSaleAmount,
                TotalUtilityAmount = snapshot.FinancialTotals?.TotalUtilityAmount ?? snapshot.TotalUtilityAmount,
                TotalCostUsd = snapshot.TotalCostUsd, TotalSaleUsd = snapshot.TotalSaleUsd, TotalUtilityUsd = snapshot.TotalUtilityUsd,
                TotalCostCrc = snapshot.TotalCostCrc, TotalSaleCrc = snapshot.TotalSaleCrc, TotalUtilityCrc = snapshot.TotalUtilityCrc,
                MarginPercentage = snapshot.FinancialTotals?.MarginPercentage ?? snapshot.MarginPercentage,
                RateDetails = snapshot.Details.Select(line =>
                {
                    var detail = line.ToDetail(snapshot.Id);
                    return line.Commercial is null ? UniqueAcceptedLine(captured[line.Id])?.Apply(detail) ?? detail : detail;
                }).ToArray()
            };
        }

        var references = await costs.GetOperationalReferencesAsync(
            rate.RateDetails.Select(detail => detail.CostId).OfType<Guid>().Distinct().ToArray(), ct);
        var lines = rate.RateDetails.Select(detail =>
        {
            var source = detail.CostId is Guid costId ? references.GetValueOrDefault(costId) : null;
            var accepted = UniqueAcceptedLine(captured[detail.Id]);
            var category = accepted?.CommercialCategory ?? ((detail.CostDetailType, source?.PortRole) switch
            {
                ("InlandTransport", CostPortRole.Pol) => "pickup_origin",
                ("InlandTransport", CostPortRole.Poe or CostPortRole.Pod) => "delivery_destination",
                _ => detail.CostDetailType
            });
            var supplier = accepted?.SupplierName ?? (detail.CostDetailType switch
            {
                "AgentCharge" => source?.AgentName ?? rate.AgentName,
                "Freight" => source?.CarrierName ?? source?.AgentName ?? rate.CarrierName,
                _ => source?.CarrierName ?? source?.AgentName
            });
            var totals = new Amounts(Currency(detail.CurrencyCode, detail.CurrencyName),
                detail.CommercialCostSubtotal, detail.CommercialSaleSubtotal, detail.CommercialTaxAmount,
                detail.CommercialSaleSubtotal - detail.CommercialCostSubtotal);
            return new { detail.Id, detail.Name, Supplier = supplier, Category = category,
                ChargeBasis = detail.ChargeBasis == "PerLb" &&
                    (detail.CommercialQuantity != detail.Quantity || detail.CommercialUnitSale != detail.SaleAmount ||
                     detail.CommercialUnitCost != detail.CostAmount) ? "PerKg" : detail.ChargeBasis,
                Quantity = detail.CommercialQuantity, detail.Notes,
                UnitCost = detail.CommercialUnitCost, UnitSale = detail.CommercialUnitSale, Totals = totals };
        }).ToArray();

        var currencies = Aggregate(lines.Select(line => line.Totals));
        var currency = Currency(rate.CurrencyCode, rate.CurrencyName);
        var tax = currency switch
        {
            "USD" => rate.TotalTaxUsd,
            "CRC" => rate.TotalTaxCrc,
            _ => currencies.FirstOrDefault(item => item.Currency == currency)?.Tax ?? 0
        };
        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new
        {
            binding.CaseId, binding.CaseVersion, binding.QuoteId, binding.OptionId, binding.Revision, rate.QuoNumber, rate.RateCode,
            ExchangeRate = rate.ExchangeRateApplied is > 0 ? rate.ExchangeRateApplied : rate.ExchangeRateSale,
            rate.MarginPercentage,
            Conditions = new Conditions(binding.Conditions?.Includes ?? rate.Includes,
                binding.Conditions?.Excludes ?? rate.Excludes, binding.Conditions?.SubjectTo ?? rate.SubjectTo),
            Summary = new Amounts(currency, rate.TotalCostAmount, rate.TotalSaleAmount, tax, rate.TotalUtilityAmount),
            Currencies = currencies,
            Categories = lines.GroupBy(line => line.Category).Select(group => new
            {
                Category = group.Key, Lines = group, Totals = Aggregate(group.Select(line => line.Totals))
            })
        });
    }

    private static AcceptedLine? UniqueAcceptedLine(IEnumerable<AcceptedLine> lines) =>
        lines.Take(2).ToArray() is [var line] ? line : null;

    internal static Amounts[] Aggregate(IEnumerable<Amounts> lines) => lines.GroupBy(line => line.Currency)
        .Select(group => new Amounts(group.Key, group.Sum(line => line.Cost), group.Sum(line => line.Sale),
            group.Sum(line => line.Tax), group.Sum(line => line.Utility))).ToArray();

    internal static string Currency(string? code, string? name)
    {
        var value = code?.Trim().ToUpperInvariant();
        var label = name?.Trim().ToUpperInvariant();
        if (value is "USD" or "CRC") return value;
        if (label?.Contains("USD", StringComparison.Ordinal) is true) return "USD";
        if (label?.Contains("CRC", StringComparison.Ordinal) is true ||
            label?.Contains("COLON", StringComparison.Ordinal) is true ||
            label?.Contains("COLÓN", StringComparison.Ordinal) is true) return "CRC";
        if (value is { Length: 3 } && value.All(char.IsAsciiLetter) && value != "CUR") return value;
        return label switch
        {
            "DÓLAR" or "DÓLARES" or "DOLAR" or "DOLARES" => "USD",
            "COLÓN" or "COLONES" or "COLON" => "CRC",
            _ => label ?? value ?? ""
        };
    }
}
