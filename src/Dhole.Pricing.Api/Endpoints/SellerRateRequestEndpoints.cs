using System.Security.Claims;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Pricing.Application.Abstractions.Messaging;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Api.Authorization;
using Dhole.Pricing.Api.Extensions;
using Dhole.Pricing.Api.Services;
using Dhole.Pricing.Domain.Shared;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Api.Endpoints;

public static class SellerRateRequestEndpoints
{
    public static IEndpointRouteBuilder MapSellerRateRequestEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/pricing/rate-requests/mine", GetMineAsync)
            .WithTags("Seller rate requests")
            .RequireAuthorization()
            .RequireScope("dhole.pricing.rate-requests.view-mine");

        app.MapGet("/api/pricing/rate-requests/mine/{id:guid}", GetMineByIdAsync)
            .WithTags("Seller rate requests")
            .RequireAuthorization()
            .RequireScope("dhole.pricing.rate-requests.view-mine-detail");

        app.MapPut("/api/pricing/rate-requests/mine/{id:guid}", UpdateMineAsync)
            .WithTags("Seller rate requests")
            .RequireAuthorization()
            .RequireScope("dhole.pricing.rate-requests.edit-mine");

        app.MapPost("/api/pricing/seller-rates/{rateId:guid}/modification-requests", CreateModificationAsync)
            .WithTags("Seller rate requests")
            .RequireIdempotency()
            .RequireAuthorization()
            .RequireAnyScope("dhole.pricing.seller-rates.create-modification", "operations.case.read");

        app.MapModificationSource();

        app.MapGet("/api/pricing/rate-requests/dashboard", GetAdminDashboardAsync)
            .WithTags("Seller dashboards")
            .RequireAuthorization()
            .RequireScope("dhole.pricing.rate-requests.view-dashboard");

