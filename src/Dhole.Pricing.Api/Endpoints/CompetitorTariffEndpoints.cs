using System.Security.Cryptography;
using System.Text.Json;
using CustomCodeFramework.Core.Pagination;
using Dhole.Pricing.Api.Authorization;
using Dhole.Pricing.Api.Extensions;
using Dhole.Pricing.Api.Services;
using Dhole.Pricing.Application.Abstractions.MarketPricing;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Application.MarketPricing.Normalization;
using Dhole.Pricing.Contracts.Competitors;
using Dhole.Pricing.Domain.Competitors.Entities;
using Dhole.Pricing.Domain.MarketPricing.Entities;
using Dhole.Pricing.Domain.MarketPricing.Enums;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Domain.Shared;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Api.Endpoints;

public static class CompetitorTariffEndpoints
{
    public static IEndpointRouteBuilder MapCompetitorTariffEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app
            .MapGroup("/api/pricing/competitor-tariffs")
            .WithTags("Competitor tariffs")
            .RequireAuthorization();

        group.MapGet("/", BrowseAsync).RequireScope("dhole.pricing.competitor-tariffs.view");
        group.MapGet("/matching", GetMatchingAsync).RequireScope("dhole.pricing.competitor-tariffs.view-matching");
        group.MapPost("/import", ImportAsync).RequireScope("dhole.pricing.competitor-tariffs.import");
        group.MapPost("/{competitorTariffId:guid}/retry", RetryImportAsync)
            .RequireScope("dhole.pricing.competitor-tariffs.retry-import");
        group.MapPut("/{competitorTariffId:guid}/routes", CompetitorTariffRouteOverride.ApplyAsync)
            .RequireScope("dhole.pricing.competitor-tariffs.edit-routes");
        group.MapGet("/{competitorTariffId:guid}/observations", GetObservationsAsync)
            .RequireScope("dhole.pricing.competitor-tariffs.view-observations");
        group.MapPut(
                "/{competitorTariffId:guid}/observations/{observationId:guid}",
                ReviewObservationAsync
            )
            .RequireScope("dhole.pricing.competitor-tariffs.review-observation");
        group.MapGet("/{competitorTariffId:guid}", GetByIdAsync).RequireScope("dhole.pricing.competitor-tariffs.view-detail");
        group.MapPost("/", CreateAsync).RequireIdempotency().RequireScope("dhole.pricing.competitor-tariffs.create");
        group.MapPut("/{competitorTariffId:guid}", UpdateAsync).RequireScope("dhole.pricing.competitor-tariffs.edit");
        group.MapDelete("/{competitorTariffId:guid}", DeleteAsync).RequireScope("dhole.pricing.competitor-tariffs.delete");

