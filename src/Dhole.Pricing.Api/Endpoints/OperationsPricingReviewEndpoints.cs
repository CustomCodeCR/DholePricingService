using Dhole.Pricing.Persistence.Repositories;
using System.Security.Claims;
using Dhole.Pricing.Api.Authorization;
using Dhole.Pricing.Api.Services;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Pricing.Application.Features.Rates.SetRateStatus;
using Dhole.Pricing.Application.Abstractions.Messaging;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Domain.Shared;
using Dhole.Pricing.Persistence.DbContexts;
using Dhole.Pricing.Domain.Rates;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Api.Endpoints;

/// <summary>Operations service additions are reviewed only by Pricing staff.
/// Reviewing a request never rewrites an accepted quotation or grants low-margin approval.</summary>
public static class OperationsPricingReviewEndpoints
{
    public sealed record DecisionRequest(string Outcome, string? Reason, long ExpectedVersion, string[]? Fields = null, Guid? LeaseToken = null);
    public sealed record SavedRevisionRequest(Guid RateId, int RevisionNumber);
    public sealed record WorkLeaseRequest(Guid? Token, bool RecoverOwnLease = false, long? ExpectedVersion = null);
    public sealed record WorkStatusRequest(Guid Token, string WorkStatus);
    private static readonly TimeSpan WorkLeaseDuration = TimeSpan.FromMinutes(2);

