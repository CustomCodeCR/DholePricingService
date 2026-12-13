using System.Security.Claims;
using Dhole.Pricing.Api.Authorization;
using Microsoft.AspNetCore.Http;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class RouteCatalogAuthorizationTests
{
    [TestMethod]
    [DataRow(true, true, true, "pricing", "dhole-route-discovery", "", true)]
    [DataRow(false, true, true, "pricing", "dhole-route-discovery", "", false)]
    [DataRow(true, false, true, "pricing", "dhole-route-discovery", "", false)]
    [DataRow(true, true, false, "pricing", "dhole-route-discovery", "", false)]
    [DataRow(true, true, true, "auth", "dhole-route-discovery", "", false)]
    [DataRow(true, true, true, "pricing", "other-service", "", false)]
    [DataRow(true, true, true, "pricing", "", "", false)]
    [DataRow(true, true, true, "pricing", "dhole-route-discovery", "session_id", false)]
    [DataRow(true, true, true, "pricing", "dhole-route-discovery", "sid", false)]
    [DataRow(true, true, true, "pricing", "dhole-route-discovery", "impersonation", false)]
    public void RequiresDedicatedMachineCapability(bool authenticated, bool machine, bool exactScope,
        string target, string source, string extraClaim, bool expected)
    {
        var claims = new List<Claim>
        {
            new("sub", machine ? "31b0f3f4-9187-4667-b85c-b871ce6399ab" : Guid.NewGuid().ToString()),
            new("scope", exactScope ? RouteCatalogAuthorization.Scope : "integrations.thirdparty.manage * dhole.pricing.internal.*"),
            new("integration_target", target),
            new("integration_source", source)
        };
        if (extraClaim.Length > 0) claims.Add(new(extraClaim, "true"));
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticated ? "jwt" : null)) };
        Assert.AreEqual(expected, RouteCatalogAuthorization.Allows(http));
    }
}
