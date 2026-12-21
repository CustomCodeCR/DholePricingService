using System.Security.Claims;
using System.Text.Json;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Api.Authorization;
using Dhole.Pricing.Api.Extensions;
using Dhole.Pricing.Api.Services;
using Dhole.Pricing.Application.Features.Rates.GetRateById;
using Dhole.Pricing.Application.Features.Rates.GenerateRateDocument;
using CustomCodeFramework.Cqrs.Dispatching;
using Dhole.Pricing.Contracts.Rates.Response;
using Dhole.Pricing.Domain.Shared;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Api.Endpoints;

public static class SellerRateEndpoints
{
    public static IEndpointRouteBuilder MapSellerRateEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/pricing/seller-rates", GetMineAsync)
            .WithTags("Seller rates")
            .RequireAuthorization()
            .RequireScope("dhole.pricing.seller-rates.view");

        app.MapGet("/api/pricing/seller-rates/{rateId:guid}", GetOneAsync)
            .WithTags("Seller rates")
            .RequireAuthorization()
            .RequireScope("dhole.pricing.seller-rates.view-detail");

        app.MapGet("/api/pricing/seller-rates/{rateId:guid}/document", DownloadAsync)
            .WithTags("Seller rates")
            .RequireAuthorization()
            .RequireScope("dhole.pricing.seller-rates.view-document");

        app.MapGet("/api/pricing/seller-rates/dashboard", GetAdminDashboardAsync)
            .WithTags("Seller dashboards")
            .RequireAuthorization()
            .RequireScope("dhole.pricing.seller-rates.view-dashboard");

