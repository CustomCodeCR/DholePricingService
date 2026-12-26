using CustomCodeFramework.Cqrs.Dispatching;
using Dhole.Pricing.Api.Authorization;
using Microsoft.AspNetCore.Authorization;
using Dhole.Pricing.Api.Extensions;
using Dhole.Pricing.Api.Services;
using Dhole.Pricing.Application.Abstractions.Auditing;
using Dhole.Pricing.Application.Abstractions.Cache;
using Dhole.Pricing.Application.Auditing;
using Dhole.Pricing.Application.Features.Rates.SetRateStatus;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Api.Endpoints;

public static class SellerRateStatusEndpoints
{
    public static IEndpointRouteBuilder MapSellerRateStatusEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPatch("/api/pricing/seller-rates/{rateId:guid}/received", MarkReceivedAsync)
            .WithTags("Seller rates")
            .RequireAuthorization()
            .RequireScope("dhole.pricing.seller-rates.mark-received");

        app.MapPatch("/api/pricing/seller-rates/{rateId:guid}/status", SetStatusAsync)
            .WithTags("Seller rates")
            .RequireAuthorization()
            .RequireAnyScope("dhole.pricing.seller-rates.edit-status", "pricing.seller-rate.client-decision");

        app.MapGet("/api/pricing/seller-rates/{rateId:guid}/options", GetGroupOptionsAsync)
            .WithTags("Seller rates").RequireAuthorization()
            .RequireScope("dhole.pricing.seller-rates.view-options");

        app.MapPost("/api/pricing/seller-rates/{rateId:guid}/group-select", SelectSellerGroupOptionAsync)
            .WithTags("Seller rates").RequireAuthorization()
            .RequireScope("dhole.pricing.seller-rates.select-group");

