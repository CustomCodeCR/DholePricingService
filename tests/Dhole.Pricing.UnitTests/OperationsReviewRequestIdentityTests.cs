using System.Text.Json;
using Dhole.Pricing.Domain.Rates.Entities;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class OperationsReviewRequestIdentityTests
{
    private static PricingOperationsReviewRequest Copy(PricingOperationsReviewRequest source) => new()
    {
        OperationsRequestId = source.OperationsRequestId, CaseId = source.CaseId,
        CompanyId = source.CompanyId, Idtra = source.Idtra, ServiceId = source.ServiceId,
        ServiceCode = source.ServiceCode, QuoteId = source.QuoteId,
        AcceptedOptionId = source.AcceptedOptionId, RequestedBy = source.RequestedBy,
        Reason = source.Reason
    };

    private static PricingOperationsReviewRequest Original() => new()
    {
        OperationsRequestId = Guid.NewGuid(), CaseId = Guid.NewGuid(), CompanyId = Guid.NewGuid(),
        Idtra = "IDTRA12345", ServiceId = Guid.NewGuid(), ServiceCode = "QUOTE_DISCREPANCY",
        QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(),
        RequestedBy = Guid.NewGuid(), Reason = "Operational cost change"
    };

    [TestMethod]
    public void VerifiedRequesterIsIndependentOfCommercialHistory()
    {
        var review = Original();
        var requestedAt = review.RequestedAtUtc;
        var pricingOwner = Guid.NewGuid();
        review.LockedByUserId = pricingOwner;
        review.Status = "REJECTED";
        var sender = Guid.NewGuid();
        var sentAt = requestedAt.AddMinutes(10);

        Assert.IsFalse(review.RecordRequester(null, null, null, null));
        Assert.IsTrue(review.RecordRequester(sender, "María Solís", "Origen", sentAt));
        Assert.IsFalse(review.RecordRequester(sender, "María Solís", "Destino", sentAt.AddDays(1)));
        Assert.AreEqual(sender, review.SubmittedBy);
        Assert.AreEqual("María Solís", review.SubmittedByName);
        Assert.AreEqual("Origen", review.SubmittedByTeam);
        Assert.AreEqual(sentAt, review.SubmittedAtUtc);
        Assert.AreEqual(requestedAt, review.RequestedAtUtc);
        Assert.AreEqual(pricingOwner, review.LockedByUserId);
        Assert.AreEqual("REJECTED", review.Status);
    }

    [TestMethod]
    [DataRow(8, 9, false)]
    [DataRow(9, 8, false)]
    [DataRow(9, 9, true)]
    public void APreparedRevisionOnlyUnlocksDifferencesBasedOnAnAcceptedReference(
        int baseline, int accepted, bool editable)
    {
        var review = Original();
        var requestedAt = review.RequestedAtUtc;
        review.Status = "REVISION_REQUIRED";
        review.PreparedRevisionNumber = 9;
        review.WorkStatus = "AwaitingCommercial";
        review.LockToken = Guid.NewGuid();
        review.DecisionReason = PricingOperationsReviewRequest.ApprovedMarker(9);
        review.EvidenceJson = $$"""
            {"commercialRevision":{{baseline}},"rows":[{"Field":"incoterm","Status":"CHANGED","Quoted":"FOB","Current":"EXW"}],
            "pricingDecisions":[{"Field":"weightValue","outcome":"NO_PRICE_CHANGE_REQUIRED"}]}
            """;
        var evidence = review.EvidenceJson;

        Assert.AreEqual(editable, review.ResetSupersededPreparation(accepted));
        Assert.AreEqual(editable ? "PENDING_REVIEW" : "REVISION_REQUIRED", review.Status);
        Assert.AreEqual(editable, review.PreparedRevisionNumber is null);
        Assert.AreEqual(editable, review.LockToken is null);
        Assert.AreEqual(requestedAt, review.RequestedAtUtc);
        Assert.AreEqual(evidence, review.EvidenceJson);
        Assert.IsFalse(review.ResetSupersededPreparation(accepted));
    }

    [TestMethod]
    public void ApplyingAnAmendmentRequiresSavingASeparateCommercialRevision()
    {
        var review = Original();
        review.PreparedRevisionNumber = 10;
        review.EvidenceJson = """{"rows":[{"Field":"pickupAddress","Label":"Recolecta","Status":"CHANGED","Quoted":"","Current":"aaa"}]}""";
        using var evidence = JsonDocument.Parse(review.EvidenceJson);
        review.RecordApplication(evidence.RootElement.GetProperty("rows")[0], Guid.NewGuid(), DateTimeOffset.UtcNow);
        Assert.IsTrue(review.RevisionNeedsUpdate());
        Assert.IsFalse(review.HasUndecidedFields());
        review.ClearRevisionUpdate();
        Assert.IsFalse(review.RevisionNeedsUpdate());
        Assert.IsFalse(review.HasUndecidedFields());
        Assert.AreEqual(10, review.PreparedRevisionNumber);
    }

    [TestMethod]
    public void AppliedDecisionsCanBeOverriddenWithoutDeletingTheirAudit()
    {
        var review = Original();
        review.EvidenceJson = """{"rows":[{"Field":"incoterm","Label":"Incoterm","Status":"CHANGED","Quoted":"FOB","Current":"EXW"}]}""";
        using var source = System.Text.Json.JsonDocument.Parse(review.EvidenceJson);
        var row = source.RootElement.GetProperty("rows")[0];
        var actor = Guid.NewGuid();
        review.RecordApplication(row, actor, DateTimeOffset.UtcNow);
        Assert.IsFalse(review.HasUndecidedFields());
        review.RemoveApplications(["incoterm"]);
        Assert.IsTrue(review.HasUndecidedFields());
        review.RecordApplication(row, actor, DateTimeOffset.UtcNow);
        Assert.IsFalse(review.HasUndecidedFields());
        using var saved = System.Text.Json.JsonDocument.Parse(review.EvidenceJson!);
        Assert.AreEqual(2, saved.RootElement.GetProperty("pricingDecisions").GetArrayLength());
        Assert.AreEqual(actor, saved.RootElement.GetProperty("pricingDecisions")[0].GetProperty("DecidedBy").GetGuid());
    }

    [TestMethod]
    public void OnlyCurrentValuesRequireADecisionAfterReconciliation()
    {
        var review = Original();
        review.EvidenceJson = """
            {
              "rows":[
                {"Field":"equipment-unit:one","Status":"CHANGED","ReferenceFingerprint":"old"},
                {"Field":"equipment-unit:one","Status":"CHANGED","Label":"Peso individual","ReferenceFingerprint":"current"},
                {"Field":"overweight:one","Status":"CHANGED","Label":"Sobrepeso","Quoted":"No","Current":"Sí"},
                {"Field":"retired","Status":"CHANGED"},
                {"Field":"retired","Status":"MATCH"}
              ],
              "pricingApplications":{"equipment-unit:one":{"ReferenceFingerprint":"current"}},
              "pricingPendingNoApply":["overweight:one"],
              "pricingDecisions":[
                {"Field":"overweight:one","outcome":"NO_PRICE_CHANGE_REQUIRED","pricingDecisionVersion":4,
                 "row":{"Field":"overweight:one","Quoted":"No","Current":"Sí"}},
                {"Field":"overweight:one","outcome":"APPLY","pricingDecisionVersion":3}
              ]
            }
            """;

        var decisions = PricingOperationsReviewRequest.CurrentDecisions(review.EvidenceJson);
        CollectionAssert.AreEqual(new[] { "APPLY", "DOES_NOT_APPLY" }, decisions.Select(row => row.Outcome).ToArray());
        Assert.IsFalse(review.HasUndecidedFields());

        review.EvidenceJson = review.EvidenceJson.Replace(
            """ "Label":"Sobrepeso","Quoted":"No","Current":"Sí" """.Trim(),
            """ "Label":"Sobrepeso","Quoted":"No","Current":"No" """.Trim(), StringComparison.Ordinal);
        decisions = PricingOperationsReviewRequest.CurrentDecisions(review.EvidenceJson);
        Assert.AreEqual("APPLY", decisions[0].Outcome);
        Assert.IsNull(decisions[1].Outcome);
        Assert.IsTrue(review.HasUndecidedFields());
    }

    [TestMethod]
    public void PickupConsolidationIsScopedToTheExactCaseAndQuoteAndIsIdempotent()
    {
        var canonical = Original();
        var pickup = Copy(canonical);
        pickup.OperationsRequestId = Guid.NewGuid();
        pickup.Reason = PricingOperationsReviewRequest.LegacyExwReason;
        pickup.ServiceCode = "PICKUP";
        var now = DateTimeOffset.UtcNow;
        pickup.QuoteId = Guid.NewGuid();
        Assert.IsFalse(pickup.TrySupersedePickupWith(canonical, now));
        pickup.QuoteId = canonical.QuoteId;
        Assert.IsTrue(pickup.TrySupersedePickupWith(canonical, now));
        var version = pickup.Version;
        Assert.IsTrue(pickup.TrySupersedePickupWith(canonical, now.AddMinutes(1)));
        Assert.AreEqual(version, pickup.Version);
        Assert.AreEqual(now, pickup.DecidedAtUtc);
        Assert.AreEqual(PricingOperationsReviewRequest.LegacyExwReason, pickup.Reason);
        Assert.IsFalse(pickup.IsOpen);
    }

    [TestMethod]
    public void PreparedReviewLeavesOnlyUndecidedOrNewFieldsInTheWorkQueue()
    {
        var review = Original();
        const string evidence = """{"rows":[{"Field":"incoterm","Status":"CHANGED","Quoted":"FOB","Current":"EXW"},{"Field":"cost:freight","Status":"CHANGED","Quoted":"USD 9100","Current":"USD 9250"}]}""";
        review.EvidenceJson = evidence;
        using var comparison = System.Text.Json.JsonDocument.Parse(evidence);
        var rows = comparison.RootElement.GetProperty("rows");
        review.SetApplication(rows[0]);
        Assert.IsTrue(review.HasUndecidedFields());
        review.SetApplication(rows[1]);
        Assert.IsFalse(review.HasUndecidedFields());
        review.SetPendingFieldDecision(["cost:freight"]);
        Assert.IsTrue(review.EvidenceJson!.Contains("pricingPendingNoApply", StringComparison.Ordinal));
        Assert.IsFalse(review.IncomingEvidence()!.Contains("pricingPendingNoApply", StringComparison.Ordinal));
        review.SetPendingFieldDecision(null);
        var amended = new PricingOperationsReviewRequest { EvidenceJson = evidence.Replace("9250", "9300") };
        review.PreservePricingDecisions(amended);
        Assert.IsTrue(amended.HasUndecidedFields());
    }

    [TestMethod]
    public void HistoricalIncotermReferenceRequiresOneUnambiguousBusinessCode()
    {
        static string? Resolve(string? value) =>
            Dhole.Pricing.Application.Features.Rates.GetRateRevisions.GetRateRevisionsQueryHandler.NormalizeIncotermReference(value);
        Assert.AreEqual("FOB", Resolve("FOB - Free on Board"));
        Assert.AreEqual("EXW", Resolve("exw"));
        Assert.IsNull(Resolve("INC-2026-004"));
        Assert.IsNull(Resolve("FOB / EXW"));
    }

    [TestMethod]
    public void LegacyExwRecoveryUsesOperationsStreamAndPreservesDeploymentOverride()
    {
        const string key = "Redis:Streams:Destinations:pricing.operations-review.recovery-requested.v1";
        var config = new Microsoft.Extensions.Configuration.ConfigurationManager();
        config["Redis:Streams:DefaultStreamName"] = "dhole.pricing.events";
        Dhole.Pricing.Infrastructure.DependencyInjection.InfrastructureServiceCollectionExtensions.EnsureOperationsReviewRecoveryRoute(config);
        Assert.AreEqual("dhole.operations.events", config[key]);
        config[key] = "isolated.operations.events";
        Dhole.Pricing.Infrastructure.DependencyInjection.InfrastructureServiceCollectionExtensions.EnsureOperationsReviewRecoveryRoute(config);
        Assert.AreEqual("isolated.operations.events", config[key]);
        Assert.AreEqual("dhole.pricing.events", config["Redis:Streams:DefaultStreamName"]);
    }

    [TestMethod]
    public void PreferredPricingStepIsDerivedFromStructuredDifferencesNotTheReason()
    {
        const string cost = """{"schemaVersion":1,"commercialRevision":2,"rows":[{"Field":"cost:freight","Status":"CHANGED"}]}""";
        const string mixed = """{"schemaVersion":1,"commercialRevision":2,"rows":[{"Field":"cost:freight","Status":"CHANGED"},{"Field":"incoterm","Status":"CHANGED"}]}""";
        const string empty = """{"schemaVersion":1,"commercialRevision":2,"rows":[]}""";
        Assert.AreEqual(7, PricingOperationsReviewRequest.PreferredPricingStepFor("QUOTE_DISCREPANCY", cost));
        Assert.AreEqual(5, PricingOperationsReviewRequest.PreferredPricingStepFor("QUOTE_DISCREPANCY", mixed));
        Assert.IsNull(PricingOperationsReviewRequest.PreferredPricingStepFor("QUOTE_DISCREPANCY", empty));
        Assert.IsNull(PricingOperationsReviewRequest.PreferredPricingStepFor("PICKUP", cost));
        Assert.IsNull(PricingOperationsReviewRequest.PreferredPricingStepFor("QUOTE_DISCREPANCY", "{"));
    }

    [TestMethod]
    public void CurrentAcceptedReferenceIsExplicitExactAndNeverASubstituteForHistory()
    {
        var accepted = Dhole.Pricing.Domain.Rates.Enums.RateStatus.AcceptedByClient;
        var open = Dhole.Pricing.Domain.Rates.Enums.RateStatus.Open;
        bool Project(int? expected, int actual, Dhole.Pricing.Domain.Rates.Enums.RateStatus status, bool pending = false, bool acceptedAt = true, bool exists = false)
            => Dhole.Pricing.Application.Features.Rates.GetRateRevisions.GetRateRevisionsQueryHandler.CanProjectAcceptedReference(expected, actual, status, pending, acceptedAt, exists);
        Assert.IsTrue(Project(2, 2, accepted));
        Assert.IsFalse(Project(null, 2, accepted));
        Assert.IsFalse(Project(1, 2, accepted));
        Assert.IsFalse(Project(2, 2, open));
        Assert.IsFalse(Project(2, 2, accepted, pending: true));
        Assert.IsFalse(Project(2, 2, accepted, acceptedAt: false));
        Assert.IsFalse(Project(2, 2, accepted, exists: true));
    }

    [TestMethod]
    public void HistoricalDiscrepancyWithoutEvidenceCanRecoverOnlyItsOwnOpenRequest()
    {
        var request = Original();
        request.ServiceId = request.OperationsRequestId;
        Assert.IsTrue(request.CanRecoverMissingEvidence);
        request.EvidenceJson = "{}";
        Assert.IsFalse(request.CanRecoverMissingEvidence);
        request.EvidenceJson = null;
        request.PreparedRevisionNumber = 2;
        Assert.IsFalse(request.CanRecoverMissingEvidence);
        request.PreparedRevisionNumber = null;
        request.Status = "RESOLVED_MODIFIED";
        Assert.IsFalse(request.CanRecoverMissingEvidence);
        request.Status = "PENDING_REVIEW";
        request.ServiceId = Guid.NewGuid();
        Assert.IsFalse(request.CanRecoverMissingEvidence);
    }

    [TestMethod]
    public void IdenticalReplayStillMatchesAfterCommercialDecision()
    {
        var stored = Original();
        var replay = Copy(stored);
        stored.Status = "REVISION_REQUIRED";
        stored.DecidedBy = Guid.NewGuid();
        stored.DecisionReason = "Request approved for review";
        stored.Version = 2;
        Assert.IsTrue(stored.MatchesRequest(replay));
    }

    [TestMethod]
    public void OperationsSlaUsesOriginalReceiptAndSamePriorityWindows()
    {
        var review = Original();
        var received = new DateTimeOffset(2026, 11, 29, 18, 42, 0, TimeSpan.Zero);
        review.RequestedAtUtc = received;
        Assert.AreEqual(received.AddHours(48), review.DueAtUtc);
        review.Reason = "Recotización integral requerida: cambio de ruta";
        Assert.AreEqual(received.AddHours(24), review.DueAtUtc);
    }

    [TestMethod]
    public void ActiveLeaseIsExclusiveAndExpiredLeaseCanBeTaken()
    {
        var review = Original();
        var actor = Guid.NewGuid();
        var other = Guid.NewGuid();
        var token = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        Assert.IsTrue(review.CanClaim(actor, null, now));
        review.LockedByUserId = actor;
        review.LockToken = token;
        review.LockExpiresAtUtc = now.AddMinutes(2);
        Assert.IsFalse(review.CanClaim(other, null, now));
        Assert.IsFalse(review.CanClaim(actor, null, now));
        Assert.IsTrue(review.CanClaim(actor, token, now));
        Assert.IsTrue(review.CanClaim(actor, null, now, recoverOwnLease: true));
        Assert.IsTrue(review.CanClaim(actor, Guid.NewGuid(), now, recoverOwnLease: true));
        Assert.IsFalse(review.CanClaim(other, null, now, recoverOwnLease: true));
        Assert.IsFalse(review.CanClaim(Guid.Empty, null, now, recoverOwnLease: true));
        var replacementToken = Guid.NewGuid();
        review.LockToken = replacementToken;
        Assert.IsFalse(review.OwnsLease(actor, token, now));
        Assert.IsTrue(review.OwnsLease(actor, replacementToken, now));
        review.LockToken = token;
        Assert.IsTrue(review.OwnsLease(actor, token, now));
        var commercialVersion = review.Version;
        review.WorkStatus = "RequestedFromProvider";
        review.WorkVersion++;
        Assert.AreEqual(commercialVersion, review.Version);
        Assert.IsFalse(review.OwnsLease(other, token, now));
        Assert.IsTrue(review.CanClaim(other, null, now.AddMinutes(3)));
        Assert.IsFalse(review.OwnsLease(actor, token, now.AddMinutes(3)));
        review.Status = "RESOLVED_MODIFIED";
        Assert.IsFalse(review.CanClaim(actor, token, now));
        Assert.IsFalse(review.CanClaim(actor, null, now, recoverOwnLease: true));
    }

    [TestMethod]
    public void VerifiedExwRecoveryPreservesExistingRequestAndRejectsMismatchedIdentity()
    {
        var original = Original();
        original.ServiceCode = "PICKUP";
        original.Reason = PricingOperationsReviewRequest.LegacyExwReason;
        var replay = Copy(original);
        var proposal = Copy(original);
        proposal.ServiceId = original.OperationsRequestId;
        proposal.ServiceCode = "QUOTE_DISCREPANCY";
        proposal.Reason = "Recotización integral requerida: Incoterm FOB → EXW";
        proposal.EvidenceJson = """{"schemaVersion":1,"commercialRevision":1,"rows":[{"Field":"incoterm","Current":"EXW","Status":"CHANGED"},{"Field":"pickupAddress","Current":"Factory A","Status":"CHANGED"}]}""";
        var id = original.Id;
        var time = original.RequestedAtUtc;
        var token = Guid.NewGuid();
        original.LockToken = token;
        Assert.IsFalse(original.TryRecoverLegacyExw(proposal, replay.ServiceId, "OTHER", 1));
        Assert.IsFalse(original.TryRecoverLegacyExw(proposal, replay.ServiceId, replay.ServiceCode, 2));
        Assert.IsTrue(original.TryRecoverLegacyExw(proposal, replay.ServiceId, replay.ServiceCode, 1));
        Assert.AreEqual(id, original.Id);
        Assert.AreEqual(time, original.RequestedAtUtc);
        Assert.AreEqual(token, original.LockToken);
        Assert.AreEqual(2L, original.Version);
        Assert.IsTrue(original.IsRecoveredLegacyReplay(replay));
        replay.ServiceId = Guid.NewGuid();
        Assert.IsFalse(original.IsRecoveredLegacyReplay(replay));
        original.PreserveRecoveredLegacyIdentity(proposal);
        Assert.AreEqual(original.EvidenceJson, proposal.EvidenceJson);
    }

    [TestMethod]
    public void SameRequestIdWithDifferentImmutableContentIsNotReplay()
    {
        var original = Original();
        Action<PricingOperationsReviewRequest>[] conflicts = [
            x => x.CaseId = Guid.NewGuid(), x => x.CompanyId = Guid.NewGuid(),
            x => x.ServiceId = Guid.NewGuid(), x => x.QuoteId = Guid.NewGuid(),
            x => x.AcceptedOptionId = Guid.NewGuid(), x => x.RequestedBy = Guid.NewGuid(),
            x => x.Idtra = "IDTRA99999", x => x.ServiceCode = "AdditionalCost",
            x => x.Reason = "Different operational adjustment"
        ];
        foreach (var change in conflicts)
        {
            var replay = Copy(original);
            change(replay);
            Assert.IsFalse(original.MatchesRequest(replay));
        }
    }
}
