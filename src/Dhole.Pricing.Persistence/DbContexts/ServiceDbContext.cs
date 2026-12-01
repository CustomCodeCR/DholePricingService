using System.Text.Json;
using CustomCodeFramework.Core.Domain.Entities;
using CustomCodeFramework.Messaging.Inbox;
using CustomCodeFramework.Messaging.Outbox;
using CustomCodeFramework.Postgres.EntityFramework.Configurations;
using CustomCodeFramework.Postgres.EntityFramework.DbContexts;
using Dhole.Pricing.Domain.Competitors.Entities;
using Dhole.Pricing.Domain.Costs.Entities;
using Dhole.Pricing.Domain.Imports.Entities;
using Dhole.Pricing.Domain.MarketPricing.Entities;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Persistence.Auditing;
using Dhole.Pricing.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Dhole.Pricing.Persistence.DbContexts;

public sealed class ServiceDbContext(
    DbContextOptions<ServiceDbContext> options,
    IConfiguration? realtimeConfiguration = null)
    : AppDbContextBase(options)
{
    private const string SourceService = "DholePricingService";

    public DbSet<CompetitorAnalysisDocument> CompetitorAnalysisDocuments => Set<CompetitorAnalysisDocument>();

    public DbSet<CompetitorTariff> CompetitorTariffs => Set<CompetitorTariff>();

    public DbSet<CompetitorTariffImportPayload> CompetitorTariffImportPayloads => Set<CompetitorTariffImportPayload>();

    public DbSet<CompetitorRateObservation> CompetitorRateObservations => Set<CompetitorRateObservation>();

    public DbSet<PricingMarketDecision> PricingMarketDecisions => Set<PricingMarketDecision>();

    public DbSet<PricingMarketDecisionObservation> PricingMarketDecisionObservations =>
        Set<PricingMarketDecisionObservation>();

    public DbSet<AutoPricingProfile> AutoPricingProfiles => Set<AutoPricingProfile>();

    public DbSet<ChargePricingRule> ChargePricingRules => Set<ChargePricingRule>();

    public DbSet<Cost> Costs => Set<Cost>();
    public DbSet<CostIncoterm> CostIncoterms => Set<CostIncoterm>();

    public DbSet<ImportFclRates> ImportFclRates => Set<ImportFclRates>();

    public DbSet<ManualImportExtractionJob> ManualImportExtractionJobs => Set<ManualImportExtractionJob>();

    public DbSet<PricingImportFromExtractionJob> PricingImportFromExtractionJobs =>
        Set<PricingImportFromExtractionJob>();

    public DbSet<RateHeader> RateHeaders => Set<RateHeader>();

    public DbSet<RateDetail> RateDetails => Set<RateDetail>();

    public DbSet<RateContainerAllocation> RateContainerAllocations => Set<RateContainerAllocation>();

    public DbSet<RateTermItem> RateTermItems => Set<RateTermItem>();

    public DbSet<RateRequest> RateRequests => Set<RateRequest>();

    public DbSet<PricingOperationsReviewRequest> OperationsReviewRequests => Set<PricingOperationsReviewRequest>();

    public DbSet<RateComparison> RateComparisons => Set<RateComparison>();

    public DbSet<RateComparisonDetail> RateComparisonDetails => Set<RateComparisonDetail>();

    public DbSet<DynamicsQuoteSyncJob> DynamicsQuoteSyncJobs => Set<DynamicsQuoteSyncJob>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        // Keep linked request labels consistent in the SAME SaveChanges transaction
        // as changes to the quotation. Historical payloads are never rewritten.
        await SynchronizeLinkedRequestIdentitiesAsync(cancellationToken);
        AddRealtimeRateInvalidations();
        AddAnalyticsChanges();
        AddDomainEventsToOutbox();
        return await base.SaveChangesAsync(cancellationToken);
    }

    public override int SaveChanges()
    {
        SynchronizeLinkedRequestIdentities();
        AddRealtimeRateInvalidations();
        AddAnalyticsChanges();
        AddDomainEventsToOutbox();
        return base.SaveChanges();
    }

    private Dictionary<Guid, RateHeader> ChangedClientRateHeaders()
    {
        ChangeTracker.DetectChanges();
        return ChangeTracker.Entries<RateHeader>()
            .Where(entry => entry.State == EntityState.Modified &&
                (entry.Property(x => x.ClientName).IsModified ||
                 entry.Property(x => x.ExecutiveName).IsModified ||
                 entry.Property(x => x.ClientAccountId).IsModified ||
                 entry.Property(x => x.ClientLeadId).IsModified))
            .Select(entry => entry.Entity)
            .Where(rate => !rate.IsDeleted)
            .ToDictionary(rate => rate.Id);
    }

    private async Task SynchronizeLinkedRequestIdentitiesAsync(CancellationToken ct)
    {
        var rates = ChangedClientRateHeaders();
        if (rates.Count == 0) return;
        var ids = rates.Keys.ToArray();
        var requests = await RateRequests
            .Where(request => request.RateId.HasValue && ids.Contains(request.RateId.Value))
            .ToListAsync(ct);
        foreach (var request in requests)
            if (request.RateId is Guid rateId)
                request.SyncCrmClientIdentity(rates[rateId].ClientName, rates[rateId].ExecutiveName);
    }

    private void SynchronizeLinkedRequestIdentities()
    {
        var rates = ChangedClientRateHeaders();
        if (rates.Count == 0) return;
        var ids = rates.Keys.ToArray();
        var requests = RateRequests
            .Where(request => request.RateId.HasValue && ids.Contains(request.RateId.Value))
            .ToList();
        foreach (var request in requests)
            if (request.RateId is Guid rateId)
                request.SyncCrmClientIdentity(rates[rateId].ClientName, rates[rateId].ExecutiveName);
    }

    // F6.02: reuse Pricing's durable EF Outbox. A business update and the
    // notification row share the SAME EF SaveChanges/transaction; workers
    // publish only committed Outbox entries, never raw entity data.
    private void AddRealtimeRateInvalidations()
    {
        if (!PricingRealtimeInvalidation.IsEnabled(realtimeConfiguration))
            return;

        ChangeTracker.DetectChanges();
        var modified = ChangeTracker.Entries<RateHeader>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified ||
                        (e.State == EntityState.Deleted))
            .ToList();

        foreach (var tracked in modified)
        {
            var rate = tracked.Entity;
            if (rate.Id == Guid.Empty) continue;
            var kind = tracked.State == EntityState.Added ? "created" :
                tracked.State == EntityState.Deleted || rate.IsDeleted ? "deleted" : "updated";
            var eventType = PricingRealtimeInvalidation.EventType(kind);
            var id = Guid.NewGuid();
            var at = DateTimeOffset.UtcNow;
            var envelope = PricingRealtimeInvalidation.Envelope(
                id, rate.Id, Math.Max(1, rate.RevisionNumber), kind, at,
                (AuditExecutionContextAccessor.Current?.CorrelationId ?? id).ToString("D"));
            OutboxMessages.Add(new OutboxMessage
            {
                EventId = id,
                EventType = eventType,
                EventName = eventType,
                SourceService = SourceService,
                PayloadJson = envelope,
                CorrelationId = id.ToString("D"),
                Status = OutboxMessageStatus.Pending,
                RetryCount = 0,
                CreatedAtUtc = at.UtcDateTime,
            });
        }

        // A new rate/cost GUID is unknown to existing open collection screens.
        // Emit one metadata-only collection signal per changed collection, in
        // the same EF SaveChanges transaction as the originating write.
        // Incoming Operations reviews do not mutate RateHeader. They still change
        // Pricing's work queue/dashboard; send a metadata-only invalidation atomically.
        if (modified.Count != 0 || ChangeTracker.Entries<PricingOperationsReviewRequest>().Any(x =>
                x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
            AddCollectionInvalidation("rate-list");
        if (ChangeTracker.Entries<Cost>().Any(x =>
                x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
            AddCollectionInvalidation("cost-list");
    }

    // The signal is persisted in the same transaction as the owner record.
    // No company or aggregate version is inferred. Reconciliation is required.
    private void AddAnalyticsChanges()
    {
        if (!PricingAnalyticsChange.IsEnabled(realtimeConfiguration)) return;
        ChangeTracker.DetectChanges();
        var changes = ChangeTracker.Entries<RateHeader>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(e => (Kind: "rate", Id: e.Entity.Id,
                Action: e.State == EntityState.Deleted || e.Entity.IsDeleted ? "deleted" :
                    e.State == EntityState.Added ? "created" : "updated"))
            .Concat(ChangeTracker.Entries<Cost>()
                .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                .Select(e => (Kind: "cost", Id: e.Entity.Id,
                    Action: e.State == EntityState.Deleted || e.Entity.IsDeleted ? "deleted" :
                        e.State == EntityState.Added ? "created" : "updated")))
            .ToArray();
        foreach (var change in changes)
            OutboxMessages.Add(PricingAnalyticsChange.Create(change.Kind, change.Id, change.Action, DateTimeOffset.UtcNow));
    }

    private void AddCollectionInvalidation(string kind)
    {
        var eventId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var eventType = "pricing." + kind + ".changed.v1";
        OutboxMessages.Add(new OutboxMessage
        {
            EventId = eventId,
            EventType = eventType,
            EventName = eventType,
            SourceService = SourceService,
            PayloadJson = PricingRealtimeInvalidation.CollectionEnvelope(eventId, kind, now,
                (AuditExecutionContextAccessor.Current?.CorrelationId ?? eventId).ToString("D")),
            CorrelationId = eventId.ToString("D"),
            Status = OutboxMessageStatus.Pending,
            RetryCount = 0,
            CreatedAtUtc = now.UtcDateTime,
        });
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("pricing");

        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ServiceDbContext).Assembly);

        modelBuilder.Entity<PricingOperationsReviewRequest>(entity =>
        {
            entity.ToTable("pricing_operations_review_requests");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Idtra).HasMaxLength(32).IsRequired();
            entity.Property(x => x.ServiceCode).HasMaxLength(60).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(40).IsRequired();
            entity.Property(x => x.Reason).HasColumnType("text").IsRequired();
            entity.Property(x => x.EvidenceJson).HasColumnType("text");
            entity.Property(x => x.DecisionReason).HasColumnType("text");
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.Property(x => x.WorkVersion).IsConcurrencyToken().HasDefaultValue(0L);
            entity.Property(x => x.LockedByName).HasMaxLength(200);
            entity.Property(x => x.WorkStatus).HasMaxLength(32);
            entity.Ignore(x => x.IsOpen);
            entity.Ignore(x => x.SlaHours);
            entity.Ignore(x => x.DueAtUtc);
            entity.HasIndex(x => x.OperationsRequestId).IsUnique();
            entity.HasIndex(x => new { x.Status, x.RequestedAtUtc });
            entity.HasIndex(x => x.CaseId);
        });

        modelBuilder.Entity<DynamicsQuoteSyncJob>(entity =>
        {
            // Legacy migration intentionally creates quoted PascalCase columns.
            // Pin each column name: global snake_case convention must not rename
            // the physical schema used by the durable delivery worker.
            entity.ToTable("DynamicsQuoteSyncJobs");
            entity.HasKey(x => x.Id).HasName("DynamicsQuoteSyncJobs_pkey");
            entity.Property(x => x.Id).ValueGeneratedNever().HasColumnName("Id");
            entity.Property(x => x.RateId).HasColumnName("RateId");
            entity.Property(x => x.RevisionNumber).HasColumnName("RevisionNumber");
            entity.Property(x => x.EventId).HasColumnName("EventId");
            entity.Property(x => x.PayloadJson).HasColumnName("PayloadJson");
            entity.Property(x => x.Status).HasColumnName("Status").HasMaxLength(32);
            entity.Property(x => x.Attempts).HasColumnName("Attempts");
            entity.Property(x => x.RecoveryAttempt).HasColumnName("RecoveryAttempt").HasDefaultValue(0);
            entity.Property(x => x.RecoveryReason).HasColumnName("RecoveryReason").HasMaxLength(500);
            entity.Property(x => x.RecoveryApprovedBy).HasColumnName("RecoveryApprovedBy").HasMaxLength(128);
            entity.Property(x => x.RecoveryApprovedAtUtc).HasColumnName("RecoveryApprovedAtUtc");
            entity.Property(x => x.NextAttemptAtUtc).HasColumnName("NextAttemptAtUtc");
            entity.Property(x => x.LeaseExpiresAtUtc).HasColumnName("LeaseExpiresAtUtc");
            entity.Property(x => x.LastError).HasColumnName("LastError").HasMaxLength(500);
            entity.Property(x => x.ResponseJson).HasColumnName("ResponseJson");
            entity.Property(x => x.CreatedAtUtc).HasColumnName("CreatedAtUtc");
            entity.Property(x => x.CompletedAtUtc).HasColumnName("CompletedAtUtc");
            entity.HasIndex(x => new { x.RateId, x.RevisionNumber })
                .IsUnique().HasDatabaseName("UX_DynamicsQuoteSyncJobs_RateRevision");
            entity.HasIndex(x => x.EventId)
                .IsUnique().HasDatabaseName("UX_DynamicsQuoteSyncJobs_Event");
        });

        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new InboxMessageConfiguration());
    }

    private void AddDomainEventsToOutbox()
    {
        var aggregateRoots = ChangeTracker
            .Entries()
            .Select(x => x.Entity)
            .OfType<AggregateRoot<Guid>>()
            .Where(x => x.DomainEvents.Count > 0)
            .ToList();

        if (aggregateRoots.Count == 0)
        {
            return;
        }

        var outboxMessages = new List<OutboxMessage>();

        foreach (var aggregateRoot in aggregateRoots)
        {
            foreach (var domainEvent in aggregateRoot.DomainEvents)
            {
                var eventType = DomainEventOutboxMapper.GetEventType(domainEvent);
                var eventName = DomainEventOutboxMapper.GetEventName(domainEvent);

                var payloadJson = JsonSerializer.Serialize(domainEvent, domainEvent.GetType());
                var correlationId =
                    AuditExecutionContextAccessor.Current?.CorrelationId ?? Guid.NewGuid();

                outboxMessages.Add(
                    new OutboxMessage
                    {
                        EventId = domainEvent.EventId,
                        EventType = eventType,
                        EventName = eventName,
                        SourceService = SourceService,
                        PayloadJson = payloadJson,
                        HeadersJson = null,
                        CorrelationId = correlationId.ToString(),
                        Status = OutboxMessageStatus.Pending,
                        RetryCount = 0,
                        ErrorMessage = null,
                        CreatedAtUtc = DateTime.UtcNow,
                    }
                );
            }

            aggregateRoot.ClearDomainEvents();
        }

        OutboxMessages.AddRange(outboxMessages);
    }
}