        return app;
    }

    private static async Task<IResult> MarkReceivedAsync(
        Guid rateId,
        ServiceDbContext db,
        SellerRateAccessService sellerAccess,
        IPricingAuditService audit,
        IRateHeaderCacheService cache,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var sellerId = httpContext.GetCurrentUserId();
        if (!sellerId.HasValue || sellerId.Value == Guid.Empty) return Results.Unauthorized();

        var rate = await db.RateHeaders
            .FirstOrDefaultAsync(x => x.Id == rateId && !x.IsDeleted, cancellationToken);
        if (rate is null) return Results.NotFound();
        // Only the explicitly assigned executive can acknowledge; never "Castro Fallas".
        if (!await sellerAccess.IsAssignedExecutiveAsync(rate, sellerId.Value, cancellationToken))
            return Results.Forbid();
        if (rate.SellerReceivedAtUtc.HasValue) return Results.NoContent();

        if (rate.Status is not (RateStatus.Sent or RateStatus.RequestedByClient))
            return Results.Conflict(new {
                code = "Pricing.SellerReceiptRequiresSent",
                message = "Solo puede marcarse Recibida una tarifa enviada al vendedor.",
            });

        var before = PricingAuditSnapshots.From(rate);
        rate.MarkReceivedBySeller(sellerId.Value);
        await audit.PublishAsync(
            new PricingAuditEvent(
                EventType: PricingAuditEventTypes.RateHeaderUpdated,
                Action: PricingAuditActions.Updated,
                EntityType: PricingAuditEntityTypes.RateHeader,
                EntityId: rate.Id,
                ActorUserId: sellerId,
                Before: before,
                After: PricingAuditSnapshots.From(rate),
                Payload: new {
                    rate.Id,
                    Source = "SellerReceiptAcknowledgement",
                    rate.SellerReceivedAtUtc,
                    rate.SellerReceivedBy,
                }
            ),
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await cache.RemoveRateHeaderCacheAsync(rate.Id, cancellationToken);
        return Results.NoContent();
    }


    private static async Task<IResult> GetGroupOptionsAsync(
        Guid rateId, ServiceDbContext db, SellerRateAccessService sellerAccess, SellerVisibilityService visibility,
        HttpContext httpContext, CancellationToken cancellationToken)
    {
        var userId = httpContext.GetCurrentUserId();
        if (!userId.HasValue || userId.Value == Guid.Empty) return Results.Unauthorized();
        var requested = await db.RateHeaders.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == rateId && !x.IsDeleted, cancellationToken);
        if (requested is null) return Results.NotFound();
        if (!visibility.CanManageAllCommercialRates(httpContext.User, requested)
            && !await sellerAccess.CanReadAsync(requested, userId.Value, cancellationToken))
            return Results.Forbid();

        var connection = db.Database.GetDbConnection();
        var close = connection.State != System.Data.ConnectionState.Open;
        if (close) await connection.OpenAsync(cancellationToken);
        var options = new List<(Guid Id, string BaseQuote, string Suffix,
            string Selection, string Status, string Poe, string? Pod, string Carrier)>();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT a.rate_id, a.base_quote, a.suffix, a.status,
                       h.status, h.poe_name, h.pod_name, h.carrier_name
                FROM pricing.rate_quote_alternatives a
                JOIN pricing."RateHeaders" h ON h.id = a.rate_id AND NOT h.is_deleted
                WHERE a.parent_rate_id = (
                    SELECT parent_rate_id FROM pricing.rate_quote_alternatives
                    WHERE rate_id = @rate_id LIMIT 1)
                ORDER BY length(a.suffix), a.suffix;
                """;
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@rate_id";
            parameter.Value = rateId;
            command.Parameters.Add(parameter);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                options.Add((reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                    reader.GetString(3), reader.GetString(4), reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetString(7)));
        }
        finally
        {
            if (close) await connection.CloseAsync();
        }

        if (options.Count == 0)
            return Results.Ok(new { parentQuoteNumber = requested.QuoNumber ?? requested.RateCode,
                selectedRateId = (Guid?)null, alternatives = Array.Empty<object>() });

        var available = new List<object>();
        foreach (var option in options)
        {
            var member = await db.RateHeaders.AsNoTracking()
                .FirstOrDefaultAsync(rate => rate.Id == option.Id && !rate.IsDeleted, cancellationToken);
            if (member is null || (!visibility.CanManageAllCommercialRates(httpContext.User, member)
                && !await sellerAccess.CanReadAsync(member, userId.Value, cancellationToken)))
                continue;
            // Never expose prices or unpublished supplier costs from a draft to Sales.
            available.Add(new
            {
                rateId = option.Id, suffix = option.Suffix,
                status = option.Selection, rateStatus = option.Status,
                poeName = option.Poe, podName = option.Pod, carrierName = option.Carrier
            });
        }
        return Results.Ok(new
        {
            parentQuoteNumber = options[0].BaseQuote,
            selectedRateId = options.Where(x => x.Selection == "Selected")
                .Select(x => (Guid?)x.Id).FirstOrDefault(),
            alternatives = available,
        });
    }

    private static async Task<IResult> SelectSellerGroupOptionAsync(
        Guid rateId, ServiceDbContext db, SellerRateAccessService sellerAccess, SellerVisibilityService visibility,
        HttpContext httpContext, CancellationToken cancellationToken)
    {
        var userId = httpContext.GetCurrentUserId();
        if (!userId.HasValue || userId.Value == Guid.Empty) return Results.Unauthorized();
        var rate = await db.RateHeaders.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == rateId && !x.IsDeleted, cancellationToken);
        if (rate is null) return Results.NotFound();
        if (!visibility.CanManageAllCommercialRates(httpContext.User, rate)
            && !await sellerAccess.CanReadAsync(rate, userId.Value, cancellationToken))
            return Results.Forbid();
        if (rate.Status is not (RateStatus.Sent or RateStatus.RequestedByClient or RateStatus.Expired))
            return Results.Conflict(new { code = "Pricing.SellerAlternativeNotSent",
                message = "Solo puede elegir una opción previamente enviada al cliente." });
        return await RateEndpoints.SelectRateGroupAsync(rateId, db, httpContext, cancellationToken);
    }

    private static async Task<IResult> SetStatusAsync(
        Guid rateId,
        SellerRateStatusRequest request,
        ServiceDbContext db,
        ICommandDispatcher dispatcher,
        AcceptedRateOpeningsNotificationService openingsNotificationService,
        SellerRateAccessService sellerAccess,
        SellerVisibilityService visibility,
        ILoggerFactory loggerFactory,
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        var currentUserId = httpContext.GetCurrentUserId();
        if (!currentUserId.HasValue || currentUserId.Value == Guid.Empty)
            return Results.Unauthorized();

        if (!Enum.TryParse<RateStatus>(request.Status, true, out var status)
            || status is not (RateStatus.AcceptedByClient or RateStatus.RejectedByClient or RateStatus.Cancelled))
        {
            return Results.BadRequest(new
            {
                code = "Pricing.SellerInvalidRateStatus",
                message = "El vendedor solo puede aceptar, rechazar o cancelar sus cotizaciones.",
            });
        }

        // An acceptance/rejection-only grant never authorizes cancellation.
        if (status == RateStatus.Cancelled && !(await httpContext.RequestServices.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(httpContext.User, null, "Scope:dhole.pricing.seller-rates.edit-status")).Succeeded)
            return Results.Forbid();

        // Sales records the commercial decision only. Existing identifiers are loaded by the handler.
        if (!string.IsNullOrWhiteSpace(request.IdtraNumber)) return Results.Forbid();

        var rateRequest = await db.RateRequests
            .AsNoTracking()
            .Where(x => x.SellerUserId == currentUserId.Value && x.RateId == rateId
                && !EF.Functions.JsonContains(x.PayloadJson, SellerRateAccessService.DelegatedGlobalMarker))
            .OrderByDescending(x => x.RequestedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        var currentRate = await db.RateHeaders
            .FirstOrDefaultAsync(x => x.Id == rateId && !x.IsDeleted, cancellationToken);

        if (currentRate is null)
            return Results.NotFound();

        if (rateRequest is null
            && !(status != RateStatus.Cancelled && visibility.CanManageAllCommercialRates(httpContext.User, currentRate))
            && !await sellerAccess.IsAssignedExecutiveAsync(currentRate, currentUserId.Value, cancellationToken))
            return Results.Forbid();

        // An option can never be commercially accepted while another option
        // is selected, or before the seller explicitly chooses the winner.
        var groupChoices = await db.Database.SqlQuery<string>($"""
            SELECT a.status || '|' || COALESCE(
                (SELECT chosen.rate_id::text FROM pricing.rate_quote_alternatives chosen
                 WHERE chosen.parent_rate_id = a.parent_rate_id
                   AND chosen.status = 'Selected' LIMIT 1), '') AS "Value"
            FROM pricing.rate_quote_alternatives a
            WHERE a.rate_id = {rateId}
            """).ToListAsync(cancellationToken);
        if (status == RateStatus.AcceptedByClient && groupChoices.Count > 0)
        {
            var choice = groupChoices[0].Split('|', 2);
            if (choice[0] != "Selected" || choice.Length < 2 ||
                !Guid.TryParse(choice[1], out var chosenId) || chosenId != rateId)
                return Results.Conflict(new { code = "Pricing.SellerAlternativeRequiresSelection",
                    message = "Seleccione una opción de la cotización antes de aceptarla." });
        }
        if (groupChoices.Count > 0 && groupChoices[0].Split('|', 2) is { Length: 2 } selected
            && Guid.TryParse(selected[1], out var selectedId) && selectedId != rateId)
            return Results.Conflict(new { code = "Pricing.QuoteAlternativeDiscarded",
                message = "La decisión comercial corresponde a la opción elegida del grupo." });

        var operationsRevision = await OperationsPricingReviewEndpoints.VerifyOperationsRevisionAsync(rateId, status, db, cancellationToken);
        if (!operationsRevision.CanAdvance)
            return Results.Conflict(new { code = "PRICING_OPERATIONS_REVIEW_REQUIRES_COMMERCIAL_REAPPROVAL",
                message = "La revisión de Operations debe enviarse antes de registrar la nueva aceptación." });

        // Reintentos después de guardar correctamente deben ser idempotentes.
        // QueueAsync utiliza una clave estable para no duplicar correos de Apertura.
        if (currentRate.Status == status)
        {
            if (status == RateStatus.AcceptedByClient)
            {
                // A duplicate PATCH must not send the unpublished newer revision
                // to Apertura after a prior successful direct Open decision.
                var unpublishedNewer = await db.Set<RateRevision>().AsNoTracking()
                    .AnyAsync(x => x.RateHeaderId == rateId
                        && x.RevisionNumber < currentRate.RevisionNumber
                        && (x.Status == "Sent" || x.Status == "RequestedByClient" || x.Status == "Expired"),
                        cancellationToken);
                if (unpublishedNewer)
                    return Results.Ok(new {
                        status = status.ToString(),
                        openingNotificationDeferred = true,
                    });

                if (!await openingsNotificationService.QueueAsync(
                    rateId, RateAcceptanceActor.Seller, cancellationToken))
                    return AcceptanceEmailPending(rateId);
            }
            return Results.NoContent();
        }

        // Cancellation follows the same rule as Pricing: only an accepted quote can be cancelled.
        // Check the persisted state, not the status sent from the browser.
        // An already-cancelled quote remains idempotent in the block above.
        if (status == RateStatus.Cancelled && currentRate.Status != RateStatus.AcceptedByClient)
        {
            return Results.Conflict(new
            {
                code = "Pricing.SellerCancellationRequiresAcceptance",
                message = "Solo puede cancelar una cotización aceptada por el cliente.",
            });
        }

        // The seller can decide on a PREVIOUSLY ISSUED quote even if Pricing
        // reopened the current header. Do not grant this to a brand-new unsent
        // draft, low-margin pending approval, or active seller modification.
        var isOpenDecision = SellerRateDecisionPolicy.RequiresPublishedRevision(currentRate.Status, status);
        var decisionOnOlderPublishedRevision = false;
        if (isOpenDecision)
        {
            if (currentRate.RequiredApproval)
                return Results.Conflict(new {
                    code = "Pricing.SellerDecisionRequiresApproval",
                    message = "La tarifa requiere aprobación antes de registrar una decisión comercial.",
                });

            var published = await db.Set<RateRevision>().AsNoTracking()
                .Where(x => x.RateHeaderId == rateId
                    && (x.Status == "Sent" || x.Status == "RequestedByClient" || x.Status == "Expired"))
                .OrderByDescending(x => x.RevisionNumber)
                .Select(x => new { x.RevisionNumber, x.Status })
                .FirstOrDefaultAsync(cancellationToken);
            if (published is null || published.RevisionNumber > currentRate.RevisionNumber)
                return Results.Conflict(new {
                    code = "Pricing.SellerDecisionRequiresPublishedRevision",
                    message = "La tarifa Abierta necesita una revisión previamente enviada para aceptarse o rechazarse.",
                });

            var openWork = await db.RateRequests.AsNoTracking()
                .Where(x => x.RateId == rateId && x.Status == RateRequestStatus.Open)
                .Select(x => x.PayloadJson)
                .ToListAsync(cancellationToken);
            if (openWork.Any(RateModificationRequestPayload.IsModification))
                return Results.Conflict(new {
                    code = "Pricing.SellerModificationStillOpen",
                    message = "Pricing todavía está procesando la modificación. Espere a que termine antes de registrar la decisión.",
                });

            decisionOnOlderPublishedRevision = currentRate.RevisionNumber > published.RevisionNumber;
        }
        else if (!SellerRateDecisionPolicy.CanDecideWithoutPublishedRevision(currentRate.Status, status))
        {
            return Results.Conflict(new
            {
                code = "Pricing.SellerRateNotAwaitingClient",
                message = "No se puede registrar la decisión del cliente desde el estado actual de la cotización. Actualice la información y verifique que la cotización esté enviada o tenga una revisión publicada.",
            });
        }

        if (status == RateStatus.AcceptedByClient && request.Observations?.Trim().Length > 2000)
            return Results.BadRequest(new {
                code = "Pricing.SellerAcceptanceObservationsTooLong",
                message = "Las observaciones de apertura no pueden superar 2000 caracteres.",
            });

        var acceptanceObservations = status == RateStatus.AcceptedByClient
            ? request.Observations?.Trim() : null;

        if (status == RateStatus.RejectedByClient && string.IsNullOrWhiteSpace(request.Reason))
        {
            return Results.BadRequest(new
            {
                code = "Pricing.SellerRejectionReasonRequired",
                message = "Indique el motivo por el que el cliente rechazó la tarifa.",
            });
        }

        if (status == RateStatus.Cancelled && (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 1000))
        {
            return Results.BadRequest(new
            {
                code = "Pricing.SellerCancellationReasonRequired",
                message = "Indique un motivo de cancelación de 1 a 1000 caracteres.",
            });
        }

        // Use the same server-owned group identity for both commercial entry points.
        // Operations serializes on the parent QUO and the selected option.
        Guid? quoteGroupId = null;
        if (status == RateStatus.AcceptedByClient && groupChoices.Count > 0)
        {
            quoteGroupId = await db.Database.SqlQuery<Guid>($"""
                SELECT parent_rate_id AS "Value" FROM pricing.rate_quote_alternatives
                WHERE rate_id = {rateId} AND status = 'Selected'
                """).Select(x => (Guid?)x).SingleOrDefaultAsync(cancellationToken);
            if (quoteGroupId is null || quoteGroupId == Guid.Empty)
                return Results.Conflict(new { code = "Pricing.SellerAlternativeRequiresSelection" });
        }

        // Único flujo de dominio para decisiones con IDTRA y sin IDTRA.
        // SetCommercialStatus registra AcceptedAtUtc, revisión, auditoría y eventos.
        // La capacidad del consolidado no es un requisito de aceptación comercial.
        try
        {
            var result = await dispatcher.DispatchAsync(
                new SetRateStatusCommand(
                    rateId,
                    status,
                    request.Reason,
                    null,
                    currentUserId,
                    AllowDirectClientDecision: isOpenDecision,
                    AcceptanceObservations: acceptanceObservations,
                    QuoteGroupId: quoteGroupId,
                    SaleWithdrawalAuthorized: await SaleWithdrawalAuthorization.IsAuthorizedAsync(httpContext, status),
                    ExpectedRevisionNumber: operationsRevision.Revision
                ),
                cancellationToken
            );

            if (result.IsSuccess && status == RateStatus.AcceptedByClient)
            {
                if (operationsRevision.Revision is int acceptedRevision)
                    await Dhole.Pricing.Api.Services.OperationsRevisionRecoveryWorker.PublishAcceptanceAsync(
                        httpContext.RequestServices, rateId, acceptedRevision, cancellationToken);
                if (decisionOnOlderPublishedRevision)
                {
                    // The opening-email generator reads the live header and would
                    // attach an UNPUBLISHED PDF. Never send that draft to Apertura.
                    // Keep the decision committed; Pricing must publish/reconcile
                    // the accepted revision before an opening PDF can be sent.
                    loggerFactory.CreateLogger(nameof(SellerRateStatusEndpoints)).LogWarning(
                        "Seller accepted a previously published revision with an unpublished newer draft. " +
                        "Opening document deferred. RateId={RateId} PublishedDecisionStatus={Status}",
                        rateId, status);
                }
                else
                {
                    if (!await openingsNotificationService.QueueAsync(
                        rateId,
                        RateAcceptanceActor.Seller,
                        cancellationToken,
                        acceptanceObservations))
                        return AcceptanceEmailPending(rateId);
                }
            }

            if (result.IsSuccess && decisionOnOlderPublishedRevision)
                return Results.Ok(new {
                    status = status.ToString(),
                    openingNotificationDeferred = status == RateStatus.AcceptedByClient,
                    message = "Decisión guardada sobre la última revisión publicada. " +
                              "El envío del PDF a Apertura queda pendiente de validación por Pricing.",
                });

            return EndpointResults.FromResult(result, httpContext);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            loggerFactory.CreateLogger(nameof(SellerRateStatusEndpoints)).LogError(
                exception,
                "Error al registrar decisión de cliente. RateId={RateId} Status={Status} TraceId={TraceId}",
                rateId,
                status,
                httpContext.TraceIdentifier
            );
            return Results.Problem(
                title: "No se pudo registrar la decisión del cliente.",
                detail: "No se confirmó la operación. Revise el estado de la tarifa antes de reintentar.",
                statusCode: StatusCodes.Status500InternalServerError,
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = "Pricing.SellerRateStatusFailed",
                    ["traceId"] = httpContext.TraceIdentifier,
                }
            );
        }
    }

    private static IResult AcceptanceEmailPending(Guid rateId) => Results.Json(new
    {
        code = "Pricing.AcceptanceSavedEmailPending",
        message = "La tarifa quedó aceptada, pero no se preparó el correo de Apertura. Reintente la notificación.",
        accepted = true,
        notificationQueued = false,
        rateId
    }, statusCode: StatusCodes.Status202Accepted);

    private sealed record SellerRateStatusRequest(
        string Status,
        string? Reason,
        string? IdtraNumber,
        string? Observations = null
    );
}
