using Dhole.Pricing.Api.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class LowMarginApprovedRecipientPolicyTests
{
    [TestMethod]
    public void OnlyAuthorizedNonSellersReceiveInternalApproval()
    {
        var pricing = new SellerDirectoryUser(Guid.NewGuid(), "pricing@example.com", "Pricing", null);
        var seller = new SellerDirectoryUser(Guid.NewGuid(), "seller@example.com", "Seller", null);
        var unauthorized = new SellerDirectoryUser(Guid.NewGuid(), "other@example.com", "Other", null);
        var invalid = new SellerDirectoryUser(Guid.Empty, "invalid@example.com", null, null);
        var recipients = LowMarginApprovedNotificationService.SelectAuthorizedRecipients(
            new[] { pricing, seller, pricing, invalid }, new[] { seller });
        Assert.AreEqual(1, recipients.Count);
        Assert.AreEqual(pricing.UserId, recipients[0].UserId);
        Assert.IsFalse(recipients.Any(x => x.UserId == unauthorized.UserId));
        Assert.AreEqual("pricing.rate.approve-low-margin", LowMarginApprovedNotificationService.RequiredScope);
    }

    [TestMethod]
    public void SharedSellerAddressCannotReceiveConfidentialEmail()
    {
        var seller = new SellerDirectoryUser(Guid.NewGuid(), "seller@example.com", null, null);
        var pricing = new SellerDirectoryUser(Guid.NewGuid(), " SELLER@example.com ", null, null);
        var recipients = LowMarginApprovedNotificationService.SelectAuthorizedRecipients(
            new[] { pricing }, new[] { seller });
        Assert.AreEqual(1, recipients.Count);
        Assert.IsNull(recipients[0].Email);
    }

    [TestMethod]
    public void NoAuthorizedRecipientsDoesNotFallBackToSeller()
    {
        var seller = new SellerDirectoryUser(Guid.NewGuid(), "seller@example.com", null, null);
        Assert.AreEqual(0, LowMarginApprovedNotificationService.SelectAuthorizedRecipients(
            Array.Empty<SellerDirectoryUser>(), new[] { seller }).Count);
    }
}