        return app;
    }

    private static async Task<IResult> GetMineAsync(
        ServiceDbContext db,
        IQueryDispatcher dispatcher,
        RateCreatorIdentityService creatorIdentityService,
        SellerRateAccessService sellerAccess,
        ILoggerFactory loggerFactory,
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        var currentUserId = httpContext.GetCurrentUserId();
        if (!currentUserId.HasValue || currentUserId.Value == Guid.Empty)
            return Results.Unauthorized();

        return await GetForSellerAsync(currentUserId.Value, db, dispatcher,
            creatorIdentityService, sellerAccess, loggerFactory, cancellationToken);
    }

    // Única proyección autorizada para un vendedor, reutilizada por su sesión
    // y por la supervisión. Nunca cambiar la identidad de quien consulta.
    private static async Task<IResult> GetForSellerAsync(
        Guid sellerUserId,
        ServiceDbContext db,
        IQueryDispatcher dispatcher,
        RateCreatorIdentityService creatorIdentityService,
        SellerRateAccessService sellerAccess,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var linkedIds = await db.RateRequests
            .AsNoTracking()
            .Where(x => x.SellerUserId == sellerUserId && x.RateId.HasValue
                && !EF.Functions.JsonContains(x.PayloadJson, SellerRateAccessService.DelegatedGlobalMarker))
            .OrderByDescending(x => x.RequestedAtUtc)
            .Select(x => x.RateId!.Value)
            .ToListAsync(cancellationToken);

        // A receipt is a persisted, user-ID-based assignment. Preserve visibility
        // even if the executive display name changes or Auth is unavailable.
        var receivedIds = await db.RateHeaders
            .AsNoTracking()
            .Where(rate => !rate.IsDeleted && rate.SellerReceivedBy == sellerUserId)
            .Select(rate => rate.Id)
            .ToArrayAsync(cancellationToken);

        // Rates issued directly by Pricing may not have a linked RateRequest.
        // Auth is only needed to resolve those name-based assignments: an Auth
        // outage must never hide requests or receipts already linked by user ID.
        IReadOnlyCollection<Guid> assignedIds;
        try
        {
            assignedIds = await sellerAccess.AssignedRateIdsAsync(sellerUserId, cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            loggerFactory.CreateLogger("SellerRateEndpoints").LogWarning(error,
                "No se pudieron resolver los ejecutivos de Auth para el vendedor {UserId}.",
                sellerUserId);

            if (linkedIds.Count == 0 && receivedIds.Length == 0)
            {
                return Results.Problem(
                    detail: "No se pudieron verificar las tarifas asignadas. Intente nuevamente.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            assignedIds = Array.Empty<Guid>();
        }

        var orderedIds = linkedIds.Concat(receivedIds).Concat(assignedIds).Distinct().ToArray();
        if (orderedIds.Length == 0)
            return Results.Ok(Array.Empty<RateDto>());

        // A linked/assigned child grants access to its group, but each sibling
        // is separately checked against the seller's authorization before use.
        var allIds = orderedIds.ToList();
        var siblingIds = await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT sibling.rate_id AS "Value"
            FROM pricing.rate_quote_alternatives sibling
            WHERE sibling.parent_rate_id IN (
                SELECT linked.parent_rate_id
                FROM pricing.rate_quote_alternatives linked
                WHERE linked.rate_id = ANY({orderedIds}))
            """).ToListAsync(cancellationToken);
        foreach (var siblingId in siblingIds.Except(allIds).ToArray())
        {
            var member = await db.RateHeaders.AsNoTracking()
                .FirstOrDefaultAsync(rate => rate.Id == siblingId && !rate.IsDeleted, cancellationToken);
            if (member is not null &&
                await sellerAccess.CanReadAsync(member, sellerUserId, cancellationToken))
                allIds.Add(siblingId);
        }

        var items = new List<RateDto>(allIds.Count);
        foreach (var rateId in allIds)
        {
            var result = await dispatcher.DispatchAsync(
                new GetRateByIdQuery(rateId),
                cancellationToken
            );

            if (result.IsSuccess && result.Value is not null)
                items.Add(result.Value);
        }

        var enrichedItems = await creatorIdentityService.EnrichAsync(
            items,
            cancellationToken
        );

        // Parent or chosen child represents the entire QUO. This happens
        // before the seller dashboard counts/ranks accepted vs rejected.
        var visibleIds = enrichedItems.Select(item => item.Id).ToArray();
        var membership = await GetCommercialGroupsAsync(db, visibleIds, cancellationToken);
        var dateIds = visibleIds.Concat(membership.Values.Select(group => group.Parent)).Distinct().ToArray();
        var dates = await db.RateHeaders.AsNoTracking()
            .Where(rate => dateIds.Contains(rate.Id) && !rate.IsDeleted)
            .ToDictionaryAsync(rate => rate.Id, rate => rate.CreatedAtUtc, cancellationToken);
        var datedItems = enrichedItems.Select(item => item with {
            CreatedAtUtc = dates.TryGetValue(item.Id, out var created) ? created : null
        }).ToArray();
        var representatives = datedItems.GroupBy(item =>
            membership.TryGetValue(item.Id, out var group) ? group.Parent : item.Id)
            .Select(group =>
            {
                var info = group.Select(item => membership.TryGetValue(item.Id, out var m)
                    ? m : ((Guid Parent, string BaseQuote, Guid? Selected, int Count)?)null)
                    .FirstOrDefault(value => value.HasValue);
                if (!info.HasValue) return group.First();
                var member = info.Value;
                var chosen = group.FirstOrDefault(item => item.Id == (member.Selected ?? member.Parent))
                    ?? group.First();
                var prefix = chosen.RateName.StartsWith(chosen.RateCode, StringComparison.OrdinalIgnoreCase)
                    ? chosen.RateCode : chosen.QuoNumber ?? chosen.RateCode;
                var commercialName = chosen.RateName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    ? member.BaseQuote + chosen.RateName[prefix.Length..] : chosen.RateName;
                return chosen with { QuoNumber = member.BaseQuote,
                    GroupQuoteNumber = member.BaseQuote, GroupAlternativeCount = member.Count,
                    CommercialGroupId = member.Parent,
                    CreatedAtUtc = dates.TryGetValue(member.Parent, out var groupCreated) ? groupCreated : chosen.CreatedAtUtc,
                    RateName = commercialName };
            }).ToArray();

        var visibleItems = new List<object>(representatives.Length);
        foreach (var item in representatives)
        {
            var published = await ToSellerViewAsync(item, db, cancellationToken);
            if (published is not null)
                visibleItems.Add(published);
        }

        return Results.Ok(visibleItems.ToArray());
    }
    private static async Task<Dictionary<Guid, (Guid Parent, string BaseQuote, Guid? Selected, int Count)>> GetCommercialGroupsAsync(
        ServiceDbContext db, Guid[] rateIds, CancellationToken cancellationToken)
    {
        var groupData = await db.Database.SqlQuery<string>($"""
            SELECT a.rate_id::text || '|' || a.parent_rate_id::text || '|' ||
                   a.base_quote || '|' || COALESCE(chosen.rate_id::text, '') ||
                   '|' || totals.total::text AS "Value"
            FROM pricing.rate_quote_alternatives a
            LEFT JOIN pricing.rate_quote_alternatives chosen
              ON chosen.parent_rate_id = a.parent_rate_id AND chosen.status = 'Selected'
            JOIN (
                SELECT parent_rate_id, COUNT(*) AS total
                FROM pricing.rate_quote_alternatives GROUP BY parent_rate_id
            ) totals ON totals.parent_rate_id = a.parent_rate_id
            WHERE a.rate_id = ANY({rateIds})
            """).ToListAsync(cancellationToken);
        var membership = new Dictionary<Guid, (Guid Parent, string BaseQuote, Guid? Selected, int Count)>();
        foreach (var row in groupData)
        {
            var fields = row.Split('|', 5);
            if (fields.Length != 5 || !Guid.TryParse(fields[0], out var id)
                || !Guid.TryParse(fields[1], out var parent)
                || !int.TryParse(fields[4], out var count)) continue;
            membership[id] = (parent, fields[2],
                Guid.TryParse(fields[3], out var selected) ? selected : null, count);
        }

        return membership;
    }

    private static async Task<IResult> GetOneAsync(
        Guid rateId,
        ServiceDbContext db,
        IQueryDispatcher dispatcher,
        SellerRateAccessService sellerAccess,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.GetCurrentUserId();
        if (!userId.HasValue || userId.Value == Guid.Empty) return Results.Unauthorized();
        var rate = await db.RateHeaders.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == rateId && !x.IsDeleted, cancellationToken);
        if (rate is null) return Results.NotFound();
        if (!await sellerAccess.CanReadAsync(rate, userId.Value, cancellationToken)) return Results.Forbid();

        // Old child URLs still resolve to the chosen option of the same QUO.
        var snapshot = await db.Database.SqlQuery<string>($"""
            SELECT a.base_quote || '|' || totals.total::text || '|' ||
                   COALESCE(chosen.rate_id::text, '') AS "Value"
            FROM pricing.rate_quote_alternatives a
            JOIN (SELECT parent_rate_id, COUNT(*) AS total
                  FROM pricing.rate_quote_alternatives GROUP BY parent_rate_id)
              totals ON totals.parent_rate_id = a.parent_rate_id
            LEFT JOIN pricing.rate_quote_alternatives chosen
              ON chosen.parent_rate_id = a.parent_rate_id AND chosen.status = 'Selected'
            WHERE a.rate_id = {rateId}
            """).FirstOrDefaultAsync(cancellationToken);
        var groupData = snapshot?.Split('|', 3);
        if (groupData is { Length: 3 } &&
            Guid.TryParse(groupData[2], out var selectedId) && selectedId != rateId)
        {
            var selected = await db.RateHeaders.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == selectedId && !x.IsDeleted, cancellationToken);
            if (selected is not null &&
                await sellerAccess.CanReadAsync(selected, userId.Value, cancellationToken))
                rateId = selectedId;
        }
        var result = await dispatcher.DispatchAsync(new GetRateByIdQuery(rateId), cancellationToken);
        if (!result.IsSuccess || result.Value is null) return Results.NotFound();
        var commercial = result.Value;
        if (groupData is { Length: 3 } && int.TryParse(groupData[1], out var count))
        {
            var code = commercial.RateName.StartsWith(commercial.RateCode, StringComparison.OrdinalIgnoreCase)
                ? commercial.RateCode : commercial.QuoNumber ?? commercial.RateCode;
            var name = commercial.RateName.StartsWith(code, StringComparison.OrdinalIgnoreCase)
                ? groupData[0] + commercial.RateName[code.Length..] : commercial.RateName;
            commercial = commercial with { QuoNumber = groupData[0], GroupQuoteNumber = groupData[0],
                GroupAlternativeCount = count, RateName = name };
        }
        // Only the authenticated detail endpoint returns the seller's own request context.
        // Commercial amounts and conditions still come exclusively from the issued revision.
        var logistics = await GetSellerLogisticsContextAsync(commercial, userId.Value, db, cancellationToken);
        var visible = await ToSellerViewAsync(commercial, db, cancellationToken, logistics);
        return visible is not null ? Results.Ok(visible) : Results.NotFound();
    }

    private static async Task<IResult> DownloadAsync(
        Guid rateId,
        ServiceDbContext db,
        ICommandDispatcher dispatcher,
        SellerRateAccessService sellerAccess,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.GetCurrentUserId();
        if (!userId.HasValue || userId.Value == Guid.Empty) return Results.Unauthorized();
        var rate = await db.RateHeaders.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == rateId && !x.IsDeleted, cancellationToken);
        if (rate is null) return Results.NotFound();
        if (!await sellerAccess.CanReadAsync(rate, userId.Value, cancellationToken)) return Results.Forbid();

        // Generating the PDF for a revision still being priced would expose an
        // unpublished offer. The prior issued PDF remains in the seller's email.
        var hasUnpublishedRevision = (rate.Status is RateStatus.AcceptedByClient or RateStatus.RejectedByClient)
            && await db.Set<RateRevision>().AsNoTracking()
                .AnyAsync(x => x.RateHeaderId == rateId && x.RevisionNumber < rate.RevisionNumber
                    && (x.Status == "Sent" || x.Status == "RequestedByClient"), cancellationToken);
        if (IsPricingDraft(rate.Status.ToString()) || hasUnpublishedRevision)
            return Results.Conflict(new {
                message = "La nueva revisión todavía no ha sido enviada. El PDF de la última cotización publicada sigue disponible en el correo original."
            });

        var result = await dispatcher.DispatchAsync(
            new GenerateRateDocumentCommand(rateId, null, "pdf"), cancellationToken);
        return result.IsSuccess
            ? Results.File(result.Value.Content, result.Value.ContentType, result.Value.FileName)
            : Results.Problem("No fue posible generar el PDF de la cotización.");
    }

    // Sólo el SuperUsuario o quien tiene permiso view-all puede consultar este resumen.
    // Se proyectan datos de cabecera, sin cargar cada tarifa por separado.
    private static async Task<IResult> GetAdminDashboardAsync(
        Guid? sellerUserId,
        ServiceDbContext db,
        IQueryDispatcher dispatcher,
        RateCreatorIdentityService creatorIdentityService,
        SellerRateAccessService sellerAccess,
        ILoggerFactory loggerFactory,
        SellerVisibilityService visibility,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (!IsAdminViewer(httpContext.User, visibility))
            return Results.Forbid();

        // Filtrar en el servidor por identidad Auth real, no por las solicitudes
        // que casualmente tengan RateId. Esto incluye asignaciones manuales,
        // recibos y revisiones publicadas; coincide con /seller-rates.
        if (sellerUserId.HasValue)
        {
            if (sellerUserId.Value == Guid.Empty)
                return Results.BadRequest(new { message = "Seleccione un vendedor válido." });

            return await GetForSellerAsync(sellerUserId.Value, db, dispatcher,
                creatorIdentityService, sellerAccess, loggerFactory, cancellationToken);
        }

        // Global supervisory dashboard: include manual and other quotations
        // even when they were not created from a RateRequest.
        var rows = await db.RateHeaders
            .AsNoTracking()
            .Where(rate => !rate.IsDeleted &&
                !(rate.RateType == Dhole.Pricing.Domain.Rates.Enums.RateType.Tariff &&
                  rate.ClientName != null && rate.ClientName.ToLower().Contains("tarifario")))
            .OrderByDescending(rate => rate.CreatedAtUtc)
            .Select(rate => new
            {
                rate.Id,
                rate.RateCode,
                rate.QuoNumber,
                rate.IdtraNumber,
                rate.ClientName,
                rate.ExecutiveName,
                rate.PolName,
                rate.PoeName,
                rate.PodName,
                rate.ContainerQuantity,
                rate.ContainerTypeName,
                rate.ShipmentMode,
                rate.CreatedAtUtc,
                rate.AcceptedAtUtc,
        rate.ClosedAtUtc,
        rate.CommercialStatusChangedAtUtc,
        rate.SentAtUtc,
        rate.ReapprovalRequestedAtUtc,
                rate.PendingReapproval,
                rate.ValidFrom,
                rate.ValidTo,
                rate.TotalSaleAmount,
                rate.CurrencyName,
                rate.CurrencyCode,
                rate.Status,
            })
            .ToListAsync(cancellationToken);

        var membership = await GetCommercialGroupsAsync(db, rows.Select(rate => rate.Id).ToArray(), cancellationToken);
        var dates = rows.ToDictionary(rate => rate.Id, rate => rate.CreatedAtUtc);
        var representatives = rows.GroupBy(rate => membership.TryGetValue(rate.Id, out var group) ? group.Parent : rate.Id)
            .Select(group =>
            {
                var first = group.First();
                if (!membership.TryGetValue(first.Id, out var info)) return first;
                return group.FirstOrDefault(rate => rate.Id == (info.Selected ?? info.Parent))
                    ?? group.FirstOrDefault(rate => rate.Id == info.Parent) ?? first;
            });
        return Results.Ok(representatives.Select(rate => new
        {
            rate.Id,
            rate.RateCode,
            QuoNumber = membership.TryGetValue(rate.Id, out var member) ? member.BaseQuote : rate.QuoNumber,
            GroupQuoteNumber = membership.TryGetValue(rate.Id, out var group) ? group.BaseQuote : null,
            GroupAlternativeCount = membership.TryGetValue(rate.Id, out var count) ? (int?)count.Count : null,
            CommercialGroupId = membership.TryGetValue(rate.Id, out var parent) ? (Guid?)parent.Parent : null,
            CreatedAtUtc = membership.TryGetValue(rate.Id, out var groupDate) && dates.TryGetValue(groupDate.Parent, out var created) ? created : rate.CreatedAtUtc,
            rate.IdtraNumber,
            rate.ClientName,
            rate.ExecutiveName,
            rate.PolName,
            rate.PoeName,
            rate.PodName,
            rate.ContainerQuantity,
            rate.ContainerTypeName,
            shipmentMode = rate.ShipmentMode.ToString(),
            rate.ValidFrom,
            rate.ValidTo,
            rate.TotalSaleAmount,
            rate.CurrencyName,
            rate.CurrencyCode,
            status = rate.Status.ToString(),
            rate.AcceptedAtUtc,
            rate.PendingReapproval,
        }));
    }


    private static bool IsPricingDraft(string status) => status is
        "Open" or "PendingApproval" or "ApprovedByManagement" or "RejectedByManagement";

    private static async Task<object?> ToSellerViewAsync(
        RateDto rate, ServiceDbContext db, CancellationToken cancellationToken, object? logistics = null)
    {
        var decisionAfterReopen = rate.Status is "AcceptedByClient" or "RejectedByClient";
        if (!IsPricingDraft(rate.Status) && !decisionAfterReopen)
            return ToSellerView(rate, logistics);

        // A new draft replaces the live header while its previous published
        // revision is stored in RateRevisions. Never disclose the new draft's
        // commercial terms to Sales until Pricing explicitly resends it.
        var published = await db.Set<RateRevision>().AsNoTracking()
            .Where(revision => revision.RateHeaderId == rate.Id
                && (revision.Status == "Sent"
                    || revision.Status == "RequestedByClient"
                    || revision.Status == "AcceptedByClient"
                    || revision.Status == "RejectedByClient"
                    || revision.Status == "Expired"))
            .OrderByDescending(revision => revision.RevisionNumber)
            .FirstOrDefaultAsync(cancellationToken);

        if (decisionAfterReopen)
        {
            // A seller may accept/reject the previous published revision while
            // the current header is Open. Never return its unpublished amounts
            // simply because the workflow transitioned to Accepted/Rejected.
            return published is not null && published.RevisionNumber < rate.RevisionNumber
                ? ToHistoricalSellerView(rate, published, false,
                    decisionStatus: rate.Status, revisionPending: false, logistics: logistics)
                : ToSellerView(rate, logistics);
        }

        if (published is null) return null; // Never reveal a quote never issued.
        // An unpublished draft is not synonymous with an open Pricing request.
        // Keep the issued revision private from draft changes, but expose the
        // actual work-queue state separately for accurate seller dashboards.
        var openModificationPayloads = await db.RateRequests.AsNoTracking()
            .Where(request => request.RateId == rate.Id
                && request.Status == RateRequestStatus.Open)
            .Select(request => request.PayloadJson)
            .ToListAsync(cancellationToken);
        var pricingModificationActive = openModificationPayloads
            .Any(RateModificationRequestPayload.IsModification);

        return ToHistoricalSellerView(rate, published, pricingModificationActive, logistics: logistics);
    }

    internal static JsonElement SellerField(JsonElement json, string name)
    {
        if (json.ValueKind == JsonValueKind.Object)
            foreach (var property in json.EnumerateObject())
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) return property.Value;
        return default;
    }

    internal static string? SellerText(JsonElement json, string name)
    {
        var value = SellerField(json, name);
        return value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim() : null;
    }

    internal static decimal? SellerNumber(JsonElement json, string name)
    {
        var value = SellerField(json, name);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var amount)) return amount;
        if (value.ValueKind == JsonValueKind.String && decimal.TryParse(value.GetString(),
            System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out amount)) return amount;
        return null;
    }

    internal static JsonElement[] SellerCargoLines(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            try { using var parsed = JsonDocument.Parse(value.GetString() ?? "[]"); return SellerCargoLines(parsed.RootElement); }
            catch (JsonException) { return []; }
        }
        return value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).Select(item => item.Clone()).ToArray()
            : [];
    }

    internal static decimal? SellerEquipmentWeight(JsonElement value)
    {
        var units = SellerCargoLines(value).SelectMany(item =>
            SellerField(item, "UnitWeightsKg").ValueKind == JsonValueKind.Array
                ? SellerField(item, "UnitWeightsKg").EnumerateArray().Select(weight =>
                    weight.ValueKind == JsonValueKind.Number && weight.TryGetDecimal(out var kg) ? kg : 0m).ToArray()
                : Array.Empty<decimal>()).Sum();
        return units > 0m ? units : null;
    }

    private static string[] SellerStrings(JsonElement value, string? objectField = null) =>
        value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String
                ? item.GetString() : objectField is null ? null : SellerText(item, objectField))
                .Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item!).Distinct().ToArray()
            : [];

    private static async Task<object> GetSellerLogisticsContextAsync(RateDto current, Guid sellerId,
        ServiceDbContext db, CancellationToken ct)
    {
        var requests = await db.RateRequests.AsNoTracking()
            .Where(request => request.RateId == current.Id && request.SellerUserId == sellerId)
            .OrderByDescending(request => request.RequestedAtUtc)
            .Select(request => new { request.Status, request.PayloadJson, request.RequestedAtUtc })
            .ToListAsync(ct);
        object? original = null, pending = null;
        foreach (var request in requests)
        {
            var modification = RateModificationRequestPayload.IsModification(request.PayloadJson);
            if ((modification && (pending is not null || request.Status != RateRequestStatus.Open))
                || (!modification && original is not null)) continue;
            try
            {
                using var document = JsonDocument.Parse(request.PayloadJson);
                var root = document.RootElement;
                var form = SellerField(root, "form");
                var names = SellerField(root, "requestContext");
                var context = SellerField(root, "sellerContext");
                if (form.ValueKind != JsonValueKind.Object) continue;
                // Never return raw JSON: it can contain internal pricing keys.
                var projection = new {
                    request.RequestedAtUtc,
                    Incoterm = SellerText(names, "incotermName") ?? SellerText(form, "incotermCode")
                        ?? SellerText(form, "incotermName"),
                    WeightKg = SellerEquipmentWeight(SellerField(form, "fclContainers"))
                        ?? SellerEquipmentWeight(SellerField(form, "landContainers")) ?? SellerNumber(form, "cargoWeightKg"),
                    Packages = SellerNumber(form, "cargoPackages"),
                    Pallets = SellerNumber(form, "cargoPallets"),
                    VolumeCbm = SellerNumber(context, "physicalVolumeCbm") ?? SellerNumber(form, "cargoVolumeCbm"),
                    CargoValue = SellerNumber(form, "cargoValue"),
                    Description = SellerText(form, "cargoDescription"),
                    Observations = SellerText(form, "cargoObservations"),
                    PickupAddress = SellerText(form, "pickupAddress") ?? SellerText(SellerField(form, "inlandPickupLocation"), "address"),
                    DeliveryAddress = SellerText(SellerField(form, "inlandDeliveryLocation"), "address"),
                    CargoReadyDate = SellerText(context, "cargoReadyDate") ?? SellerText(form, "loadDate"),
                    PortHandlingMode = SellerText(context, "portHandlingMode"),
                    Services = SellerStrings(SellerField(names, "serviceNames"))
                };
                if (modification) pending = projection; else original = projection;
            }
            catch (JsonException) { /* A legacy malformed request must not hide the quote. */ }
        }
        return new {
            OriginalRequest = original,
            PendingRequest = pending,
            // These are operational facts, never a published commercial revision.
            // Keep this explicit context separate from the issued quote and its totals.
            CurrentPricing = new {
                current.RevisionNumber,
                Incoterm = current.IncotermName ?? current.IncotermCode,
                current.CarrierName, current.AgentName,
                WeightKg = current.Containers.Sum(container => container.UnitWeightsKg?.Sum() ?? 0m) is > 0m and var weight ? weight : current.TotalWeightKg, Packages = current.TotalPackages,
                Pallets = current.TotalPallets, VolumeCbm = current.TotalVolumeCbm,
                current.CargoValue,
                Description = string.Join("; ", current.CargoLines.Select(line => line.Description).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct()),
                current.PickupAddress,
                DeliveryAddress = current.InlandDeliveryLocation?.Address,
                Services = current.Services.Select(service => service.Name).ToArray(),
            }
        };
    }

    private sealed record SellerPublishedRateDetail(
        Guid Id, string Name, decimal Quantity, string? CurrencyCode,
        decimal SaleAmount, bool BillToClient);

    private static object ToHistoricalSellerView(
        RateDto current, RateRevision published, bool pricingModificationActive,
        string? decisionStatus = null, bool revisionPending = true, object? logistics = null)
    {
        using var document = JsonDocument.Parse(published.SnapshotJson);
        var previous = document.RootElement;

        static JsonElement Field(JsonElement json, string name) => SellerField(json, name);
        static string? Text(JsonElement json, string name)
        {
            var value = Field(json, name);
            return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        static decimal Amount(JsonElement json, string name)
        {
            var value = Field(json, name);
            return value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var amount)
                ? amount : 0m;
        }
        static int Number(JsonElement json, string name)
        {
            var value = Field(json, name);
            return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var amount)
                ? amount : 0;
        }
        static DateTime Date(JsonElement json, string name, DateTime fallback)
        {
            var value = Field(json, name);
            return value.ValueKind == JsonValueKind.String && value.TryGetDateTime(out var parsed)
                ? parsed : fallback;
        }

        var modeValue = Field(previous, "ShipmentMode");
        var shipmentMode = modeValue.ValueKind == JsonValueKind.Number && modeValue.TryGetInt32(out var modeCode)
            ? ((ShipmentMode)modeCode).ToString()
            : modeValue.ValueKind == JsonValueKind.String ? modeValue.GetString() ?? current.ShipmentMode
            : current.ShipmentMode;

        var detailsValue = Field(previous, "Details");
        var details = detailsValue.ValueKind == JsonValueKind.Array
            ? detailsValue.EnumerateArray()
                .Where(item => Amount(item, "SaleAmount") > 0m)
                .Select(item => new SellerPublishedRateDetail(
                    Guid.TryParse(Text(item, "Id"), out var detailId) ? detailId : Guid.Empty,
                    Text(item, "Name") ?? "",
                    Amount(item, "Quantity"),
                    Text(item, "CurrencyCode"),
                    Amount(item, "SaleAmount"),
                    true
                )).ToArray()
            : Array.Empty<SellerPublishedRateDetail>();

        var cargo = SellerCargoLines(Field(previous, "CargoLinesJson"));
        if (cargo.Length == 0) cargo = SellerCargoLines(Field(previous, "CargoLines"));
        decimal? CargoTotal(string header, string line)
        {
            var total = SellerNumber(previous, header);
            if (header == "TotalWeightKg" && SellerEquipmentWeight(Field(previous, "Containers")) is { } units)
                return units;
            if (total is > 0m) return total;
            var values = cargo.Select(item => SellerNumber(item, line)).Where(value => value.HasValue).ToArray();
            return values.Length > 0 ? values.Sum() : total;
        }
        string? StableName(string name, string id, Guid? currentId, string? currentName) =>
            SellerText(previous, name) ?? (currentId.HasValue
                && Guid.TryParse(SellerText(previous, id), out var oldId)
                && oldId == currentId.Value ? currentName : null);

        var historicalName = published.RateName;
        if (current.GroupQuoteNumber is not null &&
            !string.IsNullOrWhiteSpace(published.QuoNumber) &&
            historicalName.StartsWith(published.QuoNumber, StringComparison.OrdinalIgnoreCase))
            historicalName = current.GroupQuoteNumber + historicalName[published.QuoNumber.Length..];

        return new
        {
            current.Id,
            RateCode = Text(previous, "RateCode") ?? current.RateCode,
            RateName = historicalName,
            RevisionNumber = published.RevisionNumber,
            QuoNumber = current.GroupQuoteNumber ?? published.QuoNumber,
            current.GroupQuoteNumber,
            current.GroupAlternativeCount,
            current.CommercialGroupId,
            current.CreatedAtUtc,
            IdtraNumber = published.IdtraNumber,
            current.ConfirmedOperationsIdtras,
            current.OperationsBindingVersion,
            ClientName = Text(previous, "ClientName"),
            ExecutiveName = Text(previous, "ExecutiveName"),
            Status = decisionStatus ?? published.Status,
            // The saved quotation is still protected, but its live workflow status
            // is safe to show independently. An Open header is not necessarily
            // an Open seller modification request.
            CurrentRateStatus = current.Status,
            current.AcceptedAtUtc,
            current.ClosedAtUtc,
            current.CommercialStatusChangedAtUtc,
            current.SentAtUtc,
            current.ReapprovalRequestedAtUtc,
            PendingReapproval = current.PendingReapproval,
            ReapprovalReason = current.ReapprovalReason,
            SellerReceivedAtUtc = (DateTime?)null,
            SellerReceivedBy = (Guid?)null,
            ShipmentMode = shipmentMode,
            IncotermName = StableName("IncotermName", "IncotermId", current.IncotermId, current.IncotermName),
            IncotermCode = StableName("IncotermCode", "IncotermId", current.IncotermId, current.IncotermCode),
            CarrierName = StableName("CarrierName", "CarrierId", current.CarrierId, current.CarrierName),
            AgentName = StableName("AgentName", "AgentId", current.AgentId, current.AgentName),
            TotalPackages = CargoTotal("TotalPackages", "packages"),
            TotalWeightKg = CargoTotal("TotalWeightKg", "weightKg"),
            TotalVolumeCbm = CargoTotal("TotalVolumeCbm", "volumeCbm"),
            TotalPallets = CargoTotal("TotalPallets", "pallets"),
            CargoValue = SellerNumber(previous, "CargoValue"),
            PickupAddress = SellerText(previous, "PickupAddress"),
            CommercialServiceNames = SellerStrings(Field(previous, "Services"), "ServiceName"),
            CargoDescription = string.Join("; ", cargo.Select(item => SellerText(item, "description")).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct()),
            SellerLogistics = logistics,
            FreeDays = Field(previous, "FreeDays").ValueKind == JsonValueKind.Number ? (int?)Number(previous, "FreeDays") : null,
            ContainerQuantity = Number(previous, "ContainerQuantity"),
            ContainerTypeName = Text(previous, "ContainerTypeName"),
            PolName = Text(previous, "PolName"),
            PoeName = Text(previous, "PoeName"),
            PodName = Text(previous, "PodName"),
            CurrencyName = Text(previous, "CurrencyName"),
            CurrencyCode = Text(previous, "CurrencyCode"),
            ValidFrom = Date(previous, "ValidFrom", current.ValidFrom),
            ValidTo = Date(previous, "ValidTo", current.ValidTo),
            TotalSaleAmount = Amount(previous, "TotalSaleAmount"),
            Includes = Text(previous, "Includes"),
            SubjectTo = Text(previous, "SubjectTo"),
            Excludes = Text(previous, "Excludes"),
            TransitTime = Text(previous, "TransitTime"),
            RateDetails = details,
            RevisionPending = revisionPending,
            PricingModificationActive = pricingModificationActive,
        };
    }

    // Expose commercial provider names only; never expose Pricing costs, margins or internal supplier data.
    // Seller API returns only the commercial information found in their quotation.
    private static object ToSellerView(RateDto rate, object? logistics = null) => new
    {
        rate.Id,
        rate.RateCode,
        rate.RateName,
        rate.RevisionNumber,
        rate.QuoNumber,
        rate.GroupQuoteNumber,
        rate.GroupAlternativeCount,
        rate.CommercialGroupId,
        rate.CreatedAtUtc,
        rate.IdtraNumber,
        rate.ConfirmedOperationsIdtras,
        rate.OperationsBindingVersion,
        rate.ClientName,
        rate.ExecutiveName,
        rate.Status,
        CurrentRateStatus = rate.Status,
        rate.AcceptedAtUtc,
        rate.PendingReapproval,
        rate.ReapprovalReason,
        rate.SellerReceivedAtUtc,
        rate.SellerReceivedBy,
        rate.ShipmentMode,
        rate.IncotermName,
        rate.IncotermCode,
        rate.CarrierName,
        rate.AgentName,
        rate.TotalPackages,
        TotalWeightKg = rate.Containers.Sum(container => container.UnitWeightsKg?.Sum() ?? 0m) is > 0m and var weight ? weight : rate.TotalWeightKg,
        rate.TotalVolumeCbm,
        rate.TotalPallets,
        rate.CargoValue,
        rate.PickupAddress,
        CommercialServiceNames = rate.Services.Select(service => service.Name).ToArray(),
        CargoDescription = string.Join("; ", rate.CargoLines.Select(line => line.Description).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct()),
        SellerLogistics = logistics,
        rate.FreeDays,
        rate.ContainerQuantity,
        rate.ContainerTypeName,
        rate.PolName,
        rate.PoeName,
        rate.PodName,
        rate.CurrencyName,
        rate.CurrencyCode,
        rate.ValidFrom,
        rate.ValidTo,
        rate.TotalSaleAmount,
        rate.Includes,
        rate.SubjectTo,
        rate.Excludes,
        rate.TransitTime,
        RevisionPending = false,
        PricingModificationActive = false,
        RateDetails = rate.RateDetails
            .Where(detail => detail.SaleAmount > 0m)
            .Select(detail => new
            {
                detail.Id,
                detail.Name,
                detail.Quantity,
                detail.CurrencyCode,
                detail.SaleAmount,
                detail.BillToClient,
            }).ToArray(),
    };

    internal static bool IsAdminViewer(ClaimsPrincipal principal, SellerVisibilityService visibility)
    {
        if (visibility.HasScope(principal, PricingConstants.Scopes.RateRequestViewAll))
            return true;

        return principal.Claims
            .Where(claim => claim.Type == ClaimTypes.Role
                || claim.Type.Equals("role", StringComparison.OrdinalIgnoreCase)
                || claim.Type.Equals("roles", StringComparison.OrdinalIgnoreCase))
            .SelectMany(claim => claim.Value.Split(
                new[] { ' ', ',', ';' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Any(role => role.Equals("SuperUsuario", StringComparison.OrdinalIgnoreCase)
                || role.Equals("SuperUser", StringComparison.OrdinalIgnoreCase));
    }

}
