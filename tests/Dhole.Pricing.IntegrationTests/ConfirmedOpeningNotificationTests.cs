using Dhole.Pricing.Api.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public class ConfirmedOpeningNotificationTests
{
    private static DynamicsOperationsBindingResolver.Link Link(string idtra) =>
        new(Guid.NewGuid(), idtra, "Regional", ["team@example.test"], DateTimeOffset.UtcNow);
    private static DynamicsOperationsBindingResolver.Result Result(string state, params DynamicsOperationsBindingResolver.Link[] links) =>
        new(Guid.NewGuid(), Guid.NewGuid(), state, links);

    [TestMethod]
    public void RequiresConfirmedBindingAndMatchingProjection()
    {
        var link = Link("IDTRA13104");
        Assert.IsFalse(ConfirmedOpeningNotificationWorker.IsReady(Result("Pending", link), "IDTRA13104", null));
        Assert.IsFalse(ConfirmedOpeningNotificationWorker.IsReady(Result("Confirmed", link), null, null));
        Assert.IsFalse(ConfirmedOpeningNotificationWorker.IsReady(Result("Confirmed", link), "IDTRA13105", null));
        Assert.IsTrue(ConfirmedOpeningNotificationWorker.IsReady(Result("Confirmed", link), "IDTRA13104", null));
    }

    [TestMethod]
    public void MultipleBindingsWaitForAllExpectedCasesAndTeams()
    {
        var first = Link("IDTRA13104");
        var second = Link("IDTRA13105");
        const string expected = "IDTRA999.13105, IDTRA999.13104";
        Assert.IsFalse(ConfirmedOpeningNotificationWorker.IsReady(Result("Confirmed", first), first.Idtra, expected));
        Assert.IsFalse(ConfirmedOpeningNotificationWorker.IsReady(Result("Confirmed", first, second with { TeamEmails = [] }), "IDTRA13104, IDTRA13105", expected));
        Assert.IsTrue(ConfirmedOpeningNotificationWorker.IsReady(Result("Confirmed", first, second), "IDTRA13104, IDTRA13105", expected));
    }
}
