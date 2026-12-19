using System.Data;
using System.Text.Json;
using CustomCodeFramework.Messaging.Outbox;
using Dhole.Pricing.Application.Abstractions.Messaging;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Api.Services;

// Durable acceptance intent is created in the commercial acceptance transaction.
// Only a live Operations binding plus the ordered Redis projection authorizes mail.
public sealed class ConfirmedOpeningNotificationWorker(
    IServiceScopeFactory scopes, ILogger<ConfirmedOpeningNotificationWorker> logger) : BackgroundService
{
    public const string EventName = "pricing.opening.notification.prepare.v1";
    private sealed record Intent(Guid RateId, int Revision, Guid? ActorId, string? Observations, string? ExistingIdtras);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<ServiceDbContext>();
                var ids = await db.OutboxMessages.AsNoTracking()
                    .Where(x => x.EventName == EventName && x.Status == OutboxMessageStatus.Pending)
                    .OrderBy(x => x.RetryCount).ThenBy(x => x.CreatedAtUtc)
                    .Select(x => x.Id).Take(50).ToArrayAsync(ct);
                foreach (var id in ids)
                {
                    try { await ProcessAsync(id, ct); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { logger.LogError(ex, "Could not process opening notification intent {Id}", id); }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { logger.LogError(ex, "Opening notification reconciliation failed"); }
            await Task.Delay(TimeSpan.FromMinutes(1), ct);
        }
    }

    internal static bool IsReady(DynamicsOperationsBindingResolver.Result binding, string? projection, string? expected)
    {
        if (binding.Idtras is null || !string.Equals(binding.Idtras, projection, StringComparison.Ordinal) ||
            binding.Links.Any(l => l.CaseId == Guid.Empty || l.TeamEmails is not { Length: > 0 } ||
                string.IsNullOrWhiteSpace(l.Team) || l.OpenedAtUtc is null))
            return false;
        if (string.IsNullOrWhiteSpace(expected)) return true;
        try
        {
            return Dhole.Pricing.Domain.Rates.IdtraNumberNormalizer.Parse(expected).ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals(Dhole.Pricing.Domain.Rates.IdtraNumberNormalizer.Parse(binding.Idtras));
        }
        catch (InvalidOperationException) { return false; }
    }

    private async Task ProcessAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ServiceDbContext>();
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var job = (await db.OutboxMessages.FromSqlInterpolated(
                $"SELECT * FROM pricing.outbox_messages WHERE id = {id} FOR UPDATE").ToListAsync(ct)).SingleOrDefault();
            if (job is null || job.Status != OutboxMessageStatus.Pending) return;
            var intent = JsonSerializer.Deserialize<Intent>(job.PayloadJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new InvalidOperationException("Invalid opening notification intent.");
            await db.Database.SqlQueryRaw<Guid>("SELECT id AS \"Value\" FROM pricing.\"RateHeaders\" WHERE id = {0} FOR UPDATE", intent.RateId).ToArrayAsync(ct);
            var rate = await db.RateHeaders.AsNoTracking().SingleOrDefaultAsync(r => r.Id == intent.RateId && !r.IsDeleted, ct);
            if (rate is null || rate.Status != RateStatus.AcceptedByClient || rate.RevisionNumber != intent.Revision)
            {
                job.Status = OutboxMessageStatus.Processed;
                job.ErrorMessage = "Acceptance superseded or no longer valid; no notification sent.";
            }
            else
            {
                var binding = await services.GetRequiredService<DynamicsOperationsBindingResolver>()
                    .ResolveAsync(rate.Id, rate.ClientAccountId, rate.ConfirmedOperationsIdtras, rate.OperationsBindingVersion, ct, true);
                var ready = IsReady(binding, rate.ConfirmedOperationsIdtras, intent.ExistingIdtras);
                var result = ready;
                if (ready)
                    foreach (var link in binding.Links)
                    {
                        var mail = await services.GetRequiredService<AcceptedRateOpeningsNotificationService>()
                            .QueueDetailedAsync(rate.Id, RateAcceptanceActor.Pricing, ct, intent.Observations,
                                confirmed: link, acceptedActorId: intent.ActorId,
                                reusedExisting: !string.IsNullOrWhiteSpace(intent.ExistingIdtras));
                        if (!mail.Queued) { result = false; break; }
                    }
                if (result)
                {
                    job.Status = OutboxMessageStatus.Processed;
                    job.ErrorMessage = null;
                }
                else
                {
                    job.RetryCount++;
                    job.ErrorMessage = "Waiting for confirmed binding, team or commercial documents.";
                    // After a sustained failure, alert the internal team; never request manual IDTRA creation.
                    // Keep the intent pending so a subsequently successful opening can still notify.
                    if (job.RetryCount == 60)
                    {
                        var quo = rate.QuoNumber ?? rate.RateCode;
                        await services.GetRequiredService<IIntegrationEventOutboxWriter>().WriteAsync(
                            "notifications.notification.requested", "notifications.notification.requested",
                            new { notificationType = "pricing.rate.accepted.opening-error", channel = "Email",
                                entityType = "RateHeader", entityId = rate.Id.ToString(),
                                subject = $"ALERTA - Error de apertura automática - {quo} - {rate.ClientName}",
                                body = $"No se confirmó la apertura o su notificación tras los reintentos. Revisar el seguimiento interno de {System.Net.WebUtility.HtmlEncode(quo)}.",
                                recipients = new[] { new { address = "pricingcf@castrofallas.com" } },
                                payload = new { rateId = rate.Id, quo, revisionNumber = rate.RevisionNumber }, maxAttempts = 5 },
                            $"opening-alert:{rate.Id:N}:r{rate.RevisionNumber}", ct);
                    }
                }
            }
            if (job.Status == OutboxMessageStatus.Processed) job.ProcessedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        });
    }
}
