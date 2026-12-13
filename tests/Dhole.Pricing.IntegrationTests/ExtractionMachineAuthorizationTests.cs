using Dhole.Pricing.Api.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class ExtractionMachineAuthorizationTests
{
    [TestMethod]
    public void IndependentKeysRejectMissingWrongSharedAndMixedCredentials()
    {
        var import = new string('a', 32);
        var learning = new string('b', 32);
        var values = new Dictionary<string, string?> {
            ["Pricing:Internal:ExtractionImportKey"] = import,
            ["Pricing:Internal:ExtractionLearningKey"] = learning
        };
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var http = new DefaultHttpContext();
        Assert.IsFalse(ExtractionMachineAuthorization.Allows(http, config, true));
        http.Request.Headers[ExtractionMachineAuthorization.ImportHeader] = import;
        Assert.IsTrue(ExtractionMachineAuthorization.Allows(http, config, true));
        Assert.IsFalse(ExtractionMachineAuthorization.Allows(http, config, false));
        http.Request.Headers[ExtractionMachineAuthorization.ImportHeader] = learning;
        Assert.IsFalse(ExtractionMachineAuthorization.Allows(http, config, true));
        http.Request.Headers[ExtractionMachineAuthorization.ImportHeader] = import;
        http.Request.Headers["Authorization"] = "Bearer invalid";
        Assert.IsFalse(ExtractionMachineAuthorization.Allows(http, config, true));
        http.Request.Headers.Clear();
        http.Request.Headers[ExtractionMachineAuthorization.LearningHeader] = learning;
        Assert.IsTrue(ExtractionMachineAuthorization.Allows(http, config, false));
        config["Pricing:Internal:ExtractionImportKey"] = learning;
        Assert.IsFalse(ExtractionMachineAuthorization.Allows(http, config, false));
    }
}
