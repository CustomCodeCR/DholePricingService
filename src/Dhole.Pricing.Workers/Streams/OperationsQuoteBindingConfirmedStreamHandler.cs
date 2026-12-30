using Dhole.Pricing.Infrastructure.Crm;
using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using CustomCodeFramework.Redis.Streams.Abstractions;
using CustomCodeFramework.Redis.Streams.Messages;
using Dhole.Pricing.Application.Abstractions.Auditing;
using Dhole.Pricing.Application.Abstractions.Cache;
using Dhole.Pricing.Application.Auditing;
using Dhole.Pricing.Domain.Rates;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Persistence.Auditing;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Worker.Streams;

/// <summary>Operations owns the binding; the ordered projection and first delivery job
/// are persisted atomically. Previous delivery attempts are never overwritten.</summary>
internal sealed class OperationsQuoteBindingConfirmedStreamHandler(
    ServiceDbContext db, IPricingAuditService audit, IRateHeaderCacheService cache,
    ILogger<OperationsQuoteBindingConfirmedStreamHandler> logger, OperationsAccountIdentityClient crm) : IRedisStreamMessageHandler
{
    public string MessageType => "operations.quote-binding.confirmed.v1";
    private sealed record Link(Guid CaseId, string Idtra);
    private sealed record Snapshot(Guid RateId, Guid CompanyId, Guid AccountId, Guid ActorId,
        long Version, bool Complete, bool AllowAutoEnqueue, Link[] Links, bool Individual = false);

    public async Task HandleAsync(RedisStreamEnvelope envelope, CancellationToken cancellationToken = default)
    {
        var input = PricingExtractionStreamPayloadReader.Read<Snapshot>(envelope);
        if (input.RateId == Guid.Empty || input.AccountId == Guid.Empty || input.CompanyId == Guid.Empty ||
            input.ActorId == Guid.Empty || input.Version <= 0 || input.Links is null ||
            input.Links.Any(l => l.CaseId == Guid.Empty || string.IsNullOrWhiteSpace(l.Idtra)))
            throw new InvalidOperationException("Invalid Operations binding confirmation.");
        // Preserve Operations' exact identifiers; only the Dynamics payload builder canonicalizes.
        var ids = input.Links.Length > 0
            ? string.Join(", ", input.Links.Select(l => l.Idtra.Trim()))
            : null;
        if (ids is not null && IdtraNumberNormalizer.Parse(ids).Length != input.Links.Length)
            throw new InvalidOperationException("Operations binding contains duplicate or invalid IDTRA identities.");
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await db.Database.SqlQueryRaw<Guid>("SELECT id AS \"Value\" FROM pricing.\"RateHeaders\" WHERE id = {0} FOR UPDATE", input.RateId).ToArrayAsync(cancellationToken);
            var rate = await db.RateHeaders.Include(x => x.RateContainers).Include(x => x.RateDetails)
                .Include(x => x.RateServices).AsSplitQuery().SingleOrDefaultAsync(x => x.Id == input.RateId && !x.IsDeleted, cancellationToken);
            if (rate is null)
                throw new InvalidOperationException("Operations binding does not match a Pricing quote.");
            if (input.Individual || rate.ClientAccountId != input.AccountId)
            {
                var pricing = await crm.ResolveAsync(rate.ClientAccountId, rate.ClientLeadId, cancellationToken);
                var operations = rate.ClientAccountId == input.AccountId && !rate.ClientLeadId.HasValue
                    ? pricing : await crm.ResolveAsync(input.AccountId, null, cancellationToken);
                if (!pricing.Available || !operations.Available)
                    throw new HttpRequestException("CRM identity resolution is temporarily unavailable.");
                if (pricing.Reason is not null || operations.Reason is not null || pricing.AccountId != operations.AccountId)
                    throw new InvalidOperationException("Operations binding does not match canonical Pricing identity.");
            }
            var before = PricingAuditSnapshots.From(rate);
            var confirmedIds = ids;
            // A delayed old snapshot must not restore a just-replaced/unlinked override.
            if (!input.Individual && rate.OperationalIdtraOverride && (input.Links.Length != (rate.OperationalIdtraCaseId.HasValue ? 1 : 0) ||
                input.Links.Any(l => l.CaseId != rate.OperationalIdtraCaseId)))
                confirmedIds = null;
            if (!rate.ApplyConfirmedOperationsBinding(input.Version, confirmedIds, input.ActorId, input.Individual))
            { await tx.CommitAsync(cancellationToken); return; }
            var after = PricingAuditSnapshots.From(rate);
            await audit.PublishAsync(new PricingAuditEvent(
                EventType: PricingAuditEventTypes.RateHeaderUpdated, Action: PricingAuditActions.Updated,
                EntityType: PricingAuditEntityTypes.RateHeader, EntityId: rate.Id,
                ActorUserId: input.ActorId, Before: before, After: after,
                Payload: new { Source = MessageType, input.Version, input.Complete, rate.ConfirmedOperationsIdtras }), cancellationToken);
            // Only a pristine, never claimed job can be corrected in place.
            // A completed/attempted job retains its payload, ledger key and evidence;
            // a changed binding then requires a separately reconciled UPSERT.
            if (!input.Individual && input.Complete && confirmedIds is not null && rate.Status == RateStatus.AcceptedByClient)
            {
                var pristine = await db.DynamicsQuoteSyncJobs.AsNoTracking().SingleOrDefaultAsync(
                    j => j.RateId == rate.Id && j.RevisionNumber == rate.RevisionNumber &&
                         j.Status == "Pending" && j.Attempts == 0 && j.RecoveryAttempt == 0, cancellationToken);
                if (pristine is not null)
                {
                    var payload = JsonNode.Parse(pristine.PayloadJson)!.AsObject();
                    payload["idtraNumber"] = confirmedIds;
                    var updatedPayload = payload.ToJsonString();
                    await db.DynamicsQuoteSyncJobs.Where(j => j.Id == pristine.Id &&
                        j.Status == "Pending" && j.Attempts == 0 && j.RecoveryAttempt == 0)
                        .ExecuteUpdateAsync(set => set.SetProperty(j => j.PayloadJson, updatedPayload), cancellationToken);
                }
            }
            if (!input.Individual && input.AllowAutoEnqueue && confirmedIds is not null && rate.Status == RateStatus.AcceptedByClient &&
                !await db.DynamicsQuoteSyncJobs.AnyAsync(j => j.RateId == rate.Id, cancellationToken))
            {
                var payload = JsonSerializer.SerializeToNode(after, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
                payload["idtraNumber"] = confirmedIds;
                db.DynamicsQuoteSyncJobs.Add(new DynamicsQuoteSyncJob {
                    Id = Guid.NewGuid(), EventId = Guid.NewGuid(), RateId = rate.Id,
                    RevisionNumber = rate.RevisionNumber, PayloadJson = payload.ToJsonString(), Status = "Pending",
                    CreatedAtUtc = DateTime.UtcNow, NextAttemptAtUtc = DateTime.UtcNow
                });
            }
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        });
        try { await cache.RemoveRateHeaderCacheAsync(input.RateId, cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Confirmed binding cache refresh will retry through realtime."); }
    }
}
