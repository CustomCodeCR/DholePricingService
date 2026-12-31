using CustomCodeFramework.Core.Domain.Entities;
using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Domain.Rates;
using Dhole.Pricing.Domain.Rates.Events;

namespace Dhole.Pricing.Domain.Rates.Entities;

public sealed class RateHeader : SoftDeletableAggregateRoot<Guid>
{
    private const decimal MinimumMarginPercentage = 12m;
    private readonly List<RateDetail> _rateDetails = [];
    private readonly List<RateService> _rateServices = [];
    private readonly List<RateContainerAllocation> _rateContainers = [];

    private RateHeader() { }

    private RateHeader(
        Guid id,
        string rateCode,
        Guid? sourceImportFclRateId,
        Guid? agentId,
        string? agentName,
        string? agentCode,
        Guid? carrierId,
        string? carrierName,
        string? carrierCode,
        Guid polId,
        string polName,
        string polCode,
        Guid poeId,
        string poeName,
        string poeCode,
        Guid? podId,
        string? podName,
        string? podCode,
        Guid containerTypeId,
        string containerTypeName,
        string containerTypeCode,
        Guid? incotermId,
        string? incotermName,
        string? incotermCode,
        Guid currencyId,
        string currencyName,
        string currencyCode,
        int freeDays,
        DateTime validFrom,
        DateTime validTo,
        int containerQuantity,
        string? clientName,
        string? idtraNumber,
        string? quoNumber,
        string? includes,
        string? subjectTo,
        string? excludes,
        string? transitTime,
        RateType rateType,
        Guid? createdBy
    )
        : base(id)
    {
        ValidateHeader(
            agentId,
            agentName,
            agentCode,
            carrierId,
            carrierName,
            carrierCode,
            polId,
            polName,
            polCode,
            poeId,
            poeName,
            poeCode,
            podId,
            podName,
            podCode,
            containerTypeId,
            containerTypeName,
            containerTypeCode,
            incotermId,
            incotermName,
            incotermCode,
            currencyId,
            currencyName,
            currencyCode,
            freeDays,
            validFrom,
            validTo,
            containerQuantity
        );

        ValidateRateTerms(includes, subjectTo, excludes);

        SourceImportFclRateId = sourceImportFclRateId;
        AgentId = agentId;
        AgentName = agentName?.Trim();
        AgentCode = agentCode?.Trim();
        CarrierId = carrierId;
        CarrierName = carrierName?.Trim();
        CarrierCode = carrierCode?.Trim();
        PolId = polId;
        PolName = polName.Trim();
        PolCode = polCode.Trim();
        PoeId = poeId;
        PoeName = poeName.Trim();
        PoeCode = poeCode.Trim();
        PodId = NormalizeId(podId);
        PodName = PodId.HasValue ? Normalize(podName) : null;
        PodCode = PodId.HasValue ? Normalize(podCode) : null;
        ContainerTypeId = containerTypeId;
        ContainerTypeName = containerTypeName.Trim();
        ContainerTypeCode = containerTypeCode.Trim();
        IncotermId = NormalizeId(incotermId);
        IncotermName = IncotermId.HasValue ? Normalize(incotermName) : null;
        IncotermCode = IncotermId.HasValue ? Normalize(incotermCode) : null;
        CurrencyId = currencyId;
        CurrencyName = currencyName.Trim();
        CurrencyCode = currencyCode.Trim();
        FreeDays = freeDays;
        ValidFrom = validFrom;
        ValidTo = validTo;
        ContainerQuantity = containerQuantity;
        _rateContainers.Add(
            RateContainerAllocation.Create(
                Id,
                containerTypeId,
                containerTypeName,
                containerTypeCode,
                containerQuantity
            )
        );
        ClientName = Normalize(clientName);
        IdtraNumber = IdtraNumberNormalizer.NormalizeCsvOrNull(idtraNumber);
        QuoNumber = Normalize(quoNumber);
        Includes = Normalize(includes);
        SubjectTo = Normalize(subjectTo);
        Excludes = Normalize(excludes);
        TransitTime = Normalize(transitTime);
        RateType = rateType;
        RateCode = ValidateRateCode(rateCode);
        RateName = CreateRateName(
            RateCode,
            BuildContainerDescription(),
            PolName,
            PoeName,
            PodName,
            IncotermName ?? IncotermCode,
            ClientName
        );

        Status = RateStatus.PendingApproval;
        CommercialStatusChangedAtUtc = DateTime.UtcNow;
        RequiredApproval = true;
        MarkAsCreated(DateTime.UtcNow, createdBy?.ToString());
    }

    public Guid? SourceImportFclRateId { get; private set; }
    public Guid? SourceTariffRateId { get; private set; }
    public int? SourceTariffRevisionNumber { get; private set; }

    public Guid? AgentId { get; private set; }
    public string? AgentName { get; private set; } = string.Empty;
    public string? AgentCode { get; private set; } = string.Empty;

    // Agente de Grupo Castro Fallas elegido para LCL; distinto del agente / coloader.
    public Guid? LclGroupAgentId { get; private set; }
    public string? LclGroupAgentName { get; private set; }
    public string? LclGroupAgentCode { get; private set; }

    public Guid? CarrierId { get; private set; }
    public string? CarrierName { get; private set; } = string.Empty;
    public string? CarrierCode { get; private set; } = string.Empty;

    public Guid PolId { get; private set; }
    public string PolName { get; private set; } = string.Empty;
    public string PolCode { get; private set; } = string.Empty;

    public Guid PoeId { get; private set; }
    public string PoeName { get; private set; } = string.Empty;
    public string PoeCode { get; private set; } = string.Empty;

    public Guid? PodId { get; private set; }
    public string? PodName { get; private set; }
    public string? PodCode { get; private set; }

    public Guid ContainerTypeId { get; private set; }
    public string ContainerTypeName { get; private set; } = string.Empty;
    public string ContainerTypeCode { get; private set; } = string.Empty;

    public Guid? IncotermId { get; private set; }
    public string? IncotermName { get; private set; }
    public string? IncotermCode { get; private set; }

    public Guid? WarehouseId { get; private set; }
    public string? PickupAddress { get; private set; }
    public decimal? PickupLatitude { get; private set; }
    public decimal? PickupLongitude { get; private set; }
    public string? PickupLocationsJson { get; private set; }
    public string? InlandServiceLocationsJson { get; private set; }

    public Guid CurrencyId { get; private set; }
    public string CurrencyName { get; private set; } = string.Empty;
    public string CurrencyCode { get; private set; } = string.Empty;

    public decimal? ExchangeRatePurchase { get; private set; }
    public decimal? ExchangeRateSale { get; private set; }
    public decimal? ExchangeRateApplied { get; private set; }
    public DateTime? ExchangeRateDate { get; private set; }
    public DateTime? ExchangeRateCapturedAtUtc { get; private set; }
    public string? ExchangeRateSource { get; private set; }
    public bool ExchangeRateManualOverride { get; private set; }

    public int FreeDays { get; private set; }
    public DateTime ValidFrom { get; private set; }
    public DateTime ValidTo { get; private set; }

    public string RateCode { get; private set; } = string.Empty;
    public string RateName { get; private set; } = string.Empty;
    public int RevisionNumber { get; private set; } = 1;
    public int ContainerQuantity { get; private set; }

    public ShipmentMode ShipmentMode { get; private set; } = ShipmentMode.Fcl;
    public RateOperationType OperationType { get; private set; } = RateOperationType.TransitDomestic;
    public decimal CargoValue { get; private set; }
    public int TotalPackages { get; private set; }
    public int? StorageDays { get; private set; }
    public int TotalPallets { get; private set; }
    public decimal TotalWeightKg { get; private set; }
    public decimal TotalVolumeCbm { get; private set; }
    public decimal KgPerCbm { get; private set; } = 500m;
    public decimal ChargeableQuantity { get; private set; } = 1m;
    public string? CargoLinesJson { get; private set; }
    public string? GetCargoLinesJson() => RateCargoMeasurements.Read(CargoLinesJson).Lines;
    public RateCargoMeasurements? GetCargoMeasurements() => RateCargoMeasurements.Read(CargoLinesJson).Measurements;
    public Guid[] FinalBackupStorageIds { get; private set; } = [];

    public Guid? ClientAccountId { get; private set; }
    public Guid? ClientLeadId { get; private set; }
    /// <summary>Associate a human-verified legacy quote with its CRM account without changing financial terms.</summary>
    public void ConfigureClientAccount(Guid accountId)
    {
        if (accountId == Guid.Empty) throw new ArgumentException("Valid CRM account required.", nameof(accountId));
        if (ClientLeadId.HasValue || (ClientAccountId.HasValue && ClientAccountId != accountId))
            throw new InvalidOperationException("The quotation already belongs to a different CRM identity.");
        if (ClientAccountId == accountId) return;
        ClientAccountId = accountId;
        MarkAsUpdated(DateTime.UtcNow, null);
        AddDomainEvent(new RateHeaderUpdatedDomainEvent(Id, null));
    }

    /// <summary>
    /// Reconcile a human-confirmed historical QUO with its current CRM identity.
    /// This updates the visible rate header, not prices, commercial status, or past revisions.
    /// The original client label remains in previously published revision snapshots.
    /// </summary>
    public bool ReconcileLegacyClientAccount(Guid accountId, string clientName, string? executiveName)
    {
        if (accountId == Guid.Empty)
            throw new ArgumentException("Valid CRM account required.", nameof(accountId));
        var normalizedClient = Normalize(clientName);
        if (normalizedClient is null || normalizedClient.Length > 220)
            throw new ArgumentException("El nombre del cliente CRM es obligatorio (máximo 220 caracteres).", nameof(clientName));
        var normalizedExecutive = Normalize(executiveName);
        if (normalizedExecutive?.Length > 220)
            throw new ArgumentException("El ejecutivo CRM excede 220 caracteres.", nameof(executiveName));
        if (ClientLeadId.HasValue || (ClientAccountId.HasValue && ClientAccountId != accountId))
            throw new InvalidOperationException("La QUO ya pertenece a otra identidad CRM.");

        var changed = ClientAccountId != accountId ||
            !string.Equals(ClientName, normalizedClient, StringComparison.Ordinal) ||
            (normalizedExecutive is not null &&
             !string.Equals(ExecutiveName, normalizedExecutive, StringComparison.Ordinal));
        if (!changed) return false;

        ClientAccountId = accountId;
        ClientName = normalizedClient;
        if (normalizedExecutive is not null) ExecutiveName = normalizedExecutive;
        RateName = CreateRateName(
            RateCode,
            BuildShipmentDescription(),
            PolName,
            PoeName,
            PodName,
            IncotermName ?? IncotermCode,
            ClientName
        );
        MarkAsUpdated(DateTime.UtcNow, null);
        AddDomainEvent(new RateHeaderUpdatedDomainEvent(Id, null));
        return true;
    }

