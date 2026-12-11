using Dhole.Pricing.Application.Features.Rates.SetRateStatus;
using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class RateStatusWorkflowTests
{
    [TestMethod]
    public void LinkedQuotation_IsIndependentDecision_AndCannotBecomeExpired()
    {
        var source = CreateRate(validTo: DateTime.UtcNow.Date.AddDays(-1));
        var acceptedId = Guid.NewGuid();
        AddFreight(source, cost: 80m, sale: 100m);
        source.SetAmounts(updatedBy: null);
        source.SetCommercialStatus(RateStatus.Sent, null, null);
        Assert.IsTrue(source.MarkExpired(DateTime.UtcNow.Date));

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            source.SetCommercialStatus(RateStatus.QUOVinculada, null, null));
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            source.SetCommercialStatus(RateStatus.QUOVinculada, null, null,
                linkedAcceptedRateId: source.Id));

        source.SetCommercialStatus(RateStatus.QUOVinculada, null, null,
            linkedAcceptedRateId: acceptedId);

        Assert.AreEqual(RateStatus.QUOVinculada, source.Status);
        Assert.AreEqual(acceptedId, source.LinkedAcceptedRateId);
        Assert.IsFalse(source.MarkExpired(DateTime.UtcNow.Date.AddDays(30)));

        source.SetCommercialStatus(RateStatus.QUOVinculada, null, null,
            linkedAcceptedRateId: acceptedId);
        Assert.AreEqual(acceptedId, source.LinkedAcceptedRateId);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            source.SetCommercialStatus(RateStatus.Sent, null, null));
    }

    [TestMethod]
    public void LinkedQuotation_RequiresDifferentAcceptedQuoteFromSameClient()
    {
        var source = CreateRate();
        var accepted = CreateRate("QUO-B7K2P-9X4M8Q");
        var accountId = Guid.NewGuid();
        source.ConfigureClientAccount(accountId);
        accepted.ConfigureClientAccount(accountId);

        Assert.IsFalse(RateAcceptedQuotationLinkPolicy.CanLink(source, accepted));
        AddFreight(accepted, cost: 80m, sale: 100m);
        accepted.SetAmounts(updatedBy: null);
        accepted.SetCommercialStatus(RateStatus.Sent, null, null);
        accepted.SetCommercialStatus(RateStatus.AcceptedByClient, null, null);

        Assert.IsTrue(RateAcceptedQuotationLinkPolicy.CanLink(source, accepted));
        Assert.IsFalse(RateAcceptedQuotationLinkPolicy.CanLink(accepted, accepted));

        var differentAccount = CreateRate("QUO-C7K2P-9X4M8Q");
        differentAccount.ConfigureClientAccount(Guid.NewGuid());
        Assert.IsFalse(RateAcceptedQuotationLinkPolicy.CanLink(differentAccount, accepted));

        var differentLead = CreateRate("QUO-D7K2P-9X4M8Q");
        differentLead.ConfigureClientLead(Guid.NewGuid());
        Assert.IsFalse(RateAcceptedQuotationLinkPolicy.CanLink(differentLead, accepted));
    }

    [TestMethod]
    public void QuoteReferences_IdtraCsvAndInternalReferences_RemainIndependent()
    {
        var rate = CreateRate();
        rate.SetIdtraNumber("IDTRA999.12565, IDTRA999.12566, IDTRA999.12565", updatedBy: null);
        rate.SetOtherReferences("  BL-2026-100 / PO-200  ", updatedBy: null);

        Assert.AreEqual("IDTRA999.12565, IDTRA999.12566", rate.IdtraNumber);
        Assert.AreEqual("BL-2026-100 / PO-200", rate.OtherReferences);

        rate.SetOtherReferences(string.Empty, updatedBy: null);

        Assert.AreEqual("IDTRA999.12565, IDTRA999.12566", rate.IdtraNumber);
        Assert.IsNull(rate.OtherReferences);
    }

    [TestMethod]
    public void QuoteReferences_InternalReferencesOverTwoThousandCharacters_AreRejected()
    {
        var rate = CreateRate();
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            rate.SetOtherReferences(new string('A', 2001), updatedBy: null));
    }

    [TestMethod]
    public void AdvanceRevision_AfterEachSavedEdit_IncrementsWithoutChangingSentStatus()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);

        Assert.AreEqual(1, rate.RevisionNumber);
        rate.AdvanceRevision(updatedBy: null);
        Assert.AreEqual(2, rate.RevisionNumber);
        Assert.AreEqual(RateStatus.Sent, rate.Status);

        rate.AdvanceRevision(updatedBy: null);
        Assert.AreEqual(3, rate.RevisionNumber);
        Assert.AreEqual(RateStatus.Sent, rate.Status);
    }

    [TestMethod]
    public void EditedSentRate_RequiresExplicitResendOfNewRevision()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);

        // Recalculating edited amounts invalidates the delivery of the previous revision.
        rate.SetAmounts(updatedBy: null);
        rate.AdvanceRevision(updatedBy: null, updateReason: "Actualización comercial");

        Assert.AreEqual(2, rate.RevisionNumber);
        Assert.AreEqual(RateStatus.Open, rate.Status);

        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);
        Assert.AreEqual(RateStatus.Sent, rate.Status);
    }

    [TestMethod]
    public void AdvanceRevision_DoesNotBypassMarginApproval()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 90m, sale: 100m);
        rate.SetAmounts(updatedBy: null);

        rate.AdvanceRevision(updatedBy: null);

        Assert.AreEqual(2, rate.RevisionNumber);
        Assert.AreEqual(RateStatus.PendingApproval, rate.Status);
        Assert.IsTrue(rate.RequiredApproval);
    }

    [TestMethod]
    public void AdvanceRevision_RequiresAcceptedRateToUseBeginRevision()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);
        rate.SetIdtraNumber("IDTRA-001", updatedBy: null);
        rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null, updatedBy: null);

        Assert.ThrowsExactly<InvalidOperationException>(() => rate.AdvanceRevision(updatedBy: null));
        rate.BeginRevision(updatedBy: null, modificationReason: "Nueva revisión");

        Assert.AreEqual(2, rate.RevisionNumber);
        Assert.AreEqual(RateStatus.Open, rate.Status);
    }

    [TestMethod]
    public void SetAmounts_MarginAtLeastTwelve_LeavesRateOpen()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 88m, sale: 100m);

        rate.SetAmounts(updatedBy: null);

        Assert.AreEqual(12m, rate.MarginPercentage);
        Assert.AreEqual(RateStatus.Open, rate.Status);
        Assert.IsFalse(rate.RequiredApproval);
    }

    [TestMethod]
    public void SetAmounts_MarginBelowTwelve_RequiresManagementApproval()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 90m, sale: 100m);

        rate.SetAmounts(updatedBy: null);

        Assert.AreEqual(10m, rate.MarginPercentage);
        Assert.AreEqual(RateStatus.PendingApproval, rate.Status);
        Assert.IsTrue(rate.RequiredApproval);
    }

    [TestMethod]
    public void ApprovedLowMargin_CanBeSentWithoutManualOpening()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 90m, sale: 100m);
        rate.SetAmounts(updatedBy: null);

        rate.SetApprovalMargin(updatedBy: null, isApproved: true);
        Assert.AreEqual(RateStatus.ApprovedByManagement, rate.Status);
        Assert.IsFalse(rate.RequiredApproval);

        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);
        Assert.AreEqual(RateStatus.Sent, rate.Status);
    }

    [TestMethod]
    public void PendingReapproval_WaitsForMarginApprovalBeforeResending()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 90m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetApprovalMargin(updatedBy: null, isApproved: true);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);
        rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null, updatedBy: null);

        rate.BeginRevision(updatedBy: null, modificationReason: "Cambio solicitado por vendedor");

        Assert.IsTrue(rate.PendingReapproval);
        Assert.AreEqual(RateStatus.PendingApproval, rate.Status);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null));

        rate.SetApprovalMargin(updatedBy: null, isApproved: true);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);

        Assert.AreEqual(RateStatus.Sent, rate.Status);
        Assert.IsTrue(rate.PendingReapproval);
    }

    [TestMethod]
    public void AutomaticallyApproveLowMargin_ByScope_LeavesRateOpen()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 90m, sale: 100m);
        rate.SetAmounts(updatedBy: null);

        rate.SetApprovalMargin(
            updatedBy: null,
            isApproved: true,
            openAfterAutomaticApproval: true
        );

        Assert.AreEqual(RateStatus.Open, rate.Status);
        Assert.IsFalse(rate.RequiredApproval);
    }

    [TestMethod]
    public void RejectLowMargin_UsesManagementRejection_AndCannotBeSent()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 90m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetApprovalMargin(updatedBy: null, isApproved: false);

        Assert.AreEqual(RateStatus.RejectedByManagement, rate.Status);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null)
        );
    }

    [TestMethod]
    public void CommercialFlow_MustMoveFromOpenToSentBeforeClientDecision()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null, updatedBy: null)
        );

        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);
        rate.SetIdtraNumber("IDTRA-2026-00125", updatedBy: null);
        rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null, updatedBy: null);

        Assert.AreEqual(RateStatus.AcceptedByClient, rate.Status);
        Assert.AreEqual("IDTRA999.2026-00125", rate.IdtraNumber);

        rate.SetIdtraNumber("IDTRA-2026-00127", updatedBy: null);

        Assert.AreEqual(RateStatus.AcceptedByClient, rate.Status);
        Assert.AreEqual("IDTRA999.2026-00127", rate.IdtraNumber);
    }

    [TestMethod]
    public void ClientAcceptance_CapturesActualTimestamp_AndDoesNotChangeOnSubsequentEdits()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);

        Assert.IsNull(rate.AcceptedAtUtc);
        var earliest = DateTime.UtcNow.AddSeconds(-1);
        rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null, updatedBy: null);
        var firstAcceptance = rate.AcceptedAtUtc;

        Assert.IsNotNull(firstAcceptance);
        Assert.IsTrue(firstAcceptance.Value >= earliest);
        Assert.AreEqual(DateTimeKind.Utc, firstAcceptance.Value.Kind);

        rate.SetIdtraNumber("IDTRA999.10001", updatedBy: null);
        rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null, updatedBy: null);
        Assert.AreEqual(firstAcceptance, rate.AcceptedAtUtc);

        rate.BeginRevision(updatedBy: null, modificationReason: "Ajuste comercial");
        Assert.IsTrue(rate.PendingReapproval);
        Assert.AreEqual(firstAcceptance, rate.AcceptedAtUtc);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);
        rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null, updatedBy: null);
        Assert.IsNotNull(rate.AcceptedAtUtc);
        Assert.AreEqual(firstAcceptance, rate.AcceptedAtUtc);
    }

    [TestMethod]
    public void PreviouslyAcceptedRevision_PreservesDateThroughExpiryAndReacceptance()
    {
        var rate = CreateRate(validTo: DateTime.UtcNow.Date.AddDays(-1));
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, null, null);
        rate.SetCommercialStatus(RateStatus.AcceptedByClient, null, null);
        var firstAcceptance = rate.AcceptedAtUtc;
        rate.BeginRevision(null, "Actualización");
        rate.SetCommercialStatus(RateStatus.Sent, null, null);
        Assert.IsTrue(rate.MarkExpired(DateTime.UtcNow.Date));
        Assert.IsTrue(rate.PendingReapproval);
        Assert.AreEqual(firstAcceptance, rate.AcceptedAtUtc);
        rate.SetCommercialStatus(RateStatus.AcceptedByClient, null, null);
        Assert.AreEqual(firstAcceptance, rate.AcceptedAtUtc);
    }

    [TestMethod]
    public void SentRate_CanBeAcceptedWithoutIdtra_AndAssignedLater()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);

        rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null, updatedBy: null);

        Assert.AreEqual(RateStatus.AcceptedByClient, rate.Status);
        Assert.IsNull(rate.IdtraNumber);

        rate.SetIdtraNumber("IDTRA-2026-00127", updatedBy: null);

        Assert.AreEqual(RateStatus.AcceptedByClient, rate.Status);
        Assert.AreEqual("IDTRA999.2026-00127", rate.IdtraNumber);
    }

    [TestMethod]
    public void OpenRate_CanBeAcceptedDirectlyWithoutIdtra_WhenAuthorized()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);

        rate.SetCommercialStatus(
            RateStatus.AcceptedByClient,
            reason: null,
            updatedBy: null,
            allowDirectClientDecision: true);

        Assert.AreEqual(RateStatus.AcceptedByClient, rate.Status);
        Assert.IsNull(rate.IdtraNumber);
    }

    [TestMethod]
    public void OpenPreviouslyIssuedQuote_CanBeRejectedDirectlyWithMandatoryReason()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);
        rate.SetAmounts(updatedBy: null);
        rate.AdvanceRevision(updatedBy: null, updateReason: "Cotización en ajuste");

        Assert.AreEqual(RateStatus.Open, rate.Status);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            rate.SetCommercialStatus(RateStatus.RejectedByClient,
                reason: "No aceptada", updatedBy: null));

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            rate.SetCommercialStatus(RateStatus.RejectedByClient,
                reason: "", updatedBy: null, allowDirectClientDecision: true));

        rate.SetCommercialStatus(RateStatus.RejectedByClient, reason: "Cliente no acepta",
            updatedBy: null, allowDirectClientDecision: true);
        Assert.AreEqual(RateStatus.RejectedByClient, rate.Status);
        Assert.AreEqual("Cliente no acepta", rate.ClosedReason);
    }

    [TestMethod]
    public void OpenPreviouslyIssuedQuote_CanBeAcceptedDirectlyAndRetainDecisionOnRetry()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);
        rate.SetAmounts(updatedBy: null);
        rate.AdvanceRevision(updatedBy: null, updateReason: "Ajuste");

        rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null,
            updatedBy: null, allowDirectClientDecision: true);
        var acceptedAt = rate.AcceptedAtUtc;

        Assert.AreEqual(RateStatus.AcceptedByClient, rate.Status);
        Assert.IsNotNull(acceptedAt);
        rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null,
            updatedBy: null, allowDirectClientDecision: true);
        Assert.AreEqual(acceptedAt, rate.AcceptedAtUtc);
    }

    [TestMethod]
    public void SentRate_CanBeMarkedRequestedByClient_WithoutClientDecision()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);

        rate.SetCommercialStatus(RateStatus.RequestedByClient, reason: null, updatedBy: null);

        Assert.AreEqual(RateStatus.RequestedByClient, rate.Status);
        Assert.AreNotEqual(RateStatus.AcceptedByClient, rate.Status);
        Assert.AreNotEqual(RateStatus.RejectedByClient, rate.Status);
    }

    [TestMethod]
    public void RequestedByClient_CanLaterBeAccepted()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);
        rate.SetCommercialStatus(RateStatus.RequestedByClient, reason: null, updatedBy: null);
        rate.SetIdtraNumber("IDTRA-2026-00126", updatedBy: null);

        rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null, updatedBy: null);

        Assert.AreEqual(RateStatus.AcceptedByClient, rate.Status);
    }

    [TestMethod]
    public void CloseRate_RequiresReason()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            rate.SetCommercialStatus(RateStatus.Closed, reason: " ", updatedBy: null)
        );
    }

    [TestMethod]
    public void CloseRate_PersistsReasonAndAuditMetadata()
    {
        var userId = Guid.NewGuid();
        var rate = CreateRate();
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);

        rate.SetCommercialStatus(
            RateStatus.Closed,
            reason: "El cliente pospuso el embarque.",
            updatedBy: userId
        );

        Assert.AreEqual(RateStatus.Closed, rate.Status);
        Assert.AreEqual("El cliente pospuso el embarque.", rate.ClosedReason);
        Assert.IsNotNull(rate.ClosedAtUtc);
        Assert.AreEqual(userId, rate.ClosedBy);
    }

    [TestMethod]
    public void AcceptedRate_CanBeCancelledWithMandatoryReason_WithoutLosingIdtra()
    {
        var actor = Guid.NewGuid();
        var rate = CreateRate(idtraNumber: "IDTRA-2026-00125");
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);
        rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null, updatedBy: null);

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            rate.SetCommercialStatus(RateStatus.Cancelled, reason: "", updatedBy: actor)
        );
        Assert.AreEqual(RateStatus.AcceptedByClient, rate.Status);

        rate.SetCommercialStatus(
            RateStatus.Cancelled,
            reason: "El cliente canceló la operación después de aceptarla.",
            updatedBy: actor
        );

        Assert.AreEqual(RateStatus.Cancelled, rate.Status);
        Assert.AreEqual("IDTRA999.2026-00125", rate.IdtraNumber);
        Assert.AreEqual("El cliente canceló la operación después de aceptarla.", rate.ClosedReason);
        Assert.AreEqual(actor, rate.ClosedBy);
        Assert.IsNotNull(rate.ClosedAtUtc);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null, updatedBy: actor)
        );
    }

    [TestMethod]
    public void AcceptedRate_CanBeRejectedLaterWithMandatoryReason()
    {
        var actor = Guid.NewGuid();
        var rate = CreateRate(idtraNumber: "IDTRA-2026-00126");
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);
        rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null, updatedBy: null);

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            rate.SetCommercialStatus(RateStatus.RejectedByClient, reason: null, updatedBy: actor)
        );
        rate.SetCommercialStatus(
            RateStatus.RejectedByClient,
            reason: "El cliente retiró su aceptación.",
            updatedBy: actor
        );

        Assert.AreEqual(RateStatus.RejectedByClient, rate.Status);
        Assert.AreEqual("El cliente retiró su aceptación.", rate.ClosedReason);
        Assert.AreEqual(actor, rate.ClosedBy);
        Assert.AreEqual("IDTRA999.2026-00126", rate.IdtraNumber);
    }

    [TestMethod]
    public void SentRate_CannotBeCancelledWithoutPriorAcceptance()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            rate.SetCommercialStatus(RateStatus.Cancelled, reason: "Motivo", updatedBy: null));
        Assert.AreEqual(RateStatus.Sent, rate.Status);
        Assert.IsNull(rate.ClosedReason);
    }

    [TestMethod]
    public void SetAmounts_WithIdtraAndQuo_DoesNotBypassMarginApproval()
    {
        var rate = CreateRate(idtraNumber: "IDTRA-2026-00125", quoNumber: "QUO-2026-00458");
        AddFreight(rate, cost: 95m, sale: 100m);

        rate.SetAmounts(updatedBy: null);

        Assert.AreEqual(RateStatus.PendingApproval, rate.Status);
        Assert.IsTrue(rate.RequiredApproval);
    }

    [TestMethod]
    public void SetAmounts_WithOnlyOneCommercialIdentifier_DoesNotAutoAccept()
    {
        var rate = CreateRate(idtraNumber: "IDTRA-2026-00125", quoNumber: null);
        AddFreight(rate, cost: 80m, sale: 100m);

        rate.SetAmounts(updatedBy: null);

        Assert.AreEqual(RateStatus.Open, rate.Status);
    }

    private static void AddFreight(RateHeader rate, decimal cost, decimal sale)
    {
        rate.AddRateDetail(
            rate.Id,
            costId: null,
            name: "Flete internacional",
            costDetailType: CostDetailType.Freight,
            costType: CostType.Variable,
            currencyId: rate.CurrencyId,
            currencyName: rate.CurrencyName,
            currencyCode: rate.CurrencyCode,
            costAmount: cost,
            saleAmount: sale,
            notes: null,
            quantity: 1,
            updatedBy: null
        );
    }

    [TestMethod]
    public void MarkExpired_WhenValidityEnded_ChangesActiveRateToExpired()
    {
        var today = DateTime.UtcNow.Date;
        var rate = CreateRate(validTo: today.AddDays(-1));
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);

        var changed = rate.MarkExpired(today);

        Assert.IsTrue(changed);
        Assert.AreEqual(RateStatus.Expired, rate.Status);
        Assert.IsFalse(rate.RequiredApproval);
    }

    [TestMethod]
    public void ExpiredRate_CanBeAcceptedWithoutRenewingValidity()
    {
        var today = DateTime.UtcNow.Date;
        var validTo = today.AddDays(-1);
        var rate = CreateRate(validTo: validTo);
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);
        Assert.IsTrue(rate.MarkExpired(today));

        rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null, updatedBy: null);

        Assert.AreEqual(RateStatus.AcceptedByClient, rate.Status);
        Assert.AreEqual(validTo, rate.ValidTo);
        Assert.IsNotNull(rate.AcceptedAtUtc);
    }

    [TestMethod]
    public void ExpiredRate_CanBeRejectedWithReasonAndPreservesValidity()
    {
        var today = DateTime.UtcNow.Date;
        var validTo = today.AddDays(-1);
        var actor = Guid.NewGuid();
        var rate = CreateRate(validTo: validTo);
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);
        Assert.IsTrue(rate.MarkExpired(today));
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            rate.SetCommercialStatus(RateStatus.RejectedByClient, reason: null, updatedBy: actor));

        rate.SetCommercialStatus(RateStatus.RejectedByClient,
            reason: "Cliente no acepta", updatedBy: actor);

        Assert.AreEqual(RateStatus.RejectedByClient, rate.Status);
        Assert.AreEqual(validTo, rate.ValidTo);
        Assert.AreEqual("Cliente no acepta", rate.ClosedReason);
        Assert.AreEqual(actor, rate.ClosedBy);
    }

    [TestMethod]
    public void MarkExpired_DoesNotReplaceClosedDecision()
    {
        var today = DateTime.UtcNow.Date;
        var rate = CreateRate(validTo: today.AddDays(-1));
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(
            RateStatus.Closed,
            reason: "La operación fue cerrada antes de vencer.",
            updatedBy: null
        );

        var changed = rate.MarkExpired(today);

        Assert.IsFalse(changed);
        Assert.AreEqual(RateStatus.Closed, rate.Status);
    }

    [TestMethod]
    public void Create_WithRandomQuoFormat_PreservesGeneratedCode()
    {
        var rate = CreateRate();

        Assert.AreEqual("QUO-A7K2P-9X4M8Q", rate.RateCode);
    }

    [TestMethod]
    public void Create_WithInvalidQuoFormat_Throws()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => CreateRate("QUO-A7K2!-9X4M8Q"));
    }

    [TestMethod]
    public void Create_WithLowercaseQuo_NormalizesToUppercase()
    {
        var rate = CreateRate("quo-a7k2p-9x4m8q");

        Assert.AreEqual("QUO-A7K2P-9X4M8Q", rate.RateCode);
    }

    [TestMethod]
    public void SellerCancellation_OnlyAcceptedQuote_CanBeCancelledWithReasonAndIdempotency()
    {
        var rate = CreateRate();
        AddFreight(rate, cost: 80m, sale: 100m);
        rate.SetAmounts(updatedBy: null);
        rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);
        rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null, updatedBy: null);
        var actor = Guid.NewGuid();

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            rate.SetCommercialStatus(RateStatus.Cancelled, reason: "  ", updatedBy: actor));
        rate.SetCommercialStatus(RateStatus.Cancelled, reason: "Operación cancelada", updatedBy: actor);
        var cancellationDate = rate.ClosedAtUtc;
        rate.SetCommercialStatus(RateStatus.Cancelled, reason: "Operación cancelada", updatedBy: actor);

        Assert.AreEqual(RateStatus.Cancelled, rate.Status);
        Assert.AreEqual("Operación cancelada", rate.ClosedReason);
        Assert.AreEqual(actor, rate.ClosedBy);
        Assert.AreEqual(cancellationDate, rate.ClosedAtUtc);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            rate.SetCommercialStatus(RateStatus.AcceptedByClient, reason: null, updatedBy: actor));
    }

    [TestMethod]
    public void SellerCancellation_NonAcceptedStates_AreRejected()
    {
        foreach (var origin in new[] { RateStatus.Open, RateStatus.Sent, RateStatus.RequestedByClient, RateStatus.Expired })
        {
            var rate = CreateRate(validTo: origin == RateStatus.Expired
                ? DateTime.UtcNow.Date.AddDays(-1) : null);
            AddFreight(rate, cost: 80m, sale: 100m);
            rate.SetAmounts(updatedBy: null);
            if (origin != RateStatus.Open)
                rate.SetCommercialStatus(RateStatus.Sent, reason: null, updatedBy: null);
            if (origin == RateStatus.RequestedByClient)
                rate.SetCommercialStatus(RateStatus.RequestedByClient, reason: null, updatedBy: null);
            if (origin == RateStatus.Expired)
                Assert.IsTrue(rate.MarkExpired(DateTime.UtcNow.Date));

            Assert.ThrowsExactly<InvalidOperationException>(() =>
                rate.SetCommercialStatus(RateStatus.Cancelled, reason: "Motivo", updatedBy: Guid.NewGuid()));
            Assert.AreEqual(origin, rate.Status);
            Assert.IsNull(rate.ClosedAtUtc);
        }
    }

    [TestMethod]
    public void PreviouslyAcceptedRevision_CanWithdrawSaleAcrossOpenSentRequestedAndExpired()
    {
        foreach (var origin in new[] { RateStatus.Open, RateStatus.Sent, RateStatus.RequestedByClient, RateStatus.Expired })
        foreach (var decision in new[] { RateStatus.Cancelled, RateStatus.RejectedByClient })
        {
            var rate = CreateRate(idtraNumber: "IDTRA-2026-00125",
                validTo: origin == RateStatus.Expired ? DateTime.UtcNow.Date.AddDays(-1) : null);
            AddFreight(rate, cost: 80m, sale: 100m);
            rate.SetAmounts(updatedBy: null);
            rate.SetCommercialStatus(RateStatus.Sent, null, null);
            rate.SetCommercialStatus(RateStatus.AcceptedByClient, null, null);
            var acceptedAt = rate.AcceptedAtUtc;
            var idtra = rate.IdtraNumber;
            var quo = rate.RateCode;
            rate.BeginRevision(null, "Cambio de tarifa");
            if (origin != RateStatus.Open)
                rate.SetCommercialStatus(RateStatus.Sent, null, null);
            if (origin == RateStatus.RequestedByClient)
                rate.SetCommercialStatus(RateStatus.RequestedByClient, null, null);
            if (origin == RateStatus.Expired)
                Assert.IsTrue(rate.MarkExpired(DateTime.UtcNow.Date));
            Assert.AreEqual(origin, rate.Status);
            Assert.IsTrue(rate.HasActiveCommercialAcceptance());
            var actor = Guid.NewGuid();
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                rate.SetCommercialStatus(decision, " ", actor));
            rate.SetCommercialStatus(decision, "Cambio de tarifa", actor);
            var closedAt = rate.ClosedAtUtc;
            rate.SetCommercialStatus(decision, "Cambio de tarifa", actor);
            Assert.AreEqual(decision, rate.Status);
            Assert.AreEqual(acceptedAt, rate.AcceptedAtUtc);
            Assert.AreEqual(idtra, rate.IdtraNumber);
            Assert.AreEqual(quo, rate.RateCode);
            Assert.AreEqual("Cambio de tarifa", rate.ClosedReason);
            Assert.AreEqual(actor, rate.ClosedBy);
            Assert.AreEqual(closedAt, rate.ClosedAtUtc);
            Assert.IsFalse(rate.PendingReapproval);
            Assert.IsFalse(rate.HasActiveCommercialAcceptance());
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                rate.SetCommercialStatus(RateStatus.AcceptedByClient, null, actor));
        }
    }

    [TestMethod]
    public void PriorAcceptancePolicy_ExcludesTerminalStatesAndNeverAcceptedQuotes()
    {
        foreach (var state in new[] { RateStatus.Closed, RateStatus.Cancelled, RateStatus.RejectedByClient, RateStatus.QUOVinculada })
            Assert.IsFalse(RateHeader.HasActiveCommercialAcceptance(state, true, DateTime.UtcNow));
        Assert.IsFalse(RateHeader.HasActiveCommercialAcceptance(RateStatus.Open, false, null));
        Assert.IsTrue(RateHeader.HasActiveCommercialAcceptance(RateStatus.PendingApproval, true, null));
        Assert.IsTrue(RateHeader.HasActiveCommercialAcceptance(RateStatus.ApprovedByManagement, false, DateTime.UtcNow));
    }

    private static RateHeader CreateRate(
        string rateCode = "QUO-A7K2P-9X4M8Q",
        string? idtraNumber = null,
        string? quoNumber = null,
        DateTime? validTo = null
    )
    {
        var today = DateTime.UtcNow.Date;
        var resolvedValidTo = validTo ?? today.AddDays(30);
        var resolvedValidFrom = resolvedValidTo < today
            ? resolvedValidTo.AddDays(-30)
            : today;

        return RateHeader.Create(
            rateCode,
            sourceImportFclRateId: null,
            agentId: Guid.NewGuid(),
            agentName: "Agente",
            agentCode: "AGT",
            carrierId: Guid.NewGuid(),
            carrierName: "Naviera",
            carrierCode: "CAR",
            polId: Guid.NewGuid(),
            polName: "Shanghai",
            polCode: "CNSHA",
            poeId: Guid.NewGuid(),
            poeName: "Caldera",
            poeCode: "CRCAL",
            podId: Guid.NewGuid(),
            podName: "San José",
            podCode: "CRSJO",
            containerTypeId: Guid.NewGuid(),
            containerTypeName: "40HC",
            containerTypeCode: "40HC",
            incotermId: null,
            incotermName: null,
            incotermCode: null,
            currencyId: Guid.NewGuid(),
            currencyName: "Dólar",
            currencyCode: "USD",
            freeDays: 7,
            validFrom: resolvedValidFrom,
            validTo: resolvedValidTo,
            containerQuantity: 1,
            clientName: "Cliente",
            idtraNumber,
            quoNumber,
            includes: null,
            subjectTo: null,
            excludes: null,
            transitTime: "20 días",
            rateType: RateType.Tariff,
            createdBy: null
        );
    }
}