        return app;
    }



    public static IEndpointRouteBuilder MapModificationSource(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/pricing/seller-rates/{rateId:guid}/modification-source", GetModificationSourceAsync)
            .WithTags("Seller rate requests")
            .RequireAuthorization()
            .RequireScope("dhole.pricing.seller-rates.view-modification-source");
        return app;
    }

    private static async Task<IResult> GetModificationSourceAsync(
        Guid rateId, ServiceDbContext db, SellerRateAccessService access, SellerVisibilityService visibility,
        HttpContext context, CancellationToken ct)
    {
        var userId = context.GetCurrentUserId();
        if (userId is null || userId == Guid.Empty) return Results.Unauthorized();
        var rate = await db.RateHeaders.AsNoTracking().Include(x => x.RateServices).Include(x => x.RateContainers)
            .FirstOrDefaultAsync(x => x.Id == rateId && !x.IsDeleted, ct);
        if (rate is null) return Results.NotFound();
        if (!visibility.CanManageAllCommercialRates(context.User, rate)
            && !await access.CanReadAsync(rate, userId.Value, ct)) return Results.Forbid();
        if (SellerRateModificationPolicy.RequiresPricing(rate.Status, rate.AcceptedAtUtc.HasValue))
            return Results.Conflict(new {
                code = "Pricing.SellerModificationRequiresPricing",
                message = "Una cotización aceptada solo puede ser modificada por Pricing."
            });
        if (!RateModificationWizardSnapshot.IsEligible(rate))
            return Results.Conflict(new { message = "Esta tarifa no admite solicitudes de modificación." });
        var expiryRenewal = ExpiredRateUpdateApprovalPolicy.RequiresApproval(rate, DateTimeOffset.UtcNow);
        if (expiryRenewal && !await ExpiredRateUpdateApprovalPolicy.IsApprovedAsync(db, rate.Id, rate.RevisionNumber, ct))
            return Results.Conflict(new {
                code = "Pricing.ExpiredUpdateApprovalRequired",
                message = "Solicite autorización a jefatura y justifique el vencimiento antes de actualizar la tarifa."
            });

        // Original seller request owns the wizard 1–4 values. Pricing's generated
        // RateHeader is still the authoritative baseline for the later difference.
        var linked = await db.RateRequests.AsNoTracking()
            .Where(x => x.RateId == rateId)
            .OrderBy(x => x.RequestedAtUtc)
            .Select(x => new { x.PayloadJson, x.Priority })
            .ToListAsync(ct);
        JsonElement? originalRequest = null;
        string? priority = null;
        foreach (var entry in linked)
        {
            if (RateModificationRequestPayload.IsModification(entry.PayloadJson)) continue;
            try
            {
                using var document = JsonDocument.Parse(entry.PayloadJson);
                var root = document.RootElement;
                if (!root.TryGetProperty("form", out var requestForm)
                    || requestForm.ValueKind != JsonValueKind.Object)
                    continue;
                // Keep the first original request, even after later amendments.
                originalRequest = root.Clone();
                priority = entry.Priority.ToString();
                break;
            }
            catch (JsonException) { }
        }

        JsonElement? PayloadField(string name)
            => originalRequest is { ValueKind: JsonValueKind.Object } source
                && source.TryGetProperty(name, out var value) ? value.Clone() : null;

        var savedForm = PayloadField("form");
        var sourceForm = RateModificationWizardSnapshot.OriginalForm(rate);
        if (savedForm is { ValueKind: JsonValueKind.Object } originalForm)
            foreach (var field in originalForm.EnumerateObject())
                sourceForm[field.Name] = field.Value.Clone();

        // A legacy request's stored client/executive must not override a CRM
        // association made after the initial quotation was issued.
        sourceForm["clientId"] = rate.ClientAccountId?.ToString() ?? rate.ClientLeadId?.ToString() ?? "";
        sourceForm["crmClientKind"] = rate.ClientLeadId.HasValue ? "lead" : rate.ClientAccountId.HasValue ? "account" : "";
        sourceForm["clientName"] = rate.ClientName ?? "";
        sourceForm["executiveName"] = rate.ExecutiveName ?? "";

        return Results.Ok(new
        {
            rateId = rate.Id,
            reference = rate.QuoNumber ?? rate.RateCode,
            revisionNumber = rate.RevisionNumber,
            expiryRenewal,
            priority = priority ?? "Green",
            form = sourceForm,
            pickupLocations = (object)(PayloadField("pickupLocations") ??
                JsonSerializer.SerializeToElement(RateModificationWizardSnapshot.PickupLocations(rate))),
            supportEntityId = PayloadField("supportEntityId"),
            supportDocuments = PayloadField("supportDocuments"),
            sellerContext = RateModificationWizardSnapshot.SellerCargoContext(
                rate, PayloadField("sellerContext")),
            names = RateModificationWizardSnapshot.Names(rate),
        });
    }

    private static async Task<IResult> CreateModificationAsync(
        Guid rateId, CreateSellerRateModificationRequest request,
        ServiceDbContext db, SellerRateAccessService sellerAccess, SellerVisibilityService visibility,
        AuthSellerDirectoryService sellerDirectory,
        IPricingNotificationRecipientProvider recipientProvider,
        IIntegrationEventOutboxWriter outbox, ILoggerFactory loggerFactory,
        HttpContext httpContext, CancellationToken cancellationToken)
    {
        var sellerId = httpContext.GetCurrentUserId();
        if (sellerId is null || sellerId == Guid.Empty) return Results.Unauthorized();
        // Keep one public submission endpoint. Operations owns its case authorization,
        // verified costs and transactional outbox; never impersonate a seller.
        if (request.Operations is not null)
            return await SubmitOperationsModificationAsync(rateId, request, httpContext, cancellationToken);
        var authorization = httpContext.RequestServices.GetRequiredService<IAuthorizationService>();
        if (!(await authorization.AuthorizeAsync(httpContext.User, null,
                "Scope:dhole.pricing.seller-rates.create-modification")).Succeeded)
            return Results.Forbid();
        var rate = await db.RateHeaders.Include(x => x.RateServices).Include(x => x.RateContainers)
            .FirstOrDefaultAsync(x => x.Id == rateId && !x.IsDeleted, cancellationToken);
        if (rate is null) return Results.NotFound();
        var ownsRate = await sellerAccess.CanReadAsync(rate, sellerId.Value, cancellationToken);
        if (!ownsRate && !visibility.CanManageAllCommercialRates(httpContext.User, rate))
            return Results.Forbid();
        if (SellerRateModificationPolicy.RequiresPricing(rate.Status, rate.AcceptedAtUtc.HasValue))
            return Results.Conflict(new {
                code = "Pricing.SellerModificationRequiresPricing",
                message = "Una cotización aceptada solo puede ser modificada por Pricing."
            });
        if (!RateModificationWizardSnapshot.IsEligible(rate))
            return Results.Conflict(new { message = "Esta tarifa no admite solicitudes de modificación." });
        var expiryRenewal = ExpiredRateUpdateApprovalPolicy.RequiresApproval(rate, DateTimeOffset.UtcNow);
        if (expiryRenewal && !await ExpiredRateUpdateApprovalPolicy.IsApprovedAsync(db, rate.Id, rate.RevisionNumber, cancellationToken))
            return Results.Conflict(new {
                code = "Pricing.ExpiredUpdateApprovalRequired",
                message = "Solicite autorización a jefatura y justifique el vencimiento antes de actualizar la tarifa."
            });
        if (!Enum.TryParse<RateRequestPriority>(request.Priority, true, out var priority) || !Enum.IsDefined(priority))
            return Results.BadRequest(new { message = "Seleccione una prioridad válida." });
        if (request.Payload.ValueKind != JsonValueKind.Object
            || !request.Payload.TryGetProperty("form", out var form)
            || form.ValueKind != JsonValueKind.Object
            || request.Payload.GetRawText().Length > 250000)
            return Results.BadRequest(new { message = "Envíe el formulario del wizard de Ventas (pantallas 1 a 4)." });
        if (!request.Payload.TryGetProperty("sourceRevisionNumber", out var sourceRevision)
            || !sourceRevision.TryGetInt32(out var originalRevision)
            || originalRevision != rate.RevisionNumber)
            return Results.Conflict(new {
                code = "Pricing.RateModificationStaleSource",
                message = "La tarifa cambió después de abrir el wizard. Actualice los datos y vuelva a comparar."
            });

        // Compare the requested cargo against the real quote; fall back to the
        // original seller request when older quotes have no persisted cargo lines.
        JsonElement? originalSellerContext = null;
        var relatedPayloads = await db.RateRequests.AsNoTracking()
            .Where(x => x.RateId == rateId)
            .OrderBy(x => x.RequestedAtUtc)
            .Select(x => x.PayloadJson)
            .ToListAsync(cancellationToken);
        foreach (var json in relatedPayloads)
        {
            if (RateModificationRequestPayload.IsModification(json)) continue;
            try
            {
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                if (root.TryGetProperty("sellerContext", out var context)
                    && context.ValueKind == JsonValueKind.Object)
                {
                    originalSellerContext = context.Clone();
                    break;
                }
            }
            catch (JsonException) { }
        }

        // Serialised in the same row as the existing RateRequest. The original tariff is unchanged.
        var comparison = RateModificationWizardSnapshot.Compare(
            rate, request.Payload, originalSellerContext);
        if (expiryRenewal)
            comparison.Add(new RateModificationWizardSnapshot.Change("Vigencia", "Actualizar",
                rate.ValidTo.ToString("dd/MM/yyyy"), "Renovación autorizada por jefatura; Pricing debe confirmar la nueva vigencia."));
        if (comparison.Count == 0)
            return Results.BadRequest(new { message = "No hay diferencias entre la tarifa original y los cambios del wizard." });

        var active = await db.RateRequests.AsNoTracking()
            .Where(x => x.RateId == rateId && x.Status == RateRequestStatus.Open)
            .Select(x => new { x.Id, x.PayloadJson }).ToListAsync(cancellationToken);
        var pending = active.FirstOrDefault(x => RateModificationRequestPayload.IsModification(x.PayloadJson));
        if (pending is not null)
            return Results.Conflict(new {
                code = "Pricing.RateModificationAlreadyOpen",
                message = "Esta tarifa ya tiene una solicitud de modificación pendiente.",
                requestId = pending.Id
            });

        var userName = httpContext.User.FindFirst(ClaimTypes.Name)?.Value
            ?? httpContext.User.FindFirst("name")?.Value ?? httpContext.User.Identity?.Name;
        var email = httpContext.User.FindFirst(ClaimTypes.Email)?.Value
            ?? httpContext.User.FindFirst("email")?.Value;
        var original = await db.RateRequests.AsNoTracking()
            .Where(x => x.RateId == rateId && x.SellerUserId == sellerId)
            .OrderByDescending(x => x.RequestedAtUtc).FirstOrDefaultAsync(cancellationToken);
        userName ??= original?.SellerName;
        email ??= original?.SellerEmail;
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(userName))
        {
            var directoryUser = await sellerDirectory.GetSalesExecutiveAsync(sellerId.Value, cancellationToken)
                ?? await sellerDirectory.GetSellerAsync(sellerId.Value, cancellationToken);
            email = !string.IsNullOrWhiteSpace(email) ? email : directoryUser?.Email;
            userName = !string.IsNullOrWhiteSpace(userName) ? userName
                : directoryUser?.DisplayName ?? directoryUser?.UserName;
        }
        if (string.IsNullOrWhiteSpace(email))
            return Results.BadRequest(new { message = "No fue posible identificar el correo del vendedor en Auth." });

        var payload = JsonSerializer.Serialize(new {
            kind = "Modification",
            delegatedGlobal = !ownsRate,
            modification = new {
                sourceRevisionNumber = rate.RevisionNumber,
                expiryRenewal,
                quote = rate.QuoNumber ?? rate.RateCode,
                // Explicit camelCase also inside PayloadJson (JsonElement is returned
                // without applying ASP.NET's response naming policy).
                changes = comparison.Select(change => new {
                    field = change.Field,
                    action = change.Action,
                    original = change.Original,
                    requested = change.Requested
                }).ToArray(),
                original = RateModificationWizardSnapshot.OriginalForm(rate),
            },
            form = form.Clone(),
            pickupLocations = request.Payload.TryGetProperty("pickupLocations", out var pickups)
                ? pickups.Clone() : default(JsonElement?),
            supportEntityId = request.Payload.TryGetProperty("supportEntityId", out var supportId)
                ? supportId.Clone() : default(JsonElement?),
            supportDocuments = request.Payload.TryGetProperty("supportDocuments", out var documents)
                ? documents.Clone() : default(JsonElement?),
            sellerContext = request.Payload.TryGetProperty("sellerContext", out var sellerContext)
                ? sellerContext.Clone() : default(JsonElement?),
            requestContext = request.Payload.TryGetProperty("requestContext", out var requestContext)
                ? requestContext.Clone() : default(JsonElement?),
        });

        var entity = RateRequest.Create(priority, sellerId, userName, email,
            rate.ClientName, rate.ExecutiveName, rate.ShipmentMode.ToString(),
            rate.PolName, rate.PodName ?? rate.PoeName, payload);
        entity.SetRoute(rate.PoeId, rate.PoeName, rate.PodId, rate.PodName);
        entity.AttachRate(rate.Id);
        db.RateRequests.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        try
        {
            await RateRequestEndpoints.QueuePricingRealtimeNotificationAsync(
                entity, recipientProvider, outbox, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception error)
        {
            loggerFactory.CreateLogger("RateModificationNotifications").LogError(
                error, "La solicitud {RequestId} fue creada, pero su alerta no pudo enviarse.", entity.Id);
        }
        return Results.Ok(new { id = entity.Id, rateId = rate.Id, status = entity.Status.ToString(),
            changes = comparison.Count });
    }

    internal sealed record OperationsModification(Guid CaseId, long ExpectedVersion,
        string Fingerprint, string? Comment, Guid? ReviewId = null, bool CostOnly = false,
        Guid? LegacyPricingReviewId = null, Guid? LegacyLeaseToken = null,
        long? ExpectedAmendmentVersion = null, bool RespondToCorrection = false);

    internal sealed record CreateSellerRateModificationRequest(string Priority, JsonElement Payload,
        OperationsModification? Operations = null);

    internal static async Task<IResult> SubmitOperationsModificationAsync(
        Guid rateId, CreateSellerRateModificationRequest request, HttpContext http, CancellationToken ct)
    {
        var input = request.Operations!;
        var authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
        if (!(await authorization.AuthorizeAsync(http.User, null, "Scope:operations.case.read")).Succeeded)
            return Results.Forbid();
        // No financial or form edits are accepted from the caller in this branch.
        // Operations calculates the immutable evidence from persisted case data.
        if (rateId == Guid.Empty || input.CaseId == Guid.Empty ||
            input.ExpectedVersion < 1 || string.IsNullOrWhiteSpace(input.Fingerprint) ||
            input.Fingerprint.Length != 64 || input.ReviewId == Guid.Empty ||
            request.Payload.ValueKind != JsonValueKind.Object ||
            request.Payload.EnumerateObject().Any())
            return Results.BadRequest(new { code = "OPERATIONS_DISCREPANCY_INVALID" });

        long? legacyRecoveryPricingVersion = null;
        if (input.LegacyPricingReviewId.HasValue || input.LegacyLeaseToken.HasValue)
        {
            if (input.LegacyPricingReviewId is not Guid pricingReviewId || pricingReviewId == Guid.Empty ||
                input.LegacyLeaseToken is not Guid token || token == Guid.Empty ||
                input.ReviewId is not Guid operationsReviewId || input.CostOnly)
                return Results.BadRequest(new { code = "OPERATIONS_LEGACY_RECOVERY_INVALID" });
            if (!(await authorization.AuthorizeAsync(http.User, null, "Scope:dhole.pricing.operations-reviews.claim")).Succeeded)
                return Results.Forbid();
            var actor = http.GetCurrentUserId();
            if (actor is null || actor == Guid.Empty) return Results.Unauthorized();
            var db = http.RequestServices.GetRequiredService<ServiceDbContext>();
            var existing = await db.OperationsReviewRequests.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == pricingReviewId && x.OperationsRequestId == operationsReviewId &&
                x.CaseId == input.CaseId && x.AcceptedOptionId == rateId, ct);
            if (existing is null || !existing.CanRecoverLegacyExw ||
                !existing.OwnsLease(actor.Value, token, DateTimeOffset.UtcNow))
                return Results.Conflict(new { code = "OPERATIONS_LEGACY_RECOVERY_LEASE_OR_REFERENCE_CHANGED" });
            legacyRecoveryPricingVersion = existing.Version;
        }

        var bearer = http.Request.Headers.Authorization.ToString();
        if (!bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return Results.Unauthorized();
        var client = http.RequestServices.GetRequiredService<IHttpClientFactory>()
            .CreateClient("DholeOperationsModification");
        using var message = new HttpRequestMessage(HttpMethod.Post,
            $"api/operations/cases/{input.CaseId:D}/commercial/comparison/review");
        message.Headers.TryAddWithoutValidation("Authorization", bearer);
        message.Content = JsonContent.Create(new
        {
            input.ExpectedVersion, input.Fingerprint, input.Comment, input.ReviewId,
            input.CostOnly, input.ExpectedAmendmentVersion, input.RespondToCorrection, expectedRateId = rateId,
            legacyRecoveryPricingVersion
        });
        try
        {
            using var response = await client.SendAsync(message, ct);
            var status = (int)response.StatusCode;
            if (status is 401 or 403) return Results.StatusCode(status);
            if (status is 200 or 400 or 404 or 409)
            {
                var content = await response.Content.ReadAsStringAsync(ct);
                var mediaType = response.Content.Headers.ContentType?.MediaType;
                if (!string.IsNullOrWhiteSpace(content) &&
                    (mediaType == "application/json" || mediaType == "application/problem+json"))
                    return Results.Content(content, mediaType, statusCode: status);
                return Results.StatusCode(status);
            }
        }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }

        // The Operations command itself deduplicates by case, revision and fingerprint.
        // A timeout is not evidence that the command failed; retry the same request.
        return Results.Json(new { code = "OPERATIONS_REVIEW_SUBMISSION_UNAVAILABLE",
            message = "No se pudo confirmar el envío. Actualice la comparación y reintente la misma solicitud." },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<IResult> GetMineAsync(
        ServiceDbContext db,
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        var currentUserId = httpContext.GetCurrentUserId();
        if (!currentUserId.HasValue || currentUserId.Value == Guid.Empty)
            return Results.Unauthorized();

        var requests = await db.RateRequests
            .AsNoTracking()
            .Where(x => x.SellerUserId == currentUserId.Value)
            .OrderByDescending(x => x.RequestedAtUtc)
            .ToListAsync(cancellationToken);

        await RateRequestCurrentIdentity.ApplyAsync(requests, db, cancellationToken);
        return Results.Ok(requests.Select(ToDto).ToArray());
    }

    private static async Task<IResult> GetMineByIdAsync(
        Guid id,
        ServiceDbContext db,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var currentUserId = httpContext.GetCurrentUserId();
        if (!currentUserId.HasValue || currentUserId.Value == Guid.Empty)
            return Results.Unauthorized();

        var request = await db.RateRequests.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && x.SellerUserId == currentUserId.Value, cancellationToken);
        if (request is null) return Results.NotFound();
        await RateRequestCurrentIdentity.ApplyAsync([request], db, cancellationToken);
        return Results.Ok(ToDto(request));
    }

    private static async Task<IResult> UpdateMineAsync(
        Guid id,
        UpdateSellerRateRequest request,
        ServiceDbContext db,
        HttpContext httpContext,
        IPricingNotificationRecipientProvider recipientProvider,
        IIntegrationEventOutboxWriter outbox,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("Pricing.SellerRateRequestEdit");
        var currentUserId = httpContext.GetCurrentUserId();
        if (!currentUserId.HasValue || currentUserId.Value == Guid.Empty)
            return Results.Unauthorized();

        // Never accept an owner override from the caller. Sellers edit only their own requests.
        var entity = await db.RateRequests
            .FirstOrDefaultAsync(x => x.Id == id && x.SellerUserId == currentUserId.Value, cancellationToken);
        if (entity is null) return Results.NotFound();

        var wasReturned = entity.Status == RateRequestStatus.Returned;
        var linkedRateId = entity.RateId;
        var isModification = linkedRateId.HasValue && RateModificationRequestPayload.IsModification(entity.PayloadJson);
        var previousPayload = entity.PayloadJson;
        if (entity.Status is not (RateRequestStatus.Open or RateRequestStatus.Returned)
            || (linkedRateId.HasValue && (!isModification || wasReturned || entity.PreparedRevisionNumber.HasValue)))
            return Results.Conflict(new { message = "La solicitud ya está siendo procesada o fue completada y no puede editarse." });

        if (entity.LockExpiresAtUtc > DateTime.UtcNow)
            return Results.Conflict(new {
                code = "Pricing.RateRequestAlreadyClaimed",
                message = $"La solicitud está siendo atendida por {entity.LockedByName ?? "Pricing"}. Espere a que liberen la reserva.",
                ownerName = entity.LockedByName,
                expiresAtUtc = entity.LockExpiresAtUtc,
            });

        if (!Enum.TryParse<Dhole.Pricing.Domain.Rates.Enums.RateRequestPriority>(
                request.Priority, true, out var priority) || !Enum.IsDefined(priority))
            return Results.BadRequest(new { message = "Seleccione una prioridad válida." });

        if (request.Payload.ValueKind != JsonValueKind.Object
            || !request.Payload.TryGetProperty("form", out var form)
            || form.ValueKind != JsonValueKind.Object)
            return Results.BadRequest(new { message = "Los datos del formulario de la solicitud son obligatorios." });

        if (string.IsNullOrWhiteSpace(request.ClientName)
            || string.IsNullOrWhiteSpace(request.ExecutiveName)
            || string.IsNullOrWhiteSpace(request.ShipmentMode)
            || string.IsNullOrWhiteSpace(request.OriginName)
            || string.IsNullOrWhiteSpace(request.DestinationName))
            return Results.BadRequest(new { message = "Complete cliente, ejecutivo, modalidad y ruta." });

        var poeSelectionError = RateRequestPoeSelection.Validate(request.Payload, request.ShipmentMode, request.PoeId);
        if (poeSelectionError is not null)
            return Results.BadRequest(new { code = "Pricing.RateRequestInvalidPoeSelection", message = poeSelectionError });

        if (request.Payload.TryGetProperty("supportDocuments", out var documents)
            && documents.ValueKind != JsonValueKind.Null
            && (documents.ValueKind != JsonValueKind.Array
                || documents.EnumerateArray().Any(document => document.ValueKind != JsonValueKind.Object)))
            return Results.BadRequest(new { code = "Pricing.RateRequestInvalidSupportDocuments",
                message = "Los documentos de respaldo deben ser una lista de archivos válidos." });

        var payloadJson = request.Payload.GetRawText();
        int? sourceRevisionNumber = null;
        if (isModification)
        {
            if (payloadJson.Length > 250000)
                return Results.BadRequest(new { message = "La solicitud supera el tamaño permitido." });
            var rate = await db.RateHeaders.AsNoTracking().Include(x => x.RateServices).Include(x => x.RateContainers)
                .FirstOrDefaultAsync(x => x.Id == linkedRateId && !x.IsDeleted, cancellationToken);
            if (rate is null) return Results.NotFound();
            sourceRevisionNumber = RateModificationRequestPayload.SourceRevisionNumber(previousPayload);
            if (sourceRevisionNumber != rate.RevisionNumber
                || SellerRateModificationPolicy.RequiresPricing(rate.Status, rate.AcceptedAtUtc.HasValue))
                return Results.Conflict(new { code = "Pricing.RateModificationStaleSource",
                    message = "La cotización cambió o ya no admite modificaciones de Ventas." });

            JsonElement? originalSellerContext = null;
            var related = await db.RateRequests.AsNoTracking().Where(x => x.RateId == linkedRateId)
                .OrderBy(x => x.RequestedAtUtc).Select(x => x.PayloadJson).ToListAsync(cancellationToken);
            foreach (var json in related)
            {
                var context = RateModificationRequestPayload.ReadOriginalSellerContext(json);
                if (context.HasValue)
                { originalSellerContext = context.Value; break; }
            }

            var saved = JsonNode.Parse(previousPayload) as JsonObject;
            if (saved is null || saved["modification"] is not JsonObject modification)
                return Results.Conflict(new { message = "No se pudo recuperar la revisión original de la solicitud." });
            // Creation already enforces expired-quote approval. Editing this
            // owned, open request is not a new renewal or a direct quote edit.
            // Preserve only server-stored approval metadata; never infer a new
            // approval from the current validity or historical timestamps.
            var expiryRenewal = RateModificationRequestPayload.HasApprovedExpiryRenewal(modification);

            var comparison = RateModificationWizardSnapshot.Compare(rate, request.Payload, originalSellerContext);
            if (expiryRenewal)
                comparison.Add(new RateModificationWizardSnapshot.Change("Vigencia", "Actualizar",
                    rate.ValidTo.ToString("dd/MM/yyyy"), "Renovación autorizada por jefatura; Pricing debe confirmar la nueva vigencia."));
            if (comparison.Count == 0)
                return Results.BadRequest(new { message = "La modificación debe conservar al menos una diferencia con la cotización original." });
            var incoming = JsonNode.Parse(payloadJson)!.AsObject();
            foreach (var field in new[] { "form", "pickupLocations", "supportEntityId", "supportDocuments",
                "sellerContext", "requestContext", "selectedPoeIds", "selectedPoeNames" })
                if (incoming.TryGetPropertyValue(field, out var value))
                    saved[field] = value?.DeepClone();
            modification["changes"] = JsonSerializer.SerializeToNode(comparison.Select(change => new {
                field = change.Field, action = change.Action, original = change.Original, requested = change.Requested
            }).ToArray());
            // A repeated PUT with identical content must not publish another alert.
            if (priority == entity.Priority && JsonNode.DeepEquals(saved, JsonNode.Parse(previousPayload)))
                return Results.Ok(entity.Id);
            payloadJson = saved.ToJsonString();
        }

        entity.UpdateSubmission(
            priority,
            request.ClientName,
            request.ExecutiveName,
            request.ShipmentMode,
            request.OriginName,
            request.DestinationName,
            payloadJson);
        entity.SetRoute(request.PoeId, request.PoeName, request.PodId, request.PodName);

        // ExecuteUpdate is the only writer of the request. Detach BEFORE the CAS:
        // on a conflict, endpoint auditing must not flush the rejected tracked edit.
        db.Entry(entity).State = EntityState.Detached;

        async Task<IResult> PersistAsync(bool isRetry)
        {
            if (isRetry)
            {
                // Discard pending Outbox entities from a rolled-back attempt. Keep the
                // original compare-and-swap snapshot, never overwrite a newer edit.
                db.ChangeTracker.Clear();
                // A connection loss during Commit may mean the first attempt succeeded.
                // The payload and route are committed together with the Outbox.
                var alreadyCommitted = await db.RateRequests.AsNoTracking().AnyAsync(x =>
                    x.Id == id && x.SellerUserId == currentUserId.Value
                    && x.RateId == linkedRateId && x.PayloadJson == entity.PayloadJson
                    && x.Priority == entity.Priority && x.Status == entity.Status
                    && x.ClientName == entity.ClientName && x.ExecutiveName == entity.ExecutiveName
                    && x.ShipmentMode == entity.ShipmentMode && x.OriginName == entity.OriginName
                    && x.DestinationName == entity.DestinationName && x.PoeId == entity.PoeId
                    && x.PoeName == entity.PoeName && x.PodId == entity.PodId
                    && x.PodName == entity.PodName, cancellationToken);
                if (alreadyCommitted) return Results.Ok(entity.Id);
            }

            // The edit and its durable realtime notification must commit together.
            await using var transaction = isModification
                ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
            // Both seller edits and Pricing claims must compete in the database, not
            // against an earlier in-memory snapshot. A claim between the GET above
            // and this write must win: stale seller tabs cannot overwrite Pricing work.
            var now = DateTime.UtcNow;
            var updated = await db.RateRequests
                .Where(x => x.Id == id && x.SellerUserId == currentUserId.Value
                    && x.Status == (wasReturned ? RateRequestStatus.Returned : RateRequestStatus.Open)
                    && x.RateId == linkedRateId && x.PayloadJson == previousPayload
                    && (!isModification || (x.PreparedRevisionNumber == null
                        && db.RateHeaders.Any(rate => rate.Id == linkedRateId && !rate.IsDeleted
                            && rate.RevisionNumber == sourceRevisionNumber)))
                    && (x.LockExpiresAtUtc == null || x.LockExpiresAtUtc <= now))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Priority, entity.Priority)
                    .SetProperty(x => x.Status, entity.Status)
                    .SetProperty(x => x.RequestedAtUtc, entity.RequestedAtUtc)
                    .SetProperty(x => x.DueAtUtc, entity.DueAtUtc)
                    .SetProperty(x => x.SlaReminderSentAtUtc, entity.SlaReminderSentAtUtc)
                    .SetProperty(x => x.ClientName, entity.ClientName)
                    .SetProperty(x => x.ExecutiveName, entity.ExecutiveName)
                    .SetProperty(x => x.ShipmentMode, entity.ShipmentMode)
                    .SetProperty(x => x.OriginName, entity.OriginName)
                    .SetProperty(x => x.DestinationName, entity.DestinationName)
                    .SetProperty(x => x.PayloadJson, entity.PayloadJson)
                    .SetProperty(x => x.PoeId, entity.PoeId)
                    .SetProperty(x => x.PoeName, entity.PoeName)
                    .SetProperty(x => x.PodId, entity.PodId)
                    .SetProperty(x => x.PodName, entity.PodName),
                    cancellationToken);

            if (updated != 1)
            {
                var latest = await db.RateRequests.AsNoTracking()
                    .Where(x => x.Id == id && x.SellerUserId == currentUserId.Value)
                    .Select(x => new { x.LockExpiresAtUtc, x.LockedByName })
                    .FirstOrDefaultAsync(cancellationToken);
                if (latest is null) return Results.NotFound();
                if (latest.LockExpiresAtUtc > DateTime.UtcNow)
                    return Results.Conflict(new
                    {
                        code = "Pricing.RateRequestAlreadyClaimed",
                        message = $"La solicitud está siendo atendida por {latest.LockedByName ?? "Pricing"}. No se guardaron los cambios.",
                        ownerName = latest.LockedByName,
                        expiresAtUtc = latest.LockExpiresAtUtc,
                    });
                return Results.Conflict(new
                {
                    code = "Pricing.RateRequestEditConflict",
                    message = "La solicitud cambió de estado o fue vinculada a una tarifa. No se guardaron los cambios.",
                });
            }

            if (wasReturned || isModification)
            {
                await RateRequestEndpoints.QueuePricingRealtimeNotificationAsync(
                    entity, recipientProvider, outbox, cancellationToken, updated: isModification);
                await db.SaveChangesAsync(cancellationToken);
            }
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return Results.Ok(entity.Id);

        }

        if (!isModification) return await PersistAsync(false);

        // Npgsql enables retry-on-failure; explicit transactions must execute
        // inside the provider strategy, including their queries and commit.
        var attempt = 0;
        try
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(
                () => PersistAsync(attempt++ > 0));
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or TaskCanceledException)
        {
            // The transaction was rolled back during disposal. Do not let endpoint
            // audit SaveChanges persist any rolled-back notification entities.
            db.ChangeTracker.Clear();
            logger.LogError(exception, "Seller modification notification dependency failed. RequestId={RequestId} TraceId={TraceId}",
                id, httpContext.TraceIdentifier);
            return Results.Json(new { code = "Pricing.RateRequestNotificationUnavailable",
                message = "No se pudo confirmar la notificación a Pricing. No se guardaron los cambios; vuelva a intentar." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Seller modification persistence failed. RequestId={RequestId} TraceId={TraceId}",
                id, httpContext.TraceIdentifier);
            throw;
        }
    }

    private sealed record UpdateSellerRateRequest(
        string Priority,
        string? ClientName,
        string? ExecutiveName,
        string? ShipmentMode,
        string? OriginName,
        string? DestinationName,
        Guid? PoeId,
        string? PoeName,
        Guid? PodId,
        string? PodName,
        JsonElement Payload);

    // Resumen de solicitudes para la vista por roles, con autorización en el servidor.
    private static async Task<IResult> GetAdminDashboardAsync(
        ServiceDbContext db,
        SellerVisibilityService visibility,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (!SellerRateEndpoints.IsAdminViewer(httpContext.User, visibility))
            return Results.Forbid();

        var requests = await db.RateRequests
            .AsNoTracking()
            .OrderByDescending(request => request.RequestedAtUtc)
            .ToListAsync(cancellationToken);

        await RateRequestCurrentIdentity.ApplyAsync(requests, db, cancellationToken);
        return Results.Ok(requests.Select(ToDto).ToArray());
    }

    private static object ToDto(Dhole.Pricing.Domain.Rates.Entities.RateRequest request)
    {
        using var document = JsonDocument.Parse(request.PayloadJson);
        var root = document.RootElement;
        var context = GetObject(root, "requestContext");
        var form = GetObject(root, "form");

        return new
        {
            request.Id,
            kind = RateModificationRequestPayload.IsModification(request.PayloadJson) ? "Modification" : "New",
            priority = request.Priority.ToString(),
            status = request.Status.ToString(),
            request.WorkStatus,
            request.WorkStatusUpdatedAtUtc,
            request.PreparedRevisionNumber,
            request.RequestedAtUtc,
            request.DueAtUtc,
            request.CompletedAtUtc,
            request.CancelledAtUtc,
            request.CancelledByName,
            request.CancellationReason,
            request.CancellationDetails,
            returnReason = root.TryGetProperty("pricingReturn", out var returnNode)
                && returnNode.ValueKind == JsonValueKind.Object
                && returnNode.TryGetProperty("reason", out var returnReasonNode)
                ? returnReasonNode.GetString() : null,
            request.SlaReminderSentAtUtc,
            request.RateId,
            request.LockedByUserId,
            request.LockedByName,
            request.LockExpiresAtUtc,
            request.SellerUserId,
            request.SellerName,
            request.SellerEmail,
            request.ClientName,
            request.ExecutiveName,
            request.ShipmentMode,
            request.OriginName,
            request.DestinationName,
            selectedPoeIds = RateRequestPoeSelection.Ids(root, request.PoeId),
            selectedPoeNames = RateRequestPoeSelection.Names(root, request.PoeName),
            equipmentType = FirstString(context, "equipmentType") ?? FirstString(form, "equipmentType") ?? FirstString(form, "equipmentSize"),
            equipmentQuantity = FirstInt(context, "equipmentQuantity") ?? FirstInt(form, "equipmentQuantity") ?? 1,
            modality = FirstString(context, "modality") ?? FirstString(form, "modality") ?? request.ShipmentMode,
            incotermName = FirstString(context, "incotermName") ?? FirstString(form, "incotermName") ?? FirstString(form, "incotermCode"),
            payload = root.Clone(),
        };
    }

    private static JsonElement? GetObject(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.Object)
            {
                return property.Value;
            }
        }
        return null;
    }

    private static string? FirstString(JsonElement? element, string name)
    {
        if (!element.HasValue || element.Value.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in element.Value.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            return property.Value.ValueKind == JsonValueKind.String
                ? property.Value.GetString()?.Trim()
                : property.Value.ToString().Trim();
        }
        return null;
    }

    private static int? FirstInt(JsonElement? element, string name)
    {
        if (!element.HasValue || element.Value.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in element.Value.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var value)) return value;
            if (int.TryParse(property.Value.ToString(), out value)) return value;
        }
        return null;
    }
}