    /// <summary>
    /// Manually reconcile a confirmed legacy QUO to its CRM prospect. Never reassign
    /// another CRM identity and never rewrite prices, statuses or historical revisions.
    /// </summary>
    public bool ReconcileLegacyClientLead(Guid leadId, string clientName, string? executiveName)
    {
        if (leadId == Guid.Empty)
            throw new ArgumentException("Valid CRM lead required.", nameof(leadId));
        var normalizedClient = Normalize(clientName);
        if (normalizedClient is null || normalizedClient.Length > 220)
            throw new ArgumentException("Nombre de prospecto obligatorio (máximo 220 caracteres).", nameof(clientName));
        var normalizedExecutive = Normalize(executiveName);
        if (normalizedExecutive?.Length > 220)
            throw new ArgumentException("El vendedor CRM excede 220 caracteres.", nameof(executiveName));
        if (ClientAccountId.HasValue || (ClientLeadId.HasValue && ClientLeadId != leadId))
            throw new InvalidOperationException("La QUO ya pertenece a otra identidad CRM.");

        var changed = ClientLeadId != leadId ||
            !string.Equals(ClientName, normalizedClient, StringComparison.Ordinal) ||
            (normalizedExecutive is not null &&
             !string.Equals(ExecutiveName, normalizedExecutive, StringComparison.Ordinal));
        if (!changed) return false;
        ClientLeadId = leadId;
        ClientName = normalizedClient;
        if (normalizedExecutive is not null) ExecutiveName = normalizedExecutive;
        RateName = CreateRateName(RateCode, BuildShipmentDescription(),
            PolName, PoeName, PodName, IncotermName ?? IncotermCode, ClientName);
        MarkAsUpdated(DateTime.UtcNow, null);
        AddDomainEvent(new RateHeaderUpdatedDomainEvent(Id, null));
        return true;
    }

    /// <summary>Persist the CRM prospect identity, never infer it from a company name.</summary>
    public void ConfigureClientLead(Guid leadId)
    {
        if (leadId == Guid.Empty) throw new ArgumentException("Valid CRM lead required.", nameof(leadId));
        if (ClientAccountId.HasValue || (ClientLeadId.HasValue && ClientLeadId != leadId))
            throw new InvalidOperationException("The quotation already belongs to a different CRM identity.");
        if (ClientLeadId == leadId) return;
        ClientLeadId = leadId;
        MarkAsUpdated(DateTime.UtcNow, null);
        AddDomainEvent(new RateHeaderUpdatedDomainEvent(Id, null));
    }

    /// <summary>Change CRM identity only as part of an authorized commercial revision.
    /// Historical linking retains its stricter ownership protections.</summary>
    public void ReassignClientForRevision(Guid? accountId, Guid? leadId, Guid? updatedBy)
    {
        if ((accountId.HasValue && leadId.HasValue) ||
            accountId == Guid.Empty || leadId == Guid.Empty)
            throw new InvalidOperationException("Seleccione una cuenta o un prospecto CRM válido, no ambos.");

        // Older callers may omit both identifiers; do not erase existing identity.
        if (!accountId.HasValue && !leadId.HasValue) return;
        if (ClientAccountId == accountId && ClientLeadId == leadId) return;

        ClientAccountId = accountId;
        ClientLeadId = leadId;
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
        AddDomainEvent(new RateHeaderUpdatedDomainEvent(Id, updatedBy));
    }

    public string? ClientName { get; private set; }
    public string? ExecutiveName { get; private set; }
    public string? IdtraNumber { get; private set; }
    // Operational link is independent of the historical Dynamics reference.
    public bool OperationalIdtraOverride { get; private set; }
    public Guid? OperationalIdtraCaseId { get; private set; }
    public string? OperationalIdtraNumber { get; private set; }
    public long OperationsBindingVersion { get; private set; }
    public string? ConfirmedOperationsIdtras { get; private set; }

    // Never overwrite the historical Dynamics reference. This projection is only
    // written by ordered, confirmed Operations snapshots.
    public bool ApplyConfirmedOperationsBinding(long version, string? idtras, Guid actor, bool individual = false)
    {
        if (version <= OperationsBindingVersion) return false;
        OperationsBindingVersion = version;
        if (individual)
        {
            OperationalIdtraOverride = string.IsNullOrWhiteSpace(idtras);
            OperationalIdtraCaseId = null;
            OperationalIdtraNumber = null;
        }
        // The projection stores Operations identifiers, not the Dynamics lookup format.
        if (!string.IsNullOrWhiteSpace(idtras)) _ = IdtraNumberNormalizer.Parse(idtras);
        ConfirmedOperationsIdtras = string.IsNullOrWhiteSpace(idtras) ? null : idtras.Trim();
        MarkAsUpdated(DateTime.UtcNow, actor.ToString());
        AddDomainEvent(new RateHeaderUpdatedDomainEvent(Id, actor));
        return true;
    }

    public string? EffectiveOperationalIdtra => OperationalIdtraOverride ? OperationalIdtraNumber : IdtraNumber;

    public void SetOperationalIdtra(Guid? caseId, string? number, Guid actor)
    {
        if (caseId == Guid.Empty || caseId.HasValue != !string.IsNullOrWhiteSpace(number))
            throw new InvalidOperationException("Operational IDTRA requires a verified case identity.");
        ConfirmedOperationsIdtras = null;
        OperationalIdtraOverride = true;
        OperationalIdtraCaseId = caseId;
        OperationalIdtraNumber = number;
        MarkAsUpdated(DateTime.UtcNow, actor.ToString());
        AddDomainEvent(new RateHeaderUpdatedDomainEvent(Id, actor));
    }
    public string? OtherReferences { get; private set; }
    public string? QuoNumber { get; private set; }
    public string? Includes { get; private set; }
    public string? SubjectTo { get; private set; }
    public string? Excludes { get; private set; }
    public string? TransitTime { get; private set; }
    public string? CarrierRoute { get; private set; }
    public string? CarrierComments { get; private set; }
    public bool UseAllInPresentation { get; private set; }
    public bool? ManualAllInPresentation { get; private set; }
    public RateType RateType { get; private set; } = RateType.Tariff;

    public decimal TotalCostAmount { get; private set; }
    public decimal TotalSaleAmount { get; private set; }
    public decimal TotalUtilityAmount { get; private set; }
    public decimal TotalCostUsd { get; private set; }
    public decimal TotalSaleUsd { get; private set; }
    public decimal TotalUtilityUsd { get; private set; }
    public decimal TotalCostCrc { get; private set; }
    public decimal TotalSaleCrc { get; private set; }
    public decimal TotalUtilityCrc { get; private set; }
    public decimal MarginPercentage { get; private set; }
    public bool RequiredApproval { get; private set; }
    // Se conserva independientemente del estado de aprobación de margen.
    public bool PendingReapproval { get; private set; }
    public string? ReapprovalReason { get; private set; }
    public RateStatus Status { get; private set; }
    // QUO comercial que el cliente sí aceptó en lugar de esta cotización.
    public Guid? LinkedAcceptedRateId { get; private set; }
    public DateTime? AcceptedAtUtc { get; private set; }
    public DateTime? CommercialStatusChangedAtUtc { get; private set; }
    public DateTime? SentAtUtc { get; private set; }
    public DateTime? ReapprovalRequestedAtUtc { get; private set; }

    private void ChangeCommercialStatus(RateStatus status)
    {
        if (Status != status)
        {
            CommercialStatusChangedAtUtc = DateTime.UtcNow;
            if (status == RateStatus.Sent) SentAtUtc = CommercialStatusChangedAtUtc;
        }
        Status = status;
    }
    public DateTime? SellerReceivedAtUtc { get; private set; }
    public Guid? SellerReceivedBy { get; private set; }
    public string? ClosedReason { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }
    public Guid? ClosedBy { get; private set; }

    public IReadOnlyCollection<RateDetail> RateDetails => _rateDetails.AsReadOnly();
    public IReadOnlyCollection<RateService> RateServices => _rateServices.AsReadOnly();
    public IReadOnlyCollection<RateContainerAllocation> RateContainers => _rateContainers.AsReadOnly();

    public void ConfigureLclGroupAgent(Guid? agentId, string? agentName, string? agentCode)
    {
        LclGroupAgentId = agentId is { } value && value != Guid.Empty ? value : null;
        LclGroupAgentName = LclGroupAgentId.HasValue ? agentName?.Trim() : null;
        LclGroupAgentCode = LclGroupAgentId.HasValue ? agentCode?.Trim() : null;
    }

    public static RateHeader Create(
        string rateCode,
        Guid? sourceImportFclRateId,
        Guid? agentId,
        string? agentName,
        string? agentCode,
        Guid? carrierId,
        string? carrierName,
        string? carrierCode,
        Guid polId,
        string polName,
        string polCode,
        Guid poeId,
        string poeName,
        string poeCode,
        Guid? podId,
        string? podName,
        string? podCode,
        Guid containerTypeId,
        string containerTypeName,
        string containerTypeCode,
        Guid? incotermId,
        string? incotermName,
        string? incotermCode,
        Guid currencyId,
        string currencyName,
        string currencyCode,
        int freeDays,
        DateTime validFrom,
        DateTime validTo,
        int containerQuantity,
        string? clientName,
        string? idtraNumber,
        string? quoNumber,
        string? includes,
        string? subjectTo,
        string? excludes,
        string? transitTime,
        RateType rateType,
        Guid? createdBy
    )
    {
        var rate = new RateHeader(
            Guid.NewGuid(),
            rateCode,
            sourceImportFclRateId,
            agentId,
            agentName,
            agentCode,
            carrierId,
            carrierName,
            carrierCode,
            polId,
            polName,
            polCode,
            poeId,
            poeName,
            poeCode,
            podId,
            podName,
            podCode,
            containerTypeId,
            containerTypeName,
            containerTypeCode,
            incotermId,
            incotermName,
            incotermCode,
            currencyId,
            currencyName,
            currencyCode,
            freeDays,
            validFrom,
            validTo,
            containerQuantity,
            clientName,
            idtraNumber,
            quoNumber,
            includes,
            subjectTo,
            excludes,
            transitTime,
            rateType,
            createdBy
        );

        rate.AddDomainEvent(new RateHeaderCreatedDomainEvent(rate.Id, createdBy));
        return rate;
    }