    public static IEndpointRouteBuilder MapOperationsPricingReviewEndpoints(
        this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/pricing/operations-reviews")
            .RequireAuthorization();

        // Narrow read-only status for operational/financial closure checks.
        // Never infer tenant from an IDTRA or expose the review's commercial evidence.
        api.MapGet("/cases/{caseId:guid}/status", async (
            Guid caseId, HttpContext http, ServiceDbContext db, CancellationToken ct) =>
        {
            var company = ReviewStatusCompany(http.User);
            if (company is null) return Results.Forbid();
            if (caseId == Guid.Empty) return Results.BadRequest();
            var statuses = await db.OperationsReviewRequests.AsNoTracking()
                .Where(x => x.CompanyId == company.Value && x.CaseId == caseId)
                .GroupBy(x => x.Status).Select(g => new { status = g.Key, count = g.Count() })
                .ToArrayAsync(ct);
            return Results.Ok(new { caseId, total = statuses.Sum(x => x.count),
                hasOpenReview = statuses.Any(x => x.status is "PENDING_REVIEW" or "REVISION_REQUIRED"), statuses });
        });

        api.MapGet("/", async (
            int? page, int? pageSize, string? status, bool? activeOnly, bool? pendingWorkOnly, Guid? reviewId,
            Guid? operationsRequestId, Guid? caseId, Guid? acceptedOptionId, HttpContext http, ServiceDbContext db,
            CancellationToken ct) =>
        {
            if (!IsPricingReviewer(http.User)) return Results.Forbid();
            var offset = Math.Max(0, (page ?? 1) - 1);
            var limit = Math.Clamp(pageSize ?? 25, 1, 100);
            var query = db.OperationsReviewRequests.AsNoTracking();
            if (reviewId.HasValue) query = query.Where(x => x.Id == reviewId.Value);
            // Resolve an already-open canonical review for this exact case and QUO,
            // never choose a different request by QUO number or mutable text.
            if (operationsRequestId.HasValue || caseId.HasValue || acceptedOptionId.HasValue)
            {
                if (operationsRequestId is not Guid requestId || requestId == Guid.Empty ||
                    caseId is not Guid sourceCaseId || sourceCaseId == Guid.Empty ||
                    acceptedOptionId is not Guid sourceRateId || sourceRateId == Guid.Empty)
                    return Results.BadRequest(new { code = "PRICING_OPERATIONS_REVIEW_REFERENCE_INVALID" });
                query = query.Where(x => x.OperationsRequestId == requestId && x.CaseId == sourceCaseId &&
                    x.AcceptedOptionId == sourceRateId && x.ServiceCode == "QUOTE_DISCREPANCY");
            }
            if (activeOnly == true || pendingWorkOnly == true)
                query = query.Where(x => x.Status == "PENDING_REVIEW" || x.Status == "REVISION_REQUIRED");
            if (pendingWorkOnly == true)
            {
                http.Response.Headers.CacheControl = "no-store";
                query = query.Where(x => x.WorkStatus != "CorrectionRequested" && x.WorkStatus != "AwaitingOperations");
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var normalized = status.Trim().ToUpperInvariant();
                if (normalized is not ("PENDING_REVIEW" or "REVISION_REQUIRED" or "NO_PRICE_CHANGE_REQUIRED" or "RESOLVED_MODIFIED" or "REJECTED" or "SUPERSEDED"))
                    return Results.BadRequest(new { code = "PRICING_OPERATIONS_REVIEW_STATUS_INVALID" });
                query = query.Where(x => x.Status == normalized);
            }
            var total = await query.CountAsync(ct);
            var items = await query.OrderBy(x => x.Status == "PENDING_REVIEW" ? 0 : 1)
                .ThenByDescending(x => x.RequestedAtUtc).ThenBy(x => x.Id)
                .Skip(offset * limit).Take(limit)
                .Select(x => new {
                    x.Id, x.OperationsRequestId, x.Idtra,
                    x.CaseId, x.QuoteId, x.AcceptedOptionId, x.ServiceCode,
                    quoNumber = db.RateHeaders.Where(r => r.Id == x.AcceptedOptionId).Select(r => r.QuoNumber).FirstOrDefault(),
                    quotedContext = db.RateHeaders.Where(r => r.Id == x.AcceptedOptionId)
                        .Select(r => new { r.ClientName, r.ExecutiveName, r.PolName, r.PoeName, r.PodName,
                            r.IncotermName, r.IncotermCode, r.ContainerTypeName, r.ContainerQuantity, r.ShipmentMode }).FirstOrDefault(),
                    containers = db.Set<RateContainerAllocation>().Where(c => c.RateHeaderId == x.AcceptedOptionId)
                        .OrderBy(c => c.ContainerTypeName).ThenBy(c => c.Id)
                        .Select(c => new { c.ContainerTypeName, c.Quantity }).ToArray(),
                    x.Reason, x.EvidenceJson, fieldDecisions = PricingOperationsReviewRequest.CurrentDecisions(x.EvidenceJson), x.RequestedBy, x.Status, x.RequestedAtUtc, x.DecidedAtUtc, x.DecidedBy,
                    x.SubmittedBy, x.SubmittedByName, x.SubmittedByTeam, x.SubmittedAtUtc,
                    preferredPricingStep = PricingOperationsReviewRequest.PreferredPricingStepFor(x.ServiceCode, x.EvidenceJson),
                    x.DecisionReason, x.Version, x.PreparedRevisionNumber,
                    rateStatus = db.RateHeaders.Where(r => r.Id == x.AcceptedOptionId).Select(r => r.Status.ToString()).FirstOrDefault(),
                    acceptedRateRevision = db.RateHeaders.Where(r => r.Id == x.AcceptedOptionId && !r.IsDeleted &&
                        r.Status == RateStatus.AcceptedByClient && !r.PendingReapproval && !r.RequiredApproval && r.AcceptedAtUtc.HasValue)
                        .Select(r => (int?)r.RevisionNumber).FirstOrDefault(),
                    canContinuePreparedRevision = db.RateHeaders.Any(r => r.Id == x.AcceptedOptionId && !r.IsDeleted &&
                        ((r.RevisionNumber == x.PreparedRevisionNumber && r.PendingReapproval && r.ReapprovalReason == "Solicitado por operativo" &&
                          (r.Status == RateStatus.Open || r.Status == RateStatus.PendingApproval || r.Status == RateStatus.ApprovedByManagement)) ||
                         (r.RevisionNumber >= x.PreparedRevisionNumber && r.Status == RateStatus.AcceptedByClient &&
                          !r.PendingReapproval && !r.RequiredApproval && r.AcceptedAtUtc.HasValue))),
                    preparedRevisionAccepted = db.RateHeaders.Any(r => r.Id == x.AcceptedOptionId &&
                        r.RevisionNumber == x.PreparedRevisionNumber && !r.IsDeleted &&
                        r.Status == RateStatus.AcceptedByClient && !r.PendingReapproval && !r.RequiredApproval && r.AcceptedAtUtc.HasValue),
                    x.LockedByUserId, x.LockedByName, x.LockExpiresAtUtc, x.WorkStatus, x.WorkVersion,
                    priority = x.Reason.StartsWith("Recotización integral requerida:") ? "Red" : "Yellow",
                    dueAtUtc = x.RequestedAtUtc.AddHours(x.Reason.StartsWith("Recotización integral requerida:") ? 24 : 48)
                })
                .ToArrayAsync(ct);
            return Results.Ok(new {
                page = offset + 1, pageSize = limit, total, items
            });
        });

        api.MapPost("/{reviewId:guid}/claim", async (Guid reviewId, WorkLeaseRequest input,
            HttpContext http, ServiceDbContext db, IIntegrationEventOutboxWriter integrationEvents, CancellationToken ct) =>
        {
            if (!CanUpdateRate(http.User)) return Results.Forbid();
            var actor = UserId(http.User);
            if (actor == Guid.Empty) return Results.Forbid();
            var review = await db.OperationsReviewRequests.SingleOrDefaultAsync(x => x.Id == reviewId, ct);
            if (review is null) return Results.NotFound();
            var now = DateTimeOffset.UtcNow;
            if (!review.IsOpen || review.WorkStatus is "AwaitingOperations" or "CorrectionRequested")
                return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_ALREADY_DECIDED",
                    message = "La solicitud ya no está abierta para modificación." });
            // Only explicit recovery by the authenticated owner may rotate a lost token.
            if (!review.CanClaim(actor, input.Token, now, input.RecoverOwnLease))
                return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_ALREADY_CLAIMED",
                    ownerName = review.LockedByName, expiresAtUtc = review.LockExpiresAtUtc,
                    message = review.LockedByUserId == actor
                        ? "Tiene una reserva de esta solicitud en otra pestaña. Pulse Recuperar reserva para continuar aquí."
                        : $"La solicitud está siendo atendida por {review.LockedByName ?? "otro usuario"}. Espere a que se libere la reserva." });
            var resumedDecisions = false;
            if (input.ExpectedVersion == review.Version && review.ServiceCode == "QUOTE_DISCREPANCY" && review.PreparedRevisionNumber.HasValue && review.HasUndecidedFields())
            {
                var acceptedRevision = await db.RateHeaders.AsNoTracking().Where(r => r.Id == review.AcceptedOptionId && !r.IsDeleted &&
                    r.Status == RateStatus.AcceptedByClient && !r.PendingReapproval && !r.RequiredApproval)
                    .Select(r => (int?)r.RevisionNumber).SingleOrDefaultAsync(ct);
                if (acceptedRevision is int revision) resumedDecisions = review.ResetSupersededPreparation(revision);
            }
            var name = (http.User.FindFirst(ClaimTypes.Name)?.Value ?? http.User.FindFirst("name")?.Value ??
                http.User.FindFirst("preferred_username")?.Value ?? http.User.Identity?.Name ?? "Usuario de Pricing").Trim();
            review.LockedByUserId = actor;
            review.LockedByName = name[..Math.Min(name.Length, 200)];
            review.LockToken = Guid.NewGuid();
            review.LockExpiresAtUtc = now.Add(WorkLeaseDuration);
            review.WorkStatus ??= "Working";
            review.WorkVersion++;
            var recoveryPending = review.CanRecoverLegacyExw || review.CanRecoverMissingEvidence;
            if (recoveryPending)
                await integrationEvents.WriteAsync("pricing.operations-review.recovery-requested.v1",
                    "pricing.operations-review.recovery-requested.v1",
                    new { pricingReviewId = review.Id, review.OperationsRequestId, review.CaseId, review.CompanyId,
                        review.ServiceId, review.ServiceCode, review.QuoteId, review.AcceptedOptionId,
                        review.RequestedBy, review.RequestedAtUtc, expectedVersion = review.Version, requestedByPricing = actor },
                    correlationId: $"pricing-review-recovery:{review.OperationsRequestId:D}:{review.Version}:{review.WorkVersion}",
                    cancellationToken: ct);
            if (review.ServiceCode == "QUOTE_DISCREPANCY" && !recoveryPending && review.EvidenceJson is not null)
            {
                var pickups = await db.OperationsReviewRequests.AsNoTracking().Where(x => x.CaseId == review.CaseId &&
                    x.CompanyId == review.CompanyId && x.Idtra == review.Idtra && x.QuoteId == review.QuoteId &&
                    x.AcceptedOptionId == review.AcceptedOptionId && x.Reason == PricingOperationsReviewRequest.LegacyExwReason &&
                    x.ServiceCode != "QUOTE_DISCREPANCY" && x.Status == "PENDING_REVIEW").ToArrayAsync(ct);
                foreach (var pickup in pickups.Where(x => x.CanRecoverLegacyExw))
                    await integrationEvents.WriteAsync("pricing.operations-review.recovery-requested.v1",
                        "pricing.operations-review.recovery-requested.v1",
                        new { pricingReviewId = pickup.Id, pickup.OperationsRequestId, pickup.CaseId, pickup.CompanyId,
                            pickup.ServiceId, pickup.ServiceCode, pickup.QuoteId, pickup.AcceptedOptionId,
                            pickup.RequestedBy, pickup.RequestedAtUtc, expectedVersion = pickup.Version, requestedByPricing = actor },
                        correlationId: $"pricing-review-recovery:{pickup.OperationsRequestId:D}:{pickup.Version}:{review.Id:D}:{review.WorkVersion}",
                        cancellationToken: ct);
            }
            if (review.ServiceCode == "QUOTE_DISCREPANCY" && !recoveryPending)
                await integrationEvents.WriteAsync("pricing.operations-review.started.v1",
                    "pricing.operations-review.started.v1",
                    new { pricingReviewId = review.Id, review.OperationsRequestId, review.CaseId, review.CompanyId,
                        review.ServiceId, review.QuoteId, review.AcceptedOptionId, status = "REVIEW_STARTED",
                        decidedBy = actor, decidedAtUtc = now, review.Version, amendmentVersion = review.EvidenceAmendmentVersion() },
                    correlationId: $"pricing-review-started:{review.OperationsRequestId:D}:{review.WorkVersion}",
                    cancellationToken: ct);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_CONCURRENT_CHANGE", message = "La solicitud cambió durante la operación. Actualice y reintente." }); }
            return Results.Ok(new { token = review.LockToken, ownerName = review.LockedByName,
                expiresAtUtc = review.LockExpiresAtUtc, review.WorkStatus, review.Version, review.WorkVersion, recoveryPending, resumedDecisions });
        }).RequireScope("dhole.pricing.operations-reviews.claim");

        api.MapPost("/{reviewId:guid}/heartbeat", async (Guid reviewId, WorkLeaseRequest input,
            HttpContext http, ServiceDbContext db, CancellationToken ct) =>
        {
            if (!CanUpdateRate(http.User) || UserId(http.User) == Guid.Empty || !input.Token.HasValue) return Results.Forbid();
            var actor = UserId(http.User);
            var now = DateTimeOffset.UtcNow;
            var expiry = now.Add(WorkLeaseDuration);
            // Renew only a currently owned active lease; never silently claim it again.
            var count = await db.OperationsReviewRequests.Where(x => x.Id == reviewId &&
                (x.Status == "PENDING_REVIEW" || x.Status == "REVISION_REQUIRED") &&
                x.LockedByUserId == actor && x.LockToken == input.Token && x.LockExpiresAtUtc > now)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.LockExpiresAtUtc, expiry), ct);
            return count == 1 ? Results.Ok(new { expiresAtUtc = expiry }) :
                Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_LEASE_REQUIRED" });
        }).RequireScope("dhole.pricing.operations-reviews.heartbeat");

        api.MapPost("/{reviewId:guid}/release", async (Guid reviewId, WorkLeaseRequest input,
            HttpContext http, ServiceDbContext db, CancellationToken ct) =>
        {
            if (!CanUpdateRate(http.User) || UserId(http.User) == Guid.Empty || !input.Token.HasValue) return Results.Forbid();
            var review = await db.OperationsReviewRequests.SingleOrDefaultAsync(x => x.Id == reviewId, ct);
            if (review is null) return Results.NotFound();
            if (review.LockedByUserId != UserId(http.User) || review.LockToken != input.Token) return Results.NoContent();
            review.ClearLease();
            review.WorkVersion++;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_CONCURRENT_CHANGE" }); }
            return Results.NoContent();
        }).RequireScope("dhole.pricing.operations-reviews.release");

        api.MapPatch("/{reviewId:guid}/work-status", async (Guid reviewId, WorkStatusRequest input,
            HttpContext http, ServiceDbContext db, CancellationToken ct) =>
        {
            if (!CanUpdateRate(http.User)) return Results.Forbid();
            if (input.WorkStatus is not ("Working" or "RequestedFromProvider")) return Results.BadRequest();
            var review = await db.OperationsReviewRequests.SingleOrDefaultAsync(x => x.Id == reviewId, ct);
            if (review is null) return Results.NotFound();
            if (!review.OwnsLease(UserId(http.User), input.Token, DateTimeOffset.UtcNow))
                return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_LEASE_REQUIRED" });
            review.WorkStatus = input.WorkStatus;
            review.WorkVersion++;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_CONCURRENT_CHANGE" }); }
            return Results.Ok(new { review.WorkStatus, review.Version, review.WorkVersion });
        }).RequireScope("dhole.pricing.operations-reviews.edit-work-status");

        api.MapPost("/{reviewId:guid}/decision", async (
            Guid reviewId, DecisionRequest input,
            HttpContext http, ServiceDbContext db,
            IIntegrationEventOutboxWriter integrationEvents,
            CancellationToken ct) =>
        {
            if (!IsPricingReviewer(http.User)) return Results.Forbid();
            var userId = UserId(http.User);
            if (userId == Guid.Empty) return Results.Forbid();
            var decision = input.Outcome?.Trim().ToUpperInvariant() ?? "";
            var apply = decision == "APPLY";
            var direct = decision == "DOES_NOT_APPLY";
            var requestAction = decision is "RETURN_REQUEST" or "CANCEL_REQUEST";
            var restore = false;
            var eventFields = input.Fields;
            if (decision == "RETURN_REQUEST") decision = "CORRECTION_REQUESTED";
            if (decision == "CANCEL_REQUEST") decision = "REJECTED";
            if (direct) decision = "NO_PRICE_CHANGE_REQUIRED";
            var reason = direct ? "Pricing autorizó la diferencia sin cambio de tarifa." : input.Reason?.Trim();
            if ((!apply && decision is not ("NO_PRICE_CHANGE_REQUIRED" or "REVISION_REQUIRED" or "REJECTED" or "PARTIAL_VALIDATION" or "CORRECTION_REQUESTED")) ||
                (!apply && (reason is null || reason.Length is < 10 or > 2000)) ||
                (requestAction && input.Fields is { Length: > 0 }) ||
                ((direct || apply) && input.Fields is not { Length: > 0 and <= 500 }) || input.ExpectedVersion < 1)
                return Results.BadRequest(new { code = "PRICING_OPERATIONS_REVIEW_INVALID" });

            // The review, business Outbox and realtime invalidation are tracked by the
            // same DbContext and persisted in one atomic SaveChanges. Do not start a
            // user transaction outside Npgsql's retry execution strategy.
            var review = await db.OperationsReviewRequests
                .SingleOrDefaultAsync(x => x.Id == reviewId, ct);
            if (review is null) return Results.NotFound();
            if (review.Version != input.ExpectedVersion)
                return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_VERSION_CONFLICT",
                    currentVersion = review.Version });
            if (!review.IsOpen)
                return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_ALREADY_DECIDED" });
            if (review.CanRecoverLegacyExw && decision != "REJECTED")
                return Results.Conflict(new { code = "PRICING_OPERATIONS_EXW_RECOVERY_REQUIRED" });
            JsonElement[]? fieldEvidence = null;
            var isDiscrepancy = review.ServiceCode == "QUOTE_DISCREPANCY";
            if (requestAction)
            {
                if ((!isDiscrepancy && decision != "REJECTED") || !CanUpdateRate(http.User) ||
                    review.WorkStatus is "AwaitingOperations" or "CorrectionRequested" or "AwaitingCommercial" ||
                    review.PreparedRevisionNumber.HasValue ||
                    !review.OwnsLease(userId, input.LeaseToken ?? Guid.Empty, DateTimeOffset.UtcNow))
                    return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_NOT_ELIGIBLE" });
                review.ClearLease();
                review.WorkStatus = decision == "CORRECTION_REQUESTED" ? "CorrectionRequested" : null;
                if (decision == "REJECTED") review.Status = "REJECTED";
                review.WorkVersion++;
            }
            else if (isDiscrepancy)
            {
                if ((!apply && decision is not ("NO_PRICE_CHANGE_REQUIRED" or "PARTIAL_VALIDATION" or "CORRECTION_REQUESTED")) ||
                    review.WorkStatus is "AwaitingOperations" or "CorrectionRequested" ||
                    (review.PreparedRevisionNumber.HasValue && !direct && !apply) ||
                    !CanUpdateRate(http.User) || !review.OwnsLease(userId, input.LeaseToken ?? Guid.Empty, DateTimeOffset.UtcNow))
                    return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_NOT_ELIGIBLE" });
                if (input.Fields is not { Length: > 0 and <= 500 } ||
                    input.Fields.Any(string.IsNullOrWhiteSpace) ||
                    input.Fields.Distinct(StringComparer.Ordinal).Count() != input.Fields.Length ||
                    review.EvidenceJson is null)
                    return Results.BadRequest(new { code = "PRICING_OPERATIONS_REVIEW_INVALID_FIELDS" });
                using var evidence = JsonDocument.Parse(review.EvidenceJson);
                var rows = PricingOperationsReviewRequest.ActiveDiscrepancies(evidence.RootElement);
                if (decision == "PARTIAL_VALIDATION" && input.Fields.Length >= rows.Length)
                    return Results.BadRequest(new { code = "PRICING_OPERATIONS_REVIEW_INVALID_FIELDS" });
                var selectedRows = rows.Where(row => input.Fields.Contains(row.GetProperty("Field").GetString())).ToArray();
                var activeFields = selectedRows.Select(row => row.GetProperty("Field").GetString()!).ToHashSet(StringComparer.Ordinal);
                if (apply)
                {
                    var authorized = PricingOperationsReviewRequest.CurrentDecisions(review.EvidenceJson)
                        .Where(row => row.Outcome == "DOES_NOT_APPLY").Select(row => row.Field).ToHashSet(StringComparer.Ordinal);
                    var inactiveFields = input.Fields.Where(field => !activeFields.Contains(field)).ToArray();
                    if (inactiveFields.Length > 0 && (review.PreparedRevisionNumber.HasValue ||
                        !evidence.RootElement.TryGetProperty("pricingDecisions", out var decisions) ||
                        inactiveFields.Any(field => decisions.EnumerateArray().Reverse().FirstOrDefault(item =>
                            item.TryGetProperty("Field", out var key) && key.GetString() == field) is not { ValueKind: JsonValueKind.Object } latest ||
                            latest.GetProperty("outcome").GetString() is not ("NO_PRICE_CHANGE_REQUIRED" or "PARTIAL_VALIDATION"))))
                        return Results.BadRequest(new { code = "PRICING_OPERATIONS_REVIEW_INVALID_FIELDS" });
                    eventFields = input.Fields.Where(field => !activeFields.Contains(field) || authorized.Contains(field)).ToArray();
                    restore = eventFields.Length > 0;
                    if (restore)
                    {
                        fieldEvidence = selectedRows.Where(row => authorized.Contains(row.GetProperty("Field").GetString()!))
                            .Select(row => row.Clone()).ToArray();
                        if (fieldEvidence.Sum(row => row.GetRawText().Length) > 240000)
                            return Results.BadRequest(new { code = "PRICING_OPERATIONS_REVIEW_SELECTION_TOO_LARGE",
                                message = "La selección contiene demasiada evidencia. Valide las diferencias en grupos más pequeños." });
                        review.SetPendingFieldDecision([]);
                        review.WorkStatus = "AwaitingOperations";
                        review.WorkVersion++;
                        reason = "Pricing reincorporó la diferencia a la revisión comercial.";
                    }
                    else if (selectedRows.All(review.HasApplication))
                        return Results.Ok(new { review.Id, review.OperationsRequestId, review.Status, review.Version,
                            review.WorkStatus, review.WorkVersion, review.DecidedAtUtc, review.EvidenceJson,
                            fieldDecisions = PricingOperationsReviewRequest.CurrentDecisions(review.EvidenceJson) });
                    foreach (var row in selectedRows.Where(row => !authorized.Contains(row.GetProperty("Field").GetString()!)))
                        review.RecordApplication(row, userId, DateTimeOffset.UtcNow);
                }
                else
                {
                    if (selectedRows.Length != input.Fields.Length)
                        return Results.BadRequest(new { code = "PRICING_OPERATIONS_REVIEW_INVALID_FIELDS" });
                    if (direct)
                    {
                        fieldEvidence = selectedRows.Select(row => row.Clone()).ToArray();
                        if (fieldEvidence.Sum(x => x.GetRawText().Length) > 240000)
                            return Results.BadRequest(new { code = "PRICING_OPERATIONS_REVIEW_SELECTION_TOO_LARGE",
                                message = "La selección contiene demasiada evidencia. Valide las diferencias en grupos más pequeños." });
                        review.SetPendingFieldDecision(input.Fields);
                    }
                    else review.ClearLease();
                    review.WorkStatus = "AwaitingOperations";
                    review.WorkVersion++;
                }
            }
            else
            {
                if (direct || apply || decision is "PARTIAL_VALIDATION" or "CORRECTION_REQUESTED")
                    return Results.BadRequest(new { code = "PRICING_OPERATIONS_REVIEW_INVALID" });
                review.Status = decision;
                if (!review.IsOpen) { review.ClearLease(); review.WorkStatus = null; review.WorkVersion++; }
            }
            review.Version++;
            if (!apply || restore)
            {
                if (!review.PreparedRevisionNumber.HasValue)
                {
                    review.DecisionReason = reason;
                    review.DecidedAtUtc = DateTimeOffset.UtcNow;
                    review.DecidedBy = userId;
                }

                await integrationEvents.WriteAsync(
                    "pricing.operations-review.resolved.v1",
                    "pricing.operations-review.resolved.v1",
                    new {
                        pricingReviewId = review.Id,
                        review.OperationsRequestId, review.CaseId, review.CompanyId,
                        review.ServiceId, review.QuoteId, review.AcceptedOptionId,
                        status = decision, DecidedBy = userId, DecidedAtUtc = DateTimeOffset.UtcNow, fields = eventFields, directFieldDecision = direct || restore, fieldEvidence, requestAction,
                        DecisionReason = reason, review.Version, amendmentVersion = review.EvidenceAmendmentVersion()
                    },
                    correlationId: $"pricing-review:{review.OperationsRequestId:D}:{review.Version}",
                    cancellationToken: ct);
            }
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_CONCURRENT_CHANGE" });
            }
            return Results.Ok(new {
                review.Id, review.OperationsRequestId,
                review.Status, review.Version, review.WorkStatus, review.WorkVersion, review.DecidedAtUtc,
                evidenceJson = apply || direct ? review.EvidenceJson : null,
                fieldDecisions = apply || direct ? PricingOperationsReviewRequest.CurrentDecisions(review.EvidenceJson) : null
            });
        });
        // Separate from commercial acceptance: send the persisted cost projection
        // to Operations and keep the request open until its own comparison confirms it.
        api.MapPost("/{reviewId:guid}/revision-saved", PublishSavedRevisionAsync).RequireScope("dhole.pricing.operations-reviews.publish-saved-revision");
        return app;
    }

    internal static async Task<IResult> PublishSavedRevisionAsync(
        Guid reviewId, SavedRevisionRequest input, HttpContext http, ServiceDbContext db,
        IIntegrationEventOutboxWriter integrationEvents, IPricingConfigCatalogClient catalog, CancellationToken ct)
    {
        if (!IsPricingReviewer(http.User) || !CanUpdateRate(http.User)) return Results.Forbid();
        var actor = UserId(http.User);
        if (actor == Guid.Empty || input.RateId == Guid.Empty || input.RevisionNumber < 2)
            return Results.BadRequest(new { code = "PRICING_OPERATIONS_REVISION_INVALID" });
        // The review, business Outbox and realtime invalidation are tracked by the
        // same DbContext and persisted in one atomic SaveChanges. Do not start a
        // user transaction outside Npgsql's retry execution strategy.
        var review = await db.OperationsReviewRequests.SingleOrDefaultAsync(x => x.Id == reviewId, ct);
        if (review is null) return Results.NotFound();
        if (review.ServiceCode != "QUOTE_DISCREPANCY" || review.AcceptedOptionId != input.RateId ||
            review.QuoteId is null || review.Status is "REJECTED" or "NO_PRICE_CHANGE_REQUIRED")
            return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_NOT_ELIGIBLE" });
        if (review.Status == "RESOLVED_MODIFIED")
            return Results.Ok(new { review.Id, review.CaseId, review.Status, duplicate = true });
        if (review.LockExpiresAtUtc > DateTimeOffset.UtcNow &&
            (review.LockedByUserId != actor ||
             !Guid.TryParse(http.Request.Headers["X-Rate-Request-Lease"].ToString(), out var token) ||
             review.LockToken != token))
            return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_LEASE_REQUIRED" });
        return await EnqueueSavedRevisionAsync(review, input, actor, db, integrationEvents, catalog, ct);
    }

    internal static async Task<IResult> EnqueueSavedRevisionAsync(
        PricingOperationsReviewRequest review, SavedRevisionRequest input, Guid actor, ServiceDbContext db,
        IIntegrationEventOutboxWriter integrationEvents, IPricingConfigCatalogClient catalog, CancellationToken ct,
        bool replayAcceptedReference = false)
    {
        if (!review.IsOpen || review.WorkStatus is "AwaitingOperations" or "CorrectionRequested" || review.ServiceCode != "QUOTE_DISCREPANCY" || review.AcceptedOptionId != input.RateId ||
            review.QuoteId is null || actor == Guid.Empty)
            return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_NOT_ELIGIBLE" });
        var rate = await db.RateHeaders.AsNoTracking().Include(x => x.RateDetails)
            .Include(x => x.RateContainers).Include(x => x.RateServices).AsSplitQuery()
            .SingleOrDefaultAsync(x => x.Id == input.RateId && !x.IsDeleted, ct);
        var previous = await db.Set<RateRevision>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.RateHeaderId == input.RateId && x.RevisionNumber == input.RevisionNumber - 1, ct);
        if (rate is null || rate.RevisionNumber != input.RevisionNumber ||
            previous is null || (previous.CreatedBy != actor && previous.CreatedBy != review.DecidedBy) ||
            previous.CreatedAtUtc < (replayAcceptedReference || review.PreparedRevisionNumber == input.RevisionNumber
                ? review.RequestedAtUtc : review.EvidenceAmendedAtUtc() ?? review.RequestedAtUtc).UtcDateTime)
            return Results.Conflict(new { code = "PRICING_OPERATIONS_SAVED_REVISION_NOT_VERIFIED" });

        // Save prepares the exact draft, but cannot approve it or reconcile Operations.
        if (rate.PendingReapproval && (review.PreparedRevisionNumber == input.RevisionNumber ||
            (review.PreparedRevisionNumber is null && rate.ReapprovalReason == "Solicitado por operativo")))
        {
            return await PrepareRevisionAsync(review, input.RevisionNumber, previous.CreatedBy, rate.Status, db, ct);
        }

        // Acceptance clears ReapprovalReason. The persisted preparation, not a stale
        // original AcceptedAtUtc or an HTTP save response, binds the approved revision.
        var hasLegacyPreparation = review.PreparedRevisionNumber is null && review.DecidedBy == previous.CreatedBy &&
            (review.DecisionReason == PricingOperationsReviewRequest.PreparedMarker(input.RevisionNumber) ||
             review.DecisionReason == PricingOperationsReviewRequest.ApprovedMarker(input.RevisionNumber) ||
             review.DecisionReason == $"Revisión {input.RevisionNumber} guardada; conciliación operativa pendiente.");
        if ((!replayAcceptedReference && !hasLegacyPreparation && review.PreparedRevisionNumber != input.RevisionNumber) ||
            rate.Status != RateStatus.AcceptedByClient || rate.PendingReapproval || rate.RequiredApproval ||
            !rate.AcceptedAtUtc.HasValue)
            return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_REQUIRES_COMMERCIAL_REAPPROVAL" });
        // Older acceptances may have no ordering timestamp. The acceptance command
        // persisted this exact revision's notification intent in the same transaction.
        var acceptanceKey = $"opening-prepare:{rate.Id:N}:r{input.RevisionNumber}";
        if ((rate.CommercialStatusChangedAtUtc ?? rate.AcceptedAtUtc.Value) < previous.CreatedAtUtc &&
            !await db.OutboxMessages.AsNoTracking().AnyAsync(x =>
                x.EventName == "pricing.opening.notification.prepare.v1" && x.CorrelationId == acceptanceKey &&
                x.CreatedAtUtc >= previous.CreatedAtUtc, ct))
            return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_REQUIRES_COMMERCIAL_REAPPROVAL" });
        // Acceptance of this exact QUO revision is already persisted. Operations
        // reconciles that reference even if the request now has undecided concepts.
        var marker = PricingOperationsReviewRequest.ApprovedMarker(input.RevisionNumber);
        var amendmentVersion = review.EvidenceAmendmentVersion();
        var correlation = $"pricing-review:{review.OperationsRequestId:D}:reconcile-r{input.RevisionNumber}{OperationsRevisionRecoveryWorker.ReconciliationGeneration}-a{amendmentVersion}";
        if (await db.OutboxMessages.AsNoTracking().AnyAsync(x =>
            x.EventName == "pricing.operations-review.revision-saved.v1" && x.CorrelationId == correlation, ct))
            return Results.Ok(new { review.Id, review.CaseId, review.Status, review.PreparedRevisionNumber,
                awaitingApproval = false, duplicate = true });
        review.Status = "REVISION_REQUIRED";
        review.PreparedRevisionNumber = input.RevisionNumber;
        review.DecisionReason = marker;
        review.DecidedAtUtc = DateTimeOffset.UtcNow;
        review.DecidedBy = previous.CreatedBy;
        review.WorkStatus = review.HasUndecidedFields() ? null : "AwaitingCommercial";
        review.WorkVersion++;
        review.Version++;
        // Catalog ID is authoritative; do not infer currency from the amount or name.
        // Send the verified alias with each line, not a global USD fallback.
        var currencies = await catalog.GetActiveByGroupAsync(PricingConstants.CatalogSlugs.Currencies, ct);
        var commercial = RateCommercialQuoteSnapshot.Create(rate);
        var costs = rate.RateDetails.Select(line => {
            var projection = commercial.For(line);
            var item = currencies.SingleOrDefault(x => x.Id == line.CurrencyId);
            var catalogCode = item?.AdministrativeCode ?? item?.Code;
            var iso = item?.Value?.Trim().ToUpperInvariant();
            if (iso is not { Length: 3 } || !iso.All(c => c is >= 'A' and <= 'Z') ||
                !(string.Equals(line.CurrencyCode, iso, StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(line.CurrencyCode, catalogCode, StringComparison.OrdinalIgnoreCase) ||
                  Guid.TryParse(line.CurrencyCode, out var currencyId) && currencyId == line.CurrencyId))
                iso = null;
            return new { lineId = line.Id, currencyCode = line.CurrencyCode,
                currencyIso = iso, currencyCatalogCode = iso is null ? null : catalogCode,
                currencyCatalogId = iso is null ? null : item?.Id,
                chargeBasis = line.ChargeBasis.ToString(), costDetailType = line.CostDetailType.ToString(),
                quantity = projection.Quantity, unitCost = projection.UnitCost,
                costAmount = projection.CostSubtotal };
        }).ToArray();
        // Send the persisted operational snapshot as well as exact cost totals.
        // The Operations reference must never contain sales data from a newer QUO.
        var countries = await AcceptedQuoteSnapshot.ResolveRoadCountriesAsync(rate, catalog, ct);
        var costReferences = await AcceptedQuoteSnapshot.LoadCostReferencesAsync(rate, new CostRepository(db), ct);
        var snapshot = JsonSerializer.SerializeToNode(AcceptedQuoteSnapshot.Build(rate, review.QuoteId!.Value, null,
            originCountryCode: countries.Origin, destinationCountryCode: countries.Destination,
            costReferences: costReferences))!.AsObject();
        if (snapshot["costLines"] is JsonArray lines)
            foreach (var line in lines.OfType<JsonObject>())
                foreach (var key in new[] { "unitSale", "commercialUnitSale", "commercialSaleSubtotal",
                    "commercialTaxAmount", "commercialSaleTotal", "destinationTaxRate", "applyDestinationTax" })
                    line.Remove(key);
        var savedSnapshotJson = snapshot.ToJsonString();
        await integrationEvents.WriteAsync("pricing.operations-review.revision-saved.v1",
            "pricing.operations-review.revision-saved.v1",
            new { pricingReviewId = review.Id, review.OperationsRequestId, review.CaseId,
                review.CompanyId, review.ServiceId, review.QuoteId, review.AcceptedOptionId,
                status = review.Status, review.DecidedBy, review.DecidedAtUtc, review.DecisionReason,
                review.Version, amendmentVersion, commerciallyAccepted = true,
                replayAcceptedReference, reconciliationSchemaVersion = 4, savedRevision = rate.RevisionNumber, costs, savedSnapshotJson },
            correlationId: correlation,
            cancellationToken: ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_CONCURRENT_CHANGE" }); }
        return Results.Ok(new { review.Id, review.CaseId, review.Status, review.PreparedRevisionNumber, awaitingApproval = false, duplicate = false });
    }

    // Shared guard for Pricing delivery and both Pricing/Sales client decisions.
    // Never let the seller's legacy direct Open decision approve an unsent Operations draft.
    internal static async Task<(bool CanAdvance, int? Revision)> VerifyOperationsRevisionAsync(
        Guid rateId, RateStatus target, ServiceDbContext db, CancellationToken ct)
    {
        if (target is not (RateStatus.Sent or RateStatus.AcceptedByClient)) return (true, null);
        var rate = await db.RateHeaders.AsNoTracking().Where(x => x.Id == rateId && !x.IsDeleted)
            .Select(x => new { x.Status, x.PendingReapproval, x.ReapprovalReason, x.RevisionNumber, x.ShipmentMode,
                x.TotalWeightKg, x.KgPerCbm, x.CargoLinesJson }).SingleOrDefaultAsync(ct);
        if (rate is null || !rate.PendingReapproval) return (true, null);
        var active = db.OperationsReviewRequests.AsNoTracking().Where(x => x.AcceptedOptionId == rateId &&
            x.ServiceCode == "QUOTE_DISCREPANCY" && (x.Status == "REVISION_REQUIRED" || x.Status == "PENDING_REVIEW"));
        var prepared = await active.Where(x => x.PreparedRevisionNumber == rate.RevisionNumber && x.Status == "REVISION_REQUIRED")
            .ToArrayAsync(ct);
        if (prepared.Length == 0 && rate.ReapprovalReason != "Solicitado por operativo") return (true, null);
        if (target == RateStatus.AcceptedByClient && rate.Status is not (RateStatus.Sent or RateStatus.RequestedByClient or RateStatus.Expired))
            return (false, null);
        var measures = RateCargoMeasurements.Read(rate.CargoLinesJson).Measurements;
        return (prepared.Length > 0 && prepared.All(review => !review.HasUndecidedFields() && !review.RevisionNeedsUpdate() &&
            (rate.ShipmentMode != ShipmentMode.Lcl || measures?.Overrides.AirFactor is not null ||
             OperationsLclVolume.Read(review.EvidenceJson) is not { } cargo ||
             cargo.Calculate(rate.TotalWeightKg, rate.KgPerCbm) == measures)), rate.RevisionNumber);
    }

    private static bool CanUpdateRate(ClaimsPrincipal principal) =>
        principal.Claims.Where(x => x.Type is "scope" or "scp" or "scopes")
            .SelectMany(x => x.Value.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Any(scope => scope.Equals("pricing.rate.update", StringComparison.OrdinalIgnoreCase));

    private static async Task<IResult> PrepareRevisionAsync(PricingOperationsReviewRequest review, int revisionNumber,
        Guid? createdBy, RateStatus rateStatus, ServiceDbContext db, CancellationToken ct)
    {
        var prepared = PricingOperationsReviewRequest.PreparedMarker(revisionNumber);
        if (review.PreparedRevisionNumber != revisionNumber || review.DecisionReason != prepared)
        {
            review.PreparedRevisionNumber = revisionNumber;
            review.Status = "REVISION_REQUIRED";
            review.DecisionReason = prepared;
            review.ClearLease();
            review.WorkStatus = review.HasUndecidedFields() ? null : "AwaitingCommercial";
            review.WorkVersion++;
            review.DecidedAtUtc = DateTimeOffset.UtcNow;
            review.DecidedBy = createdBy;
            review.Version++;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_CONCURRENT_CHANGE" }); }
        }
        return Results.Ok(new { review.Id, review.CaseId, review.Status, review.PreparedRevisionNumber,
            awaitingApproval = true, rateStatus = rateStatus.ToString() });
    }

    private static Guid UserId(ClaimsPrincipal principal)
    {
        var raw = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value ??
            principal.FindFirst("sub")?.Value;
        return Guid.TryParse(raw, out var id) ? id : Guid.Empty;
    }

    public static Guid? ReviewStatusCompany(ClaimsPrincipal principal)
    {
        if (principal.Identity?.IsAuthenticated != true || UserId(principal) == Guid.Empty ||
            !principal.Claims.Where(x => x.Type is "scope" or "scp" or "scopes")
                .SelectMany(x => x.Value.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Any(x => x.Equals("pricing.operations-review.status.read", StringComparison.OrdinalIgnoreCase)))
            return null;

        // Multiple conflicting tenant claims fail closed.
        var claims = principal.Claims.Where(c => c.Type is "company_id" or "companyId" or "tenant_id")
            .Select(c => c.Value).ToArray();
        if (claims.Length == 0 || claims.Any(c => !Guid.TryParse(c, out var id) || id == Guid.Empty)) return null;
        var companies = claims.Select(Guid.Parse).Distinct().ToArray();
        return companies.Length == 1 ? companies[0] : null;
    }

    private static bool IsPricingReviewer(ClaimsPrincipal principal) =>
        principal.Identity?.IsAuthenticated == true &&
        (principal.IsInRole("SuperAdmin") || principal.IsInRole("SuperUsuario") ||
         principal.Claims.Where(x => x.Type is "scope" or "scp" or "scopes")
             .SelectMany(x => x.Value.Split([' ', ',', ';'],
                 StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
             .Any(scope => scope.Equals("pricing.rate.update",
                 StringComparison.OrdinalIgnoreCase) ||
                 scope.Equals("pricing.rate.approve-low-margin",
                     StringComparison.OrdinalIgnoreCase)));
}