        return app;
    }

    private static async Task<IResult> BrowseAsync(
        int? pageNumber,
        int? pageSize,
        string? search,
        string[]? importStatus,
        string[]? polId,
        string[]? poeId,
        string[]? podId,
        string[]? carrierId,
        string[]? shipmentMode,
        DateTime? validOn,
        ServiceDbContext dbContext,
        CancellationToken cancellationToken
    )
    {
        var page = PageRequest.Create(
            Math.Max(1, pageNumber ?? 1),
            Math.Clamp(pageSize ?? 20, 1, 100)
        );

        var polIds = ParseGuidList(polId);
        var poeIds = ParseGuidList(poeId);
        var podIds = ParseGuidList(podId);
        var carrierIds = ParseGuidList(carrierId);
        var shipmentModes = ParseEnumList<ShipmentMode>(shipmentMode);
        var statuses = SplitMultiValues(importStatus)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        IQueryable<CompetitorTariff> query = dbContext.CompetitorTariffs.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search.Trim()}%";
            query = query.Where(x =>
                EF.Functions.ILike(x.CompetitorCompanyName, pattern)
                || (x.OriginalFileName != null && EF.Functions.ILike(x.OriginalFileName, pattern))
            );
        }

        if (statuses.Length > 0)
            query = query.Where(x => statuses.Contains(x.ImportStatus));

        if (polIds.Length > 0)
            query = query.Where(x => x.PolIds.Any(id => polIds.Contains(id)));

        if (poeIds.Length > 0)
            query = query.Where(x => x.PoeIds.Any(id => poeIds.Contains(id)));

        if (podIds.Length > 0)
            query = query.Where(x => x.PodIds.Any(id => podIds.Contains(id)));

        if (carrierIds.Length > 0)
            query = query.Where(x => x.CarrierIds.Any(id => carrierIds.Contains(id)));

        if (shipmentModes.Length > 0)
            query = query.Where(x => shipmentModes.Contains(x.ShipmentMode));

        if (validOn.HasValue)
        {
            var moment = NormalizeUtc(validOn.Value);
            query = query.Where(x => x.ValidFrom <= moment && x.ValidTo >= moment);
        }

        var total = await query.CountAsync(cancellationToken);
        var entities = await query
            .OrderByDescending(x => x.ImportedAtUtc)
            .ThenByDescending(x => x.ValidTo)
            .Skip(page.Skip)
            .Take(page.PageSize)
            .ToListAsync(cancellationToken);

        return EndpointResults.FromPaged(
            PagedResult<CompetitorTariffDto>.Create(
                entities.Select(Map).ToArray(),
                page.PageNumber,
                page.PageSize,
                total
            )
        );
    }

    private static async Task<IResult> ImportAsync(
        HttpRequest request,
        ServiceDbContext dbContext,
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        if (!request.HasFormContentType)
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.InvalidImport",
                "La importación debe enviarse como multipart/form-data.",
                httpContext
            );
        }

        var form = await request.ReadFormAsync(cancellationToken);
        var file = form.Files.GetFile("file");

        if (file is null || file.Length <= 0)
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.FileRequired",
                "Adjunte el tarifario de la competencia.",
                httpContext
            );
        }

        if (!Guid.TryParse(form["id"].ToString(), out var id) || id == Guid.Empty)
            id = Guid.NewGuid();

        if (!Guid.TryParse(form["storageId"].ToString(), out var storageId) || storageId == Guid.Empty)
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.StorageRequired",
                "StorageId es obligatorio para conservar el archivo fuente.",
                httpContext
            );
        }

        if (!Guid.TryParse(form["incotermId"].ToString(), out var incotermId) || incotermId == Guid.Empty)
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.IncotermRequired",
                "Seleccione el Incoterm del tarifario para poder alimentar Average.",
                httpContext
            );
        }

        var competitorCompanyName = form["competitorCompanyName"].ToString().Trim();
        if (string.IsNullOrWhiteSpace(competitorCompanyName))
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.CompetitorRequired",
                "Indique el competidor o fuente del tarifario.",
                httpContext
            );
        }

        if (!TryParseDefinedEnum(form["shipmentMode"].ToString(), out ShipmentMode shipmentMode))
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.InvalidShipmentMode",
                "La modalidad indicada no es válida.",
                httpContext
            );
        }

        if (!TryParseOptionalUtcDate(form["validFrom"].ToString(), out var fallbackFrom)
            || !TryParseOptionalUtcDate(form["validTo"].ToString(), out var fallbackTo))
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.InvalidValidity",
                "La vigencia general indicada no es válida.",
                httpContext
            );
        }

        if (fallbackFrom.HasValue && fallbackTo.HasValue && fallbackTo < fallbackFrom)
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.InvalidValidity",
                "La vigencia hasta no puede ser anterior a la vigencia desde.",
                httpContext
            );
        }

        var existing = await dbContext.CompetitorTariffs
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (existing is not null)
        {
            // An unfinished import with a durable payload is already being retried.
            // Allow the same ID to re-upload when the job is failed or orphaned
            // (older deployments kept only a volatile in-memory copy of the PDF).
            var payloadExists = await dbContext.CompetitorTariffImportPayloads
                .AnyAsync(x => x.CompetitorTariffId == id, cancellationToken);
            // Re-extract legacy competitor matrices with ALL rows needing
            // review (e.g. MGF's truncated printed expiry year). Never replace
            // already approved/usable observations or any manually corrected row.
            var canReprocessUnreviewed = existing.ImportStatus == "ReviewRequired"
                && existing.ObservationCount > 0
                && existing.ReviewCount == existing.ObservationCount
                && !await dbContext.CompetitorRateObservations
                    .AnyAsync(x => x.CompetitorTariffId == id
                        && x.ExtractionConfidence >= 1m, cancellationToken);
            if (existing.ImportStatus is "Processed" or "Legacy"
                || (existing.ImportStatus == "ReviewRequired" && !canReprocessUnreviewed)
                || (existing.ImportStatus == "Processing" && payloadExists
                    && DateTime.UtcNow - existing.ImportedAtUtc < TimeSpan.FromMinutes(2)))
                return EndpointResults.Ok(Map(existing));

            if (existing.ImportStatus is not ("Processing" or "Failed" or "ReviewRequired"))
                return Results.Conflict(new { code = "CompetitorTariff.CannotRetry", status = existing.ImportStatus });

            existing.RetryImport();
        }

        await using var memory = new MemoryStream();
        await file.CopyToAsync(memory, cancellationToken);
        var bytes = memory.ToArray();

        var initialFrom = fallbackFrom ?? DateTime.UtcNow;
        var initialTo = fallbackTo ?? fallbackFrom ?? initialFrom;

        var entity = existing ?? CompetitorTariff.CreateImport(
            id, competitorCompanyName, incotermId, initialFrom,
            initialTo, shipmentMode, storageId, file.FileName
        );
        if (existing is null)
            dbContext.CompetitorTariffs.Add(entity);

        // The file and job are committed together. Restarting the API no longer
        // strands a Processing record without a recoverable source PDF.
        var payload = await dbContext.CompetitorTariffImportPayloads
            .FirstOrDefaultAsync(x => x.CompetitorTariffId == id, cancellationToken);
        if (payload is null)
        {
            payload = new CompetitorTariffImportPayload { CompetitorTariffId = id };
            dbContext.CompetitorTariffImportPayloads.Add(payload);
        }
        payload.FileContent = bytes;
        payload.FileHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        payload.ContentType = file.ContentType;
        payload.FallbackFrom = fallbackFrom;
        payload.FallbackTo = fallbackTo;
        payload.RequestedBy = httpContext.GetCurrentUserId();
        payload.RequestedByName = ResolveUserName(httpContext);
        payload.AttemptCount = 0;
        payload.LeaseUntilUtc = null;
        payload.NextAttemptAtUtc = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);
        return EndpointResults.Ok(Map(entity));
    }

    private static async Task<IResult> RetryImportAsync(
        Guid competitorTariffId,
        ServiceDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var entity = await dbContext.CompetitorTariffs
            .FirstOrDefaultAsync(x => x.Id == competitorTariffId, cancellationToken);
        if (entity is null) return Results.NotFound();
        if (entity.ImportStatus is "Processed" or "ReviewRequired" or "Legacy")
            return Results.Conflict(new { code = "CompetitorTariff.AlreadyCompleted" });

        var payload = await dbContext.CompetitorTariffImportPayloads
            .FirstOrDefaultAsync(x => x.CompetitorTariffId == competitorTariffId, cancellationToken);
        if (payload is null)
            return Results.Conflict(new
            {
                code = "CompetitorTariff.FileReuploadRequired",
                message = "La importación anterior perdió la cola en memoria. Vuelva a adjuntar el PDF usando el mismo ID de importación."
            });
        if (entity.ImportStatus == "Processing" && payload.LeaseUntilUtc > DateTime.UtcNow)
            return Results.Conflict(new { code = "CompetitorTariff.CurrentlyRunning" });
        entity.RetryImport();
        payload.LeaseUntilUtc = null;
        payload.AttemptCount = 0;
        payload.NextAttemptAtUtc = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);
        return EndpointResults.Ok(Map(entity));
    }

    private static async Task<IResult> GetObservationsAsync(
        Guid competitorTariffId,
        ServiceDbContext dbContext,
        CancellationToken cancellationToken
    )
    {
        var exists = await dbContext.CompetitorTariffs
            .AsNoTracking()
            .AnyAsync(x => x.Id == competitorTariffId, cancellationToken);

        if (!exists)
            return Results.NotFound();

        var rows = await dbContext.CompetitorRateObservations
            .AsNoTracking()
            .Where(x => x.CompetitorTariffId == competitorTariffId)
            .OrderByDescending(x => x.ValidTo)
            .ThenBy(x => x.PolName)
            .ThenBy(x => x.CarrierName)
            .ToListAsync(cancellationToken);

        return EndpointResults.Ok(rows.Select(MapObservation).ToArray());
    }

    private static async Task<IResult> ReviewObservationAsync(
        Guid competitorTariffId,
        Guid observationId,
        ReviewCompetitorRateObservationRequest request,
        ServiceDbContext dbContext,
        IMarketRateNormalizationService normalizationService,
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        if (request.IncotermId == Guid.Empty || request.PolId == Guid.Empty)
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.InvalidReview",
                "Incoterm y POL son obligatorios para revisar la observación.",
                httpContext
            );
        }

        if (string.IsNullOrWhiteSpace(request.Currency) || request.OriginalAmount < 0m)
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.InvalidReview",
                "Moneda y monto son obligatorios para revisar la observación.",
                httpContext
            );
        }

        var validFrom = NormalizeUtc(request.ValidFrom);
        var validTo = NormalizeUtc(request.ValidTo);
        if (validTo < validFrom)
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.InvalidReview",
                "La vigencia hasta no puede ser anterior a la vigencia desde.",
                httpContext
            );
        }

        var parent = await dbContext.CompetitorTariffs
            .FirstOrDefaultAsync(x => x.Id == competitorTariffId, cancellationToken);
        if (parent is null)
            return Results.NotFound();

        var observation = await dbContext.CompetitorRateObservations
            .FirstOrDefaultAsync(
                x => x.Id == observationId && x.CompetitorTariffId == competitorTariffId,
                cancellationToken
            );
        if (observation is null)
            return Results.NotFound();

        var currency = request.Currency.Trim().ToUpperInvariant();

        var normalized = await normalizationService.NormalizeAsync(
            new MarketRateNormalizationRequest(
                request.IncotermId,
                null,
                request.PolId,
                null,
                request.PoeId,
                null,
                request.PodId,
                null,
                request.CarrierId,
                null,
                request.ContainerTypeId,
                null,
                observation.Mode.ToString(),
                observation.Mode,
                currency,
                Math.Max(1, observation.Quantity),
                observation.RateBasis,
                null,
                observation.OceanFreight,
                observation.OriginCharges,
                observation.DestinationCharges,
                observation.InlandCharges,
                observation.OtherCharges,
                request.OriginalAmount,
                null,
                null,
                null,
                null,
                null,
                null,
                validFrom
            ),
            cancellationToken
        );

        observation.ApplyManualReview(
            currency,
            request.OriginalAmount,
            validFrom,
            validTo
        );

        var normalizedAmount = normalized.NormalizedAllIn
            ?? normalized.NormalizedOceanFreight;

        observation.ApplyNormalization(
            normalized.Incoterm.Id,
            normalized.Incoterm.Code,
            normalized.Route.Pol.Id,
            normalized.Route.Pol.Name,
            normalized.Route.Pol.Code,
            normalized.Route.Poe.Id,
            normalized.Route.Poe.Name,
            normalized.Route.Poe.Code,
            normalized.Route.Pod.Id,
            normalized.Route.Pod.Name,
            normalized.Route.Pod.Code,
            normalized.Carrier.Id,
            normalized.Carrier.Name,
            normalized.Carrier.Code,
            normalized.Equipment.Id,
            normalized.Equipment.Code,
            Math.Max(1, observation.Quantity),
            normalized.NormalizedOceanFreight,
            normalized.NormalizedAllIn,
            normalized.Currency.NormalizedCurrency,
            normalizedAmount,
            normalized.Currency.RateToUsd,
            normalized.Currency.ExchangeRateDate,
            normalized.NormalizationConfidence
        );

        await dbContext.SaveChangesAsync(cancellationToken);

        var allObservations = await dbContext.CompetitorRateObservations
            .Where(x => x.CompetitorTariffId == competitorTariffId)
            .ToListAsync(cancellationToken);

        var reviewCount = allObservations.Count(x => !IsUsableObservation(x));
        var from = allObservations.Count > 0
            ? allObservations.Min(x => x.ValidFrom)
            : parent.ValidFrom;
        var to = allObservations.Count > 0
            ? allObservations.Max(x => x.ValidTo)
            : parent.ValidTo;

        parent.CompleteImport(
            allObservations.Where(x => x.PolId.HasValue).Select(x => x.PolId!.Value).ToArray(),
            allObservations.Where(x => x.PoeId.HasValue).Select(x => x.PoeId!.Value).ToArray(),
            allObservations.Where(x => x.PodId.HasValue).Select(x => x.PodId!.Value).ToArray(),
            allObservations.Where(x => x.CarrierId.HasValue).Select(x => x.CarrierId!.Value).ToArray(),
            from,
            to,
            parent.ExtractionExecutionId,
            allObservations.Count,
            reviewCount,
            reviewCount == 0 ? "Processed" : "ReviewRequired"
        );

        await dbContext.SaveChangesAsync(cancellationToken);

        return EndpointResults.Ok(MapObservation(observation));
    }

    private static async Task<IResult> GetMatchingAsync(
        Guid polId,
        Guid poeId,
        Guid? podId,
        Guid carrierId,
        string shipmentMode,
        DateTime? validOn,
        ServiceDbContext dbContext,
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        if (
            polId == Guid.Empty ||
            poeId == Guid.Empty ||
            carrierId == Guid.Empty
        )
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.InvalidRoute",
                "POL, POE, POD y naviera son obligatorios para buscar tarifas de la competencia.",
                httpContext
            );
        }

        if (!TryParseDefinedEnum(shipmentMode, out ShipmentMode mode))
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.InvalidShipmentMode",
                "La modalidad indicada no es válida.",
                httpContext
            );
        }

        var moment = NormalizeUtc(validOn ?? DateTime.UtcNow);

        var entities = await dbContext
            .CompetitorTariffs
            .AsNoTracking()
            .Where(x =>
                x.PolIds.Contains(polId) &&
                x.PoeIds.Contains(poeId) &&
                (podId.HasValue && podId != Guid.Empty
                    ? (x.PodIds.Contains(podId.Value) || x.PodIds.Length == 0)
                    : x.PodIds.Length == 0) &&
                x.CarrierIds.Contains(carrierId) &&
                x.ShipmentMode == mode
            )
            .ToListAsync(cancellationToken);

        var ordered = entities
            .OrderByDescending(x => x.ValidFrom <= moment && x.ValidTo >= moment)
            .ThenByDescending(x => x.ValidTo)
            .ThenByDescending(x => x.ValidFrom)
            .Select(Map)
            .ToArray();

        return EndpointResults.Ok(ordered);
    }

    private static async Task<IResult> GetByIdAsync(
        Guid competitorTariffId,
        ServiceDbContext dbContext,
        CancellationToken cancellationToken
    )
    {
        var entity = await dbContext
            .CompetitorTariffs
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == competitorTariffId, cancellationToken);

        return entity is null
            ? Results.NotFound()
            : EndpointResults.Ok(Map(entity));
    }

    private static async Task<IResult> CreateAsync(
        UpsertCompetitorTariffRequest request,
        ServiceDbContext dbContext,
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        if (!TryParseDefinedEnum(request.ShipmentMode, out ShipmentMode shipmentMode))
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.InvalidShipmentMode",
                "La modalidad indicada no es válida.",
                httpContext
            );
        }

        var id = request.Id.GetValueOrDefault();
        if (id == Guid.Empty)
            id = Guid.NewGuid();

        if (await dbContext.CompetitorTariffs.AnyAsync(x => x.Id == id, cancellationToken))
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.AlreadyExists",
                "Ya existe un tarifario de competencia con ese identificador.",
                httpContext
            );
        }

        try
        {
            var entity = CompetitorTariff.Create(
                id,
                request.PolIds,
                request.PoeIds,
                request.PodIds,
                request.CarrierIds,
                request.ValidFrom,
                request.ValidTo,
                shipmentMode,
                request.StorageId
            );

            dbContext.CompetitorTariffs.Add(entity);
            await dbContext.SaveChangesAsync(cancellationToken);
            return EndpointResults.Ok(entity.Id);
        }
        catch (InvalidOperationException exception)
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.Invalid",
                exception.Message,
                httpContext
            );
        }
    }

    private static async Task<IResult> UpdateAsync(
        Guid competitorTariffId,
        UpsertCompetitorTariffRequest request,
        ServiceDbContext dbContext,
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        var entity = await dbContext
            .CompetitorTariffs
            .FirstOrDefaultAsync(x => x.Id == competitorTariffId, cancellationToken);

        if (entity is null)
            return Results.NotFound();

        if (!TryParseDefinedEnum(request.ShipmentMode, out ShipmentMode shipmentMode))
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.InvalidShipmentMode",
                "La modalidad indicada no es válida.",
                httpContext
            );
        }

        try
        {
            entity.Update(
                request.PolIds,
                request.PoeIds,
                request.PodIds,
                request.CarrierIds,
                request.ValidFrom,
                request.ValidTo,
                shipmentMode,
                request.StorageId
            );

            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        }
        catch (InvalidOperationException exception)
        {
            return EndpointResults.BadRequest(
                "CompetitorTariff.Invalid",
                exception.Message,
                httpContext
            );
        }
    }

    private static async Task<IResult> DeleteAsync(
        Guid competitorTariffId,
        ServiceDbContext dbContext,
        CancellationToken cancellationToken
    )
    {
        var entity = await dbContext
            .CompetitorTariffs
            .FirstOrDefaultAsync(x => x.Id == competitorTariffId, cancellationToken);

        if (entity is null)
            return Results.NotFound();

        var observations = await dbContext.CompetitorRateObservations
            .Where(x => x.CompetitorTariffId == competitorTariffId)
            .ToListAsync(cancellationToken);

        if (observations.Count > 0)
            dbContext.CompetitorRateObservations.RemoveRange(observations);

        dbContext.CompetitorTariffs.Remove(entity);
        await dbContext.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }

    private static CompetitorTariffDto Map(CompetitorTariff entity) =>
        new(
            entity.Id,
            entity.PolIds,
            entity.PoeIds,
            entity.PodIds,
            entity.CarrierIds,
            entity.ValidFrom,
            entity.ValidTo,
            entity.ShipmentMode.ToString(),
            entity.StorageId,
            entity.CompetitorCompanyName,
            entity.IncotermId,
            entity.OriginalFileName,
            entity.ExtractionExecutionId,
            entity.ObservationCount,
            entity.ReviewCount,
            entity.ImportStatus,
            entity.ImportedAtUtc,
            entity.ImportErrorCode,
            entity.ImportErrorMessage
        );

    private static CompetitorRateObservationDto MapObservation(
        CompetitorRateObservation entity
    )
    {
        var normalizedAmount = entity.NormalizedAllIn
            ?? entity.NormalizedAmount
            ?? entity.NormalizedOceanFreight;
        var usable = IsUsableObservation(entity);

        return new CompetitorRateObservationDto(
            entity.Id,
            entity.CompetitorTariffId ?? Guid.Empty,
            entity.CompetitorCompanyName,
            entity.IncotermId,
            entity.IncotermCode,
            entity.PolId,
            entity.PolName,
            entity.PolCode,
            entity.PoeId,
            entity.PoeName,
            entity.PoeCode,
            entity.PodId,
            entity.PodName,
            entity.PodCode,
            entity.CarrierId,
            entity.CarrierName,
            entity.CarrierCode,
            entity.ContainerTypeId,
            entity.ContainerTypeCode,
            entity.Mode.ToString(),
            entity.Currency,
            entity.OriginalAmount ?? SumRawComponents(entity),
            entity.NormalizedCurrency,
            normalizedAmount,
            entity.ValidFrom,
            entity.ValidTo,
            entity.ExtractionConfidence,
            entity.NormalizationConfidence,
            usable,
            !usable,
            CompetitorTariffRouteOverride.ReadOriginalPort(entity.RawPayloadJson, "OriginPort"),
            CompetitorTariffRouteOverride.ReadOriginalPort(entity.RawPayloadJson, "PortOfExit")
        );
    }

    private static bool IsUsableObservation(CompetitorRateObservation observation)
    {
        var normalizedAmount = observation.NormalizedAllIn
            ?? observation.NormalizedAmount
            ?? observation.NormalizedOceanFreight;

        if (
            observation.ExtractionConfidence <= 0m
            || !observation.IncotermId.HasValue
            || !observation.PolId.HasValue
            || !normalizedAmount.HasValue
            || !string.Equals(
                observation.NormalizedCurrency,
                "USD",
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            return false;
        }

        return observation.Mode is not (ShipmentMode.Fcl or ShipmentMode.Ftl)
            || observation.ContainerTypeId.HasValue;
    }

    private static MarketRateBasis ResolveRateBasis(ShipmentMode mode) =>
        mode switch
        {
            ShipmentMode.Fcl => MarketRateBasis.PerContainer,
            ShipmentMode.Ftl => MarketRateBasis.PerTruck,
            ShipmentMode.Lcl => MarketRateBasis.WeightOrMeasure,
            ShipmentMode.Ltl => MarketRateBasis.PerShipment,
            ShipmentMode.Air or ShipmentMode.AirConsol => MarketRateBasis.PerKg,
            _ => MarketRateBasis.Unknown,
        };

    private static decimal ResolveExtractionConfidence(string? status) =>
        status?.Trim().ToLowerInvariant() switch
        {
            "valid" or "approved" => 1m,
            "warning" or "review" or "pending" => 0.85m,
            _ => 0.65m,
        };

    private static decimal? SumRawComponents(DataExtractionFclPricingRow row)
    {
        var values = new[]
        {
            row.OceanFreight,
            row.OriginCharges,
            row.DestinationCharges,
            row.Surcharges,
        };

        return values.Any(x => x.HasValue)
            ? values.Where(x => x.HasValue).Sum(x => x!.Value)
            : null;
    }

    private static decimal? SumRawComponents(CompetitorRateObservation observation)
    {
        var values = new[]
        {
            observation.OceanFreight,
            observation.OriginCharges,
            observation.DestinationCharges,
            observation.InlandCharges,
            observation.OtherCharges,
        };

        return values.Any(x => x.HasValue)
            ? values.Where(x => x.HasValue).Sum(x => x!.Value)
            : null;
    }

    private static Guid[] ParseGuidList(IEnumerable<string>? values) =>
        SplitMultiValues(values)
            .Select(value => Guid.TryParse(value, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();

    private static TEnum[] ParseEnumList<TEnum>(IEnumerable<string>? values)
        where TEnum : struct, Enum =>
        SplitMultiValues(values)
            .Select(value => TryParseDefinedEnum(value, out TEnum item) ? item : (TEnum?)null)
            .Where(item => item.HasValue)
            .Select(item => item!.Value)
            .Distinct()
            .ToArray();

    private static IEnumerable<string> SplitMultiValues(IEnumerable<string>? values) =>
        (values ?? [])
            .SelectMany(value => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(value => !string.IsNullOrWhiteSpace(value));

    private static bool TryParseDefinedEnum<TEnum>(string? value, out TEnum parsed)
        where TEnum : struct, Enum
    {
        if (
            Enum.TryParse(value?.Trim(), ignoreCase: true, out parsed) &&
            Enum.IsDefined(parsed)
        )
        {
            return true;
        }

        parsed = default;
        return false;
    }

    private static bool TryParseOptionalUtcDate(string? value, out DateTime? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;

        if (!DateTime.TryParse(value, out var date))
            return false;

        parsed = NormalizeUtc(date);
        return true;
    }

    private static string? ResolveUserName(HttpContext httpContext) =>
        httpContext.User.Identity?.Name
        ?? httpContext.User.FindFirst("name")?.Value
        ?? httpContext.User.FindFirst("preferred_username")?.Value;

    private static DateTime NormalizeUtc(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
}