    public void Update(
        Guid agentId,
        string agentName,
        string agentCode,
        Guid carrierId,
        string carrierName,
        string carrierCode,
        Guid polId,
        string polName,
        string polCode,
        Guid poeId,
        string poeName,
        string poeCode,
        Guid? podId,
        string? podName,
        string? podCode,
        Guid containerTypeId,
        string containerTypeName,
        string containerTypeCode,
        Guid? incotermId,
        string? incotermName,
        string? incotermCode,
        Guid currencyId,
        string currencyName,
        string currencyCode,
        int freeDays,
        DateTime validFrom,
        DateTime validTo,
        int containerQuantity,
        string? clientName,
        string? idtraNumber,
        string? quoNumber,
        string? includes,
        string? subjectTo,
        string? excludes,
        string? transitTime,
        RateType rateType,
        Guid? updatedBy
    )
    {
        ValidateHeader(
            agentId,
            agentName,
            agentCode,
            carrierId,
            carrierName,
            carrierCode,
            polId,
            polName,
            polCode,
            poeId,
            poeName,
            poeCode,
            podId,
            podName,
            podCode,
            containerTypeId,
            containerTypeName,
            containerTypeCode,
            incotermId,
            incotermName,
            incotermCode,
            currencyId,
            currencyName,
            currencyCode,
            freeDays,
            validFrom,
            validTo,
            containerQuantity
        );

        ValidateRateTerms(includes, subjectTo, excludes);

        AgentId = agentId;
        AgentName = agentName.Trim();
        AgentCode = agentCode.Trim();
        CarrierId = carrierId;
        CarrierName = carrierName.Trim();
        CarrierCode = carrierCode.Trim();
        PolId = polId;
        PolName = polName.Trim();
        PolCode = polCode.Trim();
        PoeId = poeId;
        PoeName = poeName.Trim();
        PoeCode = poeCode.Trim();
        PodId = NormalizeId(podId);
        PodName = PodId.HasValue ? Normalize(podName) : null;
        PodCode = PodId.HasValue ? Normalize(podCode) : null;
        ContainerTypeId = containerTypeId;
        ContainerTypeName = containerTypeName.Trim();
        ContainerTypeCode = containerTypeCode.Trim();
        IncotermId = NormalizeId(incotermId);
        IncotermName = IncotermId.HasValue ? Normalize(incotermName) : null;
        IncotermCode = IncotermId.HasValue ? Normalize(incotermCode) : null;
        CurrencyId = currencyId;
        CurrencyName = currencyName.Trim();
        CurrencyCode = currencyCode.Trim();
        FreeDays = freeDays;
        ValidFrom = validFrom;
        ValidTo = validTo;
        ContainerQuantity = containerQuantity;
        SynchronizeFreightQuantities();
        ClientName = Normalize(clientName);
        IdtraNumber = IdtraNumberNormalizer.NormalizeCsvOrNull(idtraNumber);
        QuoNumber = Normalize(quoNumber);
        Includes = Normalize(includes);
        SubjectTo = Normalize(subjectTo);
        Excludes = Normalize(excludes);
        TransitTime = Normalize(transitTime);
        RateType = rateType;

        RateName = CreateRateName(
            RateCode,
            BuildContainerDescription(),
            PolName,
            PoeName,
            PodName,
            IncotermName ?? IncotermCode,
            ClientName
        );

        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
        AddDomainEvent(new RateHeaderUpdatedDomainEvent(Id, updatedBy));
    }

    /// <summary>
    /// Advance the visible commercial revision after an ordinary saved edit.
    /// Preserve the recalculated workflow status (Sent, Open, PendingApproval, etc.).
    /// Accepted quotes use BeginRevision so the approved snapshot is preserved
    /// and the new draft goes through the existing approval flow.
    /// </summary>
    public void AdvanceRevision(Guid? updatedBy, string? updateReason = null)
    {
        if (Status == RateStatus.AcceptedByClient || Status == RateStatus.Closed)
            throw new InvalidOperationException("La tarifa requiere el flujo de revisión comercial correspondiente.");

        RevisionNumber = checked(Math.Max(1, RevisionNumber) + 1);
        if (PendingReapproval && !string.IsNullOrWhiteSpace(updateReason))
            ReapprovalReason = updateReason.Trim();
        // Cada versión requiere su propia confirmación: no heredar el acuse anterior.
        SellerReceivedAtUtc = null;
        SellerReceivedBy = null;
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
        AddDomainEvent(new RateHeaderUpdatedDomainEvent(Id, updatedBy));
    }

    public void BeginRevision(Guid? updatedBy, string modificationReason)
    {
        if (Status != RateStatus.AcceptedByClient)
            throw new InvalidOperationException("Solo una tarifa aceptada puede iniciar una nueva revisión.");

        RevisionNumber = Math.Max(1, RevisionNumber) + 1;
        PendingReapproval = true;
        ReapprovalRequestedAtUtc = DateTime.UtcNow;
        ReapprovalReason = modificationReason.Trim();
        SellerReceivedAtUtc = null;
        SellerReceivedBy = null;
        RequiredApproval = MarginPercentage < MinimumMarginPercentage;
        ChangeCommercialStatus(RequiredApproval ? RateStatus.PendingApproval : RateStatus.Open);
        ClosedReason = null;
        ClosedAtUtc = null;
        ClosedBy = null;
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
        AddDomainEvent(new RateHeaderUpdatedDomainEvent(Id, updatedBy));
    }

    public void ConfigurePickupLocation(
        Guid? warehouseId,
        string? pickupAddress,
        decimal? pickupLatitude,
        decimal? pickupLongitude
    )
    {
        var applies = MatchesIncoterm("EXW") || MatchesIncoterm("FCA");

        if (!applies)
        {
            WarehouseId = null;
            PickupAddress = null;
            PickupLatitude = null;
            PickupLongitude = null;
            return;
        }

        if (pickupLatitude is < -90m or > 90m)
            throw new InvalidOperationException("La latitud de recolección no es válida.");
        if (pickupLongitude is < -180m or > 180m)
            throw new InvalidOperationException("La longitud de recolección no es válida.");

        WarehouseId = NormalizeId(warehouseId);
        PickupAddress = Normalize(pickupAddress);
        PickupLatitude = pickupLatitude;
        PickupLongitude = pickupLongitude;
    }

    public void ConfigurePickupLocations(string? pickupLocationsJson)
    {
        if (!MatchesIncoterm("EXW"))
        {
            PickupLocationsJson = null;
            return;
        }

        PickupLocationsJson = Normalize(pickupLocationsJson);
    }

    /// <summary>Persist the independent inland pickup/delivery addresses without requiring map coordinates.</summary>
    public void ConfigureInlandServiceLocations(string? json)
    {
        // Legacy clients do not send this field: retain any existing locations.
        if (json is null) return;
        InlandServiceLocationsJson = Normalize(json);
    }

    /// <summary>Optional carrier itinerary and notes; null retains saved values for older API clients.</summary>
    public void ConfigureCarrierDetails(string? route, string? comments, Guid? updatedBy = null)
    {
        if (route is null && comments is null) return;
        var nextRoute = route is null ? CarrierRoute : Normalize(route);
        var nextComments = comments is null ? CarrierComments : Normalize(comments);
        if (string.Equals(CarrierRoute, nextRoute, StringComparison.Ordinal)
            && string.Equals(CarrierComments, nextComments, StringComparison.Ordinal)) return;
        CarrierRoute = nextRoute;
        CarrierComments = nextComments;
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
    }

    public void ConfigureExchangeRateSnapshot(
        decimal? purchase,
        decimal? sale,
        decimal applied,
        DateTime? rateDate,
        DateTime capturedAtUtc,
        string source,
        bool manualOverride,
        Guid? updatedBy
    )
    {
        if (applied <= 0m)
            throw new InvalidOperationException("El tipo de cambio aplicado debe ser mayor que cero.");
        if (purchase.HasValue && purchase.Value <= 0m)
            throw new InvalidOperationException("El tipo de cambio de compra no es válido.");
        if (sale.HasValue && sale.Value <= 0m)
            throw new InvalidOperationException("El tipo de cambio de venta no es válido.");

        ExchangeRatePurchase = purchase;
        ExchangeRateSale = sale;
        ExchangeRateApplied = applied;
        ExchangeRateDate = rateDate?.Date;
        ExchangeRateCapturedAtUtc = capturedAtUtc;
        ExchangeRateSource = Normalize(source) ?? "Manual";
        ExchangeRateManualOverride = manualOverride;
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
    }

    public bool IsAllInPresentationEffective() =>
        ManualAllInPresentation ?? PanamaCostaRicaAllInPolicy.Applies(
            ShipmentMode.ToString(), PoeCode, PoeName, PodCode, PodName);

    // Null means an older client did not submit a manual selection. Preserve any existing override.
    public void ConfigureManualCommercialPresentation(bool? selection, Guid? updatedBy = null)
    {
        if (!selection.HasValue || ManualAllInPresentation == selection) return;
        ManualAllInPresentation = selection;
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
    }

    public void ConfigureCommercialPresentation(bool useAllInPresentation, Guid? updatedBy = null)
    {
        // Honor the explicit manual choice; legacy clients still follow the automatic route policy.
        useAllInPresentation = IsAllInPresentationEffective();
        if (UseAllInPresentation == useAllInPresentation) return;

        UseAllInPresentation = useAllInPresentation;
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
    }

    public void ConfigureFinalBackupStorageIds(IReadOnlyCollection<Guid>? storageIds)
    {
        FinalBackupStorageIds = (storageIds ?? Array.Empty<Guid>())
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();
    }

