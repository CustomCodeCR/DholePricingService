using Dhole.Pricing.Api.Authorization;
using Dhole.Pricing.Application.Abstractions.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class SaleWithdrawalRecipientPolicyTests
{
    private static PricingNotificationRecipient User(string? email) =>
        new(Guid.NewGuid(), email, null, null);

    [TestMethod]
    public void AcceptsTwoDistinctDirectoryUsersWithValidEmails()
    {
        var result = SaleWithdrawalAuthorization.ResolveRecipientEmails(
            [User("first@example.com"), User("second@example.com")]);
        CollectionAssert.AreEqual(new[] { "first@example.com", "second@example.com" }, result);
    }

    [TestMethod]
    public void RejectsMissingExtraDuplicateOrInvalidRecipients()
    {
        var first = User("first@example.com");
        var second = User("second@example.com");
        Assert.IsNull(SaleWithdrawalAuthorization.ResolveRecipientEmails([]));
        Assert.IsNull(SaleWithdrawalAuthorization.ResolveRecipientEmails([first]));
        Assert.IsNull(SaleWithdrawalAuthorization.ResolveRecipientEmails([first, second, User("third@example.com")]));
        Assert.IsNull(SaleWithdrawalAuthorization.ResolveRecipientEmails([first, first]));
        Assert.IsNull(SaleWithdrawalAuthorization.ResolveRecipientEmails([first, User("FIRST@example.com")]));
        Assert.IsNull(SaleWithdrawalAuthorization.ResolveRecipientEmails([first, User("invalid")]));
        Assert.IsNull(SaleWithdrawalAuthorization.ResolveRecipientEmails([first, User(null)]));
    }
}
