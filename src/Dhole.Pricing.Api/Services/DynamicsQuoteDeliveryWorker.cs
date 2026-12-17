using Dhole.Pricing.Domain.Rates;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Api.Services;

/// <summary>
/// Claims accepted-rate revisions atomically, then calls the narrowly scoped Dhole
/// Dynamics template with one stable idempotency key per acceptance. No API key or
/// Dataverse write is placed in a Pricing request, audit event, or source file.
/// </summary>
public sealed class DynamicsQuoteDeliveryWorker(
    IServiceScopeFactory scopes, IHttpClientFactory clients,
    IConfiguration configuration, DynamicsQuoteWorkerState workerState,
    ILogger<DynamicsQuoteDeliveryWorker> logger)
    : BackgroundService
{
    private const int MaxAttempts = 10;
    private string Url => DynamicsQuoteEndpoint.Template(configuration);
    // Readiness blocks QUO creation when Dynamics permissions are incomplete.
    // Recheck quickly during a block; use a longer interval when healthy.
    private static readonly TimeSpan HealthyReadinessInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BlockedReadinessInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // A missing secret must preserve queued approvals instead of issuing
        // unauthenticated requests or accidentally creating malformed Quotes.
        if (!configuration.GetValue("DynamicsQuoteSync:Enabled", true))
        {
            workerState.Report(false, "DYNAMICS_SYNC_DISABLED");
            logger.LogInformation("Dynamics quote delivery disabled in pricing-api.");
            return;
        }
        var apiKey = configuration["DynamicsQuoteSync:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            workerState.Report(false, "DYNAMICS_API_KEY_MISSING");
            logger.LogWarning("Dynamics quote synchronization is awaiting its backend API key.");
            return;
        }

        try
        {
            _ = Url;
        }
        catch (InvalidOperationException)
        {
            workerState.Report(false, "DYNAMICS_ENDPOINT_INVALID");
            logger.LogError("Dynamics quote delivery cannot start in pricing-api: invalid configured endpoint.");
            return;
        }
        logger.LogInformation("Dynamics quote delivery started in pricing-api; checking the environment-local connector.");
        await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        // Repair only historic failures that explicitly prove no POST was
        // attempted. Legacy unclassified failures remain untouched.
        try
        {
            await using var retryScope = scopes.CreateAsyncScope();
            var retryDb = retryScope.ServiceProvider.GetRequiredService<ServiceDbContext>();
            await retryDb.Database.ExecuteSqlRawAsync(
                """
                UPDATE pricing."DynamicsQuoteSyncJobs"
                   SET "Status" = 'Retry',
                       "NextAttemptAtUtc" = now(),
                       "LastError" = NULL
                 WHERE "Status" = 'NeedsAttention'
                   AND "LastError" LIKE '%Published CRUD template is missing msdyn_invoicesetuptotals%'
                   AND "ResponseJson"::jsonb->>'postAttempted' = 'false'
                """, stoppingToken);
            // Recover currency-label failures automatically ONLY when the old
            // diagnostic proves no Dataverse POST occurred. Do not touch
            // partial, ambiguous, completed or unclassified operations.
            // Keep the existing job, revision and idempotency identity.
            var recovered = await retryDb.Database.ExecuteSqlRawAsync(
                """
                UPDATE pricing."DynamicsQuoteSyncJobs" j
                   SET "Status" = 'Retry',
                       "NextAttemptAtUtc" = now(),
                       "LastError" = NULL,
                       "LeaseExpiresAtUtc" = NULL
                 WHERE j."Status" = 'NeedsAttention'
                   AND j."ResponseJson" IS NOT NULL
                   AND j."ResponseJson"::jsonb->>'stage' = 'schema'
                   AND j."ResponseJson"::jsonb->>'code' = 'DYNAMICS_SCHEMA_INVALID'
                   AND j."ResponseJson"::jsonb->>'postAttempted' = 'false'
                   AND j."LastError" LIKE '%The quote ISO currency must be USD or CRC%'
                   AND EXISTS (
                       SELECT 1 FROM pricing."RateHeaders" r
                        WHERE r.id = j."RateId"
                          AND r.revision_number = j."RevisionNumber"
                          AND r.status = 'AcceptedByClient'
                          AND r.is_deleted = false
                          AND NULLIF(btrim(r.confirmed_operations_idtras), '') IS NOT NULL
                   )
                """, stoppingToken);
            if (recovered > 0)
                logger.LogInformation(
                    "Resumed {Count} confirmed pre-write Dynamics currency failures with original idempotency keys.",
                    recovered);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Could not enqueue previously diagnosed pre-write failures: {ErrorType}.",
                ex.GetType().Name);
        }
        var quoteWritesReady = false;
        var lastReadinessCode = "";
        var nextReadinessCheckUtc = DateTime.MinValue;
        var nextHeartbeatLogUtc = DateTime.MinValue;
        workerState.Report(false, "DYNAMICS_WORKER_STARTING");
        while (!stoppingToken.IsCancellationRequested)
        {
            workerState.Heartbeat();
            // Keep approved acceptance jobs queued without consuming attempts
            // while the connector is still in production read-only mode.
            if (DateTime.UtcNow >= nextReadinessCheckUtc)
            {
                var probe = await ProbeWriteReadinessAsync(apiKey, stoppingToken);
                var becameReady = probe.Ready && !quoteWritesReady;
                quoteWritesReady = probe.Ready;
                workerState.Report(probe.Ready, probe.Code);
                nextReadinessCheckUtc = DateTime.UtcNow.Add(quoteWritesReady
                    ? HealthyReadinessInterval : BlockedReadinessInterval);
                if (lastReadinessCode != probe.Code)
                {
                    if (quoteWritesReady)
                        logger.LogInformation("Dynamics quote queue resumed: connector writes are ready.");
                    else
                        logger.LogWarning("Dynamics quote queue paused. Reason: {Code}. No quote was sent.", probe.Code);
                    lastReadinessCode = probe.Code;
                }
                if (becameReady)
                {
                    try { await RecoverAuthorizationFailuresAsync(stoppingToken); }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        logger.LogWarning("Dynamics authorization recovery failed ({Type}).", ex.GetType().Name);
                    }
                }
            }
            try
            {
                // Drain ready jobs back-to-back. Every job is atomically
                // claimed with FOR UPDATE SKIP LOCKED and keeps the same
                // idempotency key: this does not create duplicate Quotes.
                if (quoteWritesReady)
                {
                    var processed = await ProcessNextAsync(apiKey, stoppingToken);
                    // A successful database claim check clears a previous iteration error.
                    workerState.Report(true, "DYNAMICS_QUOTE_WRITES_READY");
                    if (DateTime.UtcNow >= nextHeartbeatLogUtc)
                    {
                        logger.LogInformation("Dynamics quote delivery heartbeat in pricing-api: ready; database claim check completed.");
                        nextHeartbeatLogUtc = DateTime.UtcNow.AddMinutes(1);
                    }
                    if (processed) continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                workerState.Report(false, "DYNAMICS_WORKER_ITERATION_FAILED");
                logger.LogError("Dynamics quote worker iteration failed ({Type}).",
                    ex.GetType().Name);
            }
            if (!quoteWritesReady && DateTime.UtcNow >= nextHeartbeatLogUtc)
            {
                logger.LogInformation("Dynamics quote delivery heartbeat in pricing-api: paused ({Code}).", lastReadinessCode);
                nextHeartbeatLogUtc = DateTime.UtcNow.AddMinutes(1);
            }
            try { await Task.Delay(Poll, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    // Only proven GET failures are automatically recovered. Never reset the
    // attempts, recovery generation or idempotency identity of a job.
    private async Task RecoverAuthorizationFailuresAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ServiceDbContext>();
        var recovered = await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE pricing."DynamicsQuoteSyncJobs" j
               SET "Status" = 'Retry',
                   "NextAttemptAtUtc" = now(),
                   "LeaseExpiresAtUtc" = NULL
             WHERE j."Status" = 'NeedsAttention'
               AND j."Attempts" < 10
               AND j."RecoveryAttempt" = 0
               AND j."ResponseJson" IS NOT NULL
               AND CASE WHEN j."ResponseJson" IS JSON OBJECT THEN
                   j."ResponseJson"::jsonb->>'stage' IN ('schema', 'currency')
                   AND j."ResponseJson"::jsonb->'postAttempted' = 'false'::jsonb
                   AND j."ResponseJson"::jsonb->>'httpStatus' IN ('401', '403')
                   AND j."ResponseJson"::jsonb->>'providerCode' IN ('integration_key_invalid', 'crud_key_invalid')
                   ELSE false END
               AND EXISTS (
                   SELECT 1 FROM pricing."RateHeaders" r
                    WHERE r.id = j."RateId"
                      AND r.revision_number = j."RevisionNumber"
                      AND r.status = 'AcceptedByClient'
                      AND r.is_deleted = false
                      AND NULLIF(btrim(r.confirmed_operations_idtras), '') IS NOT NULL
               )
               AND NOT EXISTS (
                   SELECT 1 FROM pricing."DynamicsQuoteSyncJobs" newer
                    WHERE newer."RateId" = j."RateId"
                      AND newer."RevisionNumber" > j."RevisionNumber"
               )
            """, ct);
        if (recovered > 0)
            logger.LogInformation("Dynamics resumed {Count} confirmed pre-write authorization failures; original job identities preserved.", recovered);
    }

    private async Task<(bool Ready, string Code)> ProbeWriteReadinessAsync(string apiKey, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                Url + "/write-readiness?connectionCode=principal");
            request.Headers.TryAddWithoutValidation("X-Dhole-Api-Key", apiKey);
            using var response = await clients.CreateClient("DynamicsQuoteSync")
                .SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                var providerBody = await response.Content.ReadAsStringAsync(ct);
                var (code, _) = DynamicsQuoteFailureDiagnostics.ReadProviderError(providerBody);
                return (false, SafeReadinessCode(code,
                    "DYNAMICS_PREFLIGHT_HTTP_" + (int)response.StatusCode));
            }
            using var body = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync(ct));
            var root = body.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("ready", out var value) ||
                value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return (false, "DYNAMICS_PREFLIGHT_INVALID");

            var ready = value.GetBoolean();
            var codeText = root.TryGetProperty("code", out var codeElement) &&
                codeElement.ValueKind == JsonValueKind.String
                ? codeElement.GetString() : null;
            return (ready, SafeReadinessCode(codeText,
                ready ? "DYNAMICS_QUOTE_WRITES_READY" : "DYNAMICS_PREFLIGHT_BLOCKED"));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // Failed health checks must not dispatch writes. Never expose
            // secrets, tokens, or raw connector response bodies in queue data.
            return (false, "DYNAMICS_PREFLIGHT_UNAVAILABLE");
        }
    }

    private static string SafeReadinessCode(string? code, string fallback) =>
        !string.IsNullOrWhiteSpace(code) && code.Length <= 80 &&
        code.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-')
            ? code : fallback;

    private async Task<bool> ProcessNextAsync(string apiKey, CancellationToken ct)
    {
        Guid? jobId = null;
        await using (var claimScope = scopes.CreateAsyncScope())
        {
            var db = claimScope.ServiceProvider.GetRequiredService<ServiceDbContext>();
            await db.Database.ExecuteSqlRawAsync(
                """
                UPDATE pricing."DynamicsQuoteSyncJobs"
                   SET "Status" = 'NeedsAttention',
                       "LastError" = 'Previous delivery timed out after maximum attempts.',
                       "LeaseExpiresAtUtc" = NULL
                 WHERE "Status" = 'Processing' AND "Attempts" >= 10
                   AND "LeaseExpiresAtUtc" < now()
                """, ct);
            // A delayed historical retry must never overwrite a revision that
            // has already started delivery. Preserve the old response/ledger
            // evidence for explicit reconciliation; do not claim success or
            // that any earlier attempt had no remote effect.
            await db.Database.ExecuteSqlRawAsync(
                """
                UPDATE pricing."DynamicsQuoteSyncJobs" AS stale
                   SET "Status" = 'NeedsAttention',
                       "LastError" = left('Historical revision blocked: a newer revision has started delivery. ' ||
                           COALESCE(stale."LastError", ''), 500),
                       "LeaseExpiresAtUtc" = NULL
                 WHERE (stale."Status" IN ('Pending','Retry')
                         OR (stale."Status" = 'Processing' AND stale."LeaseExpiresAtUtc" < now()))
                   AND EXISTS (
                       SELECT 1 FROM pricing."DynamicsQuoteSyncJobs" AS newer
                        WHERE newer."RateId" = stale."RateId"
                          AND newer."RevisionNumber" > stale."RevisionNumber"
                          AND (newer."Attempts" > 0 OR newer."RecoveryAttempt" > 0
                               OR newer."Status" IN ('Processing','Completed')))
                """, ct);
            await db.Database.OpenConnectionAsync(ct);
            try
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText =
                    """
                    UPDATE pricing."DynamicsQuoteSyncJobs"
                       SET "Status" = 'Processing',
                           "Attempts" = "Attempts" + 1,
                           "LeaseExpiresAtUtc" = now() + interval '3 minutes'
                     WHERE "Id" = (
                         SELECT candidate."Id" FROM pricing."DynamicsQuoteSyncJobs" AS candidate
                          WHERE ((candidate."Status" IN ('Pending','Retry')
                                  AND candidate."NextAttemptAtUtc" <= now())
                              OR (candidate."Status" = 'Processing'
                                  AND candidate."LeaseExpiresAtUtc" < now()))
                            AND candidate."Attempts" < 10
                            -- Earlier active revisions must finish or enter
                            -- explicit attention before a later revision sends.
                            AND NOT EXISTS (
                                SELECT 1 FROM pricing."DynamicsQuoteSyncJobs" AS older
                                 WHERE older."RateId" = candidate."RateId"
                                   AND older."RevisionNumber" < candidate."RevisionNumber"
                                   AND older."Status" IN ('Pending','Retry','Processing'))
                            -- Repeat the stale guard at claim time: another
                            -- worker may have advanced after the quarantine scan.
                            AND NOT EXISTS (
                                SELECT 1 FROM pricing."DynamicsQuoteSyncJobs" AS newer
                                 WHERE newer."RateId" = candidate."RateId"
                                   AND newer."RevisionNumber" > candidate."RevisionNumber"
                                   AND (newer."Attempts" > 0 OR newer."RecoveryAttempt" > 0
                                        OR newer."Status" IN ('Processing','Completed')))
                          ORDER BY candidate."CreatedAtUtc", candidate."RevisionNumber", candidate."Id"
                          LIMIT 1 FOR UPDATE OF candidate SKIP LOCKED
                     )
                    RETURNING "Id"
                    """;
                jobId = await command.ExecuteScalarAsync(ct) is Guid id ? id : null;
            }
            finally { await db.Database.CloseConnectionAsync(); }
        }

        if (jobId is null) return false;
        await using var scope = scopes.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ServiceDbContext>();
        var job = await dbContext.DynamicsQuoteSyncJobs
            .SingleAsync(x => x.Id == jobId, ct);
        // Only a trusted administrative action can approve adoption.
        var adoptSingleUnmanagedLine = IsAuthorizedSingleLineAdoption(
            job.ResponseJson, job.RateId, job.RevisionNumber);

        var stage = "schema";
        var postAttempted = false;
        HttpStatusCode? httpStatus = null;
        string? providerCode = null;
        string? providerTitle = null;
        string? providerLookupInput = null;
        string? providerLookupSearchField = null;
        try
        {
            var client = clients.CreateClient("DynamicsQuoteSync");
            using var schemaRequest = new HttpRequestMessage(HttpMethod.Get,
                Url + "/schema?connectionCode=principal");
            schemaRequest.Headers.TryAddWithoutValidation("X-Dhole-Api-Key", apiKey);
            using var schemaResponse = await client.SendAsync(schemaRequest, ct);
            if (!schemaResponse.IsSuccessStatusCode)
            {
                httpStatus = schemaResponse.StatusCode;
                (providerCode, providerTitle) = DynamicsQuoteFailureDiagnostics.ReadProviderError(
                    await schemaResponse.Content.ReadAsStringAsync(ct));
                throw new DeliveryException(
                    "Schema request HTTP " + (int)schemaResponse.StatusCode,
                    Transient(schemaResponse.StatusCode));
            }
            var schemaText = await schemaResponse.Content.ReadAsStringAsync(ct);
            var schema = DynamicsQuotePayloadBuilder.ReadSchema(schemaText);
            // A CREATE template cannot modify a previously issued Quote.
            // Never create a second Dataverse quote for a newer Pricing revision.
            // The administrator must publish UPSERT with the approved RateId
            // alternate key; execute-with-total will then update its sales line.
            if (schema.Operation == "create" &&
                await dbContext.DynamicsQuoteSyncJobs.AsNoTracking().AnyAsync(previous =>
                    previous.RateId == job.RateId &&
                    previous.RevisionNumber < job.RevisionNumber, ct))
                throw new InvalidOperationException(
                    "A previous revision was queued for this RateId. Publish crear_oferta as UPSERT with cr933_dholerateid and reconcile the existing Quote before synchronizing this revision.");
            using var source = JsonDocument.Parse(job.PayloadJson);
            if (!source.RootElement.TryGetProperty("totalSaleAmount", out var saleElement) ||
                !saleElement.TryGetDecimal(out var totalSaleAmount) || totalSaleAmount < 0 ||
                !source.RootElement.TryGetProperty("totalCostAmount", out var costElement) ||
                !costElement.TryGetDecimal(out var totalCostAmount) || totalCostAmount < 0)
                throw new InvalidOperationException("Rate snapshot has no valid Pricing sale or supplier cost.");

            // The tenant default currency can be CRC even when the Pricing
            // quote is USD. Resolve ISO -> actual Dataverse GUID on every
            // attempt, with the same active integration key (read-only).
            // Currency is a required field of the trusted Pricing integration,
            // independent of the editable crear_oferta mapping list.
            stage = "currency";
            // Pricing keeps catalog codes (CUR-...), whereas Dataverse
            // requires ISO 4217. Use the approved human-readable currency
            // name as a fallback; refuse unknown or conflicting currencies.
            var iso = DynamicsQuoteCurrency.ResolveIso(job.PayloadJson);
            var originalCurrencyCode =
                source.RootElement.TryGetProperty("currencyCode", out var currency) &&
                currency.ValueKind == JsonValueKind.String
                    ? currency.GetString() : null;
            var outboundSnapshot = DynamicsQuoteCurrency.NormalizeSnapshot(job.PayloadJson, iso);
            using var currencyRequest = new HttpRequestMessage(HttpMethod.Get,
                Url + "/resolve-currency?connectionCode=principal&currencyCode=" + iso);
            currencyRequest.Headers.TryAddWithoutValidation("X-Dhole-Api-Key", apiKey);
            using var currencyResponse = await client.SendAsync(currencyRequest, ct);
            if (!currencyResponse.IsSuccessStatusCode)
            {
                httpStatus = currencyResponse.StatusCode;
                (providerCode, providerTitle) = DynamicsQuoteFailureDiagnostics.ReadProviderError(
                    await currencyResponse.Content.ReadAsStringAsync(ct));
                throw new DeliveryException(
                    "ISO currency lookup HTTP " + (int)currencyResponse.StatusCode,
                    Transient(currencyResponse.StatusCode));
            }
            using var resolvedCurrency = JsonDocument.Parse(
                await currencyResponse.Content.ReadAsStringAsync(ct));
            if (!resolvedCurrency.RootElement.TryGetProperty("noPostExecuted", out var noWrite) ||
                noWrite.ValueKind != JsonValueKind.True ||
                !resolvedCurrency.RootElement.TryGetProperty("currencyCode", out var resolvedIso) ||
                resolvedIso.GetString() != iso ||
                !resolvedCurrency.RootElement.TryGetProperty("currencyId", out var resolvedId) ||
                !Guid.TryParse(resolvedId.GetString(), out var currencyId) ||
                currencyId == Guid.Empty)
                throw new InvalidOperationException("Dynamics ISO currency lookup returned an invalid GUID.");
            DynamicsQuoteCurrency.VerifyResolvedIdentity(originalCurrencyCode, iso, currencyId);
            stage = "mapping";
            var body = DynamicsQuotePayloadBuilder.Build(outboundSnapshot, schema, configuration, currencyId, job.RateId);

            // Two separately idempotent Dataverse writes: create Quote header
            // and create its one write-in quotedetail for the standard totalamount.
            // Never send the sale amount as a directly writable totalamount.
            var inputJson = JsonSerializer.SerializeToElement(body, Json)
                .GetProperty("inputs");
            var payload = new
            {
                connectionCode = "principal",
                dholeRateId = job.RateId,
                totalSaleAmount,
                totalCostAmount,
                currencyCode = iso,
                currencyId,
                inputs = inputJson,
                adoptSingleUnmanagedLine
            };
            stage = "execute";

            using var execute = new HttpRequestMessage(HttpMethod.Post,
                Url + "/execute-with-total")
            {
                Content = JsonContent.Create(payload, options: Json)
            };
            execute.Headers.TryAddWithoutValidation("X-Dhole-Api-Key", apiKey);
            execute.Headers.TryAddWithoutValidation("Idempotency-Key",
                "dhole-pricing-quote-" + job.RateId.ToString("N") + "-v" + job.RevisionNumber +
                (job.RecoveryAttempt > 0 ? "-r" + job.RecoveryAttempt : ""));
            // A stored job is an immutable commercial snapshot, not authority
            // to send an obsolete IDTRA after Operations has changed the link.
            stage = "operations_binding";
            var identity = await dbContext.RateHeaders.AsNoTracking()
                .Where(r => r.Id == job.RateId && !r.IsDeleted &&
                    r.Status == Dhole.Pricing.Domain.Rates.Enums.RateStatus.AcceptedByClient)
                .Select(r => new { r.ClientAccountId, r.ConfirmedOperationsIdtras, r.OperationsBindingVersion })
                .SingleOrDefaultAsync(ct);
            if (identity is null) throw new DeliveryException("Pricing rate no longer accepted.", false);
            var binding = await new DynamicsOperationsBindingResolver(clients, configuration)
                .ResolveAsync(job.RateId, identity.ClientAccountId, identity.ConfirmedOperationsIdtras,
                    identity.OperationsBindingVersion, ct);
            if (binding.BlockReason is not null)
                throw new DeliveryException(binding.BlockReason, binding.State is "Unavailable" or "Pending");
            var snapshotBinding = source.RootElement.TryGetProperty("idtraNumber", out var snapshotIdtra) &&
                snapshotIdtra.ValueKind == JsonValueKind.String ? snapshotIdtra.GetString() : null;
            if (!IdtraNumberNormalizer.Equivalent(binding.Idtras, snapshotBinding))
                throw new DeliveryException("Operations binding changed; reconcile the existing Dynamics job before sending.", false);
            stage = "execute";
            postAttempted = true;
            using var result = await client.SendAsync(execute, ct);
            if (!result.IsSuccessStatusCode)
            {
                httpStatus = result.StatusCode;
                var providerResponse = await result.Content.ReadAsStringAsync(ct);
                (providerCode, providerTitle) =
                    DynamicsQuoteFailureDiagnostics.ReadProviderError(providerResponse);
                (providerLookupInput, providerLookupSearchField) =
                    DynamicsQuoteFailureDiagnostics.ReadProviderLookup(providerResponse);
                // The connector explicitly guarantees these failures are
                // BEFORE header creation. Safe to retry after fixing grants;
                // a failure after header creation has a distinct reconciliation code.
                if (DynamicsQuoteFailureDiagnostics.IsConfirmedPreWriteFailure(providerCode))
                    postAttempted = false;
                throw new DeliveryException(
                    "Template execution HTTP " + (int)result.StatusCode,
                    // An ambiguous/409 response may mean the write was applied remotely.
                    // Never generate a new idempotency key.
                    Transient(result.StatusCode) && result.StatusCode != HttpStatusCode.Conflict);
            }
            var response = await result.Content.ReadAsStringAsync(ct);
            using var parsed = JsonDocument.Parse(response);
            if (parsed.RootElement.TryGetProperty("state", out var state) &&
                state.GetString() == "succeeded")
            {
                job.Status = "Completed";
                job.ResponseJson = response.Length > 2000 ? response[..2000] : response;
                job.LastError = null;
                job.CompletedAtUtc = DateTime.UtcNow;
                job.LeaseExpiresAtUtc = null;
                await dbContext.SaveChangesAsync(ct);
                logger.LogInformation(
                    "Dynamics quote synchronized for Pricing rate {RateId} revision {Revision}.",
                    job.RateId, job.RevisionNumber);
                return true;
            }
            throw new DeliveryException("Dynamics did not confirm a succeeded write.", false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            var retryable = ex is HttpRequestException or TaskCanceledException ||
                ex is DeliveryException { CanRetry: true };
            job.Status = retryable && job.Attempts < MaxAttempts ? "Retry" : "NeedsAttention";
            var (error, diagnostic) = DynamicsQuoteFailureDiagnostics.Format(
                stage, ex, postAttempted, httpStatus, providerCode, providerTitle,
                providerLookupInput, providerLookupSearchField);
            job.LastError = error;
            job.ResponseJson = diagnostic;
            job.LeaseExpiresAtUtc = null;
            job.NextAttemptAtUtc = DateTime.UtcNow.AddSeconds(
                Math.Min(3600, Math.Pow(2, Math.Min(job.Attempts, 10)) * 10));
            await dbContext.SaveChangesAsync(ct);
            logger.LogWarning(
                "Dynamics quote {RateId} revision {Revision}: {Status}, attempt {Attempt}, stage {Stage}, HTTP {HttpStatus}, code {ErrorCode}, postAttempted {PostAttempted}; {Error}.",
                job.RateId, job.RevisionNumber, job.Status, job.Attempts, stage,
                (int?)httpStatus, providerCode, postAttempted, job.LastError);
        }
        // The claimed job was handled (success or persisted failure);
        // check the next queued job immediately instead of sleeping.
        return true;
    }

    private static bool Transient(HttpStatusCode code) =>
        code == HttpStatusCode.TooManyRequests || (int)code >= 500;

    public static bool IsAuthorizedSingleLineAdoption(
        string? jobDiagnosticJson, Guid rateId, int revision)
    {
        if (string.IsNullOrWhiteSpace(jobDiagnosticJson) ||
            rateId == Guid.Empty || revision < 1) return false;
        try
        {
            using var document = JsonDocument.Parse(jobDiagnosticJson);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("adoptSingleUnmanagedLine", out var approved) &&
                approved.ValueKind == JsonValueKind.True &&
                root.TryGetProperty("rateId", out var authorizedRate) &&
                authorizedRate.ValueKind == JsonValueKind.String &&
                Guid.TryParse(authorizedRate.GetString(), out var authorizedId) &&
                authorizedId == rateId &&
                root.TryGetProperty("revisionNumber", out var authorizedRevision) &&
                authorizedRevision.ValueKind == JsonValueKind.Number &&
                authorizedRevision.TryGetInt32(out var number) && number == revision;
        }
        catch (JsonException) { return false; }
    }

    private sealed class DeliveryException(string message, bool canRetry)
        : Exception(message)
    {
        public bool CanRetry { get; } = canRetry;
    }
}