    public void ConfigureTariffSource(Guid sourceTariffRateId, int sourceTariffRevisionNumber)
    {
        if (sourceTariffRateId == Guid.Empty || sourceTariffRateId == Id)
            throw new InvalidOperationException("El tarifario origen no es válido.");
        if (sourceTariffRevisionNumber <= 0)
            throw new InvalidOperationException("La revisión del tarifario origen no es válida.");

        SourceTariffRateId = sourceTariffRateId;
        SourceTariffRevisionNumber = sourceTariffRevisionNumber;
    }

    public void ConfigureExecutive(string? executiveName)
    {
        // El ejecutivo comercial es editable por Pricing hasta nuevo aviso.
        // No se deriva del usuario autenticado ni se bloquea contra Auth.
        ExecutiveName = Normalize(executiveName);
    }

    public void ReplaceContainerAllocations(
        IReadOnlyCollection<RateContainerAllocationSpec> containers,
        Guid? updatedBy
    )
    {
        ReplaceContainerAllocationsInternal(containers, refreshRateName: true);
        SynchronizeFreightQuantities();
    }

    private void ReplaceContainerAllocationsInternal(
        IReadOnlyCollection<RateContainerAllocationSpec> containers,
        bool refreshRateName
    )
    {
        if (containers is null || containers.Count == 0)
        {
            throw new InvalidOperationException(
                "La tarifa debe contener al menos un tipo de contenedor."
            );
        }

        var normalized = containers
            .Select(x => new RateContainerAllocationSpec(
                x.ContainerTypeId,
                x.ContainerTypeName?.Trim() ?? string.Empty,
                x.ContainerTypeCode?.Trim() ?? string.Empty,
                x.Quantity,
                x.UnitWeightsKg
            ))
            .ToArray();

        if (normalized.Any(x =>
            x.ContainerTypeId == Guid.Empty
            || string.IsNullOrWhiteSpace(x.ContainerTypeName)
            || string.IsNullOrWhiteSpace(x.ContainerTypeCode)
            || x.Quantity <= 0))
        {
            throw new InvalidOperationException(
                "Cada tipo de contenedor debe tener catálogo válido y cantidad mayor que cero."
            );
        }

        if (normalized.Select(x => x.ContainerTypeId).Distinct().Count() != normalized.Length)
        {
            throw new InvalidOperationException(
                "Un tipo de contenedor no puede repetirse dentro de la misma tarifa."
            );
        }

        var totalQuantity = normalized.Sum(x => x.Quantity);
        if (totalQuantity <= 0)
        {
            throw new InvalidOperationException(
                "La cantidad total de contenedores debe ser mayor que cero."
            );
        }

        var requestedIds = normalized.Select(x => x.ContainerTypeId).ToHashSet();
        _rateContainers.RemoveAll(x => !requestedIds.Contains(x.ContainerTypeId));

        foreach (var item in normalized)
        {
            var existing = _rateContainers.FirstOrDefault(x =>
                x.ContainerTypeId == item.ContainerTypeId
            );
            if (existing is not null)
            {
                existing.Update(item.ContainerTypeName, item.ContainerTypeCode, item.Quantity, item.UnitWeightsKg);
                continue;
            }

            _rateContainers.Add(
                RateContainerAllocation.Create(
                    Id,
                    item.ContainerTypeId,
                    item.ContainerTypeName,
                    item.ContainerTypeCode,
                    item.Quantity,
                    item.UnitWeightsKg
                )
            );
        }

        var primary = normalized[0];
        ContainerTypeId = primary.ContainerTypeId;
        ContainerTypeName = primary.ContainerTypeName;
        ContainerTypeCode = primary.ContainerTypeCode;
        ContainerQuantity = totalQuantity;
        if (ShipmentMode is ShipmentMode.Fcl or ShipmentMode.Ftl)
            ChargeableQuantity = Math.Max(ContainerQuantity, 1);

        if (refreshRateName)
        {
            RateName = CreateRateName(
                RateCode,
                BuildShipmentDescription(),
                PolName,
                PoeName,
                PodName,
                IncotermName ?? IncotermCode,
                ClientName
            );
        }
    }

