using Dhole.Pricing.Api.Services;
using Dhole.Pricing.Persistence.Messaging;
using System.Text.Json;
using Dhole.Pricing.Domain.Rates.Enums;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class AcceptedRateIdtraNotificationPolicyTests
{
    [TestMethod]
    public void SellerAcceptanceDoesNotRequireAperturas()
    {
        Assert.AreEqual(
            "pricingcf@castrofallas.com",
            AcceptedRateOpeningsNotificationService.RecipientFor(RateAcceptanceActor.Seller));
        CollectionAssert.AreEqual(
            new[] { "pricingcf@castrofallas.com" },
            AcceptedRateOpeningsNotificationService.CopyRecipientsFor(RateAcceptanceActor.Seller));
    }

    [TestMethod]
    public void SellerAcceptanceCopiesOnlyTheAssignedSellerWithNoDuplicatesOrInvalidAddresses()
    {
        CollectionAssert.AreEqual(
            new[] { "pricingcf@castrofallas.com", "rchaves@castrofallas.com" },
            AcceptedRateOpeningsNotificationService.CopyRecipientsFor(
                RateAcceptanceActor.Seller,
                [
                    " RChaves@castrofallas.com ",
                    "rchaves@castrofallas.com",
                    "pricingcf@castrofallas.com",
                    "aperturatramites@grupocastrofallas.com",
                    "dirección inválida",
                ]));
    }

    [TestMethod]
    public void PricingAcceptanceCopiesPricingAndAssignedSeller()
    {
        CollectionAssert.AreEqual(
            new[] { "pricingcf@castrofallas.com", "rchaves@castrofallas.com" },
            AcceptedRateOpeningsNotificationService.CopyRecipientsFor(
                RateAcceptanceActor.Pricing,
                ["rchaves@castrofallas.com"]));
    }

    [TestMethod]
    public void PricingAcceptanceDoesNotRequireAperturas()
    {
        Assert.AreEqual(
            "pricingcf@castrofallas.com",
            AcceptedRateOpeningsNotificationService.RecipientFor(RateAcceptanceActor.Pricing));
        CollectionAssert.AreEqual(
            new[] { "pricingcf@castrofallas.com" },
            AcceptedRateOpeningsNotificationService.CopyRecipientsFor(RateAcceptanceActor.Pricing));
    }

    [TestMethod]
    public void NotificationIsOnlyForAcceptedRatesWithoutIdtra()
    {
        Assert.IsTrue(AcceptedRateOpeningsNotificationService.HasPendingIdtra(
            RateStatus.AcceptedByClient, null));
        Assert.IsTrue(AcceptedRateOpeningsNotificationService.HasPendingIdtra(
            RateStatus.AcceptedByClient, " "));
        Assert.IsFalse(AcceptedRateOpeningsNotificationService.HasPendingIdtra(
            RateStatus.AcceptedByClient, "IDTRA-123"));
        // IDTRA presentado junto con la aceptación: no generar ni preparar email.
        Assert.IsFalse(AcceptedRateOpeningsNotificationService.HasPendingIdtra(
            RateStatus.AcceptedByClient, null, "IDTRA-123"));
        Assert.IsFalse(AcceptedRateOpeningsNotificationService.HasPendingIdtra(
            RateStatus.AcceptedByClient, " ", "  IDTRA-2026-009  "));
        Assert.IsTrue(AcceptedRateOpeningsNotificationService.HasPendingIdtra(
            RateStatus.AcceptedByClient, null, " "));
        Assert.IsFalse(AcceptedRateOpeningsNotificationService.HasPendingIdtra(
            RateStatus.Sent, null));
    }

    [TestMethod]
    public void DeferredConfirmationDoesNotClaimEmailWasQueued()
    {
        var result = new AcceptedOpeningQueueResult(false, "Pricing.OpeningNotificationDeferred", "Waiting");
        Assert.IsTrue(result.Handled);
        Assert.IsFalse(result.Queued);
    }

    [TestMethod]
    public void AssignedIdtraIsHandledWithoutClaimingEmailWasQueued()
    {
        var result = AcceptedOpeningQueueResult.IdtraAssigned();
        Assert.IsFalse(result.Queued);
        Assert.IsTrue(result.Suppressed);
        Assert.IsTrue(result.Handled);
        Assert.IsFalse(new AcceptedOpeningQueueResult(false, "failure", "failure").Handled);
        Assert.IsFalse(AcceptedRateOpeningsNotificationService.HasPendingIdtra(
            RateStatus.AcceptedByClient, "IDTRA999.12933"));
    }

    [DataTestMethod]
    [DataRow("pricing.rate.accepted.idtra-pending", true)]
    [DataRow("pricing.rate.accepted.opening", true)]
    [DataRow("pricing.rate.accepted.notice", true)]
    [DataRow("pricing.rate.sent", false)]
    public void OutboxGuardTargetsOnlyOpeningEmails(string notificationType, bool expected)
    {
        var id = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new { notificationType, entityId = id.ToString() });
        Assert.AreEqual(expected, OpeningNotificationIdtraGuard.TryGetOpeningRateId(
            "notifications.notification.requested", payload, out var parsed));
        if (expected) Assert.AreEqual(id, parsed);
        Assert.IsFalse(OpeningNotificationIdtraGuard.TryGetOpeningRateId(
            "pricing.rate.accepted.v1", payload, out _));
    }

    [TestMethod]
    public void OpeningPartnersUseTheAcceptedRateAgentAndCarrier()
    {
        var (agent, shippingLine) = AcceptedRateOpeningsNotificationService.ResolveOpeningPartners(
            " Agente Internacional ", "Agente Alternativo", " Naviera de la QUO ", "Marítimo");
        Assert.AreEqual("Agente Internacional", agent);
        Assert.AreEqual("Naviera de la QUO", shippingLine);
    }

    [TestMethod]
    public void OpeningPartnersDoNotInventShippingLineForLandTransport()
    {
        var (agent, shippingLine) = AcceptedRateOpeningsNotificationService.ResolveOpeningPartners(
            null, "Agente LCL", "Transportista Terrestre", "Terrestre");
        Assert.AreEqual("Agente LCL", agent);
        Assert.AreEqual("No aplica", shippingLine);
    }

    [TestMethod]
    public void OpeningPartnersShowPendingForMissingMaritimeDetails()
    {
        var (agent, shippingLine) = AcceptedRateOpeningsNotificationService.ResolveOpeningPartners(
            " — ", null, null, "Multimodal");
        Assert.AreEqual("Pendiente de confirmar", agent);
        Assert.AreEqual("Pendiente de confirmar", shippingLine);
    }
}
