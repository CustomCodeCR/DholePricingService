using CustomCodeFramework.Core.Results;
using CustomCodeFramework.Cqrs.Commands;
using CustomCodeFramework.Persistence.Abstractions;
using Dhole.Pricing.Application.Abstractions.Auditing;
using Dhole.Pricing.Application.Abstractions.Cache;
using Dhole.Pricing.Application.Abstractions.Repositories;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Application.Auditing;
using Dhole.Pricing.Application.Services;
using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Domain.Shared;

namespace Dhole.Pricing.Application.Features.Rates.DuplicateRate;

public sealed class DuplicateRateCommandHandler(
    IRateHeaderRepository rateHeaders,
    IRateCodeGenerator rateCodeGenerator,
    IRateFixedCostSynchronizer fixedCostSynchronizer,
    IPricingConfigCatalogClient configCatalog,
    IPricingExchangeRateProvider exchangeRateProvider,
    IPricingAuditService audit,
    IRateHeaderCacheService cache,
    IUnitOfWork unitOfWork
) : ICommandHandler<DuplicateRateCommand, Result<Guid>>
{
    public async Task<Result<Guid>> HandleAsync(
        DuplicateRateCommand command,
        CancellationToken cancellationToken = default
    )
    {
        var source = await rateHeaders.GetByIdWithDetailsAsync(command.Id, cancellationToken);

        if (source is null || source.IsDeleted)
        {
            return Result.Failure<Guid>(PricingErrors.RateHeaderNotFound);
        }

        if (command.ApplyTariff || command.IdenticalCopy)
        {
            // Future-dated tariffs may be quoted in advance. Validity is copied
            // unchanged; expired masters and disallowed statuses remain blocked.
            if (command.ApplyTariff && !TariffApplicationPolicy.CanApply(
                source.RateType,
                source.ClientName,
                source.Status,
                source.ValidFrom,
                source.ValidTo,
                DateTime.UtcNow.Date
            ))
            {
                return Result.Failure<Guid>(PricingErrors.RateInvalidStatus);
            }

            var appliedClientName = string.IsNullOrWhiteSpace(command.ClientName)
                ? source.ClientName
                : command.ClientName.Trim();

            if (command.ApplyTariff && string.IsNullOrWhiteSpace(appliedClientName))
            {
                return Result.Failure<Guid>(PricingErrors.RateInvalidStatus);
            }

            await using var appliedCodeReservation = await rateCodeGenerator.ReserveAsync(cancellationToken);
            var appliedRateCode = appliedCodeReservation.Code;
            RateHeader appliedRate;

            try
            {
                appliedRate = RateHeader.Create(
                    appliedRateCode,
                    source.SourceImportFclRateId,
                    source.AgentId,
                    source.AgentName,
                    source.AgentCode,
                    source.CarrierId,
                    source.CarrierName,
                    source.CarrierCode,
                    source.PolId,
                    source.PolName,
                    source.PolCode,
                    source.PoeId,
                    source.PoeName,
                    source.PoeCode,
                    source.PodId,
                    source.PodName,
                    source.PodCode,
                    source.ContainerTypeId,
                    source.ContainerTypeName,
                    source.ContainerTypeCode,
                    source.IncotermId,
                    source.IncotermName,
                    source.IncotermCode,
                    source.CurrencyId,
                    source.CurrencyName,
                    source.CurrencyCode,
                    source.FreeDays,
                    source.ValidFrom,
                    source.ValidTo,
                    source.ContainerQuantity > 0 ? source.ContainerQuantity : 1,
                    appliedClientName,
                    null,
                    appliedRateCode,
                    source.Includes,
                    source.SubjectTo,
                    source.Excludes,
                    source.TransitTime,
                    command.IdenticalCopy ? source.RateType : RateType.Tariff,
                    command.CreatedBy
                );

                if (command.ApplyTariff)
                    appliedRate.ConfigureTariffSource(source.Id, source.RevisionNumber);
                else if (source.SourceTariffRateId is { } originId && source.SourceTariffRevisionNumber is { } originRevision)
                    appliedRate.ConfigureTariffSource(originId, originRevision);
                appliedRate.ConfigureLclGroupAgent(source.LclGroupAgentId, source.LclGroupAgentName, source.LclGroupAgentCode);
                appliedRate.ConfigureExecutive(
                    string.IsNullOrWhiteSpace(command.ExecutiveName)
                        ? source.ExecutiveName
                        : command.ExecutiveName.Trim()
                );
                // The authenticated API has verified these IDs and canonical owner
                // against CRM. Link the derived QUO so CRM history and followups
                // show it under the selected account or prospect.
                DuplicateRateCrmIdentity.Copy(source, appliedRate, command);
                appliedRate.ConfigurePickupLocation(
                    source.WarehouseId,
                    source.PickupAddress,
                    source.PickupLatitude,
                    source.PickupLongitude
                );
                appliedRate.ConfigureCargoValue(source.CargoValue);
                appliedRate.ConfigureStorageDays(source.StorageDays);
                appliedRate.ConfigureFinalBackupStorageIds(source.FinalBackupStorageIds);

                var sourceAppliedExchangeRate = source.ExchangeRateApplied ?? source.ExchangeRateSale;
                if (sourceAppliedExchangeRate is > 0m)
                {
                    appliedRate.ConfigureExchangeRateSnapshot(
                        source.ExchangeRatePurchase,
                        source.ExchangeRateSale,
                        sourceAppliedExchangeRate.Value,
                        source.ExchangeRateDate,
                        source.ExchangeRateCapturedAtUtc ?? DateTime.UtcNow,
                        source.ExchangeRateSource ?? "Tarifario origen",
                        source.ExchangeRateManualOverride,
                        command.CreatedBy
                    );
                }

                var sourceContainers = source.RateContainers.Count > 0
                    ? source.RateContainers
                        .Select(x => new RateContainerAllocationSpec(
                            x.ContainerTypeId,
                            x.ContainerTypeName,
                            x.ContainerTypeCode,
                            x.Quantity
                        ))
                        .ToArray()
                    : new[]
                    {
                        new RateContainerAllocationSpec(
                            source.ContainerTypeId,
                            source.ContainerTypeName,
                            source.ContainerTypeCode,
                            source.ContainerQuantity > 0 ? source.ContainerQuantity : 1
                        )
                    };

                appliedRate.ReplaceContainerAllocations(sourceContainers, command.CreatedBy);
                appliedRate.ConfigureShipment(
                    source.ShipmentMode,
                    source.TotalPackages,
                    source.TotalPallets,
                    source.TotalWeightKg,
                    source.TotalVolumeCbm,
                    source.KgPerCbm,
                    source.CargoLinesJson,
                    command.CreatedBy,
                    source.ChargeableQuantity
                );
                appliedRate.SetOperationType(source.OperationType, command.CreatedBy);
                appliedRate.ConfigureServices(
                    source.RateServices
                        .Select(x => new RateServiceSelection(
                            x.ServiceId,
                            x.ServiceName,
                            x.ServiceCode
                        ))
                        .ToArray(),
                    command.CreatedBy
                );
                appliedRate.ConfigureManualCommercialPresentation(source.ManualAllInPresentation, command.CreatedBy);
                appliedRate.ConfigureCommercialPresentation(
                    source.UseAllInPresentation,
                    command.CreatedBy
                );

                foreach (var detail in source.RateDetails)
                {
                    var copiedDetail = appliedRate.AddRateDetail(
                        appliedRate.Id,
                        detail.CostId,
                        detail.Name,
                        detail.CostDetailType,
                        detail.CostType,
                        detail.ChargeBasis,
                        detail.CurrencyId,
                        detail.CurrencyName,
                        detail.CurrencyCode,
                        detail.CostAmount,
                        detail.SaleAmount,
                        detail.Notes,
                        detail.Quantity > 0m ? detail.Quantity : 1m,
                        command.CreatedBy
                    );
                    copiedDetail.ConfigureDestinationTax(
                        detail.ApplyDestinationTax,
                        detail.DestinationTaxRate
                    );
                    copiedDetail.ConfigureBillToClient(detail.BillToClient);
                }

                // Un tarifario aplicado es un snapshot: no consulta fletes, Costs,
                // Config ni tipo de cambio nuevos. Conserva exactamente esta revisión,
                // pero nace como una QUO abierta para el cliente. La aceptación ocurre
                // después sobre la QUO hija y nunca sobre el tarifario maestro.
                appliedRate.SetAmounts(command.CreatedBy);
                if (command.ApplyTariff)
                    appliedRate.PrepareTariffApplication(command.CreatedBy);
            }
            catch (InvalidOperationException)
            {
                return Result.Failure<Guid>(PricingErrors.RateInvalidStatus);
            }

            await rateHeaders.AddAsync(appliedRate, cancellationToken);

            await audit.PublishAsync(
                new PricingAuditEvent(
                    EventType: PricingAuditEventTypes.RateHeaderCreated,
                    Action: PricingAuditActions.Created,
                    EntityType: PricingAuditEntityTypes.RateHeader,
                    EntityId: appliedRate.Id,
                    ActorUserId: command.CreatedBy,
                    After: PricingAuditSnapshots.From(appliedRate),
                    Payload: new
                    {
                        AppliedFromTariffRateHeaderId = command.ApplyTariff ? source.Id : (Guid?)null,
                        SourceTariffRevisionNumber = command.ApplyTariff ? source.RevisionNumber : source.SourceTariffRevisionNumber,
                        CopyMode = command.IdenticalCopy ? "Identical" : "ApplyTariff",
                        CommercialStatusReset = command.IdenticalCopy,
                        NewRateHeaderId = appliedRate.Id,
                        SourceQuoNumber = source.QuoNumber ?? source.RateCode,
                        NewQuoNumber = appliedRate.QuoNumber ?? appliedRate.RateCode,
                        SnapshotCopiedExactly = true,
                        appliedRate.ClientName,
                        Status = appliedRate.Status.ToString(),
                    }
                ),
                cancellationToken
            );

            await unitOfWork.SaveChangesAsync(cancellationToken);
            await appliedCodeReservation.CommitAsync(cancellationToken);
            await cache.RemoveRateHeaderCacheAsync(appliedRate.Id, cancellationToken);

            return Result.Success(appliedRate.Id);
        }

        PricingConfigCatalogItem? agent;
        PricingConfigCatalogItem? carrier;
        PricingConfigCatalogItem? pol;
        PricingConfigCatalogItem? poe;
        PricingConfigCatalogItem? pod;
        PricingConfigCatalogItem? containerType;
        PricingConfigCatalogItem? incoterm = null;
        PricingConfigCatalogItem? currency;

        // LCL and land providers include internal snapshots, not Config catalog items.
        var isLand = DuplicateRateCatalogPolicy.IsLand(source.ShipmentMode);
        var isLcl = source.ShipmentMode == ShipmentMode.Lcl;
        var isOwnLclAgent = DuplicateRateCatalogPolicy.IsInternalLclAgent(
            source.ShipmentMode, source.AgentId);

        try
        {
            agent = isLand || isOwnLclAgent ? null
                : await configCatalog.GetActiveInGroupAsync(
                    source.AgentId, PricingConstants.CatalogSlugs.Agents, cancellationToken);
            if (!isLand && !isOwnLclAgent && source.AgentId.HasValue && agent is null
                && source.ShipmentMode is not (ShipmentMode.Air or ShipmentMode.AirConsol))
                return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                    "El agente", PricingConstants.CatalogSlugs.Agents));

            carrier = DuplicateRateCatalogPolicy.RequiresCarrierLookup(
                source.ShipmentMode, source.CarrierId)
                ? await configCatalog.GetActiveInGroupAsync(
                    source.CarrierId, PricingConstants.CatalogSlugs.Carriers, cancellationToken)
                : null;
            if (DuplicateRateCatalogPolicy.RequiresActiveCarrier(source.ShipmentMode) && carrier is null)
                return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                    "La naviera", PricingConstants.CatalogSlugs.Carriers));

            pol = await configCatalog.GetActiveInGroupAsync(
                source.PolId, PricingConstants.CatalogSlugs.Pol, cancellationToken);
            poe = await configCatalog.GetActiveInGroupAsync(
                source.PoeId, PricingConstants.CatalogSlugs.Poe, cancellationToken);
            pod = source.PodId.HasValue
                ? await configCatalog.GetActiveInGroupAsync(
                    source.PodId, PricingConstants.CatalogSlugs.Pod, cancellationToken)
                : null;
            containerType = await configCatalog.GetActiveInAnyGroupAsync(
                source.ContainerTypeId,
                DuplicateRateCatalogPolicy.EquipmentCatalogGroups(source.ShipmentMode),
                cancellationToken);
            currency = await configCatalog.GetActiveInGroupAsync(
                source.CurrencyId, PricingConstants.CatalogSlugs.Currencies, cancellationToken);

            if (pol is null) return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                "El POL", PricingConstants.CatalogSlugs.Pol));
            if (poe is null) return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                "El POE", PricingConstants.CatalogSlugs.Poe));
            if (source.PodId.HasValue && pod is null)
                return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                    "El POD", PricingConstants.CatalogSlugs.Pod));
            if (containerType is null && !(DuplicateRateCatalogPolicy.CanUseHistoricalEquipmentSnapshot(source.ShipmentMode)
                && source.ContainerTypeId != Guid.Empty
                && !string.IsNullOrWhiteSpace(source.ContainerTypeName)
                && !string.IsNullOrWhiteSpace(source.ContainerTypeCode)))
                return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                    isLand ? "La unidad terrestre" : "El tipo de contenedor",
                    DuplicateRateCatalogPolicy.EquipmentErrorGroup(source.ShipmentMode)));
            if (currency is null) return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                "La moneda", PricingConstants.CatalogSlugs.Currencies));

            if (source.IncotermId.HasValue)
            {
                incoterm = await configCatalog.GetActiveInGroupAsync(
                    source.IncotermId, PricingConstants.CatalogSlugs.Incoterms, cancellationToken);
                if (incoterm is null)
                    return Result.Failure<Guid>(PricingErrors.RateInvalidIncoterm);
            }
        }
        catch (InvalidOperationException)
        {
            return Result.Failure<Guid>(PricingErrors.ConfigServiceUnavailable);
        }

        await using var codeReservation = await rateCodeGenerator.ReserveAsync(cancellationToken);
        var rateCode = codeReservation.Code;
        var currentExchangeRate = await exchangeRateProvider.GetUsdCrcAsync(cancellationToken);
        var today = DateTime.UtcNow.Date;
        var duplicateValidFrom = command.ValidFrom
            ?? (source.ShipmentMode == ShipmentMode.Fcl ? today : source.ValidFrom);
        var duplicateValidTo = command.ValidTo
            ?? (source.ShipmentMode == ShipmentMode.Fcl ? duplicateValidFrom : source.ValidTo);

        // Use the same internal provider snapshots as CreateRate and UpdateRate.
        // For air, preserve historical airline data if the reference is now inactive.
        var agentId = isLand ? DuplicateRateCatalogPolicy.LandAgentId
            : isOwnLclAgent ? DuplicateRateCatalogPolicy.OwnLclAgentId : agent?.Id ?? source.AgentId;
        var agentName = isLand || isOwnLclAgent ? "Grupo Castro Fallas"
            : agent?.SnapshotName() ?? source.AgentName;
        var agentCode = isLand || isOwnLclAgent ? "GCF"
            : agent?.Code ?? source.AgentCode;
        var carrierId = AirCarrierPolicy.Applies(source.ShipmentMode) ? AirCarrierPolicy.Id : isLand ? DuplicateRateCatalogPolicy.LandCarrierId
            : isLcl && carrier is null ? DuplicateRateCatalogPolicy.LclCarrierId
            : carrier?.Id ?? source.CarrierId;
        var carrierName = AirCarrierPolicy.Applies(source.ShipmentMode) ? AirCarrierPolicy.Name : isLand ? source.ShipmentMode == ShipmentMode.Ftl ? "TIGSA" : "No aplica (terrestre)"
            : isLcl && carrier is null ? "No aplica (LCL)"
            : carrier?.SnapshotName() ?? source.CarrierName;
        var carrierCode = AirCarrierPolicy.Applies(source.ShipmentMode) ? AirCarrierPolicy.Code : isLand ? source.ShipmentMode == ShipmentMode.Ftl ? "TIGSA" : "LAND"
            : isLcl && carrier is null ? "LCL"
            : carrier?.Code ?? source.CarrierCode;

        RateHeader duplicate;

        try
        {
            duplicate = RateHeader.Create(
                rateCode,
                // Una copia FCL nunca debe conservar la tarifa importada anterior: el flete
                // debe seleccionarse otra vez para validar vigencia/disponibilidad actual.
                sourceImportFclRateId: null,
                agentId,
                agentName,
                agentCode,
                carrierId,
                carrierName,
                carrierCode,
                pol.Id,
                pol.SnapshotName(),
                pol.Code,
                poe.Id,
                poe.SnapshotName(),
                poe.Code,
                pod?.Id,
                pod?.SnapshotName(),
                pod?.Code,
                containerType?.Id ?? source.ContainerTypeId,
                containerType?.SnapshotName() ?? source.ContainerTypeName,
                containerType?.Code ?? source.ContainerTypeCode,
                incoterm?.Id,
                incoterm?.SnapshotName(preferValue: true),
                incoterm?.Code,
                currency.Id,
                currency.SnapshotName(),
                currency.Code,
                source.FreeDays,
                duplicateValidFrom,
                duplicateValidTo,
                source.ContainerQuantity > 0 ? source.ContainerQuantity : 1,
                source.ClientName,
                null,
                rateCode,
                source.Includes,
                source.SubjectTo,
                source.Excludes,
                source.TransitTime,
                source.RateType,
                command.CreatedBy
            );
            duplicate.ConfigureLclGroupAgent(source.LclGroupAgentId, source.LclGroupAgentName, source.LclGroupAgentCode);
            duplicate.ConfigureExecutive(source.ExecutiveName);
            DuplicateRateCrmIdentity.Copy(source, duplicate, command);
            var duplicateAppliedExchangeRate = currentExchangeRate?.Sale ?? source.ExchangeRateApplied;
            if (duplicateAppliedExchangeRate is > 0m)
            {
                duplicate.ConfigureExchangeRateSnapshot(
                    currentExchangeRate?.Purchase,
                    currentExchangeRate?.Sale,
                    duplicateAppliedExchangeRate.Value,
                    currentExchangeRate?.RateDate ?? source.ExchangeRateDate,
                    currentExchangeRate?.CapturedAtUtc ?? DateTime.UtcNow,
                    currentExchangeRate?.Source ?? source.ExchangeRateSource ?? "Manual",
                    currentExchangeRate is null ? source.ExchangeRateManualOverride : false,
                    command.CreatedBy
                );
            }
            duplicate.ConfigurePickupLocation(
                source.WarehouseId,
                source.PickupAddress,
                source.PickupLatitude,
                source.PickupLongitude
            );

            IReadOnlyCollection<(Guid ContainerTypeId, int Quantity)> requestedContainers =
                source.RateContainers.Count > 0
                    ? source.RateContainers
                        .Select(x => (x.ContainerTypeId, x.Quantity))
                        .ToArray()
                    : new[]
                    {
                        (source.ContainerTypeId, source.ContainerQuantity > 0 ? source.ContainerQuantity : 1)
                    };

            var sourceContainers = new List<RateContainerAllocationSpec>();
            foreach (var requested in requestedContainers)
            {
                var resolvedContainer = await configCatalog.GetActiveInAnyGroupAsync(
                    requested.ContainerTypeId,
                    DuplicateRateCatalogPolicy.EquipmentCatalogGroups(source.ShipmentMode),
                    cancellationToken);
                var stored = source.RateContainers.FirstOrDefault(
                    x => x.ContainerTypeId == requested.ContainerTypeId);
                var storedName = stored?.ContainerTypeName ?? source.ContainerTypeName;
                var storedCode = stored?.ContainerTypeCode ?? source.ContainerTypeCode;
                if (resolvedContainer is null && !(DuplicateRateCatalogPolicy.CanUseHistoricalEquipmentSnapshot(source.ShipmentMode)
                    && requested.ContainerTypeId != Guid.Empty
                    && !string.IsNullOrWhiteSpace(storedName)
                    && !string.IsNullOrWhiteSpace(storedCode)))
                    return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                        isLand ? "La unidad terrestre" : "El tipo de contenedor",
                        DuplicateRateCatalogPolicy.EquipmentErrorGroup(source.ShipmentMode)));

                sourceContainers.Add(new RateContainerAllocationSpec(
                    resolvedContainer?.Id ?? requested.ContainerTypeId,
                    resolvedContainer?.SnapshotName() ?? storedName,
                    resolvedContainer?.Code ?? storedCode,
                    requested.Quantity));
            }
            duplicate.ReplaceContainerAllocations(sourceContainers, command.CreatedBy);
            duplicate.ConfigureShipment(
                source.ShipmentMode,
                source.TotalPackages,
                source.TotalPallets,
                source.TotalWeightKg,
                source.TotalVolumeCbm,
                source.KgPerCbm,
                source.CargoLinesJson,
                command.CreatedBy,
                source.ChargeableQuantity
            );
            duplicate.SetOperationType(source.OperationType, command.CreatedBy);
            duplicate.ConfigureCargoValue(source.CargoValue);
            duplicate.ConfigureStorageDays(source.StorageDays);
            duplicate.ConfigureFinalBackupStorageIds(source.FinalBackupStorageIds);
            duplicate.ConfigureServices(
                source.RateServices
                    .Select(x => new RateServiceSelection(x.ServiceId, x.ServiceName, x.ServiceCode))
                    .ToArray(),
                command.CreatedBy
            );
            duplicate.ConfigureManualCommercialPresentation(source.ManualAllInPresentation, command.CreatedBy);
            duplicate.ConfigureCommercialPresentation(source.UseAllInPresentation, command.CreatedBy);

            // Para FCL se conservan únicamente rubros verdaderamente manuales que no sean
            // flete. Todo rubro ligado al catálogo (fijo, variable u opcional) se vuelve a
            // resolver en el wizard con la naviera/flete escogidos y los costos vigentes.
            // Otros modos mantienen el comportamiento histórico de duplicación.
            var copiedDetails = source.RateDetails.Where(x =>
                source.ShipmentMode == ShipmentMode.Fcl
                    ? !x.CostId.HasValue && x.CostDetailType != CostDetailType.Freight
                    : !x.CostId.HasValue || x.CostType != CostType.Fixed
            );

            var detailCurrencies = new Dictionary<Guid, PricingConfigCatalogItem>();
            foreach (var detail in copiedDetails)
            {
                if (!detailCurrencies.TryGetValue(detail.CurrencyId, out var detailCurrency))
                {
                    detailCurrency = await configCatalog.GetActiveInGroupAsync(
                        detail.CurrencyId, PricingConstants.CatalogSlugs.Currencies, cancellationToken);
                    if (detailCurrency is null)
                        return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                            "La moneda del detalle", PricingConstants.CatalogSlugs.Currencies));
                    detailCurrencies[detail.CurrencyId] = detailCurrency;
                }

                var copiedDetail = duplicate.AddRateDetail(
                    duplicate.Id,
                    detail.CostId,
                    detail.Name,
                    detail.CostDetailType,
                    detail.CostType,
                    detail.ChargeBasis,
                    detailCurrency.Id,
                    detailCurrency.SnapshotName(),
                    detailCurrency.Code,
                    detail.CostAmount,
                    detail.SaleAmount,
                    detail.Notes,
                    detail.Quantity > 0 ? detail.Quantity : 1,
                    command.CreatedBy
                );
                copiedDetail.ConfigureBillToClient(detail.BillToClient);
                copiedDetail.ConfigureDestinationTax(detail.ApplyDestinationTax, detail.DestinationTaxRate);
            }

            // En FCL no cargamos costos automáticos antes de escoger el nuevo flete.
            // Esos cargos/recargos pueden depender de la naviera, POE, POD, contenedor u
            // otras variables de la nueva opción y deben reconstruirse después de la selección.
            // Para los demás modos sí sincronizamos inmediatamente contra Costs vigente.
            if (source.ShipmentMode != ShipmentMode.Fcl)
            {
                await fixedCostSynchronizer.SynchronizeAsync(
                    duplicate,
                    command.CreatedBy,
                    cancellationToken
                );
            }

            duplicate.SetAmounts(command.CreatedBy);
        }
        catch (InvalidOperationException exception) when (
            exception.Message.StartsWith("Config.", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("Config devolvió", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("catálogo 'currencies' de Config", StringComparison.OrdinalIgnoreCase)
        )
        {
            return Result.Failure<Guid>(PricingErrors.ConfigServiceUnavailable);
        }
        catch (InvalidOperationException)
        {
            return Result.Failure<Guid>(PricingErrors.RateInvalidStatus);
        }

        await rateHeaders.AddAsync(duplicate, cancellationToken);

        await audit.PublishAsync(
            new PricingAuditEvent(
                EventType: PricingAuditEventTypes.RateHeaderCreated,
                Action: PricingAuditActions.Created,
                EntityType: PricingAuditEntityTypes.RateHeader,
                EntityId: duplicate.Id,
                ActorUserId: command.CreatedBy,
                After: PricingAuditSnapshots.From(duplicate),
                Payload: new
                {
                    SourceRateHeaderId = source.Id,
                    NewRateHeaderId = duplicate.Id,
                    RequiresFreightReselection = source.ShipmentMode == ShipmentMode.Fcl,
                    CostsRefreshDeferred = source.ShipmentMode == ShipmentMode.Fcl,
                    duplicate.TotalCostAmount,
                    duplicate.TotalSaleAmount,
                    duplicate.TotalUtilityAmount,
                    duplicate.MarginPercentage,
                    duplicate.RequiredApproval,
                    Status = duplicate.Status.ToString(),
                }
            ),
            cancellationToken
        );

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await codeReservation.CommitAsync(cancellationToken);

        await cache.RemoveRateHeaderCacheAsync(duplicate.Id, cancellationToken);

        return Result.Success(duplicate.Id);
    }
}