    public void ConfigureCargoValue(decimal cargoValue)
    {
        if (cargoValue < 0m)
            throw new InvalidOperationException("El valor declarado de la carga no puede ser negativo.");
        CargoValue = Math.Round(cargoValue, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Warehouse storage days are separate from the carrier's FreeDays and transit time.
    /// A null value means no actual storage duration was supplied.
    /// </summary>
    public void ConfigureStorageDays(int? storageDays)
    {
        if (storageDays is < 0)
            throw new InvalidOperationException("Los días de almacenaje no pueden ser negativos.");
        StorageDays = storageDays;
    }

    public void ConfigureShipment(
        ShipmentMode shipmentMode,
        int totalPackages,
        int totalPallets,
        decimal totalWeightKg,
        decimal totalVolumeCbm,
        decimal kgPerCbm,
        string? cargoLinesJson,
        Guid? updatedBy,
        decimal? chargeableVolumeCbm = null
    )
    {
        if (totalPackages < 0 || totalPallets < 0 || totalWeightKg < 0m || totalVolumeCbm < 0m)
            throw new InvalidOperationException("Las métricas de carga no pueden ser negativas.");

        if (shipmentMode is ShipmentMode.Lcl or ShipmentMode.Ltl && kgPerCbm <= 0m)
            throw new InvalidOperationException("El factor KG/CBM debe ser mayor que cero para LCL/LTL.");

        shipmentMode = ShipmentModeNormalization.Normalize(shipmentMode);
        ShipmentMode = shipmentMode;
        TotalPackages = totalPackages;
        TotalPallets = totalPallets;
        TotalWeightKg = totalWeightKg;
        TotalVolumeCbm = totalVolumeCbm;
        KgPerCbm = kgPerCbm > 0m ? kgPerCbm : 500m;
        CargoLinesJson = Normalize(cargoLinesJson);

        // LCL/LTL are consolidated shipments, not physical container/trailer selections.
        // The UI may keep a legacy equipment id only to satisfy the create contract, but
        // that placeholder must never survive as commercial equipment metadata.
        if (shipmentMode is ShipmentMode.Lcl or ShipmentMode.Ltl)
        {
            _rateContainers.Clear();
            var consolidatedLabel = shipmentMode == ShipmentMode.Ltl ? "LTL" : "LCL";
            ContainerTypeName = consolidatedLabel;
            ContainerTypeCode = consolidatedLabel;
            ContainerQuantity = 0;
            FreeDays = 0;
        }

        if (shipmentMode == ShipmentMode.AirConsol)
        {
            FreeDays = 0;
            if (ContainerTypeId == AirRateFields.NoEquipmentId)
                _rateContainers.Clear();
        }

        // TotalVolumeCbm remains the physical volume. Non-stackable cargo can reserve
        // more vertical space, so chargeableVolumeCbm is calculated per cargo line and
        // is used only for the commercial chargeable quantity.
        var effectiveChargeableVolumeCbm = chargeableVolumeCbm.HasValue
            ? Math.Max(chargeableVolumeCbm.Value, 0m)
            : TotalVolumeCbm;
        var cargoChargeableQuantity = GetCargoMeasurements()?.ChargeableVolumeCbm ?? Math.Max(
            effectiveChargeableVolumeCbm, TotalWeightKg / KgPerCbm);
        // The own maritime Miami matrix charges freight in CFT with a MONETARY
        // minimum. Converting an artificial 1-CBM floor into 35.315 CFT produces
        // an incorrect freight line in the client PDF. Keep actual chargeable
        // volume in the header; the matrix's PerChargeableCft detail remains
        // authoritative for the exact Miami weight/volume and LITTLE rules.
        var isMiamiLcl = shipmentMode == ShipmentMode.Lcl &&
            (string.Equals(PolCode?.Trim(), "MIA", StringComparison.OrdinalIgnoreCase)
             || string.Equals(PolCode?.Trim(), "USMIA", StringComparison.OrdinalIgnoreCase)
             || (PolName?.Contains("Miami", StringComparison.OrdinalIgnoreCase) ?? false));

        ChargeableQuantity = shipmentMode switch
        {
            ShipmentMode.Lcl when isMiamiLcl => cargoChargeableQuantity,
            // Other consolidated modes retain their standard 1-CBM minimum.
            // Keep zero to reject shipments without chargeable volume/weight.
            ShipmentMode.Lcl or ShipmentMode.Ltl => cargoChargeableQuantity > 0m
                ? Math.Max(1m, cargoChargeableQuantity)
                : 0m,
            ShipmentMode.Ftl or ShipmentMode.Fcl => Math.Max(ContainerQuantity, 1),
            _ => 1m,
        };

        if (shipmentMode is ShipmentMode.Lcl or ShipmentMode.Ltl && ChargeableQuantity <= 0m)
            throw new InvalidOperationException("La carga LCL/LTL debe tener peso o volumen cobrable.");

        RateName = CreateRateName(
            RateCode,
            BuildShipmentDescription(),
            PolName ?? string.Empty,
            PoeName ?? string.Empty,
            PodName,
            IncotermName ?? IncotermCode,
            ClientName
        );

        SynchronizeFreightQuantities();
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
    }

    public decimal ResolveChargeQuantity(
        ChargeBasis chargeBasis,
        decimal requestedQuantity = 0m,
        decimal? kgPerCbmOverride = null
    )
    {
        var explicitQuantity = requestedQuantity > 0m ? requestedQuantity : 1m;
        var measurements = GetCargoMeasurements();
        var billingKg = measurements?.ChargeableWeightKg ?? TotalWeightKg;
        var chargeableCbm = measurements?.ChargeableVolumeCbm ?? (kgPerCbmOverride is > 0m
            ? Math.Max(TotalVolumeCbm, TotalWeightKg / kgPerCbmOverride.Value)
            : ChargeableQuantity);

        return chargeBasis switch
        {
            // Per-container/per-truck details may represent only one equipment type (for example
            // a 40 HC freight row inside a mixed FCL rate). When a quantity is supplied, preserve it.
            // Callers that need the whole shipment can omit requestedQuantity.
            ChargeBasis.PerContainer => requestedQuantity > 0m ? requestedQuantity : Math.Max(ContainerQuantity, 1),
            ChargeBasis.PerTruck => requestedQuantity > 0m ? requestedQuantity : Math.Max(ContainerQuantity, 1),
            ChargeBasis.PerTeu => ResolveTeuQuantity(requestedQuantity),
            ChargeBasis.PerPickup => requestedQuantity > 0m
                ? requestedQuantity
                : ResolvePickupQuantity(),
            // Per CBM charges use the real shipment volume. The 1 CBM commercial
            // minimum belongs to PerChargeableCbm (ocean freight), not raw-CBM fees
            // such as CFS.
            ChargeBasis.PerCbm => Math.Max(TotalVolumeCbm, 0.001m),
            ChargeBasis.PerChargeableCbm => ShipmentMode is ShipmentMode.Lcl or ShipmentMode.Ltl
                ? Math.Max(chargeableCbm, 1m)
                : Math.Max(chargeableCbm, 0.001m),
            ChargeBasis.PerCft => Math.Max(TotalVolumeCbm * 35.31466672148859m, 0.001m),
            // CFT charges calculated by the Miami/air LCL quote must keep their
            // explicitly selected billable quantity. Their minimum is monetary,
            // not an artificial 1-CBM volume floor (35.315 CFT).
            // This also preserves volume-only quantities for Miami LITTLE.
            ChargeBasis.PerChargeableCft when measurements?.Overrides.ChargeableVolumeCbm is decimal manualCbm
                => Math.Max(manualCbm * 35.31466672148859m, 0.001m),
            ChargeBasis.PerChargeableCft => requestedQuantity > 0m
                ? requestedQuantity
                : (ShipmentMode == ShipmentMode.Lcl
                    ? Math.Max(
                        kgPerCbmOverride is > 0m
                            ? chargeableCbm
                            : Math.Max(TotalVolumeCbm, TotalWeightKg / Math.Max(KgPerCbm, 1m)),
                        0.001m)
                    : ShipmentMode == ShipmentMode.Ltl
                        ? Math.Max(chargeableCbm, 1m)
                        : Math.Max(chargeableCbm, 0.001m)) * 35.31466672148859m,
            ChargeBasis.PerKg => Math.Max(billingKg, 0.001m),
            // Rates priced per pound must bill the physical weight in pounds,
            // not the default quantity of one. Keep the same conversion as the web wizard.
            ChargeBasis.PerLb => Math.Max(billingKg * 2.20462262m, 0.001m),
            ChargeBasis.Per100Kg => Math.Max(billingKg / 100m, 0.001m),
            ChargeBasis.PerTon => Math.Max(billingKg / 1000m, 0.001m),
            ChargeBasis.PerPallet => Math.Max(TotalPallets, 1),
            ChargeBasis.PerPackage => Math.Max(TotalPackages, 1),
            ChargeBasis.PerDocument => explicitQuantity,
            _ => 1m,
        };
    }

    private decimal ResolvePickupQuantity()
    {
        if (string.IsNullOrWhiteSpace(PickupLocationsJson))
            return 1m;

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(PickupLocationsJson);
            if (document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
                return Math.Max(document.RootElement.GetArrayLength(), 1);
        }
        catch (System.Text.Json.JsonException)
        {
            // Tarifas históricas conservan la recolección simple.
        }

        return 1m;
    }

    private decimal ResolveTeuQuantity(decimal requestedQuantity)
    {
        if (requestedQuantity > 0m)
            return requestedQuantity;

        if (_rateContainers.Count > 0)
        {
            return _rateContainers.Sum(container =>
            {
                var equipment = $"{container.ContainerTypeCode} {container.ContainerTypeName}";
                var isTwentyFoot = System.Text.RegularExpressions.Regex.IsMatch(
                    equipment,
                    @"(^|\D)20(\D|$)",
                    System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                return container.Quantity * (isTwentyFoot ? 1m : 2m);
            });
        }

        var headerEquipment = $"{ContainerTypeCode} {ContainerTypeName}";
        var headerIsTwentyFoot = System.Text.RegularExpressions.Regex.IsMatch(
            headerEquipment,
            @"(^|\D)20(\D|$)",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        return Math.Max(ContainerQuantity, 1) * (headerIsTwentyFoot ? 1m : 2m);
    }

    private ChargeBasis InferChargeBasis(CostDetailType costDetailType)
    {
        if (costDetailType == CostDetailType.Documentation)
            return ChargeBasis.PerDocument;

        if (costDetailType is not (CostDetailType.Freight or CostDetailType.InlandTransport))
            return ChargeBasis.PerShipment;

        return ShipmentMode switch
        {
            ShipmentMode.Fcl => ChargeBasis.PerContainer,
            ShipmentMode.Ftl => ChargeBasis.PerTruck,
            ShipmentMode.Lcl or ShipmentMode.Ltl => ChargeBasis.PerChargeableCbm,
            _ => ChargeBasis.PerShipment,
        };
    }

    public RateDetail AddRateDetail(
        Guid rateHeaderId,
        Guid? costId,
        string name,
        CostDetailType costDetailType,
        CostType costType,
        Guid currencyId,
        string currencyName,
        string currencyCode,
        decimal costAmount,
        decimal saleAmount,
        string? notes,
        int quantity,
        Guid? updatedBy
    )
    {
        if (rateHeaderId != Id)
        {
            throw new InvalidOperationException("El detalle no corresponde a la tarifa.");
        }

        ValidateDetail(name, currencyId, currencyName, currencyCode, costAmount, saleAmount);

        var chargeBasis = ResolvePickupChargeBasis(name, InferChargeBasis(costDetailType));
        var effectiveQuantity = costDetailType == CostDetailType.InlandTransport
            ? ResolvePickupChargeQuantity(name, chargeBasis, 0m)
            : ResolvePickupChargeQuantity(name, chargeBasis, quantity);

        var detail = RateDetail.Create(
            Id,
            costId,
            name.Trim(),
            costDetailType,
            costType,
            chargeBasis,
            currencyId,
            currencyName.Trim(),
            currencyCode.Trim(),
            costAmount,
            saleAmount,
            Normalize(notes),
            effectiveQuantity
        );

        _rateDetails.Add(detail);
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
        return detail;
    }

    public RateDetail AddRateDetail(
        Guid rateHeaderId,
        Guid? costId,
        string name,
        CostDetailType costDetailType,
        CostType costType,
        ChargeBasis chargeBasis,
        Guid currencyId,
        string currencyName,
        string currencyCode,
        decimal costAmount,
        decimal saleAmount,
        string? notes,
        decimal quantity,
        Guid? updatedBy
    )
    {
        if (rateHeaderId != Id)
            throw new InvalidOperationException("El detalle no corresponde a la tarifa.");

        ValidateDetail(name, currencyId, currencyName, currencyCode, costAmount, saleAmount);
        // FCL pickup is billed per container; other shipment modes retain their flat pickup.
        chargeBasis = ResolvePickupChargeBasis(name, chargeBasis);
        var effectiveQuantity = ResolvePickupChargeQuantity(name, chargeBasis, quantity);
        var detail = RateDetail.Create(
            Id, costId, name.Trim(), costDetailType, costType, chargeBasis, currencyId,
            currencyName.Trim(), currencyCode.Trim(), costAmount, saleAmount, Normalize(notes),
            effectiveQuantity
        );
        _rateDetails.Add(detail);
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
        return detail;
    }

    public void UpdateRateDetail(
        Guid rateDetailId,
        Guid? costId,
        string name,
        CostDetailType costDetailType,
        CostType costType,
        Guid currencyId,
        string currencyName,
        string currencyCode,
        decimal costAmount,
        decimal saleAmount,
        string? notes,
        int quantity,
        Guid? updatedBy
    )
    {
        var detail = _rateDetails.FirstOrDefault(x => x.Id == rateDetailId);

        if (detail is null)
        {
            throw new InvalidOperationException("El detalle de la tarifa no existe.");
        }

        ValidateDetail(name, currencyId, currencyName, currencyCode, costAmount, saleAmount);

        var chargeBasis = ResolvePickupChargeBasis(name, InferChargeBasis(costDetailType));
        var effectiveQuantity = costDetailType == CostDetailType.InlandTransport
            ? ResolvePickupChargeQuantity(name, chargeBasis, 0m)
            : ResolvePickupChargeQuantity(name, chargeBasis, quantity);

        detail.Update(
            costId,
            name.Trim(),
            costDetailType,
            costType,
            chargeBasis,
            currencyId,
            currencyName.Trim(),
            currencyCode.Trim(),
            costAmount,
            saleAmount,
            Normalize(notes),
            effectiveQuantity
        );

        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
    }

    public void UpdateRateDetail(
        Guid rateDetailId,
        Guid? costId,
        string name,
        CostDetailType costDetailType,
        CostType costType,
        ChargeBasis chargeBasis,
        Guid currencyId,
        string currencyName,
        string currencyCode,
        decimal costAmount,
        decimal saleAmount,
        string? notes,
        decimal quantity,
        Guid? updatedBy
    )
    {
        var detail = _rateDetails.FirstOrDefault(x => x.Id == rateDetailId)
            ?? throw new InvalidOperationException("El detalle de la tarifa no existe.");
        ValidateDetail(name, currencyId, currencyName, currencyCode, costAmount, saleAmount);
        // FCL pickup is billed per container; other shipment modes retain their flat pickup.
        chargeBasis = ResolvePickupChargeBasis(name, chargeBasis);
        var effectiveQuantity = ResolvePickupChargeQuantity(name, chargeBasis, quantity);
        detail.Update(costId, name.Trim(), costDetailType, costType, chargeBasis, currencyId,
            currencyName.Trim(), currencyCode.Trim(), costAmount, saleAmount, Normalize(notes), effectiveQuantity);
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
    }

    public void SetRateDetailSaleAmount(
        Guid rateDetailId,
        decimal saleAmount,
        Guid? updatedBy
    )
    {
        var detail = _rateDetails.FirstOrDefault(x => x.Id == rateDetailId)
            ?? throw new InvalidOperationException("El detalle de la tarifa no existe.");

        if (detail.CostType == CostType.Fixed)
        {
            throw new InvalidOperationException(
                "Un rubro fijo no puede ser modificado por auto pricing."
            );
        }

        detail.SetSaleAmount(saleAmount);
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
    }

    public void RemoveRateDetail(Guid rateDetailId, Guid? updatedBy)
    {
        var detail = _rateDetails.FirstOrDefault(x => x.Id == rateDetailId);
        if (detail is null)
            return;

        _rateDetails.Remove(detail);
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
    }

    public void RemoveAutomaticFixedDetails(Guid? updatedBy)
    {
        var automaticDetails = _rateDetails
            .Where(x => x.CostId.HasValue && x.CostType == CostType.Fixed)
            .ToArray();

        foreach (var detail in automaticDetails)
        {
            _rateDetails.Remove(detail);
        }

        if (automaticDetails.Length > 0)
        {
            MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
        }
    }

    public void SetOperationType(RateOperationType operationType, Guid? updatedBy = null)
    {
        OperationType = operationType;
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
    }

    public void ConfigureServices(IReadOnlyCollection<RateServiceSelection>? services, Guid? updatedBy = null)
    {
        var selections = services ?? [];
        var normalized = selections.Where(x => x.Id != Guid.Empty).GroupBy(x => x.Id).Select(x => x.First()).ToArray();
        if (normalized.Length != selections.Count)
            throw new InvalidOperationException("Los servicios de la tarifa no pueden estar vacíos ni repetidos.");
        _rateServices.Clear();
        foreach (var service in normalized)
            _rateServices.Add(new RateService(Id, service.Id, service.Name, service.Code));
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
    }

    public void SetAmounts(Guid? updatedBy, bool asDraft = false)
    {
        TotalCostAmount = 0m;
        TotalSaleAmount = 0m;
        TotalUtilityAmount = 0m;
        var exchangeRate = ExchangeRateApplied is > 0m ? ExchangeRateApplied.Value : ExchangeRateSale;
        decimal costUsd = 0m, saleUsd = 0m, costCrc = 0m, saleCrc = 0m;
        // Use the same canonical commercial snapshot as the API and PDFs.
        var commercial = RateCommercialQuoteSnapshot.Create(this);
        foreach (var detail in _rateDetails)
        {
            var pricedLine = commercial.For(detail);
            var cost = pricedLine.CostSubtotal;
            var sale = pricedLine.SaleSubtotal;
            var code = ResolveCurrencyIso(detail.CurrencyCode, detail.CurrencyName);
            if (code == "USD")
            {
                costUsd += cost;
                saleUsd += sale;
                if (exchangeRate is > 0m) { costCrc += cost * exchangeRate.Value; saleCrc += sale * exchangeRate.Value; }
            }
            else if (code == "CRC")
            {
                costCrc += cost;
                saleCrc += sale;
                if (exchangeRate is > 0m) { costUsd += cost / exchangeRate.Value; saleUsd += sale / exchangeRate.Value; }
            }
            else
            {
                // Backward compatibility for currencies outside the current USD/CRC conversion scope.
                var headerCurrency = ResolveCurrencyIso(CurrencyCode, CurrencyName);
                if (string.Equals(headerCurrency, code, StringComparison.OrdinalIgnoreCase))
                {
                    TotalCostAmount += cost;
                    TotalSaleAmount += sale;
                }
            }
        }
        TotalCostUsd = decimal.Round(costUsd, 2, MidpointRounding.AwayFromZero);
        TotalSaleUsd = decimal.Round(saleUsd, 2, MidpointRounding.AwayFromZero);
        TotalUtilityUsd = TotalSaleUsd - TotalCostUsd;
        TotalCostCrc = decimal.Round(costCrc, 2, MidpointRounding.AwayFromZero);
        TotalSaleCrc = decimal.Round(saleCrc, 2, MidpointRounding.AwayFromZero);
        TotalUtilityCrc = TotalSaleCrc - TotalCostCrc;

        var headerCurrencyCode = ResolveCurrencyIso(CurrencyCode, CurrencyName);
        if (string.Equals(headerCurrencyCode, "CRC", StringComparison.OrdinalIgnoreCase))
        {
            TotalCostAmount = TotalCostCrc;
            TotalSaleAmount = TotalSaleCrc;
            TotalUtilityAmount = TotalUtilityCrc;
        }
        else if (string.Equals(headerCurrencyCode, "USD", StringComparison.OrdinalIgnoreCase))
        {
            TotalCostAmount = TotalCostUsd;
            TotalSaleAmount = TotalSaleUsd;
            TotalUtilityAmount = TotalUtilityUsd;
        }
        else
        {
            TotalUtilityAmount = TotalSaleAmount - TotalCostAmount;
        }
        MarginPercentage = TotalSaleAmount <= 0m ? 0m : (TotalUtilityAmount / TotalSaleAmount) * 100m;

        if (Status == RateStatus.AcceptedByClient)
        {
            // Recalcular una revisión aceptada conserva su estado únicamente durante la
            // mutación actual. UpdateRateCommandHandler la convierte después en una nueva
            // revisión Open/PendingApproval, preservando primero la versión aceptada.
            RequiredApproval = false;
        }
        else if (MarginPercentage >= MinimumMarginPercentage)
        {
            RequiredApproval = false;
            ChangeCommercialStatus(asDraft ? RateStatus.Draft : RateStatus.Open);
        }
        else
        {
            RequiredApproval = true;
            ChangeCommercialStatus(asDraft ? RateStatus.Draft : RateStatus.PendingApproval);
        }

        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
        AddDomainEvent(
            new RateHeaderAmountsChangedDomainEvent(
                Id,
                TotalCostAmount,
                TotalSaleAmount,
                TotalUtilityAmount,
                MarginPercentage,
                updatedBy
            )
        );
    }

    public void SetApprovalMargin(
        Guid? updatedBy,
        bool isApproved,
        bool openAfterAutomaticApproval = false
    )
    {
        if (Status != RateStatus.PendingApproval)
        {
            throw new InvalidOperationException("La tarifa no está pendiente de aprobación.");
        }

        ChangeCommercialStatus(isApproved
            ? openAfterAutomaticApproval
                ? RateStatus.Open
                : RateStatus.ApprovedByManagement
            : RateStatus.RejectedByManagement);
        RequiredApproval = false;
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
    }

    public void SetIdtraNumber(string idtraNumber, Guid? updatedBy)
    {
        // Store the complete, normalized CSV. Each identifier remains independent
        // and the legacy IdtraNumber field remains backward-compatible.
        var numbers = IdtraNumberNormalizer.Parse(idtraNumber);
        if (numbers.Length is < 1 or > 30 ||
            numbers.Any(value => value.Length > 100 || value.Contains(';')))
            throw new InvalidOperationException("Indique entre 1 y 30 IDTRA, de hasta 100 caracteres cada uno, separados por comas.");

        var normalized = string.Join(", ", numbers);
        if (normalized.Length > 2000)
            throw new InvalidOperationException("La lista de IDTRA no puede superar los 2000 caracteres.");

        if (!string.Equals(IdtraNumber, normalized, StringComparison.OrdinalIgnoreCase))
            ConfirmedOperationsIdtras = null;
        IdtraNumber = normalized;
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
        AddDomainEvent(new RateHeaderUpdatedDomainEvent(Id, updatedBy));
    }

    public void SetOtherReferences(string? references, Guid? updatedBy)
    {
        var normalized = Normalize(references);
        if (normalized?.Length > 2000)
            throw new InvalidOperationException("Las otras referencias no pueden superar los 2000 caracteres.");
        OtherReferences = normalized;
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
        AddDomainEvent(new RateHeaderUpdatedDomainEvent(Id, updatedBy));
    }

    public void MarkReceivedBySeller(Guid sellerUserId)
    {
        if (sellerUserId == Guid.Empty || Status is not (RateStatus.Sent or RateStatus.RequestedByClient))
            throw new InvalidOperationException("Solo se puede confirmar la recepción de una tarifa enviada.");
        if (SellerReceivedAtUtc.HasValue) return; // Acuse idempotente.
        SellerReceivedAtUtc = DateTime.UtcNow;
        SellerReceivedBy = sellerUserId;
        MarkAsUpdated(DateTime.UtcNow, sellerUserId.ToString());
        AddDomainEvent(new RateHeaderUpdatedDomainEvent(Id, sellerUserId));
    }

    public void SetCommercialStatus(
        RateStatus status,
        string? reason,
        Guid? updatedBy,
        bool allowDirectClientDecision = false,
        Guid? linkedAcceptedRateId = null
    )
    {
        if (status == RateStatus.QUOVinculada &&
            (!linkedAcceptedRateId.HasValue || linkedAcceptedRateId == Guid.Empty || linkedAcceptedRateId == Id))
            throw new InvalidOperationException("Seleccione una QUO aceptada diferente de la tarifa actual.");

        // Los comandos HTTP pueden reintentarse y el frontend puede refrescar el estado
        // antes de confirmar la transición. Repetir el mismo estado debe ser idempotente,
        // no una operación inválida (por ejemplo Open -> Open al crear una solicitud).
        if (Status == status)
        {
            if (status != RateStatus.QUOVinculada || LinkedAcceptedRateId == linkedAcceptedRateId)
                return;
            // Permite corregir la relación sin cambiar la decisión ni duplicar efectos.
            LinkedAcceptedRateId = linkedAcceptedRateId;
            MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
            AddDomainEvent(new RateHeaderUpdatedDomainEvent(Id, updatedBy));
            return;
        }

        var isClosing = status is RateStatus.Closed or RateStatus.Cancelled;
        var isValidTransition = (Status, status) switch
        {
            (RateStatus.ApprovedByManagement, RateStatus.Open) => true,
            // El margen ya fue aprobado: permitir enviar la revisión directamente
            // sin obligar a realizar una transición manual adicional a Open.
            (RateStatus.ApprovedByManagement, RateStatus.Sent) => true,
            // Una solicitud puede guardarse antes de tener proveedor/costos terminados.
            // RequestedByClient funciona como la cola interna de "Abiertas" de Pricing.
            (RateStatus.PendingApproval, RateStatus.RequestedByClient) => true,
            (RateStatus.PendingApproval, RateStatus.Open) => true,
            (RateStatus.Open, RateStatus.Sent) => true,
            (RateStatus.Open, RateStatus.AcceptedByClient) when allowDirectClientDecision => true,
            (RateStatus.Open, RateStatus.RejectedByClient) when allowDirectClientDecision => true,
            (RateStatus.Sent, RateStatus.RequestedByClient) => true,
            // Una solicitud de cambio ya atendida se vuelve a enviar al vendedor.
            (RateStatus.RequestedByClient, RateStatus.Sent) => true,
            (RateStatus.Sent, RateStatus.AcceptedByClient) => true,
            (RateStatus.Sent, RateStatus.RejectedByClient) => true,
            (RateStatus.RequestedByClient, RateStatus.AcceptedByClient) => true,
            (RateStatus.RequestedByClient, RateStatus.RejectedByClient) => true,
            (RateStatus.Expired, RateStatus.AcceptedByClient) => true,
            (RateStatus.Expired, RateStatus.RejectedByClient) => true,
            (RateStatus.Open, RateStatus.QUOVinculada) => true,
            (RateStatus.Sent, RateStatus.QUOVinculada) => true,
            (RateStatus.RequestedByClient, RateStatus.QUOVinculada) => true,
            (RateStatus.Expired, RateStatus.QUOVinculada) => true,
            (RateStatus.RejectedByClient, RateStatus.QUOVinculada) => true,
            (RateStatus.Closed, RateStatus.QUOVinculada) => true,
            // Una aceptación puede cancelarse o revertirse a rechazo con motivo auditable.
            (RateStatus.AcceptedByClient, RateStatus.Cancelled) => true,
            (RateStatus.AcceptedByClient, RateStatus.RejectedByClient) => true,
            (RateStatus.PendingApproval, RateStatus.Closed) => true,
            (RateStatus.ApprovedByManagement, RateStatus.Closed) => true,
            (RateStatus.RejectedByManagement, RateStatus.Closed) => true,
            (RateStatus.Open, RateStatus.Closed) => true,
            (RateStatus.Sent, RateStatus.Closed) => true,
            (RateStatus.RequestedByClient, RateStatus.Closed) => true,
            _ => false,
        };

        if (!isValidTransition)
        {
            throw new InvalidOperationException(
                "La transición de estado comercial solicitada no es válida."
            );
        }

        if (status == RateStatus.RejectedByClient && string.IsNullOrWhiteSpace(reason))
        {
            throw new InvalidOperationException("El motivo de no aceptación del cliente es obligatorio.");
        }

        if (isClosing && string.IsNullOrWhiteSpace(reason))
        {
            throw new InvalidOperationException("El motivo de cierre es obligatorio.");
        }

        if ((isClosing || status == RateStatus.RejectedByClient) && reason!.Trim().Length > 1000)
        {
            throw new InvalidOperationException(
                "El motivo de cierre no puede superar los 1000 caracteres."
            );
        }

        ChangeCommercialStatus(status);
        LinkedAcceptedRateId = status == RateStatus.QUOVinculada ? linkedAcceptedRateId : null;
        if (status == RateStatus.QUOVinculada)
        {
            // Corrige decisiones previas sin conservar un rechazo o cierre obsoleto.
            ClosedReason = null;
            ClosedAtUtc = null;
            ClosedBy = null;
        }
        // La fecha real de aceptación no debe confundirse con una edición posterior.
        // Las revisiones no constituyen una nueva venta: conservar la primera aceptación.
        if (status == RateStatus.AcceptedByClient)
            AcceptedAtUtc ??= DateTime.UtcNow;
        RequiredApproval = false;
        if (status is RateStatus.AcceptedByClient or RateStatus.RejectedByClient or RateStatus.Closed or RateStatus.Cancelled or RateStatus.QUOVinculada)
        {
            PendingReapproval = false;
            ReapprovalReason = null;
        }

        if (isClosing || status == RateStatus.RejectedByClient)
        {
            ClosedReason = reason?.Trim();
            ClosedAtUtc = DateTime.UtcNow;
            ClosedBy = updatedBy;
        }

        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
        AddDomainEvent(new RateHeaderUpdatedDomainEvent(Id, updatedBy));
    }

    public bool MarkExpired(DateTime evaluatedAtUtc, Guid? updatedBy = null)
    {
        var effectiveDate = evaluatedAtUtc.Kind == DateTimeKind.Utc
            ? evaluatedAtUtc.Date
            : evaluatedAtUtc.ToUniversalTime().Date;

        // Comercialmente una tarifa solo puede vencer después de haber sido enviada al cliente.
        // Solicitudes abiertas, pendientes internas y tarifas ya decididas no deben convertirse en Vencidas.
        if (ValidTo.Date >= effectiveDate || Status != RateStatus.Sent)
        {
            return false;
        }

        ChangeCommercialStatus(RateStatus.Expired);
        RequiredApproval = false;
        MarkAsUpdated(DateTime.UtcNow, updatedBy?.ToString());
        AddDomainEvent(new RateHeaderUpdatedDomainEvent(Id, updatedBy));

        return true;
    }

    public void Delete(Guid? deletedBy)
    {
        MarkAsDeleted(DateTime.UtcNow, deletedBy?.ToString());
        AddDomainEvent(new RateHeaderDeletedDomainEvent(Id, deletedBy));
    }

    private static string ValidateRateCode(string rateCode)
    {
        var normalized = rateCode?.Trim().ToUpperInvariant();

        if (
            normalized is null
            || (normalized.Length != 16 && (normalized.Length < 18 || normalized.Length > 32))
            || !normalized.StartsWith("QUO-", StringComparison.Ordinal)
            || normalized[9] != '-'
            || !IsAsciiAlphanumeric(normalized.AsSpan(4, 5))
            || !IsAsciiAlphanumeric(normalized.AsSpan(10, 6))
            || (normalized.Length > 16 &&
                (normalized[16] != '-' || !IsAsciiUppercase(normalized.AsSpan(17))))
        )
        {
            throw new InvalidOperationException(
                "El identificador QUO debe cumplir QUO-XXXXX-XXXXXX o QUO-XXXXX-XXXXXX-A/B."
            );
        }

        return normalized;
    }

    private static bool IsAsciiUppercase(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty) return false;
        foreach (var character in value)
            if (character is < 'A' or > 'Z') return false;
        return true;
    }

    private static bool IsAsciiAlphanumeric(ReadOnlySpan<char> value)
    {
        foreach (var character in value)
        {
            var isDigit = character is >= '0' and <= '9';
            var isUppercaseLetter = character is >= 'A' and <= 'Z';

            if (!isDigit && !isUppercaseLetter)
            {
                return false;
            }
        }

        return true;
    }

    private static string CreateRateName(
        string rateCode,
        string containerDescription,
        string polName,
        string poeName,
        string? podName,
        string? incoterm,
        string? clientName
    )
    {
        var via = poeName switch
        {
            string name when name.Contains("caldera", StringComparison.OrdinalIgnoreCase) =>
                "Caldera",
            string name
                when name.Contains("limon", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("limón", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("moin", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("moín", StringComparison.OrdinalIgnoreCase) => "Limón/Moín",
            string name
                when name.Contains("manzanillo", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("colon", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("colón", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("rodman", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("cristobal", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("cristóbal", StringComparison.OrdinalIgnoreCase) =>
                "Multimodal",
            _ => poeName,
        };

        var incotermLabel = string.IsNullOrWhiteSpace(incoterm) ? "FOB" : incoterm.Trim();
        var hasPod = !string.IsNullOrWhiteSpace(podName);
        var destination = hasPod ? podName!.Trim() : poeName;
        var route = hasPod && !string.Equals(destination, poeName, StringComparison.OrdinalIgnoreCase)
            ? $"{polName} To {destination} Via {via}"
            : $"{polName} To {destination}";
        var baseName =
            $"{rateCode} - Tarifa {containerDescription} - {incotermLabel} - {route}";
        return string.IsNullOrWhiteSpace(clientName) ? baseName : $"{baseName} - {clientName}";
    }

    private string BuildShipmentDescription()
    {
        return ShipmentMode switch
        {
            ShipmentMode.Lcl => $"LCL · {ChargeableQuantity:0.###} CBM cobrable",
            ShipmentMode.Ltl => $"LTL · {ChargeableQuantity:0.###} CBM cobrable",
            ShipmentMode.Ftl => BuildLandEquipmentDescription(),
            _ => BuildContainerDescription(),
        };
    }

    private string BuildLandEquipmentDescription()
    {
        if (_rateContainers.Count == 0)
        {
            return $"{Math.Max(ContainerQuantity, 1)}x{CompactLandEquipmentLabel(ContainerTypeName, ContainerTypeCode)}";
        }

        return string.Join(
            " + ",
            _rateContainers
                .OrderBy(x => x.ContainerTypeName)
                .ThenBy(x => x.ContainerTypeCode)
                .Select(x => $"{x.Quantity}x{CompactLandEquipmentLabel(x.ContainerTypeName, x.ContainerTypeCode)}")
        );
    }

    private static string CompactLandEquipmentLabel(string? name, string? code)
    {
        var source = $"{code} {name}";
        var match = System.Text.RegularExpressions.Regex.Match(
            source,
            @"(?<!\d)(24|26|48|53)(?!\d)",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant
        );

        if (match.Success)
            return match.Groups[1].Value;

        if (!string.IsNullOrWhiteSpace(name))
            return name.Trim();

        if (!string.IsNullOrWhiteSpace(code))
            return code.Trim();

        return "FTL";
    }

    private string BuildContainerDescription()
    {
        if (_rateContainers.Count == 0)
        {
            return $"{ContainerQuantity} x {ContainerTypeName}";
        }

        return string.Join(
            " + ",
            _rateContainers
                .OrderBy(x => x.ContainerTypeName)
                .ThenBy(x => x.ContainerTypeCode)
                .Select(x => $"{x.Quantity} x {x.ContainerTypeName}")
        );
    }

    private static void ValidateHeader(
        Guid? agentId,
        string? agentName,
        string? agentCode,
        Guid? carrierId,
        string? carrierName,
        string? carrierCode,
        Guid polId,
        string polName,
        string polCode,
        Guid poeId,
        string poeName,
        string poeCode,
        Guid? podId,
        string? podName,
        string? podCode,
        Guid containerTypeId,
        string containerTypeName,
        string containerTypeCode,
        Guid? incotermId,
        string? incotermName,
        string? incotermCode,
        Guid currencyId,
        string currencyName,
        string currencyCode,
        int freeDays,
        DateTime validFrom,
        DateTime validTo,
        int containerQuantity
    )
    {
        if (
            !agentId.HasValue
            || agentId.Value == Guid.Empty
            || string.IsNullOrWhiteSpace(agentName)
            || string.IsNullOrWhiteSpace(agentCode)
        )
        {
            throw new InvalidOperationException("El agente es obligatorio.");
        }

        if (
            !carrierId.HasValue
            || carrierId.Value == Guid.Empty
            || string.IsNullOrWhiteSpace(carrierName)
            || string.IsNullOrWhiteSpace(carrierCode)
        )
        {
            throw new InvalidOperationException("La naviera es obligatoria.");
        }

        var normalizedIncotermId = NormalizeId(incotermId);
        if (
            normalizedIncotermId.HasValue
            && (string.IsNullOrWhiteSpace(incotermName) || string.IsNullOrWhiteSpace(incotermCode))
        )
        {
            throw new InvalidOperationException("El Incoterm seleccionado debe incluir nombre y código.");
        }

        if (
            !normalizedIncotermId.HasValue
            && (!string.IsNullOrWhiteSpace(incotermName) || !string.IsNullOrWhiteSpace(incotermCode))
        )
        {
            throw new InvalidOperationException("El identificador del Incoterm es obligatorio cuando se envía su información.");
        }

        if (
            polId == Guid.Empty
            || string.IsNullOrWhiteSpace(polName)
            || string.IsNullOrWhiteSpace(polCode)
        )
        {
            throw new InvalidOperationException("El POL es obligatorio.");
        }

        if (
            poeId == Guid.Empty
            || string.IsNullOrWhiteSpace(poeName)
            || string.IsNullOrWhiteSpace(poeCode)
        )
        {
            throw new InvalidOperationException("El POE es obligatorio.");
        }

        var normalizedPodId = NormalizeId(podId);
        if (
            normalizedPodId.HasValue
            && (string.IsNullOrWhiteSpace(podName) || string.IsNullOrWhiteSpace(podCode))
        )
        {
            throw new InvalidOperationException("El POD seleccionado debe incluir nombre y código.");
        }

        if (
            !normalizedPodId.HasValue
            && (!string.IsNullOrWhiteSpace(podName) || !string.IsNullOrWhiteSpace(podCode))
        )
        {
            throw new InvalidOperationException("El identificador del POD es obligatorio cuando se envía su información.");
        }

        if (
            containerTypeId == Guid.Empty
            || string.IsNullOrWhiteSpace(containerTypeName)
            || string.IsNullOrWhiteSpace(containerTypeCode)
        )
        {
            throw new InvalidOperationException("El tipo de contenedor es obligatorio.");
        }

        if (
            currencyId == Guid.Empty
            || string.IsNullOrWhiteSpace(currencyName)
            || string.IsNullOrWhiteSpace(currencyCode)
        )
        {
            throw new InvalidOperationException("La moneda es obligatoria.");
        }

        if (freeDays < 0)
        {
            throw new InvalidOperationException("Los días libres no pueden ser negativos.");
        }

        if (containerQuantity <= 0)
        {
            throw new InvalidOperationException(
                "La cantidad de contenedores debe ser mayor que cero."
            );
        }

        if (validTo.Date < validFrom.Date)
        {
            throw new InvalidOperationException(
                "La fecha final no puede ser menor a la fecha inicial."
            );
        }
    }

    public void RefreshAmendmentCargoQuantities()
    {
        SynchronizeFreightQuantities();
        var measurements = GetCargoMeasurements();
        var miami = RateCommercialQuoteSnapshot.CalculateLegacyMiamiBillableCft(this, measurements?.Overrides.ChargeableVolumeCbm);
        foreach (var detail in _rateDetails.Where(d => d.ChargeBasis is ChargeBasis.PerCft or ChargeBasis.PerChargeableCft))
        {
            if (detail.ChargeBasis == ChargeBasis.PerCft)
                detail.SetQuantity(ResolvePickupChargeQuantity(detail.Name, detail.ChargeBasis, detail.Quantity));
            else if (miami.HasValue && detail.CostDetailType == CostDetailType.Freight)
                detail.SetQuantity(miami.Value);
            else if (measurements?.Overrides.ChargeableVolumeCbm.HasValue == true)
                detail.SetQuantity(ResolveChargeQuantity(detail.ChargeBasis));
            else
                detail.SetQuantity(Math.Max(0.001m, (ShipmentMode is ShipmentMode.Lcl or ShipmentMode.Ltl
                    ? Math.Max(1m, measurements?.ChargeableVolumeCbm ?? ChargeableQuantity)
                    : measurements?.ChargeableVolumeCbm ?? TotalVolumeCbm) * 35.31466672148859m));
        }
        if (ShipmentMode is ShipmentMode.Fcl or ShipmentMode.Ftl)
            foreach (var detail in _rateDetails.Where(d => d.ChargeBasis == ChargeBasis.PerChargeableCbm))
                detail.SetQuantity(ResolveChargeQuantity(ChargeBasis.PerCbm));
    }

    private void SynchronizeFreightQuantities()
    {
        foreach (var detail in _rateDetails)
        {
            var isMetricBased = detail.ChargeBasis is
                ChargeBasis.PerCbm or
                ChargeBasis.PerChargeableCbm or
                ChargeBasis.PerKg or
                ChargeBasis.PerLb or
                ChargeBasis.Per100Kg or
                ChargeBasis.PerTon or
                ChargeBasis.PerPallet or
                ChargeBasis.PerPackage;

            if (isMetricBased || (GetCargoMeasurements() is not null &&
                detail.ChargeBasis is ChargeBasis.PerCft or ChargeBasis.PerChargeableCft))
            {
                detail.SetQuantity(GetCargoMeasurements() is null
                    ? ResolveChargeQuantity(detail.ChargeBasis)
                    : ResolvePickupChargeQuantity(detail.Name, detail.ChargeBasis, detail.Quantity));
                continue;
            }

            // Keep explicit ocean-freight quantities per equipment type. Inland transport and
            // automatic fixed equipment costs still follow the shipment's equipment quantity.
            var followsAllEquipment =
                detail.CostDetailType == CostDetailType.InlandTransport
                || (ShipmentMode == ShipmentMode.Fcl && IsFlatPickupChargeName(detail.Name))
                || (detail.CostId.HasValue && detail.CostType == CostType.Fixed);

            if (followsAllEquipment && detail.ChargeBasis is ChargeBasis.PerContainer or ChargeBasis.PerTruck)
                detail.SetQuantity(ResolveChargeQuantity(detail.ChargeBasis));
        }
    }

    private static void ValidateDetail(
        string name,
        Guid currencyId,
        string currencyName,
        string currencyCode,
        decimal costAmount,
        decimal saleAmount
    )
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException("El nombre del detalle es obligatorio.");
        }

        if (
            currencyId == Guid.Empty
            || string.IsNullOrWhiteSpace(currencyName)
            || string.IsNullOrWhiteSpace(currencyCode)
        )
        {
            throw new InvalidOperationException("La moneda del detalle es obligatoria.");
        }

        if (costAmount < 0m || saleAmount < 0m)
        {
            throw new InvalidOperationException("Los montos del detalle no pueden ser negativos.");
        }
    }


    private static void ValidateRateTerms(string? includes, string? subjectTo, string? excludes)
    {
        static string TermKey(string value)
        {
            var normalized = System.Text.RegularExpressions.Regex.Replace(
                value.Trim().ToUpperInvariant(),
                @"[^\p{L}\p{N}]+",
                " "
            ).Trim();
            var qualifier = System.Text.RegularExpressions.Regex.Match(
                normalized,
                @"\s(?:USD|EUR|CRC|IVI|IVA|ITBMS|\d)"
            );
            return qualifier.Success && qualifier.Index > 0
                ? normalized[..qualifier.Index].Trim()
                : normalized;
        }

        static HashSet<string> Parse(string? value) => string.IsNullOrWhiteSpace(value)
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : value
                .Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries)
                .Select(TermKey)
                .Where(x => x.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var included = Parse(includes);
        var subject = Parse(subjectTo);
        var excluded = Parse(excludes);

        var duplicate = included.FirstOrDefault(subject.Contains)
            ?? included.FirstOrDefault(excluded.Contains)
            ?? subject.FirstOrDefault(excluded.Contains);

        if (duplicate is not null)
        {
            throw new InvalidOperationException(
                $"El ítem '{duplicate}' solo puede pertenecer a una categoría: Incluye, Sujeto a o No incluye."
            );
        }
    }

    private ChargeBasis ResolvePickupChargeBasis(string? name, ChargeBasis basis)
    {
        if (!IsFlatPickupChargeName(name)) return basis;
        return ShipmentMode == ShipmentMode.Fcl ? ChargeBasis.PerContainer : ChargeBasis.PerShipment;
    }

    private decimal ResolvePickupChargeQuantity(string? name, ChargeBasis basis, decimal requestedQuantity)
    {
        // A pickup is a single service for LCL/other modes but FCL is priced
        // per physical container. Ignore a stale quantity of 1 from legacy quotes.
        if (ShipmentMode == ShipmentMode.Fcl && IsFlatPickupChargeName(name))
            return ResolveChargeQuantity(ChargeBasis.PerContainer);
        return ResolveChargeQuantity(basis, requestedQuantity);
    }

    private static bool IsFlatPickupChargeName(string? name)
    {
        var value = name?.Trim() ?? string.Empty;
        return value.StartsWith("Recolecta", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("Recolección", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("Pickup", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("Pick up", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveCurrencyIso(string? code, string? name)
    {
        static string NormalizeCurrency(string? value) =>
            string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToUpperInvariant();

        var normalizedCode = NormalizeCurrency(code);
        var normalizedName = NormalizeCurrency(name);

        if (normalizedCode is "USD" or "CRC") return normalizedCode;
        if (normalizedName.Contains("USD", StringComparison.Ordinal)) return "USD";
        if (normalizedName.Contains("CRC", StringComparison.Ordinal)
            || normalizedName.Contains("COLON", StringComparison.Ordinal)
            || normalizedName.Contains("COLÓN", StringComparison.Ordinal))
            return "CRC";

        return normalizedCode;
    }

    private bool MatchesIncoterm(string expected)
    {
        var snapshot = $"{IncotermName} {IncotermCode}";
        return snapshot.Contains(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static Guid? NormalizeId(Guid? value) =>
        value.HasValue && value.Value != Guid.Empty ? value : null;

    private static string? Normalize(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
