using System.Net.Http.Json;
using Dhole.Pricing.Application.Abstractions.Reports;
using Dhole.Pricing.Contracts.Rates.Response;

namespace Dhole.Pricing.Infrastructure.Reports;

public sealed class PricingReportsHttpClient(HttpClient httpClient, PricingReportsOptions options) : IPricingReportsClient
{
    public Task<GeneratedRateDocumentDto> GenerateAsync(
        string templateCode,
        string format,
        string dataJson,
        string fileName,
        string? sheetName = null,
        CancellationToken cancellationToken = default) =>
        GenerateCoreAsync(
            $"/api/internal/reports/templates/{Uri.EscapeDataString(templateCode)}/generate",
            options.TemplateKey,
            format,
            dataJson,
            fileName,
            sheetName,
            cancellationToken);

    public async Task<GeneratedRateDocumentDto> GenerateGroupedPricingQuoteAsync(
        string parentQuoteNumber,
        IReadOnlyList<PricingQuoteGroupDocumentItem> alternatives,
        CancellationToken cancellationToken = default)
    {
        using var response = await PostAsync(
            "/api/internal/reports/quote-groups/generate",
            options.QuoteGroupKey,
            new { parentQuoteNumber, alternatives },
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException(
                $"Reports respondió HTTP {(int)response.StatusCode}: {detail}",
                null, response.StatusCode);
        }
        var content = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        var name = response.Content.Headers.ContentDisposition?.FileNameStar
            ?? response.Content.Headers.ContentDisposition?.FileName
            ?? $"{parentQuoteNumber}.pdf";
        return new GeneratedRateDocumentDto(
            name.Trim('"'),
            response.Content.Headers.ContentType?.ToString() ?? "application/pdf",
            content);
    }

    public Task<GeneratedRateDocumentDto> GenerateTabularAsync(
        string format,
        string dataJson,
        string fileName,
        string? sheetName = null,
        CancellationToken cancellationToken = default) =>
        GenerateCoreAsync(
            "/api/internal/reports/tabular/generate",
            options.TabularKey,
            format,
            dataJson,
            fileName,
            sheetName,
            cancellationToken);

    private async Task<HttpResponseMessage> PostAsync<T>(
        string path, string key, T body, CancellationToken cancellationToken)
    {
        options.ValidateKeys();
        if (string.IsNullOrWhiteSpace(options.InternalServiceKeyHeader))
            throw new InvalidOperationException("Reports credential header is required.");
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add(options.InternalServiceKeyHeader, key);
        return await httpClient.SendAsync(request, cancellationToken);
    }

    private async Task<GeneratedRateDocumentDto> GenerateCoreAsync(
        string path,
        string key,
        string format,
        string dataJson,
        string fileName,
        string? sheetName,
        CancellationToken cancellationToken)
    {
        var request = new
        {
            format,
            dataJson,
            fileName,
            sheetName
        };

        using var response = await PostAsync(
            path,
            key,
            request,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException(
                $"Reports respondió HTTP {(int)response.StatusCode}: {detail}",
                null,
                response.StatusCode);
        }

        var content = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        var contentType = response.Content.Headers.ContentType?.ToString()
            ?? "application/octet-stream";
        var responseFileName = response.Content.Headers.ContentDisposition?.FileNameStar
            ?? response.Content.Headers.ContentDisposition?.FileName
            ?? $"{fileName}.{format}";

        return new GeneratedRateDocumentDto(
            responseFileName.Trim('"'),
            contentType,
            content);
    }
}
