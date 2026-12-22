using System.Data;
using System.Data.Common;
using System.Text.Json.Serialization;
using Dhole.Pricing.Api.Authorization;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Api.Endpoints;

/// <summary>One authoritative calendar for own maritime consolidations. No commercial fields are exposed.</summary>
public static class ConsolidationScheduleEndpoints
{
    private static readonly Guid MiamiTemplate = Guid.Parse("4d49414d-4900-4000-8000-000000000001");
    public sealed record ChangeDates(long ExpectedVersion, DateOnly? Cutoff, DateOnly? Etd);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record OperationalDates(long ExpectedVersion, DateOnly? Cutoff, DateOnly? Etd);
    public static IEndpointRouteBuilder MapConsolidationScheduleEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/pricing/own-lcl-consolidations/schedules").RequireAuthorization();
        group.MapGet("/", BrowseAsync).RequireScope("dhole.pricing.own-lcl-schedules.view");
        group.MapPatch("/{id:guid}", UpdateAsync).RequireScope("dhole.pricing.own-lcl-schedules.edit");
        // Internal network only: intentionally outside the Gateway's /api/pricing route.
        app.MapPatch("/internal/pricing/consolidation-schedules/{id:guid}/dates",
            async (Guid id, OperationalDates input, HttpContext http, IConfiguration config, ServiceDbContext db, CancellationToken ct) =>
            {
                if (!OperationsScheduleMachineAuthorization.Allows(http, config))
                    return Results.Unauthorized();
                return await UpdateAsync(id, new ChangeDates(input.ExpectedVersion, input.Cutoff, input.Etd), db, ct);
            }).WithMetadata(new OperationsScheduleMachineCapability()).AllowAnonymous().ExcludeFromDescription();
        return app;
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        if (name is "cutoff" or "etd") parameter.DbType = DbType.Date;
        command.Parameters.Add(parameter);
    }
    private static string? Text(DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static DateOnly? Date(DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateOnly>(i);

    private static async Task<IResult> BrowseAsync(int? page, int? pageSize, string? search,
        ServiceDbContext db, HttpContext http, CancellationToken ct)
    {
        if (page is < 1 or > 100000 || pageSize is < 1 or > 100 || search?.Length > 200)
            return Results.BadRequest(new { code = "Pricing.ConsolidationScheduleQueryInvalid" });
        var current = page ?? 1;
        var size = pageSize ?? 25;
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = """
                SELECT id,name,coalesce(nullif(pol_name,''),pol_code),
                  coalesce(nullif(panama_arrival_port_name,''),nullif(panama_arrival_port_code,''),nullif(pod_name,''),pod_code),
                  schedule_cutoff,etd,schedule_version
                FROM pricing."OwnLclConsolidations"
                WHERE is_active AND id<>@template AND
                  (@search='' OR strpos(lower(name),lower(@search))>0 OR strpos(lower(coalesce(pol_name,pol_code)),lower(@search))>0)
                ORDER BY etd DESC NULLS LAST, id
                OFFSET @skip LIMIT @take
                """;
            Add(command,"template",MiamiTemplate); Add(command,"search",search?.Trim() ?? "");
            Add(command,"skip",(current-1)*size); Add(command,"take",size+1);
            var items = new List<object>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                items.Add(new { id=reader.GetGuid(0),name=reader.GetString(1),modality="LCL",origin=Text(reader,2),destination=Text(reader,3),
                    cutoff=Date(reader,4),etd=Date(reader,5),version=reader.GetInt64(6) });
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new { items=items.Take(size), page=current, pageSize=size, hasMore=items.Count>size });
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private static async Task<IResult> UpdateAsync(Guid id, ChangeDates input, ServiceDbContext db, CancellationToken ct)
    {
        if (id == Guid.Empty || id == MiamiTemplate || input.ExpectedVersion < 1 || !input.Etd.HasValue ||
            (input.Cutoff.HasValue && input.Cutoff.Value > input.Etd.Value))
            return Results.BadRequest(new { code="Pricing.ConsolidationScheduleInvalid" });
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            // A single SQL statement changes the source row and emits the transactional trigger.
            command.CommandText = """
                UPDATE pricing."OwnLclConsolidations"
                  SET schedule_cutoff=@cutoff, etd=@etd, updated_at_utc=now()
                WHERE id=@id AND is_active AND schedule_version=@version
                RETURNING schedule_version
                """;
            Add(command,"id",id); Add(command,"version",input.ExpectedVersion);
            Add(command,"cutoff",input.Cutoff); Add(command,"etd",input.Etd);
            var version=await command.ExecuteScalarAsync(ct);
            return version is long revision
                ? Results.Ok(new { id,version=revision,cutoff=input.Cutoff,etd=input.Etd })
                : Results.Conflict(new { code="Pricing.ConsolidationScheduleVersionConflict" });
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
}
