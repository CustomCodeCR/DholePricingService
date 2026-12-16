using Dhole.Pricing.Api.Authorization;
using Dhole.Pricing.Api.Extensions;
using Dhole.Pricing.Api.Services;
using Dhole.Pricing.Domain.Shared;

namespace Dhole.Pricing.Api.Endpoints;

public static class SellerVisibilityEndpoints
{
    private const string SellerAssignmentManageScope = "pricing.seller.assignment.manage";

    public static IEndpointRouteBuilder MapSellerVisibilityEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/pricing/seller-visibility")
            .WithTags("Seller visibility")
            .RequireAuthorization();

        group.MapGet("/me", GetMineAsync).RequireScope("dhole.pricing.seller-visibility.view-mine");
        group.MapGet("/me/options", GetMyOptionsAsync)
            .RequireScope(PricingConstants.Scopes.RateRequestCreate)
            .RequireScope("dhole.pricing.seller-visibility.view-mine-options");

        // Los formularios de creación, edición y continuación de solicitudes usan el
        // mismo directorio comercial. El grupo ya exige autenticación; no se ata este
        // select a un único scope para que también funcione al editar/completar tarifas.
        group.MapGet("/rate-options", GetRateOptionsAsync).RequireScope("dhole.pricing.seller-visibility.view-rate-options");

        group.MapGet("/options", GetAssignmentOptionsAsync)
            .RequireScope(SellerAssignmentManageScope)
            .RequireScope("dhole.pricing.seller-visibility.view-assignment-options");

        group.MapGet("/{viewerUserId:guid}", GetAsync)
            .RequireScope(SellerAssignmentManageScope)
            .RequireScope("dhole.pricing.seller-visibility.view-assignments");

        group.MapPut("/{viewerUserId:guid}", ReplaceAsync)
            .RequireScope(SellerAssignmentManageScope)
            .RequireScope("dhole.pricing.seller-visibility.edit-assignments");

        return app;
    }

    private static async Task<IResult> GetMineAsync(
        SellerVisibilityService visibilityService,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var visibility = await visibilityService.ResolveAsync(
            httpContext,
            requireElevated: false,
            cancellationToken
        );

        if (visibility is null)
        {
            return Results.Forbid();
        }

        return Results.Ok(new
        {
            viewerUserId = visibility.ViewerUserId,
            mode = visibility.Mode.ToString(),
            sellerUserIds = visibility.SellerUserIds.OrderBy(x => x).ToArray(),
        });
    }

    private static async Task<IResult> GetMyOptionsAsync(
        SellerVisibilityService visibilityService,
        AuthSellerDirectoryService sellerDirectory,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var visibility = await visibilityService.ResolveAsync(
            httpContext,
            requireElevated: false,
            cancellationToken
        );

        if (visibility is null)
        {
            return Results.Forbid();
        }

        var sellers = await sellerDirectory.GetSellersAsync(cancellationToken);
        var visibleSellers = visibility.Mode == SellerVisibilityMode.All
            ? sellers
            : sellers.Where(x => visibility.SellerUserIds.Contains(x.UserId)).ToArray();

        var options = visibleSellers
            .OrderByDescending(x => x.UserId == visibility.ViewerUserId)
            .ThenBy(x => x.DisplayName ?? x.UserName ?? x.Email)
            .Select(x => new
            {
                x.UserId,
                x.DisplayName,
                x.Email,
                x.UserName,
                isCurrent = x.UserId == visibility.ViewerUserId,
            })
            .ToArray();

        return Results.Ok(new
        {
            viewerUserId = visibility.ViewerUserId,
            mode = visibility.Mode.ToString(),
            sellers = options,
        });
    }

    private static async Task<IResult> GetRateOptionsAsync(
        AuthSellerDirectoryService sellerDirectory,
        CancellationToken cancellationToken)
    {
        var executives = await sellerDirectory.GetSalesExecutivesAsync(cancellationToken);
        var options = executives
            .OrderBy(x => x.DisplayName ?? x.UserName ?? x.Email)
            .Select(x => new
            {
                x.UserId,
                x.DisplayName,
                x.Email,
                x.UserName,
            })
            .ToArray();

        return Results.Ok(new { sellers = options });
    }

    private static async Task<IResult> GetAssignmentOptionsAsync(
        AuthSellerDirectoryService sellerDirectory,
        CancellationToken cancellationToken)
    {
        var sellers = await sellerDirectory.GetSellersAsync(cancellationToken);
        var options = sellers
            .OrderBy(x => x.DisplayName ?? x.UserName ?? x.Email)
            .Select(x => new
            {
                x.UserId,
                x.DisplayName,
                x.Email,
                x.UserName,
            })
            .ToArray();

        return Results.Ok(new { sellers = options });
    }

    private static async Task<IResult> GetAsync(
        Guid viewerUserId,
        SellerVisibilityService visibilityService,
        CancellationToken cancellationToken)
    {
        if (viewerUserId == Guid.Empty)
        {
            return Results.BadRequest(new { message = "El usuario supervisor es requerido." });
        }

        var sellerUserIds = await visibilityService.GetAssignedSellerIdsAsync(
            viewerUserId,
            cancellationToken
        );

        return Results.Ok(new
        {
            viewerUserId,
            sellerUserIds,
            ownVisibilityIsImplicit = true,
        });
    }

    private static async Task<IResult> ReplaceAsync(
        Guid viewerUserId,
        ReplaceSellerVisibilityRequest request,
        SellerVisibilityService visibilityService,
        AuthSellerDirectoryService sellerDirectory,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (viewerUserId == Guid.Empty)
        {
            return Results.BadRequest(new { message = "El usuario supervisor es requerido." });
        }

        var sellerUserIds = request.SellerUserIds?
            .Where(value => value != Guid.Empty && value != viewerUserId)
            .Distinct()
            .ToArray() ?? [];

        if (sellerUserIds.Length > 500)
        {
            return Results.BadRequest(new
            {
                code = "Pricing.SellerVisibilityTooManyAssignments",
                message = "No se pueden asignar más de 500 vendedores a un solo usuario.",
            });
        }

        if (sellerUserIds.Length > 0)
        {
            var availableSellerIds = (await sellerDirectory.GetSellersAsync(cancellationToken))
                .Select(x => x.UserId)
                .ToHashSet();
            var invalidSellerIds = sellerUserIds
                .Where(id => !availableSellerIds.Contains(id))
                .ToArray();

            if (invalidSellerIds.Length > 0)
            {
                return Results.BadRequest(new
                {
                    code = "Pricing.SellerVisibilityInvalidSeller",
                    message = "Una o más asignaciones no corresponden a vendedores habilitados para solicitar tarifas.",
                    sellerUserIds = invalidSellerIds,
                });
            }
        }

        await visibilityService.ReplaceAssignedSellerIdsAsync(
            viewerUserId,
            sellerUserIds,
            httpContext.GetCurrentUserId(),
            cancellationToken
        );

        return Results.Ok(new
        {
            viewerUserId,
            sellerUserIds,
            ownVisibilityIsImplicit = true,
        });
    }

    private sealed record ReplaceSellerVisibilityRequest(Guid[]? SellerUserIds);
}
