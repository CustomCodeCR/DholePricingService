using Dhole.Pricing.Api.Authorization;
using Dhole.Pricing.Application.Features.Rates.SetRateStatus;
using System.Text.Json;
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

    [TestMethod]
    public async Task DeferredWithdrawalResolvesOnlyExplicitScopeAndPreservesIdempotency()
    {
        var provider = new TestRecipientProvider([User("first@example.com"), User("second@example.com")]);
        const string source = """{"notificationType":"pricing.sale.withdrawn","recipientScope":"pricing.sale.withdraw.notify","idempotencyKey":"withdrawal-123","payload":{"reason":"Cambio de tarifa"}}""";
        var prepared = await SaleWithdrawalNotificationPolicy.PrepareAsync(
            SaleWithdrawalNotificationPolicy.NotificationEvent, source, provider);
        using var document = JsonDocument.Parse(prepared);
        Assert.AreEqual("pricing.sale.withdraw.notify", provider.LastScope);
        Assert.AreEqual("withdrawal-123", document.RootElement.GetProperty("idempotencyKey").GetString());
        Assert.AreEqual("Cambio de tarifa", document.RootElement.GetProperty("payload").GetProperty("reason").GetString());
        Assert.IsFalse(document.RootElement.TryGetProperty("recipientScope", out _));
        Assert.AreEqual(2, document.RootElement.GetProperty("recipients").GetArrayLength());
    }

    [TestMethod]
    public async Task DeferredWithdrawalNeverPublishesWithoutTwoAuthorizedRecipients()
    {
        var provider = new TestRecipientProvider([User("first@example.com")]);
        const string source = """{"notificationType":"pricing.sale.withdrawn","recipientScope":"pricing.sale.withdraw.notify"}""";
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            SaleWithdrawalNotificationPolicy.PrepareAsync(
                SaleWithdrawalNotificationPolicy.NotificationEvent, source, provider));
    }

    [TestMethod]
    public async Task LegacyAndUnrelatedNotificationsAreNotReResolved()
    {
        var provider = new TestRecipientProvider([]);
        const string legacy = """{"notificationType":"pricing.sale.withdrawn","recipients":[{"address":"existing@example.com"}]}""";
        const string unrelated = """{"notificationType":"other","recipientScope":"pricing.sale.withdraw.notify"}""";
        Assert.AreEqual(legacy, await SaleWithdrawalNotificationPolicy.PrepareAsync(
            SaleWithdrawalNotificationPolicy.NotificationEvent, legacy, provider));
        Assert.AreEqual(unrelated, await SaleWithdrawalNotificationPolicy.PrepareAsync(
            SaleWithdrawalNotificationPolicy.NotificationEvent, unrelated, provider));
        Assert.IsNull(provider.LastScope);
    }

    private sealed class TestRecipientProvider(IReadOnlyCollection<PricingNotificationRecipient> recipients)
        : IPricingNotificationRecipientProvider
    {
        public string? LastScope { get; private set; }

        public Task<IReadOnlyCollection<PricingNotificationRecipient>> GetPricingRecipientsAsync(
            CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("General Pricing recipients must never be used.");

        public Task<IReadOnlyCollection<PricingNotificationRecipient>> GetRecipientsByScopeAsync(
            string requiredScope, CancellationToken cancellationToken = default)
        {
            LastScope = requiredScope;
            return Task.FromResult(recipients);
        }
    }
}
