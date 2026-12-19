using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dhole.Pricing.Domain.Rates;

namespace Dhole.Pricing.Api.Services;

public sealed class DynamicsOperationsBindingResolver(IHttpClientFactory clients, IConfiguration config)
{
    public sealed record Link(Guid CaseId, string Idtra, string? Team = null,
        string[]? TeamEmails = null, DateTimeOffset? OpenedAtUtc = null,
        string[]? Instructions = null, bool Linked = false);
    public sealed record Result(Guid RateId, Guid AccountId, string State, Link[] Links)
    {
        public string? Idtras => State == "Confirmed" && Links.Length > 0
            ? string.Join(", ", Links.Select(l => l.Idtra.Trim())) : null;
        public string? BlockReason => State switch
        {
            "Confirmed" => null,
            "Missing" => "Operations no confirma un IDTRA vinculado.",
            "Pending" => "Operations tiene una vinculación o desvinculación pendiente.",
            "Inconsistent" => "Operations reporta una vinculación inconsistente.",
            "Forbidden" => "Operations rechazó la identidad de servicio de Pricing.",
            "AccountMissing" => "La cotización no tiene una cuenta CRM verificable.",
            _ => "No se pudo verificar la vinculación con Operations."
        };
    }

    public async Task<Result> ResolveAsync(Guid rateId, Guid? accountId, string? projectedIdtras, long version, CancellationToken ct, bool includeOpeningDetails = false)
    {
        Result Failure(string state) => new(rateId, accountId ?? Guid.Empty, state, []);
        if (!accountId.HasValue || accountId == Guid.Empty) return Failure("AccountMissing");
        var key = config["Operations:PricingDynamicsBinding:InternalServiceKey"];
        if (string.IsNullOrWhiteSpace(key)) return Failure("Unavailable");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"api/internal/operations/dynamics-binding/{rateId:D}")
            {
                Content = JsonContent.Create(new { accountId, projectedIdtras, projectionVersion = version, includeOpeningDetails })
            };
            request.Headers.Add("X-Dhole-Pricing-Binding-Key", key);
            using var response = await clients.CreateClient("DholeOperationsModification").SendAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return Failure("Forbidden");
            if (!response.IsSuccessStatusCode) return Failure("Unavailable");
            var result = await response.Content.ReadFromJsonAsync<Result>(cancellationToken: ct);
            if (result is null || result.RateId != rateId || result.AccountId != accountId || result.Links is null ||
                result.State is not ("Confirmed" or "Missing" or "Pending" or "Inconsistent"))
                return Failure("Inconsistent");
            if (result.State == "Confirmed" && (result.Links.Length is < 1 or > 30 ||
                result.Links.Any(l => l.CaseId == Guid.Empty || string.IsNullOrWhiteSpace(l.Idtra)) ||
                result.Links.Select(l => l.CaseId).Distinct().Count() != result.Links.Length ||
                IdtraNumberNormalizer.Parse(result.Idtras).Length != result.Links.Length))
                return Failure("Inconsistent");
            return result;
        }
        catch (HttpRequestException) { return Failure("Unavailable"); }
        catch (JsonException) { return Failure("Inconsistent"); }
        catch (InvalidOperationException) { return Failure("Inconsistent"); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Failure("Unavailable"); }
    }
}
