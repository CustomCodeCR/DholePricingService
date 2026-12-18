using Dhole.Pricing.Domain.Rates;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Data;
using Dhole.Pricing.Application.Abstractions.Repositories;
using Dhole.Pricing.Application.Abstractions.Auditing;
using Dhole.Pricing.Application.Auditing;
using Dhole.Pricing.Domain.Rates.Enums;
using Microsoft.EntityFrameworkCore.Storage;
using System.Net;
using System.Text.Json;
using Dhole.Pricing.Api.Services;
using Dhole.Pricing.Domain.Shared;
using Dhole.Pricing.Api.Authorization;
using Dhole.Pricing.Api.Extensions;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Api.Endpoints;

/// <summary>
/// One authenticated URL per rate to diagnose Dynamics synchronization without
/// SSH, database access or API credentials. Supervisors can inspect failures
/// and explicitly retry failures proven to have occurred before the POST.
/// </summary>
public static class DynamicsQuoteDiagnosticsEndpoints
{
    public static IEndpointRouteBuilder MapDynamicsQuoteDiagnosticsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/pricing/rates").WithTags("Dynamics quote synchronization")
            .RequireAuthorization();

        group.MapGet("/{rateId:guid}/dynamics-sync", GetOneAsync)
            .RequireScope("dhole.pricing.dynamics-sync.view-detail");
        // Dynamics administrators inspect integration errors from the Dynamics
        // operations console. The handler verifies either Dynamics admin scope
        // or the existing Pricing margin-approval scope.
        group.MapGet("/dynamics-sync/issues", GetIssuesAsync).RequireScope("dhole.pricing.dynamics-sync.view-issues");
        // Exposes the complete operator queue, including pending/in-flight
        // jobs and recently confirmed success, not just errors.
        group.MapGet("/dynamics-sync/queue", GetIssuesAsync).RequireScope("dhole.pricing.dynamics-sync.view-queue");
        group.MapGet("/dynamics-sync/eligible-rates", SearchEligibleRatesAsync).RequireScope("dhole.pricing.dynamics-sync.view-eligible-rates");
        group.MapGet("/dynamics-sync/write-readiness", GetReadinessAsync).RequireScope("dhole.pricing.dynamics-sync.view-write-readiness");
        group.MapPost("/{rateId:guid}/dynamics-sync/retry", RetryPreWriteAsync).RequireScope("dhole.pricing.dynamics-sync.retry");
        // Manual recovery is different from retry: the former is allowed only
        // when the connector proves the previous header was rejected 4xx.
        group.MapPost("/{rateId:guid}/dynamics-sync/recover-rejected",
            RecoverRejectedAsync).RequireScope("dhole.pricing.dynamics-sync.recover-rejected");
        // A previous 409 may be stale: reconcile only when BOTH writes are
        // confirmed succeeded in the connector's durable ledger. No POST.
        group.MapPost("/{rateId:guid}/dynamics-sync/reconcile-confirmed",
            ReconcileConfirmedAsync).RequireScope("dhole.pricing.dynamics-sync.reconcile-confirmed");
        // Admin-only, read-only proof that a legacy line ALREADY equals the
        // immutable Pricing revision. Never generates a Dynamics write.
        group.MapPost("/{rateId:guid}/dynamics-sync/reconcile-existing",
            ReconcileConfirmedAsync).RequireScope("dhole.pricing.dynamics-sync.reconcile-existing");
        // Dedicated version-aware routes fail closed on older deployments;
        // legacy clients retain the current-revision contract.
        group.MapPost("/{rateId:guid}/dynamics-sync/reconcile-confirmed-revision",
            ReconcileConfirmedAsync).RequireScope("dhole.pricing.dynamics-sync.reconcile-confirmed-revision");
        group.MapPost("/{rateId:guid}/dynamics-sync/reconcile-existing-revision",
            ReconcileConfirmedAsync).RequireScope("dhole.pricing.dynamics-sync.reconcile-existing-revision");
        group.MapPost("/{rateId:guid}/dynamics-sync/close-superseded-revision", CloseSupersededAsync).RequireScope("dhole.pricing.dynamics-sync.close-superseded-revision");
        // Recover the missing sale line on a confirmed, existing UPSERT header.
        // Never use this for CREATE, ambiguous line writes or stale revisions.
        group.MapPost("/{rateId:guid}/dynamics-sync/resume-partial",
            ResumePartialAsync).RequireScope("dhole.pricing.dynamics-sync.resume-partial");
        // Explicit administrative consent to replace the sole unmanaged line.
        // The usual resume-partial endpoint never grants this permission.
        group.MapPost("/{rateId:guid}/dynamics-sync/adopt-single-line",
            ResumePartialAsync).RequireScope("dhole.pricing.dynamics-sync.adopt-single-line");
        // Only a VERIFIED RateId link to the unique historical CREATE quote
        // can resume the original revision. Never create a replacement QUO.
        group.MapPost("/{rateId:guid}/dynamics-sync/resume-linked-legacy",
            ResumeLinkedLegacyAsync).RequireScope("dhole.pricing.dynamics-sync.resume-linked-legacy");
        // Explicitly queue an already accepted rate with IDTRA if it predated
        // the integration or the acceptance event was not recorded. Does not
        // perform a Dataverse write in the HTTP request.
        group.MapPost("/{rateId:guid}/dynamics-sync/enqueue", EnqueueAcceptedAsync).RequireScope("dhole.pricing.dynamics-sync.enqueue");
        group.MapGet("/{rateId:guid}/dynamics-sync/validate", ValidateAsync).RequireScope("dhole.pricing.dynamics-sync.validate");
        return app;
    }

    private static async Task<IResult> GetOneAsync(
        Guid rateId, ServiceDbContext db, DynamicsOperationsBindingResolver resolver, CancellationToken cancellationToken)
    {
        var rate = await db.RateHeaders.AsNoTracking()
            .Where(x => x.Id == rateId && !x.IsDeleted)
            .Select(x => new { x.Status, IdtraNumber = x.ConfirmedOperationsIdtras, x.RevisionNumber, x.ClientAccountId, x.OperationsBindingVersion })
            .SingleOrDefaultAsync(cancellationToken);
        if (rate is null) return Results.NotFound(new { code = "rate_not_found" });
        var binding = await resolver.ResolveAsync(rateId, rate.ClientAccountId, rate.IdtraNumber, rate.OperationsBindingVersion, cancellationToken);

        var jobs = await db.DynamicsQuoteSyncJobs.AsNoTracking()
            .Where(x => x.RateId == rateId)
            .OrderByDescending(x => x.CreatedAtUtc)
            .Take(10)
            .ToListAsync(cancellationToken);

        return Results.Ok(new
        {
            rateId,
            rateStatus = rate.Status.ToString(),
            hasIdtra = binding.Idtras is not null,
            bindingVerification = binding.State,
            idtraNumber = binding.Idtras,
            bindingError = binding.BlockReason,
            currentRevision = rate.RevisionNumber,
            status = jobs.FirstOrDefault()?.Status ?? "NotQueued",
            lastError = jobs.FirstOrDefault()?.LastError,
            deliveries = jobs.Select(x => new
            {
                x.RevisionNumber, x.Status, x.Attempts, x.LastError,
                error = Diagnostic(x.ResponseJson),
                x.CreatedAtUtc, x.NextAttemptAtUtc, x.CompletedAtUtc,
                retryableWithoutDuplicateRisk = CanRetry(x.Status, x.ResponseJson)
            })
        });
    }

    private static async Task<IResult> GetIssuesAsync(
        HttpContext http, ServiceDbContext db, DynamicsQuoteWorkerState workerState,
        CancellationToken cancellationToken)
    {
        if (!CanInspectQuoteSync(http.User)) return Results.Forbid();
        // Nonterminal jobs remain visible throughout the entire lifecycle.
        // Previously Pending and Processing disappeared from the UI despite
        // Dataverse not having confirmed a successful write.
        var active = await db.DynamicsQuoteSyncJobs.AsNoTracking()
            .Where(x => x.Status == "Pending" || x.Status == "Processing" ||
                        x.Status == "Retry" || x.Status == "NeedsAttention")
            .OrderByDescending(x => x.CreatedAtUtc)
            .Take(150)
            .ToListAsync(cancellationToken);
        var completed = await db.DynamicsQuoteSyncJobs.AsNoTracking()
            .Where(x => x.Status == "Completed" || x.Status == "Superseded")
            .OrderByDescending(x => x.CompletedAtUtc)
            .Take(25)
            .ToListAsync(cancellationToken);
        var jobs = active.Concat(completed)
            .OrderByDescending(x => x.CreatedAtUtc).ToList();
        var counts = await db.DynamicsQuoteSyncJobs.AsNoTracking()
            .GroupBy(x => x.Status)
            .Select(x => new { Status = x.Key, Total = x.Count() })
            .ToListAsync(cancellationToken);
        int Count(string state) => counts.FirstOrDefault(x => x.Status == state)?.Total ?? 0;
        // Accepted quotes with an IDTRA but NO job for the current revision
        // must not disappear from monitoring just because the acceptance
        // event was missed. Expose read-only, never auto-create or resend.
        var notQueued = await db.RateHeaders.AsNoTracking()
            .Where(r => !r.IsDeleted && r.Status == RateStatus.AcceptedByClient &&
                r.ConfirmedOperationsIdtras != null && r.ConfirmedOperationsIdtras != "" &&
                !db.DynamicsQuoteSyncJobs.Any(j =>
                    j.RateId == r.Id && j.RevisionNumber == r.RevisionNumber))
            .OrderByDescending(r => r.ValidFrom)
            .Take(30)
            .Select(r => new
            {
                rateId = r.Id,
                r.RateCode,
                r.RateName,
                r.ClientName,
                IdtraNumber = r.ConfirmedOperationsIdtras,
                r.RevisionNumber,
                r.PolName,
                r.PoeName,
                r.PodName,
                r.IncotermName,
                r.TotalSaleAmount,
                r.TotalCostAmount,
                r.CurrencyCode,
                r.CurrencyName
            })
            .ToListAsync(cancellationToken);

        // The job is immutable, but the linked rate may have been deleted,
        // reapproved, or advanced to a newer revision since it was queued.
        // Surface that state so an operator never sees an unexplained 404.
        var rateIds = jobs.Select(x => x.RateId).Distinct().ToArray();
        var currentRates = await db.RateHeaders.IgnoreQueryFilters().AsNoTracking()
            .Where(x => rateIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Status, x.RevisionNumber, IdtraNumber = x.ConfirmedOperationsIdtras, x.IsDeleted })
            .ToDictionaryAsync(x => x.Id, cancellationToken);

        return Results.Ok(new
        {
            totalShown = jobs.Count,
            missingQueuedJobs = notQueued,
            missingQueuedCountShown = notQueued.Count,
            refreshedAtUtc = DateTime.UtcNow,
            worker = workerState.Snapshot(),
            queue = new
            {
                pending = Count("Pending"),
                processing = Count("Processing"),
                retry = Count("Retry"),
                needsAttention = Count("NeedsAttention"),
                completed = Count("Completed"),
                superseded = Count("Superseded")
            },
            issues = jobs.Select(x =>
            {
                currentRates.TryGetValue(x.RateId, out var rate);
                var retryBlockReason = rate is null
                    ? "La tarifa original no existe en Pricing."
                    : rate.IsDeleted
                        ? "La tarifa fue eliminada; no se puede enviar a Dynamics."
                        : rate.Status != RateStatus.AcceptedByClient
                            ? "La tarifa ya no está aceptada por el cliente."
                            : string.IsNullOrWhiteSpace(rate.IdtraNumber)
                                ? "La tarifa no tiene IDTRA asignado."
                                : rate.RevisionNumber != x.RevisionNumber
                                    ? "La incidencia pertenece a una revisión anterior; revisá la versión actual."
                                    : !BindingMatchesPayload(rate.IdtraNumber, x.PayloadJson)
                                        ? "El IDTRA confirmado cambió; conciliá la oferta existente antes de reenviar."
                                        : null;
                return new
                {
                    x.RateId, x.RevisionNumber, x.Status, x.Attempts,
                    rate = SummarizeAcceptedRate(x.PayloadJson),
                    crm = ExtractWrittenQuoteEvidence(x.ResponseJson, x.Status),
                    x.LastError, error = Diagnostic(x.ResponseJson),
                    x.CreatedAtUtc, x.NextAttemptAtUtc, x.CompletedAtUtc,
                    currentRateRevision = rate?.RevisionNumber,
                    currentRateStatus = rate?.Status.ToString(),
                    retryBlockReason,
                    retryableWithoutDuplicateRisk =
                        retryBlockReason is null && CanRetry(x.Status, x.ResponseJson)
                };
            })
        });
    }


    // Search all accepted Pricing rates, not just the first few
    // queue incidents. Explicit user selection is required for any write.
    // No records are created by this read-only discovery operation.
    private static async Task<IResult> SearchEligibleRatesAsync(
        string? search, HttpContext http, ServiceDbContext db, DynamicsOperationsBindingResolver resolver,
        CancellationToken cancellationToken)
    {
        if (!CanInspectQuoteSync(http.User)) return Results.Forbid();
        var text = search?.Trim() ?? "";
        if (text.Length is < 2 or > 100)
            return Results.BadRequest(new {
                code = "dynamics_rate_search_invalid",
                message = "Buscá por QUO, cliente, IDTRA o GUID (2 a 100 caracteres)."
            });

        var normalized = text.ToLowerInvariant();
        var rateGuid = Guid.TryParse(text, out var parsedId) ? parsedId : Guid.Empty;
        // The historical IDTRA is immutable evidence, not the current operational
        // association. An explicit unlink must never fall back to the historical IDTRA.
        // Discovery includes accepted-but-blocked records so an operator can diagnose them.
        var eligible = await db.RateHeaders.AsNoTracking()
            .Where(rate => !rate.IsDeleted &&
                rate.Status == RateStatus.AcceptedByClient &&
                (rate.Id == rateGuid ||
                 (rate.QuoNumber != null && rate.QuoNumber.ToLower().Contains(normalized)) ||
                 rate.RateCode.ToLower().Contains(normalized) ||
                 (rate.RateName != null && rate.RateName.ToLower().Contains(normalized)) ||
                 (rate.ClientName != null && rate.ClientName.ToLower().Contains(normalized)) ||
                 (rate.ConfirmedOperationsIdtras != null && rate.ConfirmedOperationsIdtras.ToLower().Contains(normalized)) ||
                 (rate.OperationalIdtraOverride
                     ? rate.OperationalIdtraNumber != null && rate.OperationalIdtraNumber.ToLower().Contains(normalized)
                     : rate.IdtraNumber != null && rate.IdtraNumber.ToLower().Contains(normalized))))
            .OrderByDescending(rate => rate.Id == rateGuid || rate.QuoNumber == text || rate.RateCode == text)
            .ThenByDescending(rate => rate.ValidFrom)
            .Take(25)
            .Select(rate => new {
                rateId = rate.Id, rate.QuoNumber, rate.RateCode, rate.RateName, rate.ClientName,
                idtraNumber = rate.ConfirmedOperationsIdtras,
                rate.OperationsBindingVersion, rate.ClientAccountId,
                confirmedIdtraNumber = rate.ConfirmedOperationsIdtras,
                historicalIdtraNumber = rate.IdtraNumber,
                rate.OperationalIdtraOverride, rate.OperationalIdtraCaseId,
                rate.RevisionNumber, rate.TotalSaleAmount, rate.CurrencyCode
            })
            .ToListAsync(cancellationToken);
        var ids = eligible.Select(rate => rate.rateId).ToArray();
        var jobs = await db.DynamicsQuoteSyncJobs.AsNoTracking()
            .Where(job => ids.Contains(job.RateId))
            .Select(job => new { job.RateId, job.RevisionNumber,
                job.Status, job.ResponseJson, job.PayloadJson })
            .ToListAsync(cancellationToken);
        var indexed = jobs.ToDictionary(
            job => (job.RateId, job.RevisionNumber),
            job => job);
        // Parallel bounded live verification; projection is only a recovery hint.
        using var concurrency = new SemaphoreSlim(5);
        var results = await Task.WhenAll(eligible.Select(async rate => {
            await concurrency.WaitAsync(cancellationToken);
            try
            {
                var binding = await resolver.ResolveAsync(rate.rateId, rate.ClientAccountId,
                    rate.confirmedIdtraNumber, rate.OperationsBindingVersion, cancellationToken);
                indexed.TryGetValue((rate.rateId, rate.RevisionNumber), out var job);
                var blockReason = binding.BlockReason;
                string? dynamicsIdtraNumber = null;
                var idtra = binding.Idtras;
                if (idtra is not null)
                {
                    try { dynamicsIdtraNumber = IdtraNumberNormalizer.NormalizeCsvOrNull(idtra); }
                    catch (InvalidOperationException ex) { blockReason = ex.Message; }
                }
                if (blockReason is null && job is not null && !BindingMatchesPayload(idtra, job.PayloadJson))
                    blockReason = "El IDTRA confirmado cambió; conciliá la oferta existente antes de reenviar.";
                return new {
                    rate.rateId, rate.QuoNumber, rate.RateCode, rate.RateName, rate.ClientName,
                    idtraNumber = idtra, dynamicsIdtraNumber, confirmedIdtraNumber = idtra, rate.historicalIdtraNumber,
                    rate.OperationalIdtraCaseId, rate.RevisionNumber, rate.TotalSaleAmount, rate.CurrencyCode,
                    jobStatus = job?.Status ?? "NotQueued",
                    bindingVerification = binding.State == "Confirmed" ? "ConfirmedByOperations" : binding.State,
                    publishBlockReason = blockReason,
                    canRetry = blockReason is null && job is not null && CanRetry(job.Status, job.ResponseJson)
                };
            }
            finally { concurrency.Release(); }
        }));
        return Results.Ok(new { results, noPostExecuted = true });
    }

    // Compare immutable job payloads against the live operational identity.
    internal static bool BindingMatchesPayload(string? currentIdtra, string payload)
    {
        if (string.IsNullOrWhiteSpace(currentIdtra)) return false;
        try
        {
            using var json = JsonDocument.Parse(payload);
            return json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("idtraNumber", out var idtra) &&
                idtra.ValueKind == JsonValueKind.String &&
                IdtraNumberNormalizer.Equivalent(idtra.GetString(), currentIdtra);
        }
        catch (JsonException) { return false; }
    }

    internal static string? GetDiscoveryBindingBlockReason(string? idtra, bool operationalOverride)
        => string.IsNullOrWhiteSpace(idtra)
            ? "No se dispone de una vinculación confirmada por Operations; revise la sincronización."
            : operationalOverride
                ? "La vinculación operativa requiere confirmación de Operations antes de publicar."
                : null;

    // These fields come from the immutable accepted snapshot for THIS
    // revision; do not show newer edited commercial details on an old job.
    private static object SummarizeAcceptedRate(string snapshot)
    {
        try
        {
            using var json = JsonDocument.Parse(snapshot);
            var rate = json.RootElement;
            if (rate.ValueKind != JsonValueKind.Object)
                return new { rateCode = (string?)null, clientName = (string?)null,
                    rateName = (string?)null, executiveName = (string?)null,
                    idtraNumber = (string?)null, shipmentMode = (string?)null,
                    incotermName = (string?)null, polName = (string?)null,
                    poeName = (string?)null, podName = (string?)null,
                    totalSaleAmount = (decimal?)null, totalCostAmount = (decimal?)null,
                    totalUtilityAmount = (decimal?)null, currencyCode = (string?)null,
                    currencyName = (string?)null };
            string? Read(string name) =>
                rate.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            decimal? Number(string name) =>
                rate.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.Number &&
                value.TryGetDecimal(out var number) ? number : null;
            return new
            {
                rateCode = Read("rateCode") ?? Read("quoNumber"),
                rateName = Read("rateName"),
                clientName = Read("clientName"),
                executiveName = Read("executiveName"),
                idtraNumber = Read("idtraNumber"),
                shipmentMode = Read("shipmentMode"),
                incotermName = Read("incotermName"),
                polName = Read("polName"),
                poeName = Read("poeName"),
                podName = Read("podName"),
                currencyCode = Read("currencyCode"),
                currencyName = Read("currencyName"),
                totalSaleAmount = Number("totalSaleAmount"),
                totalCostAmount = Number("totalCostAmount"),
                totalUtilityAmount = Number("totalUtilityAmount")
            };
        }
        catch (JsonException)
        {
            return new { error = "accepted_snapshot_invalid" };
        }
    }

    // A Completed job records connector success, NOT proof that the quote
    // and its sales line can still be read from live Dataverse. Never claim
    // live confirmation without the separate read-only verification.
    private static object ExtractWrittenQuoteEvidence(string? json, string jobStatus)
    {
        Guid? quoteId = null;
        Guid? lineId = null;
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var parsed = JsonDocument.Parse(json);
                var root = parsed.RootElement;
                Guid? Read(string name) =>
                    root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty(name, out var raw) &&
                    raw.ValueKind == JsonValueKind.String &&
                    Guid.TryParse(raw.GetString(), out var value) &&
                    value != Guid.Empty ? value : null;
                quoteId = Read("recordId");
                lineId = Read("lineRecordId");
            }
            catch (JsonException) { /* Legacy diagnostics are not write proof. */ }
        }
        return new
        {
            quoteId,
            lineId,
            connectorRecordedSuccess =
                jobStatus == "Completed" && quoteId.HasValue && lineId.HasValue,
            liveDataverseVerified = false,
            verification = quoteId.HasValue
                ? "pending_live_verification" : "no_record_identifiers"
        };
    }

    internal static async Task<IResult> EnqueueAcceptedAsync(
        Guid rateId, HttpContext http, ServiceDbContext db,
        DynamicsOperationsBindingResolver resolver, ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        if (!CanInspectQuoteSync(http.User)) return Results.Forbid();
        var logger = loggerFactory.CreateLogger(nameof(DynamicsQuoteDiagnosticsEndpoints));
        // All writes in this endpoint are to the Pricing queue. It never POSTs
        // to Dynamics. Serialize against acceptance/revision updates by
        // locking the physical rate row inside a local database transaction.
        var stage = "acquire_lock";
        try
        {
            // Resolve the authoritative binding before opening the local transaction.
            // External I/O must not be replayed by the database execution strategy.
            stage = "load_binding_projection";
            var projection = await db.RateHeaders.AsNoTracking().Where(r => r.Id == rateId)
                .Select(r => new { r.ClientAccountId, r.OperationsBindingVersion,
                    r.ConfirmedOperationsIdtras, r.RevisionNumber, r.IsDeleted })
                .SingleOrDefaultAsync(cancellationToken);
            if (projection is null || projection.IsDeleted)
                return Results.NotFound(new { code = "rate_not_found" });

            stage = "resolve_binding";
            var binding = await resolver.ResolveAsync(rateId, projection.ClientAccountId,
                projection.ConfirmedOperationsIdtras, projection.OperationsBindingVersion, cancellationToken);
            if (binding.BlockReason is not null)
                return Results.Json(new { code = "operations_binding_" + binding.State.ToLowerInvariant(),
                    message = binding.BlockReason }, statusCode: binding.State == "Unavailable" ? 503 :
                    binding.State == "Forbidden" ? 403 : 409);

            // Stable identities plus the unique (RateId, RevisionNumber) key
            // make a lost commit acknowledgement safe to retry.
            var jobId = Guid.NewGuid();
            var eventId = Guid.NewGuid();
            var now = DateTime.UtcNow;
            var attempt = 0;
            return await db.Database.CreateExecutionStrategy().ExecuteAsync<IResult>(async () =>
            {
                if (attempt++ > 0)
                {
                    stage = "verify_previous_commit";
                    var committed = await db.DynamicsQuoteSyncJobs.AsNoTracking()
                        .Where(j => j.Id == jobId && j.EventId == eventId && j.RateId == rateId &&
                            j.RevisionNumber == projection.RevisionNumber)
                        .Select(j => j.Status).SingleOrDefaultAsync(cancellationToken);
                    if (committed is not null)
                        return Results.Ok(new { rateId, revisionNumber = projection.RevisionNumber,
                            status = committed, alreadyQueued = true });
                }
                stage = "acquire_lock";
                await using var transaction = await db.Database.BeginTransactionAsync(
                    IsolationLevel.ReadCommitted, cancellationToken);
                await using (var lockCommand = db.Database.GetDbConnection().CreateCommand())
                {
                    lockCommand.Transaction = transaction.GetDbTransaction();
                    lockCommand.CommandText =
                        """SELECT id FROM pricing."RateHeaders" WHERE id = @id FOR UPDATE""";
                    var parameter = lockCommand.CreateParameter();
                    parameter.ParameterName = "@id";
                    parameter.Value = rateId;
                    lockCommand.Parameters.Add(parameter);
                    if (await lockCommand.ExecuteScalarAsync(cancellationToken) is not Guid)
                        return Results.NotFound(new { code = "rate_not_found" });
                }

                stage = "load_rate";
                // Read the locked physical row as JSON. The previous EF projection
                // still failed for legacy rates at load_rate: EF tried to convert
                // columns before the queue could validate the actual snapshot.
                // to_jsonb reads only the requested row without entity hydration
                // and tolerates historical optional column differences.
                string? databaseRow;
                await using (var readCommand = db.Database.GetDbConnection().CreateCommand())
                {
                    readCommand.Transaction = transaction.GetDbTransaction();
                    readCommand.CommandText =
                        """SELECT to_jsonb(r)::text FROM pricing."RateHeaders" r WHERE r.id = @id""";
                    var idParameter = readCommand.CreateParameter();
                    idParameter.ParameterName = "@id";
                    idParameter.Value = rateId;
                    readCommand.Parameters.Add(idParameter);
                    databaseRow = await readCommand.ExecuteScalarAsync(cancellationToken) as string;
                }
                if (databaseRow is null)
                    return Results.NotFound(new { code = "rate_not_found" });

                var rate = DynamicsQuoteEnqueueRateReader.Parse(databaseRow);
                if (rate.Id != rateId || rate.IsDeleted)
                    return Results.NotFound(new { code = "rate_not_found" });
                var identity = await db.RateHeaders.AsNoTracking().Where(r => r.Id == rateId)
                    .Select(r => new { r.ClientAccountId, r.OperationsBindingVersion,
                        r.ConfirmedOperationsIdtras, r.RevisionNumber, r.IsDeleted })
                    .SingleAsync(cancellationToken);
                if (!Equals(identity, projection) || rate.RevisionNumber != projection.RevisionNumber ||
                    !string.Equals(rate.IdtraNumber, projection.ConfirmedOperationsIdtras, StringComparison.Ordinal))
                    return Results.Conflict(new { code = "operations_binding_changed",
                        message = "La vinculación o revisión cambió. Volvé a consultar la tarifa." });
                rate = rate with { IdtraNumber = binding.Idtras };
                if (rate.Status != RateStatus.AcceptedByClient.ToString() ||
                    string.IsNullOrWhiteSpace(rate.IdtraNumber))
                    return Results.Conflict(new
                    {
                        code = "rate_not_ready_for_dynamics",
                        message = "La tarifa debe estar aceptada y tener IDTRA antes de crear la oferta."
                    });
                if (rate.RevisionNumber < 1)
                    return Results.Conflict(new { code = "invalid_rate_revision" });

                stage = "existing_job";
                // All reads in this transaction use the same underlying Npgsql
                // connection and transaction. Do not mix EF LINQ here: production
                // failures moved from load_rate to existing_job after switching the
                // first read to SQL, even though the job table is accessible to the
                // normal queue viewer.
                string? existingStatus;
                await using (var jobCommand = db.Database.GetDbConnection().CreateCommand())
                {
                    jobCommand.Transaction = transaction.GetDbTransaction();
                    jobCommand.CommandText =
                        """
                        SELECT "Status"
                        FROM pricing."DynamicsQuoteSyncJobs"
                        WHERE "RateId" = @rateId AND "RevisionNumber" = @revision
                        LIMIT 1
                        """;
                    var jobRateId = jobCommand.CreateParameter();
                    jobRateId.ParameterName = "@rateId";
                    jobRateId.Value = rate.Id;
                    jobCommand.Parameters.Add(jobRateId);
                    var jobRevision = jobCommand.CreateParameter();
                    jobRevision.ParameterName = "@revision";
                    jobRevision.Value = rate.RevisionNumber;
                    jobCommand.Parameters.Add(jobRevision);
                    existingStatus = await jobCommand.ExecuteScalarAsync(cancellationToken) as string;
                }
                if (existingStatus is not null)
                    return Results.Ok(new
                    {
                        rateId, revisionNumber = rate.RevisionNumber,
                        status = existingStatus, alreadyQueued = true,
                        message = "Ya existe una sincronización para esta revisión. No se duplicó."
                    });

                stage = "load_equipment";
                // A second EF projection can fail on historical records too. Read
                // only the three required physical columns; build the same JSON
                // shape consumed by DynamicsQuotePayloadBuilder.
                string? containersJson;
                await using (var containerCommand = db.Database.GetDbConnection().CreateCommand())
                {
                    containerCommand.Transaction = transaction.GetDbTransaction();
                    containerCommand.CommandText =
                        """
                        SELECT COALESCE(
                            jsonb_agg(jsonb_build_object(
                                'containerTypeName', c.container_type_name,
                                'containerTypeCode', c.container_type_code,
                                'quantity', c.quantity
                            ) ORDER BY c.container_type_code),
                            '[]'::jsonb)::text
                        FROM pricing."RateContainerAllocations" c
                        WHERE c.rate_header_id = @rateId
                        """;
                    var containerRateId = containerCommand.CreateParameter();
                    containerRateId.ParameterName = "@rateId";
                    containerRateId.Value = rateId;
                    containerCommand.Parameters.Add(containerRateId);
                    containersJson = await containerCommand.ExecuteScalarAsync(cancellationToken) as string;
                }

                stage = "snapshot";
                using var containersDocument = JsonDocument.Parse(containersJson ?? "[]");
                var payloadJson = rate.ToPayloadJson(containersDocument.RootElement);

                // The manual command is already audited by its immutable,
                // uniquely keyed durable job. DO NOT invoke PricingAuditService
                // with an artificial RateHeaderUpdated/Before=After event: it
                // adds unrelated outbox writes and can roll back manual enqueues.
                // Atomic PostgreSQL ON CONFLICT also handles any concurrent
                // acceptance-created job without producing a 500 or duplicates.
                stage = "insert_job";
                var inserted = await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    INSERT INTO pricing."DynamicsQuoteSyncJobs"
                        ("Id","EventId","RateId","RevisionNumber","PayloadJson",
                         "Status","Attempts","NextAttemptAtUtc","CreatedAtUtc")
                    VALUES ({jobId},{eventId},{rate.Id},{rate.RevisionNumber},
                            {payloadJson},'Pending',0,{now},{now})
                    ON CONFLICT ("RateId","RevisionNumber") DO NOTHING
                    """, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                if (inserted == 0)
                {
                    // Another acceptance or administrator inserted this revision.
                    // Return its real state; never create a second operation.
                    // The database unique constraint already proved another job
                    // owns this revision. Do not run an EF query after COMMIT merely
                    // to display its status; the queue GET provides its actual state.
                    return Results.Ok(new
                    {
                        rateId, revisionNumber = rate.RevisionNumber,
                        status = "Existing",
                        alreadyQueued = true,
                        message = "Esta revisión ya tiene un trabajo de Dynamics. No se duplicó. Actualizá la cola para consultar el estado."
                    });
                }
                logger.LogInformation(
                    "Manual Dynamics quote enqueue recorded for rate {RateId} revision {Revision} job {JobId}",
                    rateId, rate.RevisionNumber, jobId);
                return Results.Accepted($"/api/pricing/rates/{rateId}/dynamics-sync",
                    new
                    {
                        rateId, revisionNumber = rate.RevisionNumber,
                        status = "Pending", alreadyQueued = false,
                        message = "Trabajo guardado en Pricing. Dynamics aún no ha confirmado la QUO."
                    });
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (InvalidDataException error)
        {
            logger.LogWarning(error,
                "Dynamics enqueue refused invalid rate snapshot for {RateId} at {Stage}",
                rateId, stage);
            return Results.Conflict(new
            {
                code = "dynamics_rate_snapshot_invalid",
                stage,
                message = "La tarifa contiene datos históricos inválidos para sincronizar. Revisá el registro de Pricing; no se creó un trabajo ni se envió una QUO."
            });
        }
        catch (Exception error)
        {
            // The production exception stays in server logs. The operator
            // receives a stage, rate, and trace identifier without SQL or
            // sensitive snapshot contents.
            logger.LogError(error,
                "Dynamics manual enqueue failed at {Stage} for rate {RateId} trace {TraceId}",
                stage, rateId, http.TraceIdentifier);
            return Results.Problem(
                title: "No se pudo encolar la tarifa en Pricing.",
                detail: "La operación no fue confirmada. Revisá el registro del servicio con el identificador de seguimiento.",
                statusCode: StatusCodes.Status503ServiceUnavailable,
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = "dynamics_enqueue_failed",
                    ["stage"] = stage,
                    ["traceId"] = http.TraceIdentifier,
                    // Safe diagnostics: never return SQL, internal connection
                    // strings, stack traces or the immutable quote payload.
                    ["exceptionType"] = error.GetType().Name,
                    ["databaseCode"] = (error as Npgsql.PostgresException)?.SqlState
                });
        }
    }


    private sealed record QuoteReadiness(bool Ready, string Code, string Message,
        string[]? MissingGrants = null);

    private static async Task<QuoteReadiness> CheckQuoteReadinessAsync(
        IHttpClientFactory clients, IConfiguration configuration, CancellationToken ct)
    {
        var apiKey = configuration["DynamicsQuoteSync:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
            return new(false, "DYNAMICS_API_KEY_MISSING",
                "Falta configurar DynamicsQuoteSync__ApiKey en el servicio de Pricing.");

        var url = DynamicsQuoteEndpoint.Template(configuration) + "/write-readiness?connectionCode=principal";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("X-Dhole-Api-Key", apiKey);
            using var response = await clients.CreateClient("DynamicsQuoteSync")
                .SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                // A 429 is a temporary rate limit, never an authorization
                // failure or evidence that the real Pricing key is invalid.
                if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                    return new(false, "DYNAMICS_PREFLIGHT_RATE_LIMITED",
                        "El conector alcanzó temporalmente su límite de solicitudes. No se envió ninguna QUO; repetí la comprobación cuando se libere la ventana.");
                var (code, title) = DynamicsQuoteFailureDiagnostics.ReadProviderError(body);
                return new(false, code ?? "DYNAMICS_PREFLIGHT_HTTP_" + (int)response.StatusCode,
                    title ?? "El conector no autorizó la comprobación de QUO.");
            }
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("ready", out var ready) ||
                ready.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return new(false, "DYNAMICS_PREFLIGHT_INVALID",
                    "El conector no devolvió una confirmación válida de escrituras.");
            var enabled = ready.GetBoolean();
            var codeText = root.TryGetProperty("code", out var value) &&
                value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            // Field names originate from our authenticated connector. Permit
            // only bounded, identifier-like labels; do not surface arbitrary
            // remote text or request contents from an upstream error response.
            var missingGrants = root.TryGetProperty("missingGrants", out var items) &&
                items.ValueKind == JsonValueKind.Array
                ? items.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()!)
                    .Where(item => item.Length is >= 3 and <= 128 &&
                        System.Text.RegularExpressions.Regex.IsMatch(item,
                            @"^[A-Za-z_][A-Za-z0-9_.:|@-]*$"))
                    .Distinct(StringComparer.Ordinal)
                    .Take(30).ToArray()
                : [];
            // Do not copy arbitrary upstream response text into the admin API.
            return new(enabled,
                codeText is "DYNAMICS_QUOTE_WRITES_READY" or "production_writes_not_approved"
                    or "production_quote_writes_not_approved" or "quote_grants_incomplete"
                    ? codeText : "DYNAMICS_PREFLIGHT_UNKNOWN",
                enabled ? "La clave de Pricing tiene permisos verificados para cabecera, vínculos y línea de venta."
                    : codeText == "quote_grants_incomplete"
                        ? missingGrants.Length > 0
                            ? "La clave de Pricing no tiene autorizados estos permisos: " +
                              string.Join(", ", missingGrants.Take(12)) +
                              ". Usá «Autorizar vínculos y venta total» con la clave activa."
                            : "Faltan permisos en la clave activa de Pricing. Usá «Autorizar vínculos y venta total» y volvé a comprobar."
                        : "Producción todavía rechaza las escrituras de QUO. Se requiere autorización del cambio.",
                missingGrants);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return new(false, "DYNAMICS_PREFLIGHT_UNAVAILABLE",
                "No se pudo comprobar la autorización del conector. No se reintentó la tarifa.");
        }
    }

    private static async Task<IResult> GetReadinessAsync(
        HttpContext http, IHttpClientFactory clients, IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        if (!CanInspectQuoteSync(http.User)) return Results.Forbid();
        var check = await CheckQuoteReadinessAsync(clients, configuration, cancellationToken);
        // The opaque CRUD key embeds a public UUID. Returning ONLY this key ID
        // to a Dynamics administrator lets the UI approve grants for the exact
        // integration identity used by Pricing, without revealing the API key.
        string? configuredKeyId = null;
        if (http.User.Claims.Any(c =>
                c.Type is "scope" or "scp" or "scopes" &&
                c.Value.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries)
                    .Contains("dynamics.security.admin", StringComparer.OrdinalIgnoreCase)))
        {
            var secret = configuration["DynamicsQuoteSync:ApiKey"];
            if (secret is { Length: 81 } && secret.StartsWith("dkw1_", StringComparison.Ordinal) &&
                secret[37] == '_' &&
                Guid.TryParseExact(secret.Substring(5, 32), "N", out var id))
                configuredKeyId = id.ToString("D");
        }
        return Results.Ok(new { ready = check.Ready, code = check.Code,
            message = check.Message, missingGrants = check.MissingGrants,
            configuredKeyId, noPostExecuted = true });
    }

    private static async Task<IResult> RetryPreWriteAsync(
        Guid rateId, HttpContext http, ServiceDbContext db,
        IHttpClientFactory clients, IConfiguration configuration, DynamicsOperationsBindingResolver resolver, CancellationToken cancellationToken)
    {
        if (!CanInspectQuoteSync(http.User)) return Results.Forbid();
        var rate = await db.RateHeaders.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Id == rateId)
            .Select(x => new { x.Status, x.RevisionNumber, IdtraNumber = x.ConfirmedOperationsIdtras, x.IsDeleted, x.ClientAccountId, x.OperationsBindingVersion })
            .SingleOrDefaultAsync(cancellationToken);
        if (rate is null)
            return Results.NotFound(new
            {
                code = "rate_not_found",
                message = "La tarifa no existe en la base de Pricing que atiende este reintento."
            });
        if (rate.IsDeleted)
            return Results.Conflict(new
            {
                code = "rate_deleted_cannot_retry",
                message = "La tarifa está eliminada y no se puede sincronizar con Dynamics."
            });
        if (rate.Status != RateStatus.AcceptedByClient)
            return Results.Conflict(new
            {
                code = "rate_no_longer_accepted",
                message = "La tarifa debe permanecer aceptada y tener IDTRA para reintentar."
            });

        var job = await db.DynamicsQuoteSyncJobs.AsNoTracking()
            .Where(x => x.RateId == rateId && x.RevisionNumber == rate.RevisionNumber)
            .SingleOrDefaultAsync(cancellationToken);
        if (job is null)
        {
            var priorRevisions = await db.DynamicsQuoteSyncJobs.AsNoTracking()
                .Where(x => x.RateId == rateId)
                .OrderByDescending(x => x.RevisionNumber)
                .Select(x => x.RevisionNumber)
                .Take(10)
                .ToArrayAsync(cancellationToken);
            return priorRevisions.Length > 0
                ? Results.Conflict(new
                {
                    code = "sync_revision_changed",
                    message = "La incidencia corresponde a otra revisión. No se reintentará una oferta desactualizada.",
                    currentRevision = rate.RevisionNumber,
                    jobRevisions = priorRevisions
                })
                : Results.NotFound(new
                {
                    code = "sync_job_not_found",
                    message = "La tarifa existe, pero no tiene un trabajo de sincronización en Pricing."
                });
        }

        var binding = await resolver.ResolveAsync(rateId, rate.ClientAccountId, rate.IdtraNumber,
            rate.OperationsBindingVersion, cancellationToken);
        if (binding.BlockReason is not null || !BindingMatchesPayload(binding.Idtras, job.PayloadJson))
            return Results.Json(new { code = "operations_binding_requires_reconciliation",
                message = binding.BlockReason ?? "El IDTRA actual no coincide con el trabajo existente." },
                statusCode: binding.State == "Unavailable" ? 503 : binding.State == "Forbidden" ? 403 : 409);

        // Never replay old/uncategorized or post-attempt failures. An HTTP
        // timeout or 409 might have successfully written to Dataverse.
        if (!CanRetry(job.Status, job.ResponseJson))
            return Results.Conflict(new
            {
                code = "sync_reconciliation_required",
                detail = "No se puede garantizar que Dynamics no haya procesado el POST anterior."
            });

        // A successful mapping preview does not imply Dataverse writes are
        // approved. Fail before changing the job so policy-denied retries do
        // not silently bounce back to NeedsAttention with another HTTP 403.
        var readiness = await CheckQuoteReadinessAsync(clients, configuration, cancellationToken);
        if (!readiness.Ready)
            return Results.Conflict(new
            {
                code = "dynamics_quote_writes_not_ready",
                providerCode = readiness.Code,
                message = readiness.Message,
                retryQueued = false
            });

        var changed = await db.DynamicsQuoteSyncJobs
            .Where(x => x.Id == job.Id && x.Status == "NeedsAttention")
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, "Pending")
                .SetProperty(x => x.Attempts, 0)
                .SetProperty(x => x.LastError, (string?)null)
                .SetProperty(x => x.ResponseJson, (string?)null)
                .SetProperty(x => x.NextAttemptAtUtc, DateTime.UtcNow)
                .SetProperty(x => x.LeaseExpiresAtUtc, (DateTime?)null),
                cancellationToken);
        return changed == 1
            ? Results.Accepted($"/api/pricing/rates/{rateId}/dynamics-sync",
                new { rateId, status = "Pending", detail = "Reintento encolado con el mismo identificador." })
            : Results.Conflict(new { code = "sync_status_changed" });
    }

    private sealed record LegacyLinkProof(
        bool Linked, Guid QuoteId, bool CurrentRevisionUnsent, bool NoPostExecuted);

    private static async Task<IResult> ResumeLinkedLegacyAsync(
        Guid rateId, HttpContext http, ServiceDbContext db,
        IHttpClientFactory clients, IConfiguration configuration, DynamicsOperationsBindingResolver resolver, CancellationToken ct)
    {
        if (!CanInspectQuoteSync(http.User)) return Results.Forbid();
        var rate = await db.RateHeaders.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Id == rateId)
            .Select(x => new { x.Status, x.RevisionNumber, IdtraNumber = x.ConfirmedOperationsIdtras, x.IsDeleted, x.ClientAccountId, x.OperationsBindingVersion })
            .SingleOrDefaultAsync(ct);
        if (rate is null || rate.IsDeleted ||
            rate.Status != RateStatus.AcceptedByClient)
            return Results.Conflict(new {
                code = "legacy_quote_rate_not_accepted",
                message = "La tarifa ya no está aceptada y vigente para la revisión actual."
            });
        var job = await db.DynamicsQuoteSyncJobs.AsNoTracking()
            .SingleOrDefaultAsync(x => x.RateId == rateId &&
                x.RevisionNumber == rate.RevisionNumber, ct);
        if (job is null || job.Status != "NeedsAttention")
            return Results.Conflict(new { code = "legacy_quote_job_not_ready" });

        // A different error or an ambiguous downstream write is never
        // transformed into an authorized retry.
        try
        {
            using var diagnostic = JsonDocument.Parse(job.ResponseJson ?? "");
            var root = diagnostic.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("providerCode", out var provider) ||
                provider.GetString() != "legacy_quote_requires_rate_key_linking" ||
                !root.TryGetProperty("stage", out var stage) ||
                stage.GetString() != "execute")
                return Results.Conflict(new { code = "legacy_quote_diagnostic_mismatch" });
        }
        catch (JsonException)
        {
            return Results.Conflict(new { code = "legacy_quote_diagnostic_missing" });
        }

        var ready = await CheckQuoteReadinessAsync(clients, configuration, ct);
        if (!ready.Ready)
            return Results.Conflict(new {
                code = "dynamics_quote_writes_not_ready", providerCode = ready.Code,
                message = ready.Message
            });
        var binding = await resolver.ResolveAsync(rateId, rate.ClientAccountId, rate.IdtraNumber,
            rate.OperationsBindingVersion, ct);
        if (binding.BlockReason is not null || !BindingMatchesPayload(binding.Idtras, job.PayloadJson))
            return Results.Json(new { code = "operations_binding_requires_reconciliation",
                message = binding.BlockReason ?? "El IDTRA actual no coincide con el trabajo existente." },
                statusCode: binding.State == "Unavailable" ? 503 : binding.State == "Forbidden" ? 403 : 409);

        var apiKey = configuration["DynamicsQuoteSync:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
            return Results.Conflict(new { code = "dynamics_api_key_missing" });
        LegacyLinkProof? proof;
        try
        {
            var endpoint = DynamicsQuoteEndpoint.Template(configuration) + "/legacy-link-status";
            var url = endpoint + "?connectionCode=principal&dholeRateId=" +
                Uri.EscapeDataString(rateId.ToString("D")) +
                "&revisionNumber=" + rate.RevisionNumber;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("X-Dhole-Api-Key", apiKey);
            using var response = await clients.CreateClient("DynamicsQuoteSync")
                .SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return Results.Conflict(new {
                    code = "legacy_quote_link_not_verified",
                    message = "El conector no confirmó el vínculo de RateId. No se reenviará la QUO."
                });
            proof = await response.Content.ReadFromJsonAsync<LegacyLinkProof>(
                cancellationToken: ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return Results.Conflict(new { code = "legacy_quote_verification_unavailable" });
        }
        if (proof is not { Linked: true, CurrentRevisionUnsent: true,
            NoPostExecuted: true } || proof.QuoteId == Guid.Empty)
            return Results.Conflict(new {
                code = "legacy_quote_link_not_verified",
                message = "La QUO histórica no está vinculada o la revisión ya registró una escritura. No se reenviará."
            });

        // The previous request was rejected BEFORE reservation. Resume with
        // exactly the original idempotency key and immutable revision.
        var changed = await db.DynamicsQuoteSyncJobs
            .Where(x => x.Id == job.Id && x.Status == "NeedsAttention" &&
                x.RevisionNumber == rate.RevisionNumber &&
                x.ResponseJson == job.ResponseJson)
            .ExecuteUpdateAsync(up => up
                .SetProperty(x => x.Status, "Pending")
                .SetProperty(x => x.Attempts, 0)
                .SetProperty(x => x.LastError, (string?)null)
                .SetProperty(x => x.ResponseJson, (string?)null)
                .SetProperty(x => x.NextAttemptAtUtc, DateTime.UtcNow)
                .SetProperty(x => x.LeaseExpiresAtUtc, (DateTime?)null), ct);
        return changed == 1
            ? Results.Accepted($"/api/pricing/rates/{rateId}/dynamics-sync",
                new { status = "Pending", existingQuoteId = proof.QuoteId,
                    message = "La revisión se reanudó con su misma clave de idempotencia. Se actualizará la QUO existente, sin crear otra." })
            : Results.Conflict(new { code = "legacy_quote_concurrent_change" });
    }

    private sealed record ConfirmedWriteResult(
        bool Confirmed, string? HeaderStatus, string? TotalStatus,
        Guid? QuoteId, Guid? LineId, bool NoPostExecuted,
        bool PartialResumeSafe = false, bool LiveConfirmed = false,
        string? LiveStatus = null, bool ExistingSaleMatches = false,
        Guid? ExistingLineId = null, bool ExistingLineReconciliationSafe = false);

    private static async Task<IResult> ResumePartialAsync(
        Guid rateId, HttpContext http, ServiceDbContext db,
        IHttpClientFactory clients, IConfiguration configuration, DynamicsOperationsBindingResolver resolver, CancellationToken ct)
    {
        if (!CanApproveRecovery(http.User)) return Results.Forbid();
        var adoptSingleUnmanagedLine = http.Request.Path.Value?.EndsWith(
            "/adopt-single-line", StringComparison.Ordinal) == true;
        var rate = await db.RateHeaders.AsNoTracking()
            .Where(x => x.Id == rateId && !x.IsDeleted)
            .Select(x => new { x.Status, x.RevisionNumber, IdtraNumber = x.ConfirmedOperationsIdtras, x.ClientAccountId, x.OperationsBindingVersion })
            .SingleOrDefaultAsync(ct);
        if (rate is null || rate.Status != RateStatus.AcceptedByClient)
            return Results.Conflict(new {
                code = "partial_resume_rate_not_eligible",
                message = "La tarifa ya no está aceptada con IDTRA para su revisión actual."
            });

        var job = await db.DynamicsQuoteSyncJobs.AsNoTracking()
            .SingleOrDefaultAsync(x => x.RateId == rateId &&
                x.RevisionNumber == rate.RevisionNumber, ct);
        if (job is null || job.Status != "NeedsAttention" || job.RecoveryAttempt != 0)
            return Results.Conflict(new {
                code = "partial_resume_job_not_ready",
                message = "La revisión ya cambió, está en curso o usa otra generación de recuperación."
            });

        var binding = await resolver.ResolveAsync(rateId, rate.ClientAccountId, rate.IdtraNumber,
            rate.OperationsBindingVersion, ct);
        if (binding.BlockReason is not null || !BindingMatchesPayload(binding.Idtras, job.PayloadJson))
            return Results.Json(new { code = "operations_binding_requires_reconciliation",
                message = binding.BlockReason ?? "El IDTRA actual no coincide con el trabajo existente." },
                statusCode: binding.State == "Unavailable" ? 503 : binding.State == "Forbidden" ? 403 : 409);

        // Do not turn unrelated HTTP 409 responses into retry authorization.
        try
        {
            using var diagnostic = JsonDocument.Parse(job.ResponseJson ?? "");
            var root = diagnostic.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("providerCode", out var provider) ||
                provider.GetString() != "quote_total_partial_requires_reconciliation" ||
                !root.TryGetProperty("stage", out var stage) ||
                stage.GetString() != "execute")
                return Results.Conflict(new { code = "partial_resume_diagnostic_mismatch" });
        }
        catch (JsonException)
        {
            return Results.Conflict(new { code = "partial_resume_diagnostic_missing" });
        }
        // A dedicated, audited admin action is required. Never upgrade a
        // routine retry into permission to overwrite a manually named line.
        if (adoptSingleUnmanagedLine &&
            job.LastError?.Contains(
                "quote_line_unmanaged_requires_reconciliation",
                StringComparison.Ordinal) != true)
            return Results.Conflict(new {
                code = "partial_resume_adoption_diagnostic_mismatch",
                message = "No hay diagnóstico confirmado de una única línea con nombre distinto. No se alteró Dynamics."
            });

        var apiKey = configuration["DynamicsQuoteSync:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
            return Results.Conflict(new { code = "dynamics_api_key_missing" });

        ConfirmedWriteResult? proof;
        try
        {
            var endpoint =
                DynamicsQuoteEndpoint.Template(configuration) + "/write-result";
            var url = endpoint + "?connectionCode=principal&dholeRateId=" +
                Uri.EscapeDataString(rateId.ToString("D")) +
                "&revisionNumber=" + rate.RevisionNumber.ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("X-Dhole-Api-Key", apiKey);
            using var response = await clients.CreateClient("DynamicsQuoteSync")
                .SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return Results.Conflict(new {
                    code = "partial_resume_ledger_unavailable",
                    message = "No fue posible comprobar ambas operaciones. No se reintentó."
                });
            proof = await response.Content.ReadFromJsonAsync<ConfirmedWriteResult>(
                cancellationToken: ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return Results.Conflict(new { code = "partial_resume_verification_unavailable" });
        }
        if (proof is not {
            PartialResumeSafe: true, NoPostExecuted: true,
            HeaderStatus: "succeeded", TotalStatus: "not_sent",
            QuoteId: Guid quoteId
        } || quoteId == Guid.Empty || proof.LineId is not null)
            return Results.Conflict(new {
                code = "partial_resume_not_safe",
                message = "La cabecera no está confirmada como UPSERT único, o la línea tiene una operación previa. No se creó otra QUO."
            });

        var readiness = await CheckQuoteReadinessAsync(clients, configuration, ct);
        if (!readiness.Ready)
            return Results.Conflict(new {
                code = "dynamics_quote_writes_not_ready",
                providerCode = readiness.Code,
                message = readiness.Message
            });

        // Reuse the immutable payload, revision and ORIGINAL idempotency key.
        // A one-time, server-owned marker records explicit administrative
        // consent to adopt exactly one existing quote line. It is not part of
        // the immutable business payload, nor a new idempotency generation.
        var adoptionMarker = adoptSingleUnmanagedLine
            ? JsonSerializer.Serialize(new {
                adoptSingleUnmanagedLine = true,
                rateId = rateId.ToString("D"),
                revisionNumber = rate.RevisionNumber
              })
            : null;
        var changed = await db.DynamicsQuoteSyncJobs
            .Where(x => x.Id == job.Id && x.Status == "NeedsAttention" &&
                x.RevisionNumber == rate.RevisionNumber && x.RecoveryAttempt == 0 &&
                x.ResponseJson == job.ResponseJson)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, "Pending")
                .SetProperty(x => x.Attempts, 0)
                .SetProperty(x => x.LastError, (string?)null)
                .SetProperty(x => x.ResponseJson, adoptionMarker)
                .SetProperty(x => x.NextAttemptAtUtc, DateTime.UtcNow)
                .SetProperty(x => x.LeaseExpiresAtUtc, (DateTime?)null), ct);
        return changed == 1
            ? Results.Accepted($"/api/pricing/rates/{rateId}/dynamics-sync",
                new { status = "Pending", existingQuoteId = quoteId,
                    message = adoptSingleUnmanagedLine
                        ? "Adopción autorizada: se procesará únicamente la línea existente de la QUO. No se creará otra cabecera."
                        : "Se reanudó la revisión original para completar la línea de venta sobre la QUO existente, sin crear otra cabecera." })
            : Results.Conflict(new { code = "partial_resume_state_changed" });
    }

    internal static bool TrySelectReconciliationRevision(
        int currentRevision, bool explicitRevision, int requestedCount,
        string? requestedRevision, out int targetRevision)
    {
        targetRevision = currentRevision;
        if (currentRevision < 1) return false;
        if (!explicitRevision) return true;
        return requestedCount == 1 &&
            int.TryParse(requestedRevision, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out targetRevision) &&
            targetRevision >= 1 && targetRevision <= currentRevision;
    }

    private static async Task<IResult> ReconcileConfirmedAsync(
        Guid rateId, HttpContext http, ServiceDbContext db,
        IHttpClientFactory clients, IConfiguration configuration, CancellationToken ct)
    {
        if (!CanApproveRecovery(http.User)) return Results.Forbid();
        var path = http.Request.Path.Value ?? "";
        var explicitRevision = path.EndsWith("-revision", StringComparison.Ordinal);
        var reconcileExisting = path.EndsWith("/reconcile-existing", StringComparison.Ordinal) ||
            path.EndsWith("/reconcile-existing-revision", StringComparison.Ordinal);
        var rate = await db.RateHeaders.AsNoTracking()
            .Where(x => x.Id == rateId && !x.IsDeleted)
            .Select(x => new { x.Status, x.RevisionNumber })
            .SingleOrDefaultAsync(ct);
        if (rate is null)
            return Results.Conflict(new { code = "sync_rate_not_eligible" });

        // An explicit historical revision may be reconciled by read-only
        // evidence even when a newer revision is pending commercial approval.
        // This never authorizes a retry or a Dataverse write.
        var requestedRevision = http.Request.Query["revisionNumber"];
        if (!TrySelectReconciliationRevision(rate.RevisionNumber, explicitRevision,
                requestedRevision.Count, requestedRevision.Count == 1 ? requestedRevision[0] : null,
                out var targetRevision))
            return Results.BadRequest(new { code = "invalid_reconciliation_revision" });
        if (targetRevision == rate.RevisionNumber &&
            rate.Status != RateStatus.AcceptedByClient)
            return Results.Conflict(new { code = "sync_rate_not_eligible" });
        var job = await db.DynamicsQuoteSyncJobs.AsNoTracking()
            .Where(x => x.RateId == rateId && x.RevisionNumber == targetRevision)
            .SingleOrDefaultAsync(ct);
        if (job is null) return Results.NotFound(new { code = "sync_job_not_found" });
        if (job.Status == "Completed")
            return Results.Ok(new { status = "Completed", revisionNumber = job.RevisionNumber, alreadyReconciled = true });
        if (job.Status != "NeedsAttention")
            return Results.Conflict(new { code = "sync_job_not_ready_for_reconciliation" });
        // The comparison amount comes exclusively from the persisted immutable
        // Pricing revision, never a browser-supplied value.
        decimal expectedSale;
        try
        {
            using var snapshot = JsonDocument.Parse(job.PayloadJson);
            if (!snapshot.RootElement.TryGetProperty("totalSaleAmount", out var amount) ||
                !amount.TryGetDecimal(out expectedSale) ||
                expectedSale < 0 || expectedSale > 999999999999m)
                return Results.Conflict(new { code = "sync_sale_snapshot_invalid" });
        }
        catch (JsonException)
        {
            return Results.Conflict(new { code = "sync_sale_snapshot_invalid" });
        }
        var apiKey = configuration["DynamicsQuoteSync:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
            return Results.Conflict(new { code = "dynamics_key_missing" });

        // Never trust a browser-submitted CRM record ID. Recheck the two
        // EXACT durable write operations on the connector using Pricing's key.
        var prefix =
            DynamicsQuoteEndpoint.Template(configuration);
        var url = prefix + "/write-result?connectionCode=principal&dholeRateId=" +
            Uri.EscapeDataString(rateId.ToString("D")) +
            "&revisionNumber=" + job.RevisionNumber.ToString(
                System.Globalization.CultureInfo.InvariantCulture) +
            "&expectedSaleAmount=" + Uri.EscapeDataString(expectedSale.ToString(
                System.Globalization.CultureInfo.InvariantCulture));
        ConfirmedWriteResult? confirmation;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("X-Dhole-Api-Key", apiKey);
            using var response = await clients.CreateClient("DynamicsQuoteSync")
                .SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return Results.Conflict(new {
                    code = "sync_reconciliation_ledger_unavailable",
                    message = "No se pudo verificar el registro de idempotencia. No se modificó la tarifa."
                });
            confirmation = await response.Content.ReadFromJsonAsync<ConfirmedWriteResult>(
                cancellationToken: ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return Results.Conflict(new {
                code = "sync_reconciliation_unavailable",
                message = "No se pudo consultar Dynamics. No se modificó la tarifa."
            });
        }
        var ledgerVerified = confirmation is {
            Confirmed: true, LiveConfirmed: true, NoPostExecuted: true,
            HeaderStatus: "succeeded", TotalStatus: "succeeded",
            QuoteId: Guid, LineId: Guid
        };
        // A previously reserved/ambiguous total operation is NEVER retried.
        // The connector may prove the exact one existing Dhole line is the
        // accepted sale, after the write's uncertainty window. This action
        // remains read-only and must be expressly invoked by SecurityAdmin.
        var existingVerified = confirmation is {
            ExistingSaleMatches: true, ExistingLineReconciliationSafe: true,
            NoPostExecuted: true, HeaderStatus: "succeeded",
            QuoteId: Guid, ExistingLineId: Guid
        } && confirmation.TotalStatus is "not_sent" or "reserved" or "ambiguous";
        if (reconcileExisting ? !existingVerified : !ledgerVerified)
            return Results.Conflict(new {
                code = "sync_reconciliation_not_confirmed",
                message = "No se confirmó la cabecera, la única línea y el importe real para esta revisión. No se modificó Dynamics.",
                liveStatus = confirmation?.LiveStatus
            });
        var quoteId = confirmation!.QuoteId!.Value;
        var lineId = (reconcileExisting
            ? confirmation.ExistingLineId : confirmation.LineId)!.Value;
        if (quoteId == Guid.Empty || lineId == Guid.Empty)
            return Results.Conflict(new { code = "sync_reconciliation_missing_record" });

        var now = DateTime.UtcNow;
        var resultJson = JsonSerializer.Serialize(new {
            state = "succeeded", recordId = quoteId, lineRecordId = lineId,
            stage = "completed", reconciledFromLedger = !reconcileExisting,
            reconciledExistingSale = reconcileExisting, noPostExecuted = true
        });
        var affected = await db.DynamicsQuoteSyncJobs
            .Where(x => x.Id == job.Id && x.Status == "NeedsAttention")
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, "Completed")
                .SetProperty(x => x.ResponseJson, resultJson)
                .SetProperty(x => x.LastError, (string?)null)
                .SetProperty(x => x.CompletedAtUtc, now)
                .SetProperty(x => x.LeaseExpiresAtUtc, (DateTime?)null),
                ct);
        return affected == 1
            ? Results.Ok(new {
                status = "Completed", revisionNumber = job.RevisionNumber, quoteId, lineId,
                message = reconcileExisting
                    ? "La única línea existente ya coincide con la venta de la revisión. Conciliada sin escribir en Dynamics."
                    : "QUO y línea de venta conciliadas sin otro POST a Dataverse."
            })
            : Results.Conflict(new { code = "sync_reconciliation_state_changed" });
    }

    // Close only a superseded job whose entire attempted write history is
    // proven to have had no effect. Never call execute, retry or enqueue here.
    internal static bool CanCloseSuperseded(int currentRevision, int targetRevision,
        string currentStatus, string jobStatus, int recoveryAttempt) =>
        targetRevision >= 1 && targetRevision < currentRevision &&
        currentStatus == nameof(RateStatus.AcceptedByClient) &&
        jobStatus == "NeedsAttention" && recoveryAttempt is >= 0 and < 3;

    internal static bool IsNoEffectProof(JsonElement root, int expectedAttempt) =>
        root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty("eligible", out var eligible) && eligible.ValueKind == JsonValueKind.True &&
        root.TryGetProperty("noPostExecuted", out var readOnly) && readOnly.ValueKind == JsonValueKind.True &&
        root.TryGetProperty("nextAttempt", out var attempt) && attempt.ValueKind == JsonValueKind.Number &&
        attempt.TryGetInt32(out var actualAttempt) && actualAttempt == expectedAttempt &&
        root.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String &&
        code.GetString() == "confirmed_header_rejected";

    // Read only the closure authority fields. Historical rows can contain
    // unrelated legacy data that EF cannot materialize; never hydrate it here.
    internal static (int Revision, string Status, bool Deleted, string? Idtra)
        ParseHistoricalClosureRate(string json)
    {
        using var document = JsonDocument.Parse(json);
        var fields = document.RootElement.EnumerateObject().ToDictionary(
            p => new string(p.Name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray()),
            p => p.Value, StringComparer.Ordinal);
        if (!fields.TryGetValue("revisionnumber", out var revision) ||
            !revision.TryGetInt32(out var number) || number < 1 ||
            !fields.TryGetValue("status", out var status) ||
            status.ValueKind != JsonValueKind.String ||
            !fields.TryGetValue("isdeleted", out var deleted) ||
            deleted.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("Invalid historical closure authority.");
        var idtra = fields.TryGetValue("idtranumber", out var value) &&
            value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return (number, status.GetString()!, deleted.GetBoolean(), idtra);
    }

    private sealed record HistoricalClosureJob(Guid Id, string Status, int RecoveryAttempt,
        string? LastError, string? ResponseJson);

    private static async Task<IResult> CloseSupersededAsync(Guid rateId,
        HttpContext http, ServiceDbContext db, IHttpClientFactory clients,
        IConfiguration configuration, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        if (!CanApproveRecovery(http.User)) return Results.Forbid();
        var logger = loggerFactory.CreateLogger(nameof(DynamicsQuoteDiagnosticsEndpoints));
        var stage = "load_rate";
        var connection = db.Database.GetDbConnection();

        async Task<string?> ReadRateAsync(bool lockRow)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = lockRow
                ? """SELECT to_jsonb(r)::text FROM pricing."RateHeaders" r WHERE r.id = @id FOR UPDATE"""
                : """SELECT to_jsonb(r)::text FROM pricing."RateHeaders" r WHERE r.id = @id""";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@id";
            parameter.Value = rateId;
            command.Parameters.Add(parameter);
            return await command.ExecuteScalarAsync(ct) as string;
        }

        async Task<HistoricalClosureJob?> ReadJobAsync(int target, bool lockRow)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = """
                SELECT "Id","Status","RecoveryAttempt","LastError","ResponseJson"
                FROM pricing."DynamicsQuoteSyncJobs"
                WHERE "RateId" = @rateId AND "RevisionNumber" = @revision
                """ + (lockRow ? " FOR UPDATE" : "");
            var rateParameter = command.CreateParameter();
            rateParameter.ParameterName = "@rateId";
            rateParameter.Value = rateId;
            command.Parameters.Add(rateParameter);
            var revisionParameter = command.CreateParameter();
            revisionParameter.ParameterName = "@revision";
            revisionParameter.Value = target;
            command.Parameters.Add(revisionParameter);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;
            var job = new HistoricalClosureJob(reader.GetGuid(0), reader.GetString(1),
                reader.GetInt32(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4));
            if (await reader.ReadAsync(ct))
                throw new InvalidDataException("Duplicate historical synchronization jobs.");
            return job;
        }

        try
        {
            (int Revision, string Status, bool Deleted, string? Idtra) rate;
            HistoricalClosureJob? job;
            int target;
            // Initial inspection uses physical columns without retaining locks
            // or a database connection during the remote ledger request.
            await db.Database.OpenConnectionAsync(ct);
            try
            {
                var rawRate = await ReadRateAsync(false);
                if (rawRate is null) return Results.NotFound(new { code = "rate_not_found" });
                rate = ParseHistoricalClosureRate(rawRate);
                if (rate.Deleted || rate.Status != nameof(RateStatus.AcceptedByClient) ||
                    string.IsNullOrWhiteSpace(rate.Idtra))
                    return Results.Conflict(new { code = "sync_rate_not_eligible" });
                var requested = http.Request.Query["revisionNumber"];
                if (!TrySelectReconciliationRevision(rate.Revision, true, requested.Count,
                    requested.Count == 1 ? requested[0] : null, out target) ||
                    target >= rate.Revision)
                    return Results.BadRequest(new { code = "invalid_historical_revision" });
                stage = "load_job";
                job = await ReadJobAsync(target, false);
                if (job is null) return Results.NotFound(new { code = "sync_job_not_found" });
                if (job.Status == "Superseded")
                    return Results.Ok(new { status = "Superseded", revisionNumber = target,
                        currentRevision = rate.Revision, noPostExecuted = true, alreadyClosed = true });
                if (!CanCloseSuperseded(rate.Revision, target, rate.Status,
                    job.Status, job.RecoveryAttempt))
                    return Results.Conflict(new { code = "historical_job_not_eligible" });
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }

            stage = "verify_ledger";
            var apiKey = configuration["DynamicsQuoteSync:ApiKey"];
            if (string.IsNullOrWhiteSpace(apiKey))
                return Results.Conflict(new { code = "dynamics_key_missing" });
            var attempt = job.RecoveryAttempt + 1;
            // Verify every attempted generation with the existing read-only
            // connector policy; never create, retry or enqueue a Dynamics write.
            var url = DynamicsQuoteEndpoint.Template(configuration) + "/recovery-eligibility?connectionCode=principal" +
                "&dholeRateId=" + rateId.ToString("D") +
                "&revisionNumber=" + target.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                "&nextAttempt=" + attempt.ToString(System.Globalization.CultureInfo.InvariantCulture);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("X-Dhole-Api-Key", apiKey);
                using var response = await clients.CreateClient("DynamicsQuoteSync").SendAsync(request, ct);
                if (!response.IsSuccessStatusCode)
                    return Results.Conflict(new { code = "historical_ledger_unavailable", noPostExecuted = true });
                using var proof = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                if (!IsNoEffectProof(proof.RootElement, attempt))
                    return Results.Conflict(new { code = "historical_no_effect_not_proven", noPostExecuted = true });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                logger.LogWarning(error, "Historical Dynamics ledger unavailable for {RateId} revision {Revision} trace {TraceId}",
                    rateId, target, http.TraceIdentifier);
                return Results.Conflict(new { code = "historical_ledger_unavailable", noPostExecuted = true });
            }

            // Recheck authority and job under row locks after the remote call.
            // A changed revision, job, recovery generation or evidence fails
            // closed. No lock is held while the connector is being queried.
            return await db.Database.CreateExecutionStrategy().ExecuteAsync<IResult>(async () =>
            {
                stage = "lock_rate";
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                var lockedRate = await ReadRateAsync(true);
                if (lockedRate is null || ParseHistoricalClosureRate(lockedRate) != rate)
                    return Results.Conflict(new { code = "historical_job_state_changed", noPostExecuted = true });
                stage = "lock_job";
                var lockedJob = await ReadJobAsync(target, true);
                if (lockedJob is not null && lockedJob.Id == job.Id && lockedJob.Status == "Superseded")
                    return Results.Ok(new { status = "Superseded", revisionNumber = target,
                        currentRevision = rate.Revision, noPostExecuted = true, alreadyClosed = true });
                if (lockedJob != job)
                    return Results.Conflict(new { code = "historical_job_state_changed", noPostExecuted = true });

                var actor = http.User.Claims.FirstOrDefault(c =>
                    c.Type is ClaimTypes.NameIdentifier or "sub")?.Value ?? "dynamics-admin";
                if (actor.Length > 128) actor = actor[..128];
                var now = DateTime.UtcNow;
                var evidence = JsonSerializer.Serialize(new { state = "superseded",
                    stage = "historical_no_effect_confirmed", revisionNumber = target,
                    currentRevision = rate.Revision, recoveryAttempt = job.RecoveryAttempt,
                    verifiedAtUtc = now, actor, noPostExecuted = true,
                    previousError = job.LastError, previousResponse = job.ResponseJson });
                stage = "close_job";
                var affected = await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    UPDATE pricing."DynamicsQuoteSyncJobs"
                    SET "Status" = 'Superseded', "ResponseJson" = {evidence},
                        "LastError" = NULL, "CompletedAtUtc" = {now}, "LeaseExpiresAtUtc" = NULL
                    WHERE "Id" = {job.Id} AND "RateId" = {rateId}
                        AND "RevisionNumber" = {target} AND "Status" = 'NeedsAttention'
                        AND "RecoveryAttempt" = {job.RecoveryAttempt}
                    """, ct);
                if (affected != 1)
                    return Results.Conflict(new { code = "historical_job_state_changed", noPostExecuted = true });
                stage = "commit";
                await transaction.CommitAsync(ct);
                return Results.Ok(new { status = "Superseded", revisionNumber = target,
                    currentRevision = rate.Revision, noPostExecuted = true });
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            logger.LogError(error, "Historical Dynamics closure failed at {Stage} for {RateId} trace {TraceId}",
                stage, rateId, http.TraceIdentifier);
            return Results.Problem(title: "No se confirmó el cierre histórico en Pricing.",
                detail: "Consultá nuevamente la cola antes de repetir la acción. No se envió una QUO a Dynamics.",
                statusCode: StatusCodes.Status503ServiceUnavailable,
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = "historical_closure_failed",
                    ["stage"] = stage,
                    ["traceId"] = http.TraceIdentifier,
                    ["noPostExecuted"] = true
                });
        }
    }

    private static bool CanApproveRecovery(ClaimsPrincipal principal)
    {
        if (principal.Identity?.IsAuthenticated != true) return false;
        return principal.Claims.Where(c => c.Type is "scope" or "scp" or "scopes")
            .SelectMany(c => c.Value.Split([' ', ',', ';'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Any(scope => scope is "dynamics.security.admin" or "dynamics.*" or "*");
    }

    private static async Task<IResult> RecoverRejectedAsync(
        Guid rateId, HttpContext http,
        ServiceDbContext db, IHttpClientFactory clients,
        IConfiguration configuration, DynamicsOperationsBindingResolver resolver, CancellationToken ct)
    {
        if (!CanApproveRecovery(http.User)) return Results.Forbid();
        // The button click is the explicit authorization. The server records
        // a fixed, auditable reason and actor; no free-text or checkbox is
        // required. Ledger and read-only preview still gate every new key.
        var rate = await db.RateHeaders.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.Id == rateId)
            .Select(r => new { r.IsDeleted, r.Status, r.RevisionNumber, IdtraNumber = r.ConfirmedOperationsIdtras, r.ClientAccountId, r.OperationsBindingVersion })
            .SingleOrDefaultAsync(ct);
        if (rate is null || rate.IsDeleted ||
            rate.Status != RateStatus.AcceptedByClient)
            return Results.Conflict(new {
                code = "rate_not_eligible",
                message = "La tarifa debe estar vigente, aceptada y con IDTRA."
            });
        var job = await db.DynamicsQuoteSyncJobs.AsNoTracking()
            .SingleOrDefaultAsync(j => j.RateId == rateId &&
                j.RevisionNumber == rate.RevisionNumber, ct);
        if (job is null || job.Status != "NeedsAttention" ||
            job.RecoveryAttempt >= 3)
            return Results.Conflict(new {
                code = "recovery_job_not_eligible",
                message = "No hay una incidencia recuperable o se alcanzó el límite de 3 recuperaciones."
            });

        var binding = await resolver.ResolveAsync(rateId, rate.ClientAccountId, rate.IdtraNumber,
            rate.OperationsBindingVersion, ct);
        if (binding.BlockReason is not null || !BindingMatchesPayload(binding.Idtras, job.PayloadJson))
            return Results.Json(new { code = "operations_binding_requires_reconciliation",
                message = binding.BlockReason ?? "El IDTRA actual no coincide con el trabajo existente." },
                statusCode: binding.State == "Unavailable" ? 503 : binding.State == "Forbidden" ? 403 : 409);

        var apiKey = configuration["DynamicsQuoteSync:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
            return Results.Conflict(new { code = "dynamics_key_missing" });
        var client = clients.CreateClient("DynamicsQuoteSync");
        var prefix = DynamicsQuoteEndpoint.Template(configuration);
        var nextAttempt = job.RecoveryAttempt + 1;

        // Read-only connector ledger verification, scoped to the active key.
        // Only a confirmed pre-write 4xx rejection or a SecurityAdmin
        // reconciliation proving NO Dataverse effect authorizes a new key.
        // A reserved/ambiguous HTTP 409 alone never grants recovery.
        var ledgerUrl = prefix + "/recovery-eligibility?connectionCode=principal" +
            "&dholeRateId=" + rateId.ToString("D") +
            "&revisionNumber=" + rate.RevisionNumber +
            "&nextAttempt=" + nextAttempt;
        using (var check = new HttpRequestMessage(HttpMethod.Get, ledgerUrl))
        {
            check.Headers.TryAddWithoutValidation("X-Dhole-Api-Key", apiKey);
            using var result = await client.SendAsync(check, ct);
            if (!result.IsSuccessStatusCode)
            {
                // Do not hide the downstream cause as an opaque HTTP 409.
                // Report only the connector's vetted code and status, never
                // raw response payloads, credentials or ledger contents.
                var failure = await result.Content.ReadAsStringAsync(ct);
                var (providerCode, _) =
                    DynamicsQuoteFailureDiagnostics.ReadProviderError(failure);
                return Results.Conflict(new {
                    code = "recovery_ledger_unavailable",
                    providerCode = providerCode ?? "connector_recovery_read_failed",
                    connectorHttpStatus = (int)result.StatusCode,
                    message = providerCode == "quote_write_key_required"
                        ? "El conector no acepta todavía UPSERT para verificar recuperaciones; actualizá Dynamics Connector y volvé a intentar."
                        : providerCode == "crud_key_invalid"
                        ? "La clave activa de Pricing fue rechazada por Dynamics Connector."
                        : "La verificación del historial fue rechazada por Dynamics Connector. Revisá el código y estado del proveedor; no se reenvió la QUO.",
                    noPostExecuted = true
                });
            }
            using var json = JsonDocument.Parse(await result.Content.ReadAsStringAsync(ct));
            if (!json.RootElement.TryGetProperty("eligible", out var eligible) ||
                eligible.ValueKind != JsonValueKind.True ||
                !json.RootElement.TryGetProperty("noPostExecuted", out var readOnly) ||
                readOnly.ValueKind != JsonValueKind.True)
                return Results.Conflict(new {
                    code = "recovery_not_safe",
                    message = "El conector no confirmó rechazo 4xx previo ni conciliación administrativa sin efecto; no se reenvió la QUO."
                });
        }

        // Before reserving a new generation, validate current fields, allowed
        // lookups, text limits and schema; all read-only to Dataverse.
        object payload;
        try
        {
            using var schemaRequest = new HttpRequestMessage(HttpMethod.Get,
                prefix + "/schema?connectionCode=principal");
            schemaRequest.Headers.TryAddWithoutValidation("X-Dhole-Api-Key", apiKey);
            using var schemaResponse = await client.SendAsync(schemaRequest, ct);
            if (!schemaResponse.IsSuccessStatusCode)
                return Results.Conflict(new { code = "recovery_schema_denied" });
            var schema = DynamicsQuotePayloadBuilder.ReadSchema(
                await schemaResponse.Content.ReadAsStringAsync(ct));
            payload = await BuildQuotePayloadForReadOnlyChecksAsync(
                client, apiKey, prefix, job.PayloadJson, schema, configuration, ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            return Results.Conflict(new { code = "recovery_mapping_invalid",
                message = "La plantilla o los IDTRA no pudieron validarse. Corregí el mapeo antes de recuperar." });
        }

        using (var validate = new HttpRequestMessage(HttpMethod.Post,
            prefix + "/validate-lookups"))
        {
            validate.Headers.TryAddWithoutValidation("X-Dhole-Api-Key", apiKey);
            validate.Content = new StringContent(JsonSerializer.Serialize(payload),
                System.Text.Encoding.UTF8, "application/json");
            using var result = await client.SendAsync(validate, ct);
            if (!result.IsSuccessStatusCode)
            {
                var (code, _) = DynamicsQuoteFailureDiagnostics.ReadProviderError(
                    await result.Content.ReadAsStringAsync(ct));
                return Results.Conflict(new { code = code ?? "recovery_lookup_denied",
                    message = "La cabecera no está lista: existe un vínculo faltante o sin permiso. Diagnosticá antes de crear." });
            }
            using var check = JsonDocument.Parse(await result.Content.ReadAsStringAsync(ct));
            if (!check.RootElement.TryGetProperty("noPostExecuted", out var readOnly) ||
                readOnly.ValueKind != JsonValueKind.True)
                return Results.Conflict(new { code = "recovery_validation_unconfirmed",
                    message = "No se confirmó la validación de solo lectura. No se reenvió la QUO." });
        }
        var actor = http.User.Claims.FirstOrDefault(c =>
            c.Type is ClaimTypes.NameIdentifier or "sub")?.Value ?? "dynamics-admin";
        if (actor.Length > 128) actor = actor[..128];
        var changed = await db.DynamicsQuoteSyncJobs.Where(j =>
                j.Id == job.Id && j.Status == "NeedsAttention" &&
                j.RecoveryAttempt == job.RecoveryAttempt)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(j => j.RecoveryAttempt, nextAttempt)
                .SetProperty(j => j.RecoveryReason,
                    "Recuperación administrativa: cabecera rechazada con 4xx " +
                    "o conciliada como no aplicada, sin línea enviada; " +
                    "historial y mapeo validados.")
                .SetProperty(j => j.RecoveryApprovedBy, actor)
                .SetProperty(j => j.RecoveryApprovedAtUtc, DateTime.UtcNow)
                .SetProperty(j => j.Status, "Pending")
                .SetProperty(j => j.Attempts, 0)
                .SetProperty(j => j.LastError, (string?)null)
                .SetProperty(j => j.ResponseJson, (string?)null)
                .SetProperty(j => j.NextAttemptAtUtc, DateTime.UtcNow)
                .SetProperty(j => j.LeaseExpiresAtUtc, (DateTime?)null), ct);
        return changed == 1
            ? Results.Accepted($"/api/pricing/rates/{rateId}/dynamics-sync",
                new { status = "Pending", recoveryAttempt = nextAttempt,
                    detail = "Reenvío seguro autorizado; el worker procesa la QUO en su siguiente ciclo (1 segundo). Nueva clave -r" +
                        nextAttempt + ". El POST de esta solicitud no escribe directamente en Dataverse." })
            : Results.Conflict(new { code = "recovery_concurrent_change" });
    }

    private static async Task<IResult> ValidateAsync(
        Guid rateId, HttpContext http, ServiceDbContext db, IHttpClientFactory clients,
        IConfiguration configuration, DynamicsOperationsBindingResolver resolver, CancellationToken cancellationToken)
    {
        if (!CanInspectQuoteSync(http.User)) return Results.Forbid();
        var job = await db.DynamicsQuoteSyncJobs.AsNoTracking()
            .Where(x => x.RateId == rateId)
            .OrderByDescending(x => x.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
        if (job is null) return Results.NotFound(new { code = "sync_job_not_found" });

        var identity = await db.RateHeaders.AsNoTracking().Where(r => r.Id == rateId && !r.IsDeleted)
            .Select(r => new { r.ClientAccountId, r.ConfirmedOperationsIdtras, r.OperationsBindingVersion })
            .SingleOrDefaultAsync(cancellationToken);
        if (identity is null) return Results.NotFound(new { code = "rate_not_found" });
        var binding = await resolver.ResolveAsync(rateId, identity.ClientAccountId, identity.ConfirmedOperationsIdtras,
            identity.OperationsBindingVersion, cancellationToken);
        if (binding.BlockReason is not null || !BindingMatchesPayload(binding.Idtras, job.PayloadJson))
            return Results.Ok(new { valid = false, stage = "operations_binding",
                code = "operations_binding_requires_reconciliation",
                message = binding.BlockReason ?? "El IDTRA actual no coincide con el trabajo existente.", noPostExecuted = true });

        var apiKey = configuration["DynamicsQuoteSync:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
            return Results.Ok(new
            {
                valid = false, stage = "configuration",
                code = "DYNAMICS_API_KEY_MISSING",
                message = "La clave API no está configurada en Pricing."
            });

        var url = DynamicsQuoteEndpoint.Template(configuration) + "/schema?connectionCode=principal";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("X-Dhole-Api-Key", apiKey);
            using var response = await clients.CreateClient("DynamicsQuoteSync")
                .SendAsync(request, cancellationToken);
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var (providerCode, providerTitle) =
                    DynamicsQuoteFailureDiagnostics.ReadProviderError(text);
                return Results.Ok(new
                {
                    valid = false, stage = "schema", code = providerCode ?? "DYNAMICS_SCHEMA_HTTP_ERROR",
                    httpStatus = (int)response.StatusCode,
                    message = providerTitle ?? "No fue posible consultar el esquema activo."
                });
            }
            var schema = DynamicsQuotePayloadBuilder.ReadSchema(text);
            var body = await BuildQuotePayloadForReadOnlyChecksAsync(
                clients.CreateClient("DynamicsQuoteSync"), apiKey,
                DynamicsQuoteEndpoint.Template(configuration),
                job.PayloadJson, schema, configuration, cancellationToken);
            // Validate each exact-name lookup using the same active
            // template and approved read grants as execute-with-total.
            // This POST is a READ-ONLY preview: no quote is created.
            using var lookupRequest = new HttpRequestMessage(HttpMethod.Post,
                DynamicsQuoteEndpoint.Template(configuration) + "/validate-lookups")
            {
                Content = new StringContent(JsonSerializer.Serialize(body),
                    System.Text.Encoding.UTF8, "application/json")
            };
            lookupRequest.Headers.TryAddWithoutValidation("X-Dhole-Api-Key", apiKey);
            using var lookupResult = await clients.CreateClient("DynamicsQuoteSync")
                .SendAsync(lookupRequest, cancellationToken);
            var lookupJson = await lookupResult.Content.ReadAsStringAsync(cancellationToken);
            if (!lookupResult.IsSuccessStatusCode)
            {
                var (providerCode, _) =
                    DynamicsQuoteFailureDiagnostics.ReadProviderError(lookupJson);
                // Only schema identifiers are shown. Never return actual
                // customer names, IDTRA values, or raw upstream bodies.
                string? searchInput = null;
                string? searchField = null;
                if (lookupJson.Length <= 8192)
                {
                    using var detail = JsonDocument.Parse(lookupJson);
                    static string? Field(JsonElement x, string name) =>
                        x.ValueKind == JsonValueKind.Object &&
                        x.TryGetProperty(name, out var value) &&
                        value.ValueKind == JsonValueKind.String &&
                        System.Text.RegularExpressions.Regex.IsMatch(
                            value.GetString() ?? "", @"^[A-Za-z][A-Za-z0-9_]{0,79}$")
                            ? value.GetString() : null;
                    searchInput = Field(detail.RootElement, "lookupInput");
                    searchField = Field(detail.RootElement, "lookupSearchField");
                }
                return Results.Ok(new
                {
                    valid = false, stage = "lookup",
                    code = providerCode ?? "DYNAMICS_LOOKUP_VALIDATION_FAILED",
                    httpStatus = (int)lookupResult.StatusCode,
                    lookupInput = searchInput, lookupSearchField = searchField,
                    message = providerCode == "lookup_name_not_found"
                        ? "No existe un registro relacionado con el valor exacto enviado por Dhole. Revisá el campo de búsqueda indicado y el valor correspondiente en Dynamics."
                        : providerCode == "lookup_name_ambiguous"
                        ? "La búsqueda devolvió varios registros. Debe existir un único registro coincidente."
                        : providerCode == "quote_customer_required"
                        ? "El conector está usando una versión anterior que todavía exige customerid. Actualizá el conector para enviar QUO sin cliente; no se realizó ningún POST."
                        : providerCode is "client_denied" or "lookup_target_denied" or
                          "lookup_name_field_not_authorized" or "lookup_target_fields_denied"
                        ? "La clave de Pricing no puede consultar una relación requerida. Autorizá la lectura de Cuenta, IDTRA y divisa con «Autorizar vínculos y venta total» para la clave realmente configurada en Pricing. Volvé a diagnosticar antes de recuperar; esta consulta no crea QUO."
                        : "No se pudieron comprobar los vínculos de la oferta en Dynamics.",
                    noPostExecuted = true
                });
            }
            using var previewResult = JsonDocument.Parse(lookupJson);
            var verifiedReadOnly = previewResult.RootElement.ValueKind == JsonValueKind.Object &&
                previewResult.RootElement.TryGetProperty("noPostExecuted", out var proof) &&
                proof.ValueKind == JsonValueKind.True;
            return Results.Ok(new
            {
                valid = verifiedReadOnly, stage = "lookup",
                code = verifiedReadOnly ? "DYNAMICS_LOOKUPS_VALID" :
                    "DYNAMICS_PREVIEW_NOT_VERIFIED",
                schemaVersion = schema.Version,
                customerRequired = false,
                message = verifiedReadOnly
                    ? "IDTRA, divisa, vínculos permitidos y límites de texto verificados sin enviar cliente ni crear QUO."
                    : "El conector no confirmó la validación de solo lectura.",
                noPostExecuted = verifiedReadOnly
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            var (error, diagnostic) = DynamicsQuoteFailureDiagnostics.Format(
                "mapping", ex, false);
            return Results.Ok(new
            {
                valid = false, stage = "mapping",
                code = JsonDocument.Parse(diagnostic).RootElement.GetProperty("code").GetString(),
                message = error,
                noPostExecuted = true
            });
        }
    }

    /// <summary>
    /// READ-ONLY validation and administrative recovery must use precisely the
    /// same ISO/Dataverse currency resolution as DynamicsQuoteDeliveryWorker.
    /// The old preview omitted currencyId, making legitimate recovery fail
    /// before any customer validation could be completed.
    /// </summary>
    private static async Task<object> BuildQuotePayloadForReadOnlyChecksAsync(
        HttpClient client, string apiKey, string prefix, string snapshot,
        DynamicsCrudSchema schema, IConfiguration configuration, CancellationToken ct)
    {
        var iso = DynamicsQuoteCurrency.ResolveIso(snapshot);
        using var request = new HttpRequestMessage(HttpMethod.Get,
            prefix + "/resolve-currency?connectionCode=principal&currencyCode=" + iso);
        request.Headers.TryAddWithoutValidation("X-Dhole-Api-Key", apiKey);
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var (code, _) = DynamicsQuoteFailureDiagnostics.ReadProviderError(
                await response.Content.ReadAsStringAsync(ct));
            throw new InvalidOperationException(
                "Dynamics currency resolution rejected: " + (code ?? "currency_lookup_unavailable"));
        }
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = document.RootElement;
        if (!root.TryGetProperty("noPostExecuted", out var noWrite) ||
            noWrite.ValueKind != JsonValueKind.True ||
            !root.TryGetProperty("currencyCode", out var actualIso) ||
            actualIso.ValueKind != JsonValueKind.String ||
            actualIso.GetString() != iso ||
            !root.TryGetProperty("currencyId", out var actualId) ||
            actualId.ValueKind != JsonValueKind.String ||
            !Guid.TryParse(actualId.GetString(), out var id) || id == Guid.Empty)
            throw new InvalidOperationException("Currency validation did not return a verified Dataverse GUID.");
        using var original = JsonDocument.Parse(snapshot);
        var sourceCode = original.RootElement.TryGetProperty("currencyCode", out var field) &&
            field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        DynamicsQuoteCurrency.VerifyResolvedIdentity(sourceCode, iso, id);
        var normalized = DynamicsQuoteCurrency.NormalizeSnapshot(snapshot, iso);
        return DynamicsQuotePayloadBuilder.Build(normalized, schema, configuration, id);
    }

    private static bool CanInspectQuoteSync(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true) return false;
        var scopes = user.Claims
            .Where(claim => claim.Type.Equals("scope", StringComparison.OrdinalIgnoreCase) ||
                            claim.Type.Equals("scp", StringComparison.OrdinalIgnoreCase) ||
                            claim.Type.Equals("scopes", StringComparison.OrdinalIgnoreCase))
            .SelectMany(claim => claim.Value.Split([' ', ',', ';'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return scopes.Contains(PricingConstants.Scopes.RateApproveLowMargin) ||
               scopes.Contains("dynamics.admin") ||
               scopes.Contains("dynamics.security.admin") ||
               scopes.Contains("dynamics.*") ||
               scopes.Contains("pricing.*") ||
               scopes.Contains("*");
    }

    private static bool CanRetry(string status, string? diagnosticJson)
    {
        if (status != "NeedsAttention") return false;
        // Historical text-limit HTTP 422 is a proven pre-header validation
        // rejection, even when the old worker incorrectly set postAttempted.
        if (DynamicsQuoteFailureDiagnostics.IsKnownLegacyTextPreflight(diagnosticJson) ||
            DynamicsQuoteFailureDiagnostics.IsKnownLegacyReadGrantPreflight(diagnosticJson))
            return true;
        try
        {
            using var doc = JsonDocument.Parse(diagnosticJson ?? "{}");
            var root = doc.RootElement;
            return root.TryGetProperty("postAttempted", out var posted) &&
                posted.ValueKind == JsonValueKind.False &&
                root.TryGetProperty("stage", out var stage) &&
                stage.ValueKind == JsonValueKind.String &&
                (stage.GetString() is "schema" or "mapping" ||
                 stage.GetString() == "execute" &&
                 root.TryGetProperty("providerCode", out var provider) &&
                 DynamicsQuoteFailureDiagnostics.IsConfirmedPreWriteFailure(
                     provider.GetString()));
        }
        catch (JsonException) { return false; }
    }

    private static JsonElement? Diagnostic(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var parsed = JsonDocument.Parse(json);
            var root = parsed.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                   root.TryGetProperty("code", out _) ? root.Clone() : null;
        }
        catch (JsonException) { return null; }
    }
}
