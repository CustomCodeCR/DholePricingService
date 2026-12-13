using Dhole.Pricing.Api.Extensions;

namespace Dhole.Pricing.Api.Authorization;

// Machine-only metadata capability. Human role grants and wildcard scopes do not authorize this endpoint.
public static class RouteCatalogAuthorization
{
    public const string Scope = "dhole.pricing.internal.third-party-route-catalog.view";
    private static readonly Guid GatewayDiscoveryId = Guid.Parse("31b0f3f4-9187-4667-b85c-b871ce6399ab");

    public static bool Allows(HttpContext http) =>
        http.User.Identity?.IsAuthenticated == true &&
        http.GetCurrentUserId() == GatewayDiscoveryId &&
        !http.User.Claims.Any(c => c.Type is "session_id" or "sid" or "impersonation" or "impersonator_id" or "impersonated_by") &&
        http.User.HasClaim("integration_source", "dhole-route-discovery") &&
        http.User.HasClaim("integration_target", "pricing") &&
        http.User.Claims.Where(c => c.Type is "scope" or "scp" or "scopes")
            .SelectMany(c => c.Value.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries))
            .Contains(Scope, StringComparer.Ordinal);
}
