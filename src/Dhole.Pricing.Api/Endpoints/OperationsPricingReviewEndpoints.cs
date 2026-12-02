using System.Security.Claims;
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
    public sealed record DecisionRequest(string Outcome, string Reason, long ExpectedVersion);
    public sealed record SavedRevisionRequest(Guid RateId, int RevisionNumber);
    public sealed record WorkLeaseRequest(Guid? Token);
    public sealed record WorkStatusRequest(Guid Token, string WorkStatus);
    private static readonly TimeSpan WorkLeaseDuration = TimeSpan.FromMinutes(2);

    public static IEndpointRouteBuilder MapOperationsPricingReviewEndpoints(
        this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/pricing/operations-reviews")
            .RequireAuthorization();

        api.MapGet("/", async (
            int? page, int? pageSize, string? status, bool? activeOnly, Guid? reviewId, HttpContext http, ServiceDbContext db,
            CancellationToken ct) =>
        {
            if (!IsPricingReviewer(http.User)) return Results.Forbid();
            var offset = Math.Max(0, (page ?? 1) - 1);
            var limit = Math.Clamp(pageSize ?? 25, 1, 100);
            var query = db.OperationsReviewRequests.AsNoTracking();
            if (reviewId.HasValue) query = query.Where(x => x.Id == reviewId.Value);
            if (activeOnly == true) query = query.Where(x => x.Status == "PENDING_REVIEW" || x.Status == "REVISION_REQUIRED");
            if (!string.IsNullOrWhiteSpace(status))
            {
                var normalized = status.Trim().ToUpperInvariant();
                if (normalized is not ("PENDING_REVIEW" or "REVISION_REQUIRED" or "NO_PRICE_CHANGE_REQUIRED" or "RESOLVED_MODIFIED" or "REJECTED"))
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
                    x.Reason, x.EvidenceJson, x.RequestedBy, x.Status, x.RequestedAtUtc, x.DecidedAtUtc,
                    x.DecisionReason, x.Version, x.PreparedRevisionNumber,
                    rateStatus = db.RateHeaders.Where(r => r.Id == x.AcceptedOptionId).Select(r => r.Status.ToString()).FirstOrDefault(),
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
            HttpContext http, ServiceDbContext db, CancellationToken ct) =>
        {
            if (!CanUpdateRate(http.User)) return Results.Forbid();
            var actor = UserId(http.User);
            if (actor == Guid.Empty) return Results.Forbid();
            var review = await db.OperationsReviewRequests.SingleOrDefaultAsync(x => x.Id == reviewId, ct);
            if (review is null) return Results.NotFound();
            var now = DateTimeOffset.UtcNow;
            if (!review.CanClaim(actor, input.Token, now))
                return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_ALREADY_CLAIMED", ownerName = review.LockedByName });
            var name = (http.User.FindFirst(ClaimTypes.Name)?.Value ?? http.User.FindFirst("name")?.Value ??
                http.User.FindFirst("preferred_username")?.Value ?? http.User.Identity?.Name ?? "Usuario de Pricing").Trim();
            review.LockedByUserId = actor;
            review.LockedByName = name[..Math.Min(name.Length, 200)];
            review.LockToken = Guid.NewGuid();
            review.LockExpiresAtUtc = now.Add(WorkLeaseDuration);
            review.WorkStatus ??= "Working";
            review.WorkVersion++;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_CONCURRENT_CHANGE" }); }
            return Results.Ok(new { token = review.LockToken, ownerName = review.LockedByName,
                expiresAtUtc = review.LockExpiresAtUtc, review.WorkStatus, review.Version, review.WorkVersion });
        });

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
        });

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
        });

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
        });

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
            if (decision is not ("NO_PRICE_CHANGE_REQUIRED" or "REVISION_REQUIRED" or "REJECTED") ||
                string.IsNullOrWhiteSpace(input.Reason) ||
                input.Reason.Trim().Length is < 10 or > 2000 ||
                input.ExpectedVersion < 1)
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
            if (review.Status is "NO_PRICE_CHANGE_REQUIRED" or "RESOLVED_MODIFIED" or "REJECTED")
                return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_ALREADY_DECIDED" });
            if (review.ServiceCode == "QUOTE_DISCREPANCY" && decision == "NO_PRICE_CHANGE_REQUIRED")
                return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_REQUIRES_COMMERCIAL_REAPPROVAL" });
            review.Status = decision;
            if (!review.IsOpen) { review.ClearLease(); review.WorkStatus = null; review.WorkVersion++; }
            review.DecisionReason = input.Reason.Trim();
            review.DecidedAtUtc = DateTimeOffset.UtcNow;
            review.DecidedBy = userId;
            review.Version++;

            await integrationEvents.WriteAsync(
                "pricing.operations-review.resolved.v1",
                "pricing.operations-review.resolved.v1",
                new {
                    pricingReviewId = review.Id,
                    review.OperationsRequestId, review.CaseId, review.CompanyId,
                    review.ServiceId, review.QuoteId, review.AcceptedOptionId,
                    review.Status, review.DecidedBy, review.DecidedAtUtc,
                    review.DecisionReason, review.Version, amendmentVersion = review.EvidenceAmendmentVersion()
                },
                correlationId: $"pricing-review:{review.OperationsRequestId:D}:{review.Version}",
                cancellationToken: ct);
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
                review.Status, review.Version, review.DecidedAtUtc
            });
        });
        // Separate from commercial acceptance: send the persisted cost projection
        // to Operations and keep the request open until its own comparison confirms it.
        api.MapPost("/{reviewId:guid}/revision-saved", PublishSavedRevisionAsync);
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
        bool legacyRecovery = false)
    {
        if (!review.IsOpen || review.ServiceCode != "QUOTE_DISCREPANCY" || review.AcceptedOptionId != input.RateId ||
            review.QuoteId is null || actor == Guid.Empty)
            return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_NOT_ELIGIBLE" });
        var rate = await db.RateHeaders.AsNoTracking().Include(x => x.RateDetails)
            .Include(x => x.RateContainers).Include(x => x.RateServices).AsSplitQuery()
            .SingleOrDefaultAsync(x => x.Id == input.RateId && !x.IsDeleted, ct);
        var previous = await db.Set<RateRevision>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.RateHeaderId == input.RateId && x.RevisionNumber == input.RevisionNumber - 1, ct);
        if (rate is null || rate.RevisionNumber != input.RevisionNumber ||
            previous is null || (previous.CreatedBy != actor && previous.CreatedBy != review.DecidedBy) ||
            previous.CreatedAtUtc < (review.EvidenceAmendedAtUtc() ?? review.RequestedAtUtc).UtcDateTime)
            return Results.Conflict(new { code = "PRICING_OPERATIONS_SAVED_REVISION_NOT_VERIFIED" });

        // Validate each generic new charge against persisted Pricing amounts.
        // Client-side draft checks are not the authority for commercial approval.
        if (!await VerifyAdditionalChargesAsync(review, rate, db, catalog, ct))
            return Results.Conflict(new { code = "PRICING_OPERATIONS_ADDITIONAL_CHARGES_INCOMPLETE",
                message = "Complete los rubros adicionales solicitados: costo, moneda, base y venta deben coincidir con la evidencia de Operations." });

        // Save prepares the exact draft, but cannot approve it or reconcile Operations.
        if (rate.PendingReapproval && string.Equals(rate.ReapprovalReason, "Solicitado por operativo", StringComparison.Ordinal))
        {
            return await PrepareRevisionAsync(review, input.RevisionNumber, previous.CreatedBy, rate.Status, db, ct);
        }

        // Acceptance clears ReapprovalReason. The persisted preparation, not a stale
        // original AcceptedAtUtc or an HTTP save response, binds the approved revision.
        if (review.PreparedRevisionNumber != input.RevisionNumber || rate.Status != RateStatus.AcceptedByClient ||
            rate.PendingReapproval || rate.RequiredApproval || !rate.AcceptedAtUtc.HasValue)
            return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_REQUIRES_COMMERCIAL_REAPPROVAL" });
        var marker = PricingOperationsReviewRequest.ApprovedMarker(input.RevisionNumber);
        if (review.DecisionReason == marker)
        {
            var correlation = $"pricing-review:{review.OperationsRequestId:D}:{review.Version}";
            if (await db.OutboxMessages.AsNoTracking().AnyAsync(x =>
                x.EventName == "pricing.operations-review.revision-saved.v1" && x.CorrelationId == correlation, ct))
                return Results.Ok(new { review.Id, review.CaseId, review.Status, review.PreparedRevisionNumber,
                    awaitingApproval = false, duplicate = true });
        }
        else
        {
            review.Status = "REVISION_REQUIRED";
            review.DecisionReason = marker;
            review.DecidedAtUtc = DateTimeOffset.UtcNow;
            review.DecidedBy = previous.CreatedBy;
            review.Version++;
        }
        // Catalog ID is authoritative; do not infer currency from the amount or name.
        // Send the verified alias with each line, not a global USD fallback.
        var currencies = await catalog.GetActiveByGroupAsync(PricingConstants.CatalogSlugs.Currencies, ct);
        var commercial = RateCommercialQuoteSnapshot.Create(rate);
        var costs = rate.RateDetails.Select(line => {
            var projection = commercial.For(line);
            var item = currencies.SingleOrDefault(x => x.Id == line.CurrencyId);
            var iso = item?.Value?.Trim().ToUpperInvariant();
            if (iso is not { Length: 3 } || !iso.All(c => c is >= 'A' and <= 'Z') ||
                !(string.Equals(line.CurrencyCode, iso, StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(line.CurrencyCode, item?.Code, StringComparison.OrdinalIgnoreCase)))
                iso = null;
            return new { lineId = line.Id, currencyCode = line.CurrencyCode,
                currencyIso = iso, currencyCatalogCode = iso is null ? null : item?.Code,
                chargeBasis = line.ChargeBasis.ToString(), costDetailType = line.CostDetailType.ToString(),
                quantity = projection.Quantity, unitCost = projection.UnitCost,
                costAmount = projection.CostSubtotal };
        }).ToArray();
        // Send the persisted operational snapshot as well as exact cost totals.
        // The Operations reference must never contain sales data from a newer QUO.
        var snapshot = JsonSerializer.SerializeToNode(AcceptedQuoteSnapshot.Build(rate, review.QuoteId!.Value, null))!.AsObject();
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
                review.Version, amendmentVersion = review.EvidenceAmendmentVersion(), commerciallyAccepted = true, savedRevision = rate.RevisionNumber, costs, savedSnapshotJson },
            correlationId: $"pricing-review:{review.OperationsRequestId:D}:{review.Version}",
            cancellationToken: ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_CONCURRENT_CHANGE" }); }
        return Results.Ok(new { review.Id, review.CaseId, review.Status, review.PreparedRevisionNumber, awaitingApproval = false, duplicate = false });
    }

    // Shared guard for Pricing delivery and both Pricing/Sales client decisions.
    // Never let the seller's legacy direct Open decision approve an unsent Operations draft.
    internal static async Task<bool> CanAdvanceOperationsRevisionAsync(Guid rateId, RateStatus target,
        ServiceDbContext db, CancellationToken ct)
    {
        if (target is not (RateStatus.Sent or RateStatus.AcceptedByClient)) return true;
        var rate = await db.RateHeaders.AsNoTracking().Where(x => x.Id == rateId && !x.IsDeleted)
            .Select(x => new { x.Status, x.PendingReapproval, x.ReapprovalReason, x.RevisionNumber }).SingleOrDefaultAsync(ct);
        if (rate is null || !rate.PendingReapproval) return true;
        var active = db.OperationsReviewRequests.AsNoTracking().Where(x => x.AcceptedOptionId == rateId &&
            x.ServiceCode == "QUOTE_DISCREPANCY" && (x.Status == "REVISION_REQUIRED" || x.Status == "PENDING_REVIEW"));
        if (rate.ReapprovalReason != "Solicitado por operativo" && !await active.AnyAsync(x => x.PreparedRevisionNumber.HasValue, ct)) return true;
        if (target == RateStatus.AcceptedByClient && rate.Status is not (RateStatus.Sent or RateStatus.RequestedByClient or RateStatus.Expired)) return false;
        return await db.OperationsReviewRequests.AsNoTracking().AnyAsync(x => x.AcceptedOptionId == rateId &&
            x.ServiceCode == "QUOTE_DISCREPANCY" && x.Status == "REVISION_REQUIRED" && x.PreparedRevisionNumber == rate.RevisionNumber, ct);
    }

    private static async Task<bool> VerifyAdditionalChargesAsync(PricingOperationsReviewRequest review,
        RateHeader rate, ServiceDbContext db, IPricingConfigCatalogClient catalog, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(review.EvidenceJson)) return true;
        try
        {
            using var evidence = JsonDocument.Parse(review.EvidenceJson);
            if (!evidence.RootElement.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array) return false;
            var additions = rows.EnumerateArray().Where(row => row.TryGetProperty("Additional", out var data) &&
                data.ValueKind != JsonValueKind.Null).ToArray();
            if (additions.Length == 0) return true;
            var currencies = await catalog.GetActiveByGroupAsync(PricingConstants.CatalogSlugs.Currencies, ct);
            var commercial = RateCommercialQuoteSnapshot.Create(rate);
            var seen = new HashSet<Guid>();
            foreach (var row in additions)
            {
                var field = row.GetProperty("Field").GetString() ?? "";
                if (!field.StartsWith("cost:", StringComparison.Ordinal) || !Guid.TryParse(field[5..], out var id) ||
                    id == Guid.Empty || !seen.Add(id)) return false;
                var extra = row.GetProperty("Additional");
                var name = extra.GetProperty("Name").GetString();
                var section = extra.GetProperty("Section").GetString();
                var basis = extra.GetProperty("ChargeBasis").GetString();
                var pending = extra.GetProperty("PendingCost").GetBoolean();
                var expectedType = section switch {
                    "pickup_origin" or "delivery_destination" => "InlandTransport",
                    "origin_charges" => "OriginCharge", "international_freight" => "Freight",
                    "destination_charges" => "DestinationCharge", _ => null
                };
                if (string.IsNullOrWhiteSpace(name) || expectedType is null || string.IsNullOrWhiteSpace(basis)) return false;
                // The catalog provides identity and classification only. Amounts on the
                // quote are independently supplied by Operations/Pricing.
                if (extra.TryGetProperty("CatalogItemId", out var catalogItem) && catalogItem.ValueKind != JsonValueKind.Null)
                {
                    if (!catalogItem.TryGetGuid(out var catalogId) || catalogId == Guid.Empty) return false;
                    var item = await db.Costs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == catalogId && !x.IsDeleted, ct);
                    if (item is null || !item.IsActive || !string.Equals(item.Name, name, StringComparison.Ordinal) ||
                        item.ChargeBasis.ToString() != basis || !extra.TryGetProperty("DetailType", out var detailType) ||
                        detailType.GetString() != item.CostDetailType.ToString()) return false;
                    expectedType = item.CostDetailType.ToString();
                }
                var marker = "OperationsAdditional:" + id.ToString("D") + ":" + section;
                var matches = rate.RateDetails.Where(line => line.Notes?.Contains(marker, StringComparison.OrdinalIgnoreCase) == true).ToArray();
                if (matches.Length != 1) return false;
                var line = matches[0];
                var amount = commercial.For(line);
                if (!string.Equals(name, line.Name, StringComparison.Ordinal) || line.CostDetailType.ToString() != expectedType ||
                    line.ChargeBasis.ToString() != basis || amount.Quantity <= 0 || amount.SaleSubtotal <= 0) return false;
                var currency = currencies.SingleOrDefault(item => item.Id == line.CurrencyId);
                var iso = currency?.Value?.Trim().ToUpperInvariant();
                if (iso is not { Length: 3 } || !iso.All(c => c is >= 'A' and <= 'Z')) return false;
                if (pending)
                {
                    if (extra.GetProperty("TotalCost").ValueKind != JsonValueKind.Null ||
                        extra.GetProperty("CurrencyCode").ValueKind != JsonValueKind.Null || amount.CostSubtotal <= 0) return false;
                }
                else if (!extra.GetProperty("TotalCost").TryGetDecimal(out var total) || total <= 0 ||
                    !string.Equals(extra.GetProperty("CurrencyCode").GetString(), iso, StringComparison.Ordinal) ||
                    Math.Abs(amount.CostSubtotal - total) > 0.01m) return false;
            }
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return false;
        }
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
