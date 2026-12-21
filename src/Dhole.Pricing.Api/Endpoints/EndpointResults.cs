using CustomCodeFramework.Api.Responses;
using CustomCodeFramework.Core.Pagination;
using CustomCodeFramework.Core.Results;
using Dhole.Pricing.Application.Services;

namespace Dhole.Pricing.Api.Endpoints;

internal static class EndpointResults
{
    public static IResult FromResult<T>(Result<T> result, HttpContext httpContext)
    {
        return result.IsSuccess
            ? Results.Ok(ApiResponse<T>.Ok(result.Value))
            : FromError(result.Error, httpContext);
    }

    public static IResult FromResult(Result result, HttpContext httpContext)
    {
        return result.IsSuccess
            ? Results.NoContent()
            : FromError(result.Error, httpContext);
    }

    private static IResult FromError(Error error, HttpContext httpContext)
    {
        var issues = httpContext.RequestServices.GetService<RateCostValidationErrors>()?.Issues;
        if (issues is { Count: > 0 })
            return Results.BadRequest(new
            {
                code = error.Code,
                message = string.Join("\n", issues.Select(issue => $"{issue.Name}: {issue.Message}")),
                traceId = httpContext.TraceIdentifier,
                costErrors = issues.Select(issue => new
                {
                    issue.Code, issue.CostId, issue.ExtraDetailId, issue.Name,
                    issue.Index, issue.Field, issue.Message,
                    traceId = httpContext.TraceIdentifier
                })
            });

        return Results.BadRequest(ApiErrorResponse.Create(error.Code, error.Message, httpContext.TraceIdentifier));
    }

    public static IResult FromPaged<T>(Result<PagedResult<T>> result, HttpContext httpContext)
    {
        if (result.IsFailure)
        {
            return Results.BadRequest(
                ApiErrorResponse.Create(
                    result.Error.Code,
                    result.Error.Message,
                    httpContext.TraceIdentifier
                )
            );
        }

        return FromPaged(result.Value);
    }

    public static IResult FromNullable<T>(
        T? value,
        string notFoundCode,
        string notFoundMessage,
        HttpContext httpContext
    )
        where T : class
    {
        return value is not null
            ? Results.Ok(ApiResponse<T>.Ok(value))
            : Results.NotFound(
                ApiErrorResponse.Create(notFoundCode, notFoundMessage, httpContext.TraceIdentifier)
            );
    }

    public static IResult Ok<T>(T value)
    {
        return Results.Ok(ApiResponse<T>.Ok(value));
    }

    public static IResult BadRequest(string code, string message, HttpContext httpContext)
    {
        return Results.BadRequest(
            ApiErrorResponse.Create(code, message, httpContext.TraceIdentifier)
        );
    }

    public static IResult FromPaged<T>(PagedResult<T> result)
    {
        return Results.Ok(
            ApiPagedResponse<T>.Create(
                result.Items,
                result.PageNumber,
                result.PageSize,
                result.TotalCount
            )
        );
    }

    public static IResult Unauthorized(string code, string message, HttpContext httpContext)
    {
        return Results.Json(
            ApiErrorResponse.Create(code, message, httpContext.TraceIdentifier),
            statusCode: StatusCodes.Status401Unauthorized
        );
    }
}
