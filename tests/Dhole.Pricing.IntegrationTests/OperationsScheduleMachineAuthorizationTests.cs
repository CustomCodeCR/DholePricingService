using System.Security.Claims;
using Dhole.Pricing.Api.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class OperationsScheduleMachineAuthorizationTests
{
    [TestMethod]
    public void RequiresDedicatedCredentialAndRejectsHumanSharedAndMissingCredentials()
    {
        var key = new string('a', 64);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Pricing:OperationsScheduleKey"] = key,
            ["INTERNAL_SERVICE_KEY"] = new string('b', 64)
        }).Build();
        var http = new DefaultHttpContext();
        Assert.IsFalse(OperationsScheduleMachineAuthorization.Allows(http, config));
        http.Request.Headers[OperationsScheduleMachineAuthorization.Header] = new string('b', 64);
        Assert.IsFalse(OperationsScheduleMachineAuthorization.Allows(http, config));
        http.Request.Headers[OperationsScheduleMachineAuthorization.Header] = key;
        Assert.IsTrue(OperationsScheduleMachineAuthorization.Allows(http, config));
        http.Request.Headers.Authorization = "Bearer not-a-machine-credential";
        Assert.IsFalse(OperationsScheduleMachineAuthorization.Allows(http, config));
        http.Request.Headers.Remove("Authorization");
        http.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("scope", "dhole.operations.consolidation-itineraries.edit") }, "test"));
        Assert.IsFalse(OperationsScheduleMachineAuthorization.Allows(http, config));
        http.User = new ClaimsPrincipal(new ClaimsIdentity());
        config["INTERNAL_SERVICE_KEY"] = key;
        Assert.IsFalse(OperationsScheduleMachineAuthorization.Allows(http, config));
    }
}
