using CustomCodeFramework.Core.Results;
using CustomCodeFramework.Cqrs.Commands;
using CustomCodeFramework.Persistence.Abstractions;
using Dhole.Pricing.Application.Abstractions.Auditing;
using Dhole.Pricing.Application.Abstractions.Cache;
using Dhole.Pricing.Application.Abstractions.Repositories;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Application.Auditing;
using Dhole.Pricing.Application.Services;
using Dhole.Pricing.Application.Features.Costs.GetCostsForSelect;
using Dhole.Pricing.Contracts.Rates.Response;
using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Domain.Rates;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Domain.Shared;

namespace Dhole.Pricing.Application.Features.Rates.UpdateRate;

public sealed class UpdateRateCommandHandler(
    IRateHeaderRepository rateHeaders,
    IRateRevisionRepository rateRevisions,
    IImportFclRateRepository importedRates,
    IRateFixedCostSynchronizer fixedCostSynchronizer,
    IRateExtraDetailResolver extraDetailResolver,
    RateCostValidationErrors costValidationErrors,
    IPricingConfigCatalogClient configCatalog,
    IPricingAuditService audit,
    IRateHeaderCacheService cache,
    IUnitOfWork unitOfWork
) : ICommandHandler<UpdateRateCommand, Result>
{
    private static readonly Guid OwnLclInternalAgentId = new("7f4ed7d4-60a3-4f69-90e0-e2e2b24b4c41");
    private const string OwnLclInternalAgentName = "Grupo Castro Fallas";
    private const string OwnLclInternalAgentCode = "GCF";
    private static readonly Guid LclInternalCarrierId = new("7f4ed7d4-60a3-4f69-90e0-e2e2b24b4c44");
    private const string LclInternalCarrierName = "No aplica (LCL)";
    private const string LclInternalCarrierCode = "LCL";
    private static readonly Guid LandInternalAgentId = new("7f4ed7d4-60a3-4f69-90e0-e2e2b24b4c42");
    private const string LandInternalAgentName = "Grupo Castro Fallas";
    private const string LandInternalAgentCode = "GCF";
    private static readonly Guid LandInternalCarrierId = new("7f4ed7d4-60a3-4f69-90e0-e2e2b24b4c43");
    private const string LandInternalCarrierName = "No aplica (terrestre)";
    private const string LandInternalCarrierCode = "LAND";
    private const string FtlInternalCarrierName = "TIGSA";
    private const string FtlInternalCarrierCode = "TIGSA";

    public async Task<Result> HandleAsync(
        UpdateRateCommand command,
        CancellationToken cancellationToken = default
    )
    {
        var rate = await rateHeaders.GetByIdWithDetailsAsync(command.Id, cancellationToken);

        if (rate is null || rate.IsDeleted)
        {
            return Result.Failure(PricingErrors.RateHeaderNotFound);
        }

        var wasDraft = rate.Status == RateStatus.Draft;
        if (command.SaveAsDraft && !wasDraft)
            return Result.Failure(PricingErrors.RateRevisionChanged);

        if (wasDraft && command.ExpectedRevisionNumber is null)
            return Result.Failure(PricingErrors.RateUpdateValidationFailed("Indique la revisión actual del borrador."));

        var updateReason = command.UpdateReason?.Trim();
        if (string.IsNullOrWhiteSpace(updateReason))
            return Result.Failure(PricingErrors.RateUpdateReasonIsRequired);

        // Una tarifa cerrada es inmutable porque representa una decisión comercial final.
        // Una tarifa vencida sí se puede editar para renovar su vigencia; al recalcularla
        // se volverá a marcar como vencida si ValidTo continúa en el pasado.
        if (rate.Status == Dhole.Pricing.Domain.Rates.Enums.RateStatus.Closed)
        {
            return Result.Failure(PricingErrors.RateInvalidStatus);
        }

        // A repeated submission of an earlier wizard version is not a new edit.
        if (command.ExpectedRevisionNumber is { } expectedRevision && rate.RevisionNumber != expectedRevision)
            return Result.Failure(PricingErrors.RateUpdateValidationFailed(
                "La cotización cambió desde que inició esta edición. Recargue la revisión actual antes de guardar."));

        if ((command.ClientAccountId.HasValue && command.ClientLeadId.HasValue) ||
            command.ClientAccountId == Guid.Empty || command.ClientLeadId == Guid.Empty)
            return Result.Failure(PricingErrors.RateUpdateValidationFailed(
                "Seleccione una cuenta o un prospecto CRM válido, no ambos."));

        // Conservar la versión anterior en el historial para CADA edición guardada,
        // no solo para cotizaciones previamente aceptadas.
        var previousRevision = RateRevisionSnapshotFactory.Capture(rate);
        var previousRevisionNumber = rate.RevisionNumber;
        var commercialStatusBeforeUpdate = rate.Status;

        if (rate.SourceImportFclRateId.HasValue && command.ShipmentMode != ShipmentMode.Fcl)
            return Result.Failure(PricingErrors.RateImportedStructureLocked);

        var ownLclWithoutAgent = command.ShipmentMode == ShipmentMode.Lcl && (
            command.AgentId == OwnLclInternalAgentId
            || rate.AgentId == OwnLclInternalAgentId
            || (
                command.AgentId == Guid.Empty
                && (
                    string.Equals(command.AgentCode, OwnLclInternalAgentCode, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(command.AgentName, OwnLclInternalAgentName, StringComparison.OrdinalIgnoreCase)
                )
            )
        );
        // La fuente coloader prevalece frente a la naviera histórica de una
        // cotización que comenzó como LCL propio. El detalle es la evidencia
        // persistida del proveedor actual, aun cuando Web envíe un CarrierId viejo.
        var isLclColoader = command.ShipmentMode == ShipmentMode.Lcl
            && (command.ExtraDetails ?? Array.Empty<UpsertRateExtraDetailCommandItem>())
                .Any(detail => (detail.Notes ?? string.Empty).Contains(
                    "Fuente LCL: Coloader", StringComparison.OrdinalIgnoreCase)
                    || (detail.Notes ?? string.Empty).Contains(
                        "LCL COLOADER", StringComparison.OrdinalIgnoreCase));
        var lclWithoutCarrier =
            command.ShipmentMode == ShipmentMode.Lcl
            && (command.CarrierId == Guid.Empty || isLclColoader);
        var landWithoutProvider = command.ShipmentMode is ShipmentMode.Ftl or ShipmentMode.Ltl;
        var airWithoutCarrier = AirCarrierPolicy.Applies(command.ShipmentMode);

        // Rehidratamos todos los selectores desde Config. De esta manera cambiar naviera,
        // agente, ruta, contenedor, moneda o Incoterm nunca persiste Name/Code enviados por Web.
        try
        {
            PricingConfigCatalogItem? agent = null;
            var requestedCatalogAgent = !landWithoutProvider
                && command.AgentId != Guid.Empty
                && command.AgentId != OwnLclInternalAgentId;
            if (requestedCatalogAgent)
            {
                agent = await configCatalog.GetActiveInGroupAsync(
                    command.AgentId, PricingConstants.CatalogSlugs.Agents, cancellationToken);
                if (agent is null)
                    return Result.Failure(PricingErrors.InvalidConfigCatalogReference(
                        "El agente", PricingConstants.CatalogSlugs.Agents));
            }
            else if (!ownLclWithoutAgent && !landWithoutProvider)
            {
                return Result.Failure(PricingErrors.InvalidConfigCatalogReference(
                    "El agente", PricingConstants.CatalogSlugs.Agents));
            }

            PricingConfigCatalogItem? carrier = null;
            if (!airWithoutCarrier && !landWithoutProvider && !lclWithoutCarrier && command.CarrierId != Guid.Empty)
            {
                carrier = await configCatalog.GetActiveInGroupAsync(
                    command.CarrierId, PricingConstants.CatalogSlugs.Carriers, cancellationToken);
                if (carrier is null)
                    return Result.Failure(PricingErrors.InvalidConfigCatalogReference(
                        "La naviera", PricingConstants.CatalogSlugs.Carriers));
            }
            else if (!airWithoutCarrier && !landWithoutProvider && !lclWithoutCarrier)
            {
                return Result.Failure(PricingErrors.InvalidConfigCatalogReference(
                    "La naviera", PricingConstants.CatalogSlugs.Carriers));
            }

            PricingConfigCatalogItem? lclGroupAgent = null;
            if (command.ShipmentMode == ShipmentMode.Lcl && command.LclGroupAgentId is { } groupAgentId && groupAgentId != Guid.Empty)
            {
                lclGroupAgent = await configCatalog.GetActiveInGroupAsync(
                    groupAgentId, PricingConstants.CatalogSlugs.Agents, cancellationToken);
                if (lclGroupAgent is null)
                    return Result.Failure(PricingErrors.InvalidConfigCatalogReference(
                        "El agente de Grupo Castro Fallas", PricingConstants.CatalogSlugs.Agents));
            }

            var pol = await configCatalog.GetActiveInGroupAsync(
                command.PolId, PricingConstants.CatalogSlugs.Pol, cancellationToken);
            if (pol is null)
                return Result.Failure(PricingErrors.InvalidConfigCatalogReference(
                    "El POL", PricingConstants.CatalogSlugs.Pol));

            var poe = await configCatalog.GetActiveInGroupAsync(
                command.PoeId, PricingConstants.CatalogSlugs.Poe, cancellationToken);
            if (poe is null)
                return Result.Failure(PricingErrors.InvalidConfigCatalogReference(
                    "El POE", PricingConstants.CatalogSlugs.Poe));

            PricingConfigCatalogItem? pod = null;
            if (command.PodId.HasValue && command.PodId.Value != Guid.Empty)
            {
                pod = await configCatalog.GetActiveInGroupAsync(
                    command.PodId, PricingConstants.CatalogSlugs.Pod, cancellationToken);
                if (pod is null)
                    return Result.Failure(PricingErrors.InvalidConfigCatalogReference(
                        "El POD", PricingConstants.CatalogSlugs.Pod));
            }

            var currency = await configCatalog.GetActiveInGroupAsync(
                command.CurrencyId, PricingConstants.CatalogSlugs.Currencies, cancellationToken);
            if (currency is null)
                return Result.Failure(PricingErrors.InvalidConfigCatalogReference(
                    "La moneda", PricingConstants.CatalogSlugs.Currencies));

            PricingConfigCatalogItem? incoterm = null;
            if (command.IncotermId.HasValue && command.IncotermId.Value != Guid.Empty)
            {
                incoterm = await configCatalog.GetActiveInGroupAsync(
                    command.IncotermId, PricingConstants.CatalogSlugs.Incoterms, cancellationToken);
                if (incoterm is null)
                    return Result.Failure(PricingErrors.RateInvalidIncoterm);
            }

            var normalizedServices = new List<RateServiceSelection>();
            foreach (var selected in command.Services ?? Array.Empty<RateServiceSelection>())
            {
                var service = await configCatalog.GetActiveInGroupAsync(
                    selected.Id, PricingConstants.CatalogSlugs.PricingServices, cancellationToken);
                if (service is null)
                    return Result.Failure(PricingErrors.InvalidConfigCatalogReference(
                        "El servicio de Pricing", PricingConstants.CatalogSlugs.PricingServices));
                normalizedServices.Add(new RateServiceSelection(
                    service.Id, service.SnapshotName(preferValue: true), service.Code));
            }

            var normalizedContainers = new List<UpdateRateContainerCommandItem>();
            var requestedContainers = command.Containers is { Count: > 0 }
                ? command.Containers
                : new[]
                {
                    new UpdateRateContainerCommandItem(
                        command.ContainerTypeId,
                        command.ContainerTypeName,
                        command.ContainerTypeCode,
                        command.ContainerQuantity
                    )
                };

            var isLandShipment = command.ShipmentMode is ShipmentMode.Ftl or ShipmentMode.Ltl;
            var equipmentCatalogSlug = command.ShipmentMode == ShipmentMode.Ftl
                ? PricingConstants.CatalogSlugs.LandEquipmentSizes
                : command.ShipmentMode == ShipmentMode.Ltl
                    ? PricingConstants.CatalogSlugs.LandEquipmentTypes
                    : PricingConstants.CatalogSlugs.ContainerTypes;
            IReadOnlyCollection<string> acceptedEquipmentCatalogSlugs = command.ShipmentMode switch
            {
                ShipmentMode.Ftl =>
                [
                    PricingConstants.CatalogSlugs.LandEquipmentSizes,
                    PricingConstants.CatalogSlugs.LandEquipmentTypes,
                    PricingConstants.CatalogSlugs.LandEquipmentKinds,
                ],
                ShipmentMode.Ltl =>
                [
                    PricingConstants.CatalogSlugs.LandEquipmentTypes,
                    PricingConstants.CatalogSlugs.LandEquipmentSizes,
                    PricingConstants.CatalogSlugs.LandEquipmentKinds,
                ],
                _ => [PricingConstants.CatalogSlugs.ContainerTypes],
            };
            var equipmentCatalogLabel = isLandShipment
                ? "La unidad terrestre"
                : "El tipo de contenedor";

            foreach (var requested in requestedContainers)
            {
                if (airWithoutCarrier && requestedContainers.Count == 1
                    && (requested.ContainerTypeId == Guid.Empty || requested.ContainerTypeId == AirRateFields.NoEquipmentId))
                {
                    normalizedContainers.Add(new UpdateRateContainerCommandItem(
                        AirRateFields.NoEquipmentId, AirRateFields.NoEquipmentName, AirRateFields.NoEquipmentCode, 1));
                    continue;
                }

                var containerType = await configCatalog.GetActiveInAnyGroupAsync(
                    requested.ContainerTypeId,
                    acceptedEquipmentCatalogSlugs,
                    cancellationToken
                );
                if (containerType is null || (airWithoutCarrier && !AirCarrierPolicy.IsAirEquipment(containerType)))
                    return Result.Failure(PricingErrors.InvalidConfigCatalogReference(
                        equipmentCatalogLabel, equipmentCatalogSlug));

                var unitWeights = requested.UnitWeightsKg;
                if (command.ShipmentMode is ShipmentMode.Fcl or ShipmentMode.Ftl
                    && command.ShipmentMode == rate.ShipmentMode
                    && (unitWeights is null || unitWeights.Count == 0))
                {
                    var persisted = rate.RateContainers.FirstOrDefault(x =>
                        x.ContainerTypeId == containerType.Id && x.Quantity == requested.Quantity);
                    if (persisted is not null && persisted.UnitWeightsKg.Count == requested.Quantity)
                        unitWeights = persisted.UnitWeightsKg;
                }
                normalizedContainers.Add(new UpdateRateContainerCommandItem(
                    containerType.Id, containerType.SnapshotName(), containerType.Code, requested.Quantity, unitWeights));
            }

            var normalizedPrimaryContainer = normalizedContainers[0];
            command = command with
            {
                LclGroupAgentId = command.ShipmentMode == ShipmentMode.Lcl ? lclGroupAgent?.Id ?? rate.LclGroupAgentId : null,
                LclGroupAgentName = command.ShipmentMode == ShipmentMode.Lcl ? lclGroupAgent?.SnapshotName() ?? rate.LclGroupAgentName : null,
                LclGroupAgentCode = command.ShipmentMode == ShipmentMode.Lcl ? lclGroupAgent?.Code ?? rate.LclGroupAgentCode : null,
                AgentId = landWithoutProvider
                    ? LandInternalAgentId
                    : agent?.Id ?? OwnLclInternalAgentId,
                AgentName = landWithoutProvider
                    ? LandInternalAgentName
                    : agent?.SnapshotName() ?? OwnLclInternalAgentName,
                AgentCode = landWithoutProvider
                    ? LandInternalAgentCode
                    : agent?.Code ?? OwnLclInternalAgentCode,
                CarrierId = airWithoutCarrier ? AirCarrierPolicy.Id : landWithoutProvider
                    ? LandInternalCarrierId
                    : lclWithoutCarrier ? LclInternalCarrierId : carrier!.Id,
                CarrierName = airWithoutCarrier ? AirCarrierPolicy.Name : landWithoutProvider
                    ? command.ShipmentMode == ShipmentMode.Ftl
                        ? FtlInternalCarrierName
                        : LandInternalCarrierName
                    : lclWithoutCarrier ? LclInternalCarrierName : carrier!.SnapshotName(),
                CarrierCode = airWithoutCarrier ? AirCarrierPolicy.Code : landWithoutProvider
                    ? command.ShipmentMode == ShipmentMode.Ftl
                        ? FtlInternalCarrierCode
                        : LandInternalCarrierCode
                    : lclWithoutCarrier ? LclInternalCarrierCode : carrier!.Code,
                PolId = pol.Id,
                PolName = pol.SnapshotName(),
                PolCode = pol.Code,
                PoeId = poe.Id,
                PoeName = poe.SnapshotName(),
                PoeCode = poe.Code,
                PodId = pod?.Id,
                PodName = pod?.SnapshotName(),
                PodCode = pod?.Code,
                ContainerTypeId = normalizedPrimaryContainer.ContainerTypeId,
                ContainerTypeName = normalizedPrimaryContainer.ContainerTypeName,
                ContainerTypeCode = normalizedPrimaryContainer.ContainerTypeCode,
                ContainerQuantity = normalizedContainers.Sum(x => x.Quantity),
                Containers = normalizedContainers,
                IncotermId = incoterm?.Id,
                IncotermName = incoterm?.SnapshotName(preferValue: true),
                IncotermCode = incoterm?.Code,
                CurrencyId = currency.Id,
                CurrencyName = currency.SnapshotName(),
                CurrencyCode = currency.Code,
                Services = normalizedServices,
                FreeDays = airWithoutCarrier ? 0 : command.FreeDays,
                OperationalConditions = airWithoutCarrier
                    ? (command.OperationalConditions ?? []).Where(condition => !AirRateFields.IsMaritimeCondition(condition)).ToArray()
                    : command.OperationalConditions,
            };
        }
        catch (InvalidOperationException)
        {
            return Result.Failure(PricingErrors.ConfigServiceUnavailable);
        }

        var existingDetails = rate.RateDetails.ToDictionary(x => x.Id);
        // Editing an existing quote must NEVER interpret the Incoterm as an
        // instruction to delete its already contracted Freight or other details.
        // The catalog/responsibility rules may suggest changes for a new quote,
        // but an existing quotation is an immutable base plus explicit user edits.
        var previousFreightDetailIds = existingDetails.Values
            .Where(detail => detail.CostDetailType == CostDetailType.Freight)
            .Select(detail => detail.Id)
            .ToHashSet();

        IReadOnlyCollection<UpsertRateExtraDetailCommandItem> requestedDetails =
            command.ExtraDetails ?? Array.Empty<UpsertRateExtraDetailCommandItem>();

        // El wizard puede reusar el mismo Id persistido para dos cargos de catálogos
        // distintos (por ejemplo dos HBL). Cada detalle persistido se actualiza una
        // sola vez; las otras líneas diferentes se crean sin Id para no perder cargos.
        var extraDetails = RateDetailUpdateInputNormalizer.Normalize(
            requestedDetails,
            existingDetails.ToDictionary(pair => pair.Key, pair => pair.Value.CostId)
        );

        // A full LCL snapshot missing its existing freight is incomplete, not a
        // request to delete it. Fail before mutating rate details or revision.
        if (command.ReplaceExtraDetails && command.ShipmentMode == ShipmentMode.Lcl
            && previousFreightDetailIds.Count > 0
            && !extraDetails.Any(detail => detail.CostDetailType == CostDetailType.Freight))
            return Result.Failure(PricingErrors.RateUpdateValidationFailed(
                "El flete internacional de la cotización no está en el guardado. Recargue la tarifa y conserve o actualice el flete antes de guardar."));

        var removedIds = (command.RemovedExtraDetailIds ?? Array.Empty<Guid>())
            .Where(x => x != Guid.Empty)
            .Distinct()
            .ToHashSet();

        // Freight/equipment and carrier/merchant choices are retained until an
        // explicit detail ID is submitted in RemovedExtraDetailIds. Omitted
        // details in an edit snapshot are never a delete operation.

        // An incomplete own-LCL wizard edit must not silently erase an already
        // billed Insurance or Manejos detail. Explicit user removal remains valid.
        if (command.ReplaceExtraDetails && command.ShipmentMode == ShipmentMode.Lcl)
        {
            var missingProtected = RateDetailUpdateInputNormalizer.MissingOwnLclProtectedDetailIds(
                extraDetails,
                existingDetails.Values.Select(detail =>
                    (detail.Id, detail.Name, detail.CostDetailType, detail.Notes)),
                removedIds);
            if (missingProtected.Count > 0)
                return Result.Failure(PricingErrors.RateUpdateValidationFailed(
                    "El guardado no incluye Seguro de carga o Manejos previamente registrados. Recargue la cotización y compruebe ambos cargos antes de guardar."));
        }

        // Fail closed on an incomplete full snapshot. Legacy clients may send
        // ReplaceExtraDetails=true but a missing row is not proof of user intent.
        // Explicit IDs in RemovedExtraDetailIds are the ONLY permitted deletions.
        // This guard runs before applying ANY financial mutations or rate revision.
        if (command.ReplaceExtraDetails)
        {
            var unexpectedMissingIds = RateDetailUpdateInputNormalizer
                .MissingPersistedDetailIds(extraDetails, existingDetails.Keys)
                .Where(id => !removedIds.Contains(id))
                .ToArray();
            if (unexpectedMissingIds.Length > 0)
                return Result.Failure(PricingErrors.RateUpdateValidationFailed(
                    $"El guardado no contiene {unexpectedMissingIds.Length} cargo(s) persistido(s). " +
                    "Recargue la cotización, verifique las líneas de Pantalla 7 " +
                    "y elimine únicamente cargos seleccionados expresamente."));
        }

        // Pantalla 7 is authoritative for persisted rate details during an edit.
        // Keep the original fixed-cost snapshot so the synchronizer can distinguish between
        // details that already belonged to the quote and new catalog costs discovered later.
        var automaticFixedCostIdsBeforeUpdate = existingDetails.Values
            .Where(IsAutomaticFixed)
            .Select(x => x.CostId!.Value)
            .ToHashSet();
        var explicitlyRemovedAutomaticFixedCostIds = removedIds
            .Where(existingDetails.ContainsKey)
            .Select(id => existingDetails[id])
            .Where(IsAutomaticFixed)
            .Select(x => x.CostId!.Value)
            .ToHashSet();

        var updatedIds = extraDetails.Where(x => x.Id.HasValue).Select(x => x.Id!.Value).ToArray();

        if (updatedIds.Any(removedIds.Contains))
        {
            return Result.Failure(PricingErrors.RateUpdateValidationFailed(
                "No se puede eliminar y actualizar el mismo detalle de tarifa en una sola solicitud."));
        }

        foreach (var requestedDetail in extraDetails.Where(x => x.Id.HasValue))
        {
            var id = requestedDetail.Id!.Value;

            // During an edit, Pantalla 7 is authoritative for the persisted line snapshot.
            // Automatic fixed details can legitimately receive a different CostId after
            // catalog rehydration/synchronization, so do not lock the line by its old CostId.
            // The resolver and fixed-cost synchronizer still validate/reconcile the requested
            // catalog data; here we only need to ensure that the persisted detail exists.
            if (!existingDetails.ContainsKey(id))
            {
                costValidationErrors.Add(PricingErrors.CostDetailNotFound, requestedDetail.CostId,
                    id, requestedDetail.Name, Array.FindIndex(requestedDetails.ToArray(), row => row.Id == id), "id");
            }
        }

        foreach (var id in removedIds)
        {
            if (!existingDetails.ContainsKey(id))
            {
                costValidationErrors.Add(PricingErrors.CostDetailNotFound, null,
                    id, "Detalle eliminado", Array.IndexOf(command.RemovedExtraDetailIds.ToArray(), id), "removedExtraDetailIds");
            }
        }

        if (costValidationErrors.Issues.Count > 0)
            return Result.Failure(PricingErrors.CostDetailNotFound);

        // Reuse exactly the contextual wizard projection for every new catalog
        // selection, evaluating each configured equipment type, not just the primary one.
        var costServiceIds = command.Services.Select(service => service.Id).ToArray();
        var costContainerTypes = command.Containers.Select(container => container.ContainerTypeId)
            .Append(command.ContainerTypeId).Where(id => id != Guid.Empty && id != AirRateFields.NoEquipmentId)
            .Select(id => (Guid?)id).Distinct().DefaultIfEmpty(null);
        var costContexts = costContainerTypes.Select(containerTypeId => new GetWizardCostsQuery(
            airWithoutCarrier ? null : command.CarrierId, command.AgentId, command.PolId, command.PoeId,
            command.PodId, command.IncotermId, command.ShipmentMode, costServiceIds,
            command.SourceImportFclRateId ?? rate.SourceImportFclRateId,
            command.TotalWeightKg > 0 ? command.TotalWeightKg : null,
            command.TotalPackages > 0 ? command.TotalPackages : command.TotalPallets > 0 ? command.TotalPallets : null,
            containerTypeId, command.StorageDays) { VolumeCbm = command.TotalVolumeCbm > 0 ? command.TotalVolumeCbm : null, OperationalConditions = command.OperationalConditions ?? [] }).ToArray();

        var resolvedDetails = new List<ResolvedRateExtraDetail>();
        Error? firstCostError = null;
        var requestedRows = requestedDetails.ToArray();
        var matchedIndices = new HashSet<int>();

        foreach (var detail in extraDetails)
        {
            if (airWithoutCarrier && !detail.Id.HasValue
                && AirRateFields.IsIncompatibleCost(detail.Name, detail.ChargeBasis?.ToString()))
                continue;

            var payloadIndex = Array.FindIndex(requestedRows,
                row => ReferenceEquals(row, detail));
            if (payloadIndex < 0)
                payloadIndex = Enumerable.Range(0, requestedRows.Length).FirstOrDefault(index =>
                    !matchedIndices.Contains(index) && (requestedRows[index] with { Id = detail.Id }) == detail, -1);
            matchedIndices.Add(payloadIndex);
            var persistedDetail = detail.Id.HasValue
                ? existingDetails.GetValueOrDefault(detail.Id.Value)
                : null;
            var historical = persistedDetail is not null && detail.CostId.HasValue
                && detail.CostId == persistedDetail.CostId;

            var normalizedDetailType = NormalizeLclDetailType(
                command.ShipmentMode,
                detail.Name,
                detail.CostDetailType
            );
            var normalizedChargeBasis = NormalizeLclChargeBasis(
                command.ShipmentMode,
                detail.Name,
                detail.ChargeBasis,
                detail.Notes
            );
            var normalizedQuantity = NormalizeLclDetailQuantity(
                command.ShipmentMode,
                detail.Name,
                detail.Quantity,
                command.TotalVolumeCbm,
                detail.Notes,
                command.TotalWeightKg,
                command.KgPerCbm
            );
            // Solo las unidades por encima de 21.500 kg generan recargo.
            if (command.ShipmentMode is ShipmentMode.Fcl or ShipmentMode.Ftl
                && RateContainerOverweightPolicy.IsOverweightDetail(detail.Name))
            {
                var overweightUnits = RateContainerOverweightPolicy.CountOverweight(
                    command.PoeName, command.Containers.SelectMany(x => x.UnitWeightsKg ?? []));
                if (command.ShipmentMode == ShipmentMode.Ftl && overweightUnits == 0
                    && !command.Containers.Any(container => container.UnitWeightsKg?.Any(weight => weight > 0m) == true)
                    && command.TotalWeightKg > RateContainerOverweightPolicy.ThresholdKg
                    && RateContainerOverweightPolicy.IsEligiblePoe(command.PoeName))
                    overweightUnits = 1;
                if (overweightUnits > 0) normalizedQuantity = overweightUnits;
            }

            var resolution = await extraDetailResolver.ResolveAsync(
                new RateExtraDetailInput(
                    detail.Id,
                    detail.CostId,
                    detail.Name,
                    normalizedDetailType,
                    detail.CostType,
                    detail.CurrencyId,
                    detail.CurrencyName,
                    detail.CurrencyCode,
                    detail.CostAmount,
                    detail.SaleAmount,
                    detail.Notes,
                    historical ? detail.Quantity : normalizedQuantity,
                    historical ? detail.ChargeBasis : normalizedChargeBasis,
                    detail.ApplyDestinationTax,
                    detail.DestinationTaxRate,
                    detail.BillToClient
                ) { PersistedDetail = persistedDetail, CatalogContexts = costContexts, CargoValue = command.CargoValue ?? rate.CargoValue },
                cancellationToken
            );

            if (!resolution.IsSuccess)
            {
                firstCostError ??= resolution.Error!;
                costValidationErrors.Add(resolution.Error!, detail.CostId, detail.Id,
                    detail.Name, payloadIndex, "costId");
                continue;
            }

            var resolved = resolution.Detail!;
            // Merge duplicate generated premiums, preserving their manual observations.
            if (resolved.CostDetailType == CostDetailType.Insurance && CargoInsurancePricingRules.IsGenerated(resolved.Notes))
            {
                var duplicateIndex = resolvedDetails.FindIndex(row => row.CostDetailType == CostDetailType.Insurance
                    && CargoInsurancePricingRules.IsGenerated(row.Notes));
                if (duplicateIndex >= 0)
                {
                    var primary = resolvedDetails[duplicateIndex];
                    resolvedDetails[duplicateIndex] = primary with
                    {
                        Notes = CargoInsurancePricingRules.MergeObservations(primary.Notes, resolved.Notes)
                    };
                    if (resolved.Id.HasValue && resolved.Id != primary.Id) removedIds.Add(resolved.Id.Value);
                    continue;
                }
            }
            resolvedDetails.Add(resolved);
        }

        if (firstCostError is not null)
            return Result.Failure(firstCostError);

        var containerSpecs = (command.Containers ?? Array.Empty<UpdateRateContainerCommandItem>())
            .Select(x => new RateContainerAllocationSpec(
                x.ContainerTypeId,
                x.ContainerTypeName,
                x.ContainerTypeCode,
                x.Quantity,
                x.UnitWeightsKg
            ))
            .ToArray();

        if (containerSpecs.Length == 0)
        {
            containerSpecs =
            [
                new RateContainerAllocationSpec(
                    command.ContainerTypeId,
                    command.ContainerTypeName,
                    command.ContainerTypeCode,
                    command.ContainerQuantity
                )
            ];
        }

        if (
            rate.SourceImportFclRateId.HasValue
            && (
                containerSpecs.Length != 1
                || containerSpecs[0].ContainerTypeId != rate.ContainerTypeId
            )
        )
        {
            return Result.Failure(PricingErrors.RateImportedStructureLocked);
        }

        if (!HasValidFreightDistribution(rate, command.ShipmentMode, extraDetails, containerSpecs,
                command.IncotermCode, command.IncotermName))
        {
            return Result.Failure(PricingErrors.RateInvalidFreightDistribution);
        }

        var primaryContainer = containerSpecs[0];
        var requestedContainerQuantity = containerSpecs.Sum(x => x.Quantity);
        var currentContainerSignature = rate.RateContainers.Count > 0
            ? rate.RateContainers
                .OrderBy(x => x.ContainerTypeId)
                .Select(x => $"{x.ContainerTypeId:N}:{x.Quantity}")
                .ToArray()
            : [$"{rate.ContainerTypeId:N}:{rate.ContainerQuantity}"];
        var requestedContainerSignature = containerSpecs
            .OrderBy(x => x.ContainerTypeId)
            .Select(x => $"{x.ContainerTypeId:N}:{x.Quantity}")
            .ToArray();
        var containersChanged = !currentContainerSignature.SequenceEqual(requestedContainerSignature);

        var agentId = command.AgentId;
        var agentName = command.AgentName;
        var agentCode = command.AgentCode;
        var carrierId = command.CarrierId;
        var carrierName = command.CarrierName;
        var carrierCode = command.CarrierCode;
        var polId = command.PolId;
        var polName = command.PolName;
        var polCode = command.PolCode;
        var poeId = command.PoeId;
        var poeName = command.PoeName;
        var poeCode = command.PoeCode;
        var podId = command.PodId;
        var podName = command.PodName;
        var podCode = command.PodCode;
        var containerTypeId = primaryContainer.ContainerTypeId;
        var containerTypeName = primaryContainer.ContainerTypeName;
        var containerTypeCode = primaryContainer.ContainerTypeCode;
        var incotermId = command.IncotermId;
        var incotermName = command.IncotermName;
        var incotermCode = command.IncotermCode;
        var currencyId = command.CurrencyId;
        var currencyName = command.CurrencyName;
        var currencyCode = command.CurrencyCode;
        var freeDays = command.FreeDays;
        // Date-only JSON is Unspecified; Npgsql timestamptz requires UTC.
        // Preserve the commercial calendar day, not the server's time-zone offset.
        var validFrom = RateValidityDateNormalizer.AsUtcCalendarDate(command.ValidFrom);
        var validTo = RateValidityDateNormalizer.AsUtcCalendarDate(command.ValidTo);
        // La vigencia comercial de la QUO se recibe del wizard: ValidFrom es la
        // fecha de carga/embarque, no la vigencia de la tarifa importada asociada.
        // El flete fuente se verifica como referencia, sin reescribir las fechas.
        if (wasDraft && !command.SaveAsDraft)
        {
            if (string.IsNullOrWhiteSpace(command.ClientName))
                return Result.Failure(PricingErrors.RateUpdateValidationFailed("Seleccione el cliente de la cotización."));
            if (!incotermId.HasValue)
                return Result.Failure(PricingErrors.RateUpdateValidationFailed("Seleccione el Incoterm de la cotización."));
            if (validFrom == default || validTo == default || validTo < validFrom)
                return Result.Failure(PricingErrors.RateInvalidValidityRange);
            var today = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTimeOffset.UtcNow, "America/Costa_Rica").Date;
            if (validTo.Date < today)
                return Result.Failure(PricingErrors.RateUpdateValidationFailed("Actualice la fecha de vigencia de la cotización."));
        }

        var sourceImportId = command.SourceImportFclRateId ?? rate.SourceImportFclRateId;
        if (command.ShipmentMode == ShipmentMode.Fcl && sourceImportId.HasValue)
        {
            var sourceFreight = await importedRates.GetByIdAsync(sourceImportId.Value, cancellationToken);
            if (sourceFreight is null || sourceFreight.IsDeleted)
                return Result.Failure(PricingErrors.ImportFclRateNotFound);

            // Conservar command.ValidFrom y command.ValidTo, incluso si son históricos.
        }
        var containerQuantity = requestedContainerQuantity;
        var transitTime = command.TransitDays.HasValue
            ? (command.TransitDays.Value > 0 ? $"{command.TransitDays.Value} días" : null)
            : command.TransitTime;

        var currentServiceIds = rate.RateServices.Select(x => x.ServiceId).OrderBy(x => x).ToArray();
        var requestedServiceIds = (command.Services ?? Array.Empty<RateServiceSelection>())
            .Select(x => x.Id).OrderBy(x => x).ToArray();
        var servicesChanged = !currentServiceIds.SequenceEqual(requestedServiceIds);
        var operationTypeChanged = rate.OperationType != command.OperationType;

        // La aplicabilidad de Cargos y Recargos depende del contexto comercial del costo,
        // no del tipo/cantidad de contenedor. Cambiar 40NOR -> 40HC, moneda o vigencia
        // no debe reconstruir ni podar RateDetails ya persistidos.
        var costSelectorsChanged =
            rate.AgentId != agentId
            || (!airWithoutCarrier && rate.CarrierId != carrierId)
            || rate.PolId != polId
            || rate.PoeId != poeId
            || rate.PodId != podId
            || rate.IncotermId != incotermId
            || rate.ShipmentMode != command.ShipmentMode
            || servicesChanged;

        var selectorsChanged =
            costSelectorsChanged
            || containersChanged
            || rate.CurrencyId != currencyId
            || operationTypeChanged;

        var headerBefore = PricingAuditSnapshots.From(rate);

        var detailBefore = updatedIds
            .Concat(removedIds)
            .Distinct()
            .ToDictionary(id => id, id => PricingAuditSnapshots.From(existingDetails[id]));

        var addedDetails = new List<RateDetail>();
        var modifiedDetails = new List<RateDetail>();
        var automaticallyApprovedLowMargin = false;
        object? automaticApprovalBefore = null;

        try
        {
            rate.Update(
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
                command.ClientName,
                command.IdtraNumber,
                command.QuoNumber,
                command.Includes,
                SanitizeSubjectToForExcludedDetails(command.SubjectTo, extraDetails),
                command.Excludes,
                transitTime,
                command.RateType,
                command.UpdatedBy
            );
            rate.ConfigureLclGroupAgent(command.LclGroupAgentId, command.LclGroupAgentName, command.LclGroupAgentCode);
            rate.ReassignClientForRevision(command.ClientAccountId, command.ClientLeadId, command.UpdatedBy);
            rate.ConfigureExecutive(command.ExecutiveName);
            rate.ConfigureCarrierDetails(command.CarrierRoute, command.CarrierComments, command.UpdatedBy);
            // Null conserva referencias existentes de clientes que aún usan el contrato anterior.
            // Cadena vacía permite limpiarlas desde el wizard.
            if (command.OtherReferences is not null)
                rate.SetOtherReferences(command.OtherReferences, command.UpdatedBy);
            rate.ConfigureManualCommercialPresentation(command.ManualAllInPresentation, command.UpdatedBy);
            rate.ConfigureCommercialPresentation(command.UseAllInPresentation, command.UpdatedBy);
            if (command.FinalBackupStorageIds is not null)
                rate.ConfigureFinalBackupStorageIds(command.FinalBackupStorageIds);
            rate.SetOperationType(command.OperationType, command.UpdatedBy);
            rate.ConfigureServices(command.Services, command.UpdatedBy);
            var pickupAddress = ResolvePickupAddress(
                command.ShipmentMode,
                command.IncotermName,
                command.IncotermCode,
                command.PickupAddress,
                command.CargoLines,
                rate.PickupAddress,
                rate.CargoLinesJson
            );
            var preserveExistingPickupLocation =
                command.ShipmentMode == ShipmentMode.Lcl
                && !string.IsNullOrWhiteSpace(pickupAddress)
                && string.Equals(pickupAddress, rate.PickupAddress, StringComparison.OrdinalIgnoreCase);

            rate.ConfigurePickupLocation(
                command.WarehouseId
                    ?? (preserveExistingPickupLocation && IsIncoterm(command.IncotermName, command.IncotermCode, "FCA")
                        ? rate.WarehouseId
                        : null),
                pickupAddress,
                command.PickupLatitude
                    ?? (preserveExistingPickupLocation ? rate.PickupLatitude : null),
                command.PickupLongitude
                    ?? (preserveExistingPickupLocation ? rate.PickupLongitude : null)
            );
            if (!string.IsNullOrWhiteSpace(command.PickupLocationsJson)
                || !IsIncoterm(command.IncotermName, command.IncotermCode, "EXW"))
            {
                rate.ConfigurePickupLocations(command.PickupLocationsJson);
            }

            rate.ConfigureInlandServiceLocations(command.InlandServiceLocationsJson);

            if (command.ExchangeRateApplied is > 0m || command.ExchangeRateSale is > 0m)
            {
                var appliedRate = command.ExchangeRateApplied is > 0m
                    ? command.ExchangeRateApplied.Value
                    : command.ExchangeRateSale!.Value;
                var purchaseRate = command.ExchangeRatePurchase is > 0m
                    ? command.ExchangeRatePurchase
                    : rate.ExchangeRatePurchase;
                var saleRate = command.ExchangeRateSale is > 0m
                    ? command.ExchangeRateSale
                    : rate.ExchangeRateSale;
                var exchangeChanged =
                    purchaseRate != rate.ExchangeRatePurchase
                    || saleRate != rate.ExchangeRateSale
                    || appliedRate != rate.ExchangeRateApplied;

                rate.ConfigureExchangeRateSnapshot(
                    purchaseRate,
                    saleRate,
                    appliedRate,
                    exchangeChanged ? DateTime.UtcNow.Date : rate.ExchangeRateDate,
                    DateTime.UtcNow,
                    exchangeChanged ? "Wizard Pricing · ajuste manual" : rate.ExchangeRateSource ?? "Wizard Pricing",
                    exchangeChanged || rate.ExchangeRateManualOverride,
                    command.UpdatedBy
                );
            }

            rate.ReplaceContainerAllocations(containerSpecs, command.UpdatedBy);

            // La suma de pesos por contenedor es autoritativa para FCL/FTL.
            // La descripción de carga puede seguir guardada con peso 0 sin anularla.
            var equipmentWeightKg = containerSpecs.Sum(x => x.UnitWeightsKg?.Sum() ?? 0m);
            var effectiveDeclaredWeightKg =
                command.ShipmentMode is ShipmentMode.Fcl or ShipmentMode.Ftl && equipmentWeightKg > 0m
                    ? equipmentWeightKg
                    : command.TotalWeightKg;
            var cargoProfile = RateCargoProfileFactory.Create(
                command.ShipmentMode,
                command.KgPerCbm,
                command.CargoLines,
                command.TotalPackages,
                command.TotalPallets,
                effectiveDeclaredWeightKg,
                command.TotalVolumeCbm,
                command.ContainerTypeCode
            );
            var previous = rate.GetCargoMeasurements();
            var overrides = command.CargoMeasurements ?? previous?.Overrides;
            static object BillingInputs(RateCargoLineDto line) =>
                new { line.Packages, line.Pallets, line.WeightKg, line.LengthCm, line.WidthCm, line.HeightCm,
                    line.RecordedVolumeCbm, line.IsStackable };
            var physicalChanged = command.IsOperationsAmendment &&
                (rate.ShipmentMode != command.ShipmentMode || rate.KgPerCbm != cargoProfile.KgPerCbm ||
                 rate.TotalPackages != cargoProfile.TotalPackages || rate.TotalPallets != cargoProfile.TotalPallets ||
                 rate.TotalWeightKg != (overrides?.PhysicalWeightKg ?? cargoProfile.TotalWeightKg) ||
                 rate.TotalVolumeCbm != (overrides?.PhysicalVolumeCbm ?? cargoProfile.TotalVolumeCbm) ||
                 overrides?.AirFactor != previous?.Overrides.AirFactor ||
                 !RateCargoProfileFactory.Deserialize(rate.GetCargoLinesJson()).Select(BillingInputs)
                    .SequenceEqual(RateCargoProfileFactory.Deserialize(cargoProfile.CargoLinesJson).Select(BillingInputs)));
            if (physicalChanged && RateCargoMeasurements.Applies(command.ShipmentMode))
            {
                overrides ??= new(null, null, null, null);
                overrides = overrides with
                {
                    ChargeableVolumeCbm = overrides.ChargeableVolumeCbm == previous?.Overrides.ChargeableVolumeCbm
                        ? null : overrides.ChargeableVolumeCbm,
                    ChargeableWeightKg = overrides.ChargeableWeightKg == previous?.Overrides.ChargeableWeightKg
                        ? null : overrides.ChargeableWeightKg
                };
            }
            var refreshBilling = command.IsOperationsAmendment && (physicalChanged || overrides != previous?.Overrides);
            if (command.IsOperationsAmendment && command.ShipmentMode == ShipmentMode.Lcl &&
                command.OperationsLclVolume is { } operational && overrides?.AirFactor is null)
            {
                var measures = operational.Calculate(rate.TotalWeightKg, cargoProfile.KgPerCbm);
                cargoProfile = cargoProfile with
                {
                    TotalVolumeCbm = measures.PhysicalVolumeCbm,
                    TotalWeightKg = measures.PhysicalWeightKg,
                    ChargeableVolumeCbm = measures.ChargeableVolumeCbm,
                    CargoLinesJson = measures.Store(cargoProfile.CargoLinesJson)
                };
                refreshBilling = true;
            }
            else cargoProfile = cargoProfile.WithMeasurements(command.ShipmentMode, overrides);
            rate.ConfigureCargoValue(command.CargoValue ?? rate.CargoValue);
            rate.ConfigureStorageDays(command.StorageDays);
            rate.ConfigureShipment(
                command.ShipmentMode,
                cargoProfile.TotalPackages,
                cargoProfile.TotalPallets,
                cargoProfile.TotalWeightKg,
                cargoProfile.TotalVolumeCbm,
                cargoProfile.KgPerCbm,
                cargoProfile.CargoLinesJson,
                command.UpdatedBy,
                cargoProfile.ChargeableVolumeCbm
            );

            foreach (var id in removedIds)
            {
                rate.RemoveRateDetail(id, command.UpdatedBy);
            }

            foreach (var detail in resolvedDetails)
            {
                if (detail.Id.HasValue)
                {
                    var chargeBasis = detail.ChargeBasis ?? DefaultChargeBasis(command.ShipmentMode, detail.CostDetailType);
                    var current = rate.RateDetails.First(x => x.Id == detail.Id.Value);

                    // The wizard sends the complete detail snapshot, but only the line that
                    // actually changed should be mutated/audited. This keeps edits lossless
                    // when a single Costos y recargos item changed in the catalog.
                    if (!HasResolvedDetailChanged(current, detail, chargeBasis))
                        continue;

                    rate.UpdateRateDetail(
                        detail.Id.Value,
                        detail.CostId,
                        detail.Name,
                        detail.CostDetailType,
                        detail.CostType,
                        chargeBasis,
                        detail.CurrencyId,
                        detail.CurrencyName,
                        detail.CurrencyCode,
                        detail.CostAmount,
                        detail.SaleAmount,
                        detail.Notes,
                        detail.Quantity ?? 1m,
                        command.UpdatedBy
                    );

                    var modified = rate.RateDetails.First(x => x.Id == detail.Id.Value);
                    modified.ConfigureDestinationTax(
                        detail.ApplyDestinationTax,
                        detail.DestinationTaxRate
                    );
                    modified.ConfigureBillToClient(detail.BillToClient);
                    modifiedDetails.Add(modified);
                }
                else
                {
                    var chargeBasis = detail.ChargeBasis ?? DefaultChargeBasis(command.ShipmentMode, detail.CostDetailType);
                    var added = rate.AddRateDetail(
                        rate.Id,
                        detail.CostId,
                        detail.Name,
                        detail.CostDetailType,
                        detail.CostType,
                        chargeBasis,
                        detail.CurrencyId,
                        detail.CurrencyName,
                        detail.CurrencyCode,
                        detail.CostAmount,
                        detail.SaleAmount,
                        detail.Notes,
                        quantity: detail.Quantity ?? 1m,
                        updatedBy: command.UpdatedBy
                    );

                    added.ConfigureDestinationTax(
                        detail.ApplyDestinationTax,
                        detail.DestinationTaxRate
                    );
                    added.ConfigureBillToClient(detail.BillToClient);
                    addedDetails.Add(added);
                }
            }

            // No automatic fixed-cost synchronization on an existing quote.
            // Changing carrier, POE, Incoterm or services only proposes new costs
            // for explicit confirmation. Existing RateDetail IDs and financial
            // amounts are authoritative; CreateRate still performs catalog sync.
            if (refreshBilling) rate.RefreshAmendmentCargoQuantities();
            rate.SetAmounts(command.UpdatedBy, asDraft: command.SaveAsDraft);

            if (wasDraft && !command.SaveAsDraft && rate.TotalSaleAmount <= 0m)
                return Result.Failure(PricingErrors.RateUpdateValidationFailed(
                    "Agregue líneas de costos y ventas con un total de venta mayor que cero."));

            if (!wasDraft && rate.RequiredApproval && command.CanApproveLowMargin)
            {
                automaticApprovalBefore = PricingAuditSnapshots.From(rate);
                rate.SetApprovalMargin(
                    command.UpdatedBy,
                    isApproved: true,
                    openAfterAutomaticApproval: true
                );
                automaticallyApprovedLowMargin = true;
            }

            // Guardar una nueva revisión invalida el envío comercial anterior.
            // SetAmounts deja la revisión en Open o PendingApproval; Pricing deberá
            // reenviarla explícitamente tras revisar los cambios y, si aplica, aprobar el margen.

            // Permite renovar una tarifa Expired. Si la nueva vigencia sigue vencida,
            // conserva Expired en vez de reabrirla accidentalmente por SetAmounts().
            rate.MarkExpired(DateTime.UtcNow, command.UpdatedBy);
        }
        catch (InvalidOperationException exception) when (
            exception.Message.StartsWith("Config.", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("Config devolvió", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("de Config", StringComparison.OrdinalIgnoreCase)
        )
        {
            return Result.Failure(PricingErrors.ConfigServiceUnavailable);
        }
        catch (InvalidOperationException exception)
        {
            // Antes cualquier validación de datos terminaba reportándose como un error
            // de estado, ocultando la causa real al frontend.
            return Result.Failure(PricingErrors.RateUpdateValidationFailed(exception.Message));
        }

        // Solo una actualización validada crea una revisión. Las lecturas, el
        // PDF y las operaciones rechazadas no modifican el contador.
        await rateRevisions.AddAsync(
            RateRevision.Create(
                rate.Id, previousRevisionNumber, previousRevision.Status, previousRevision.RateName,
                previousRevision.IdtraNumber, previousRevision.QuoNumber, previousRevision.TotalSaleUsd,
                previousRevision.TotalSaleCrc, previousRevision.MarginPercentage, previousRevision.Json, command.UpdatedBy
            ),
            cancellationToken
        );

        if (commercialStatusBeforeUpdate == RateStatus.AcceptedByClient)
            rate.BeginRevision(command.UpdatedBy, updateReason);
        else
            rate.AdvanceRevision(command.UpdatedBy, updateReason);

        await audit.PublishAsync(
            new PricingAuditEvent(
                EventType: PricingAuditEventTypes.RateHeaderUpdated,
                Action: PricingAuditActions.Updated,
                EntityType: PricingAuditEntityTypes.RateHeader,
                EntityId: rate.Id,
                ActorUserId: command.UpdatedBy,
                Before: headerBefore,
                After: PricingAuditSnapshots.From(rate),
                Payload: new
                {
                    command.CargoTeamId,
                    SelectorsChanged = selectorsChanged,
                    CostSelectorsChanged = costSelectorsChanged,
                    AddedDetailIds = addedDetails.Select(x => x.Id).ToArray(),
                    UpdatedDetailIds = modifiedDetails.Select(x => x.Id).ToArray(),
                    RemovedDetailIds = removedIds.ToArray(),
                    rate.TotalCostAmount,
                    rate.TotalSaleAmount,
                    rate.TotalUtilityAmount,
                    rate.MarginPercentage,
                    rate.RequiredApproval,
                    Status = rate.Status.ToString(),
                    AutomaticallyApprovedLowMargin = automaticallyApprovedLowMargin,
                    UpdateReason = updateReason,
                }
            ),
            cancellationToken
        );

        if (automaticallyApprovedLowMargin)
        {
            await audit.PublishAsync(
                new PricingAuditEvent(
                    EventType: PricingAuditEventTypes.RateHeaderApprovalChanged,
                    Action: PricingAuditActions.Approved,
                    EntityType: PricingAuditEntityTypes.RateHeader,
                    EntityId: rate.Id,
                    ActorUserId: command.UpdatedBy,
                    Before: automaticApprovalBefore,
                    After: PricingAuditSnapshots.From(rate),
                    Payload: new
                    {
                        rate.Id,
                        rate.MarginPercentage,
                        rate.RequiredApproval,
                        Status = rate.Status.ToString(),
                        AutomaticallyApprovedByScope = true,
                    }
                ),
                cancellationToken
            );
        }

        foreach (var detail in addedDetails)
        {
            await audit.PublishAsync(
                new PricingAuditEvent(
                    EventType: PricingAuditEventTypes.RateDetailAdded,
                    Action: PricingAuditActions.Added,
                    EntityType: PricingAuditEntityTypes.RateDetail,
                    EntityId: detail.Id,
                    ActorUserId: command.UpdatedBy,
                    After: PricingAuditSnapshots.From(detail),
                    Payload: new
                    {
                        RateHeaderId = rate.Id,
                        RateDetailId = detail.Id,
                        detail.CostId,
                        CostType = detail.CostType.ToString(),
                        CostDetailType = detail.CostDetailType.ToString(),
                    }
                ),
                cancellationToken
            );
        }

        foreach (var detail in modifiedDetails)
        {
            await audit.PublishAsync(
                new PricingAuditEvent(
                    EventType: PricingAuditEventTypes.RateDetailUpdated,
                    Action: PricingAuditActions.Updated,
                    EntityType: PricingAuditEntityTypes.RateDetail,
                    EntityId: detail.Id,
                    ActorUserId: command.UpdatedBy,
                    Before: detailBefore[detail.Id],
                    After: PricingAuditSnapshots.From(detail),
                    Payload: new
                    {
                        RateHeaderId = rate.Id,
                        RateDetailId = detail.Id,
                        detail.CostId,
                        detail.CostAmount,
                        detail.SaleAmount,
                        detail.UtilityAmount,
                    }
                ),
                cancellationToken
            );
        }

        foreach (var removedId in removedIds)
        {
            await audit.PublishAsync(
                new PricingAuditEvent(
                    EventType: PricingAuditEventTypes.RateDetailRemoved,
                    Action: PricingAuditActions.Removed,
                    EntityType: PricingAuditEntityTypes.RateDetail,
                    EntityId: removedId,
                    ActorUserId: command.UpdatedBy,
                    Before: detailBefore[removedId],
                    Payload: new { RateHeaderId = rate.Id, RateDetailId = removedId }
                ),
                cancellationToken
            );
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);

        await cache.RemoveRateHeaderCacheAsync(rate.Id, cancellationToken);

        return Result.Success();
    }

    private static string? ResolvePickupAddress(
        ShipmentMode shipmentMode,
        string? incotermName,
        string? incotermCode,
        string? requestedPickupAddress,
        IReadOnlyCollection<RateCargoLineCommandItem> cargoLines,
        string? existingPickupAddress,
        string? existingCargoLinesJson
    )
    {
        if (!IsPickupIncoterm(incotermName, incotermCode))
            return null;

        if (!string.IsNullOrWhiteSpace(requestedPickupAddress))
            return requestedPickupAddress.Trim();

        if (shipmentMode != ShipmentMode.Lcl)
            return null;

        foreach (var line in cargoLines)
        {
            var extracted = ExtractPickupAddress(line.Description);
            if (!string.IsNullOrWhiteSpace(extracted))
                return extracted;
        }

        foreach (var line in RateCargoProfileFactory.Deserialize(existingCargoLinesJson))
        {
            var extracted = ExtractPickupAddress(line.Description);
            if (!string.IsNullOrWhiteSpace(extracted))
                return extracted;
        }

        // LCL edits must be lossless. If the current UI did not send the pickup
        // again, keep the dedicated value already persisted on the quotation.
        return string.IsNullOrWhiteSpace(existingPickupAddress)
            ? null
            : existingPickupAddress.Trim();
    }

    private static bool IsPickupIncoterm(string? incotermName, string? incotermCode) =>
        IsIncoterm(incotermName, incotermCode, "EXW")
        || IsIncoterm(incotermName, incotermCode, "FCA");

    private static bool IsIncoterm(string? incotermName, string? incotermCode, string expected)
    {
        var value = $"{incotermName} {incotermCode}";
        return value.Contains(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static string? ExtractPickupAddress(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return null;

        var markers = new[] { "Recolecta:", "Recolección:", "Recoleccion:", "Pickup:" };
        foreach (var marker in markers)
        {
            var markerIndex = description.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (markerIndex < 0)
                continue;

            var value = description[(markerIndex + marker.Length)..].Trim();
            var stop = value.Length;
            foreach (var separator in new[] { "\r", "\n", " · ", " | " })
            {
                var separatorIndex = value.IndexOf(separator, StringComparison.Ordinal);
                if (separatorIndex >= 0 && separatorIndex < stop)
                    stop = separatorIndex;
            }

            value = value[..stop].Trim();
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        return null;
    }


    private static CostDetailType NormalizeLclDetailType(
        ShipmentMode shipmentMode,
        string? name,
        CostDetailType detailType
    )
    {
        if (shipmentMode != ShipmentMode.Lcl)
            return detailType;

        var normalizedName = NormalizeLclDetailName(name);
        return normalizedName is "PICK UP" or "PICKUP" or "RECOLECTA" or "RECOLECCION"
            ? CostDetailType.OriginCharge
            : detailType;
    }

    private static ChargeBasis? NormalizeLclChargeBasis(
        ShipmentMode shipmentMode,
        string? name,
        ChargeBasis? chargeBasis,
        string? notes
    )
    {
        if (shipmentMode != ShipmentMode.Lcl)
            return chargeBasis;

        var normalizedName = NormalizeLclDetailName(name);
        if (normalizedName == "CFS")
            return IsOwnLclMatrixDetail(notes) ? ChargeBasis.PerChargeableCbm : ChargeBasis.PerCbm;

        if (normalizedName is "PICK UP" or "PICKUP" or "RECOLECTA" or "RECOLECCION")
            return ChargeBasis.PerShipment;

        return chargeBasis;
    }

    private static decimal? NormalizeLclDetailQuantity(
        ShipmentMode shipmentMode,
        string? name,
        decimal? quantity,
        decimal totalVolumeCbm,
        string? notes,
        decimal totalWeightKg,
        decimal kgPerCbm
    )
    {
        if (shipmentMode != ShipmentMode.Lcl)
            return quantity;

        var normalizedName = NormalizeLclDetailName(name);
        if (normalizedName == "CFS")
        {
            if (IsOwnLclMatrixDetail(notes))
            {
                // Same minimum as own-LCL freight; never overwrite a billable
                // quantity with the physical CBM received from the browser.
                var byWeight = totalWeightKg / Math.Max(1m, kgPerCbm);
                return Math.Max(1m, Math.Max(quantity.GetValueOrDefault(),
                    Math.Max(totalVolumeCbm, byWeight)));
            }
            return totalVolumeCbm > 0m ? totalVolumeCbm : quantity;
        }

        if (normalizedName is "PICK UP" or "PICKUP" or "RECOLECTA" or "RECOLECCION")
            return 1m;

        return quantity;
    }

    private static bool IsOwnLclMatrixDetail(string? notes) =>
        !string.IsNullOrWhiteSpace(notes)
        && (notes.Contains("LCL PROPIO", StringComparison.OrdinalIgnoreCase)
            || notes.Contains("ConsolidadoId:", StringComparison.OrdinalIgnoreCase)
            || notes.Contains("Fuente LCL: Propio", StringComparison.OrdinalIgnoreCase));

    private static string NormalizeLclDetailName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;

        return name.Trim()
            .ToUpperInvariant()
            .Replace("Ó", "O", StringComparison.Ordinal)
            .Replace("Í", "I", StringComparison.Ordinal)
            .Replace("Á", "A", StringComparison.Ordinal)
            .Replace("É", "E", StringComparison.Ordinal)
            .Replace("Ú", "U", StringComparison.Ordinal)
            .Replace("-", " ", StringComparison.Ordinal)
            .Replace("_", " ", StringComparison.Ordinal);
    }

    private static bool HasResolvedDetailChanged(
        RateDetail current,
        ResolvedRateExtraDetail requested,
        ChargeBasis chargeBasis
    )
    {
        var requestedApplyDestinationTax =
            requested.ApplyDestinationTax && requested.DestinationTaxRate > 0m;
        var requestedDestinationTaxRate =
            requestedApplyDestinationTax ? requested.DestinationTaxRate : 0m;

        return current.CostId != requested.CostId
            || !string.Equals(current.Name, requested.Name.Trim(), StringComparison.Ordinal)
            || current.CostDetailType != requested.CostDetailType
            || current.CostType != requested.CostType
            || current.ChargeBasis != chargeBasis
            || current.CurrencyId != requested.CurrencyId
            || !string.Equals(current.CurrencyName, requested.CurrencyName.Trim(), StringComparison.Ordinal)
            || !string.Equals(current.CurrencyCode, requested.CurrencyCode.Trim(), StringComparison.OrdinalIgnoreCase)
            || current.CostAmount != requested.CostAmount
            || current.SaleAmount != requested.SaleAmount
            || current.Quantity != requested.Quantity.GetValueOrDefault(1m)
            || !string.Equals(NormalizeDetailText(current.Notes), NormalizeDetailText(requested.Notes), StringComparison.Ordinal)
            || current.ApplyDestinationTax != requestedApplyDestinationTax
            || current.DestinationTaxRate != requestedDestinationTaxRate
            || !string.Equals(
                NormalizeDetailText(current.BillToClient),
                NormalizeDetailText(requested.BillToClient),
                StringComparison.Ordinal
            );
    }

    private static string? NormalizeDetailText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static ChargeBasis DefaultChargeBasis(ShipmentMode shipmentMode, CostDetailType detailType)
    {
        if (detailType == CostDetailType.Documentation)
            return ChargeBasis.PerDocument;

        if (detailType is not (CostDetailType.Freight or CostDetailType.InlandTransport))
            return ChargeBasis.PerShipment;
        return shipmentMode switch
        {
            ShipmentMode.Fcl => ChargeBasis.PerContainer,
            ShipmentMode.Ftl => ChargeBasis.PerTruck,
            ShipmentMode.Lcl or ShipmentMode.Ltl => ChargeBasis.PerChargeableCbm,
            _ => ChargeBasis.PerShipment,
        };
    }

    private static bool HasValidFreightDistribution(
        RateHeader rate,
        ShipmentMode shipmentMode,
        IReadOnlyCollection<UpsertRateExtraDetailCommandItem> details,
        IReadOnlyCollection<RateContainerAllocationSpec> containers,
        string? incotermCode,
        string? incotermName
    )
    {
        // Keep parameters for call-site compatibility: an Incoterm never makes
        // an explicitly quoted freight line invalid. A missing freight line
        // means the quotation is for other contracted services only.
        _ = incotermCode;
        _ = incotermName;
        var equipmentCodes = containers.Select(item => item.ContainerTypeCode).ToArray();
        if (equipmentCodes.Any(RateFreightDistributionPolicy.IsSpecialMaritimeEquipment))
        {
            return RateFreightDistributionPolicy.IsValidSpecialMaritime(shipmentMode, equipmentCodes,
                details.Where(detail => detail.CostDetailType == CostDetailType.Freight)
                    .Select(detail => detail.ChargeBasis).ToArray(), rate.SourceImportFclRateId.HasValue);
        }
        if (rate.SourceImportFclRateId.HasValue) return true;

        return RateFreightDistributionPolicy.IsValid(
            shipmentMode,
            containers.Select(item => item.Quantity).ToArray(),
            details.Where(detail => detail.CostDetailType == CostDetailType.Freight)
                .Select(detail => detail.Quantity).ToArray());
    }

    private static string? SanitizeSubjectToForExcludedDetails(
        string? subjectTo,
        IReadOnlyCollection<UpsertRateExtraDetailCommandItem> details
    )
    {
        if (string.IsNullOrWhiteSpace(subjectTo)) return subjectTo;
        if (details.Any(detail => IsEmptyContainerReturn(detail.Name))) return subjectTo;

        var lines = subjectTo
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => !IsEmptyContainerReturn(line))
            .ToArray();

        return lines.Length == 0 ? null : string.Join(Environment.NewLine, lines);
    }

    private static bool IsEmptyContainerReturn(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;

        var normalized = value
            .Trim()
            .ToLowerInvariant()
            .Replace("á", "a", StringComparison.Ordinal)
            .Replace("é", "e", StringComparison.Ordinal)
            .Replace("í", "i", StringComparison.Ordinal)
            .Replace("ó", "o", StringComparison.Ordinal)
            .Replace("ú", "u", StringComparison.Ordinal)
            .Replace("ü", "u", StringComparison.Ordinal);

        return normalized.Contains("retiro vacio", StringComparison.Ordinal)
            || normalized.Contains("retiro de vacio", StringComparison.Ordinal);
    }

    private static bool IsAutomaticFixed(RateDetail detail)
    {
        return detail.CostId.HasValue && detail.CostType == CostType.Fixed;
    }
}
