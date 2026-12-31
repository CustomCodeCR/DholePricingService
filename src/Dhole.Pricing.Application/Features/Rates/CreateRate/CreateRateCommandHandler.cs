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
using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Domain.Imports.Entities;
using Dhole.Pricing.Domain.Imports.Enums;
using Dhole.Pricing.Domain.Rates;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Domain.Shared;

namespace Dhole.Pricing.Application.Features.Rates.CreateRate;

public sealed class CreateRateCommandHandler(
    IRateHeaderRepository rateHeaders,
    IImportFclRateRepository importedRates,
    IRateCodeGenerator rateCodeGenerator,
    IRateExtraDetailResolver extraDetailResolver,
    RateCostValidationErrors costValidationErrors,
    IPricingConfigCatalogClient configCatalog,
    IPricingExchangeRateProvider exchangeRateProvider,
    IPricingAuditService audit,
    IRateHeaderCacheService cache,
    IImportRateCacheService importCache,
    IUnitOfWork unitOfWork
) : ICommandHandler<CreateRateCommand, Result<Guid>>
{
    // LCL propio no utiliza un agente externo. El marcador interno mantiene
    // compatibilidad con RateHeader sin obligar a seleccionar un agente.
    private static readonly Guid OwnLclInternalAgentId = new("7f4ed7d4-60a3-4f69-90e0-e2e2b24b4c41");
    private const string OwnLclInternalAgentName = "Grupo Castro Fallas";
    private const string OwnLclInternalAgentCode = "GCF";
    private static readonly Guid LclInternalCarrierId = new("7f4ed7d4-60a3-4f69-90e0-e2e2b24b4c44");
    private const string LclInternalCarrierName = "No aplica (LCL)";
    private const string LclInternalCarrierCode = "LCL";

    // FTL/LTL no requieren agente ni naviera elegidos por el usuario. RateHeader mantiene
    // históricamente ambos snapshots obligatorios, por lo que usamos marcadores internos
    // que nunca se consultan contra Config ni se exponen como selectores del flujo terrestre.
    private static readonly Guid LandInternalAgentId = new("7f4ed7d4-60a3-4f69-90e0-e2e2b24b4c42");
    private const string LandInternalAgentName = "Grupo Castro Fallas";
    private const string LandInternalAgentCode = "GCF";
    private static readonly Guid LandInternalCarrierId = new("7f4ed7d4-60a3-4f69-90e0-e2e2b24b4c43");
    private const string LandInternalCarrierName = "No aplica (terrestre)";
    private const string LandInternalCarrierCode = "LAND";
    private const string FtlInternalCarrierName = "TIGSA";
    private const string FtlInternalCarrierCode = "TIGSA";

    public async Task<Result<Guid>> HandleAsync(
        CreateRateCommand command,
        CancellationToken cancellationToken = default
    )
    {
        var ownLclWithoutAgent =
            command.ShipmentMode == ShipmentMode.Lcl
            && (!command.AgentId.HasValue || command.AgentId.Value == Guid.Empty)
            && (
                string.Equals(command.AgentCode, OwnLclInternalAgentCode, StringComparison.OrdinalIgnoreCase)
                || string.Equals(command.AgentName, OwnLclInternalAgentName, StringComparison.OrdinalIgnoreCase)
            );
        var lclWithoutCarrier =
            command.ShipmentMode == ShipmentMode.Lcl
            && (!command.CarrierId.HasValue || command.CarrierId.Value == Guid.Empty);
        var landWithoutProvider = command.ShipmentMode is ShipmentMode.Ftl or ShipmentMode.Ltl;
        var airWithoutCarrier = AirCarrierPolicy.Applies(command.ShipmentMode);

        // Los Id de catálogo son la única entrada confiable. Todos los snapshots usados por
        // Pricing se reconstruyen desde Dhole.Config antes de crear la tarifa.
        try
        {
            PricingConfigCatalogItem? agent = null;
            if (!ownLclWithoutAgent && !landWithoutProvider)
            {
                if (!command.AgentId.HasValue || command.AgentId.Value == Guid.Empty)
                    return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                        "El agente", PricingConstants.CatalogSlugs.Agents));

                agent = await configCatalog.GetActiveInGroupAsync(
                    command.AgentId, PricingConstants.CatalogSlugs.Agents, cancellationToken);
                if (agent is null)
                    return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                        "El agente", PricingConstants.CatalogSlugs.Agents));
            }

            PricingConfigCatalogItem? carrier = null;
            if (!airWithoutCarrier && !landWithoutProvider && command.CarrierId.HasValue && command.CarrierId.Value != Guid.Empty)
            {
                carrier = await configCatalog.GetActiveInGroupAsync(
                    command.CarrierId,
                    PricingConstants.CatalogSlugs.Carriers,
                    cancellationToken
                );
                if (carrier is null)
                    return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                        "La naviera", PricingConstants.CatalogSlugs.Carriers));
            }
            else if (!airWithoutCarrier && !landWithoutProvider && !lclWithoutCarrier)
            {
                return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                    "La naviera", PricingConstants.CatalogSlugs.Carriers));
            }

            PricingConfigCatalogItem? lclGroupAgent = null;
            if (command.ShipmentMode == ShipmentMode.Lcl && command.LclGroupAgentId is { } groupAgentId && groupAgentId != Guid.Empty)
            {
                lclGroupAgent = await configCatalog.GetActiveInGroupAsync(
                    groupAgentId, PricingConstants.CatalogSlugs.Agents, cancellationToken);
                if (lclGroupAgent is null)
                    return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                        "El agente de Grupo Castro Fallas", PricingConstants.CatalogSlugs.Agents));
            }

            var pol = await configCatalog.GetActiveInGroupAsync(
                command.PolId, PricingConstants.CatalogSlugs.Pol, cancellationToken);
            if (pol is null)
                return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                    "El POL", PricingConstants.CatalogSlugs.Pol));

            var poe = await configCatalog.GetActiveInGroupAsync(
                command.PoeId, PricingConstants.CatalogSlugs.Poe, cancellationToken);
            if (poe is null)
                return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                    "El POE", PricingConstants.CatalogSlugs.Poe));

            PricingConfigCatalogItem? pod = null;
            if (command.PodId.HasValue && command.PodId.Value != Guid.Empty)
            {
                pod = await configCatalog.GetActiveInGroupAsync(
                    command.PodId, PricingConstants.CatalogSlugs.Pod, cancellationToken);
                if (pod is null)
                    return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                        "El POD", PricingConstants.CatalogSlugs.Pod));
            }

            var currency = await configCatalog.GetActiveInGroupAsync(
                command.CurrencyId, PricingConstants.CatalogSlugs.Currencies, cancellationToken);
            if (currency is null)
                return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                    "La moneda", PricingConstants.CatalogSlugs.Currencies));

            PricingConfigCatalogItem? incoterm = null;
            if (command.IncotermId.HasValue && command.IncotermId.Value != Guid.Empty)
            {
                incoterm = await configCatalog.GetActiveInGroupAsync(
                    command.IncotermId, PricingConstants.CatalogSlugs.Incoterms, cancellationToken);
                if (incoterm is null)
                    return Result.Failure<Guid>(PricingErrors.RateInvalidIncoterm);
            }

            var normalizedServices = new List<RateServiceSelection>();
            foreach (var selected in command.Services ?? Array.Empty<RateServiceSelection>())
            {
                var service = await configCatalog.GetActiveInGroupAsync(
                    selected.Id, PricingConstants.CatalogSlugs.PricingServices, cancellationToken);
                if (service is null)
                    return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                        "El servicio de Pricing", PricingConstants.CatalogSlugs.PricingServices));
                normalizedServices.Add(new RateServiceSelection(
                    service.Id, service.SnapshotName(preferValue: true), service.Code));
            }

            var normalizedContainers = new List<RateContainerCommandItem>();
            var requestedContainers = command.Containers.Count > 0
                ? command.Containers
                : new[]
                {
                    new RateContainerCommandItem(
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
                    normalizedContainers.Add(new RateContainerCommandItem(
                        AirRateFields.NoEquipmentId, AirRateFields.NoEquipmentName, AirRateFields.NoEquipmentCode, 1));
                    continue;
                }

                var containerType = await configCatalog.GetActiveInAnyGroupAsync(
                    requested.ContainerTypeId,
                    acceptedEquipmentCatalogSlugs,
                    cancellationToken
                );
                if (containerType is null || (airWithoutCarrier && !AirCarrierPolicy.IsAirEquipment(containerType)))
                    return Result.Failure<Guid>(PricingErrors.InvalidConfigCatalogReference(
                        equipmentCatalogLabel, equipmentCatalogSlug));

                normalizedContainers.Add(new RateContainerCommandItem(
                    containerType.Id, containerType.SnapshotName(), containerType.Code, requested.Quantity, requested.UnitWeightsKg));
            }

            var primaryContainer = normalizedContainers[0];
            command = command with
            {
                LclGroupAgentId = lclGroupAgent?.Id,
                LclGroupAgentName = lclGroupAgent?.SnapshotName(),
                LclGroupAgentCode = lclGroupAgent?.Code,
                AgentId = landWithoutProvider
                    ? LandInternalAgentId
                    : ownLclWithoutAgent ? OwnLclInternalAgentId : agent?.Id,
                AgentName = landWithoutProvider
                    ? LandInternalAgentName
                    : ownLclWithoutAgent ? OwnLclInternalAgentName : agent?.SnapshotName(),
                AgentCode = landWithoutProvider
                    ? LandInternalAgentCode
                    : ownLclWithoutAgent ? OwnLclInternalAgentCode : agent?.Code,
                CarrierId = airWithoutCarrier ? AirCarrierPolicy.Id : landWithoutProvider
                    ? LandInternalCarrierId
                    : lclWithoutCarrier ? LclInternalCarrierId : carrier?.Id,
                CarrierName = airWithoutCarrier ? AirCarrierPolicy.Name : landWithoutProvider
                    ? command.ShipmentMode == ShipmentMode.Ftl
                        ? FtlInternalCarrierName
                        : LandInternalCarrierName
                    : lclWithoutCarrier ? LclInternalCarrierName : carrier?.SnapshotName(),
                CarrierCode = airWithoutCarrier ? AirCarrierPolicy.Code : landWithoutProvider
                    ? command.ShipmentMode == ShipmentMode.Ftl
                        ? FtlInternalCarrierCode
                        : LandInternalCarrierCode
                    : lclWithoutCarrier ? LclInternalCarrierCode : carrier?.Code,
                PolId = pol.Id,
                PolName = pol.SnapshotName(),
                PolCode = pol.Code,
                PoeId = poe.Id,
                PoeName = poe.SnapshotName(),
                PoeCode = poe.Code,
                PodId = pod?.Id,
                PodName = pod?.SnapshotName(),
                PodCode = pod?.Code,
                ContainerTypeId = primaryContainer.ContainerTypeId,
                ContainerTypeName = primaryContainer.ContainerTypeName,
                ContainerTypeCode = primaryContainer.ContainerTypeCode,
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
            return Result.Failure<Guid>(PricingErrors.ConfigServiceUnavailable);
        }

        var officialExchangeRate = await exchangeRateProvider.GetUsdCrcAsync(cancellationToken);
        var resolvedExchangeRatePurchase = command.ExchangeRatePurchase is > 0m
            ? command.ExchangeRatePurchase.Value
            : officialExchangeRate?.Purchase;
        var resolvedExchangeRateSale = command.ExchangeRateSale is > 0m
            ? command.ExchangeRateSale.Value
            : officialExchangeRate?.Sale;

        if (resolvedExchangeRatePurchase is null or <= 0m || resolvedExchangeRateSale is null or <= 0m)
            return Result.Failure<Guid>(PricingErrors.ExchangeRateUnavailable);

        // ExchangeRateApplied is kept only for backwards compatibility. New screens use
        // Compra/Venta directly and internally the sale rate remains the conversion default.
        var requestedAppliedExchangeRate = command.ExchangeRateApplied is > 0m
            ? command.ExchangeRateApplied.Value
            : resolvedExchangeRateSale.Value;

        var exchangeRateWasAdjustedManually = officialExchangeRate is null
            || Math.Abs(resolvedExchangeRatePurchase.Value - officialExchangeRate.Purchase) > 0.0001m
            || Math.Abs(resolvedExchangeRateSale.Value - officialExchangeRate.Sale) > 0.0001m;

        var exchangeRateSource = officialExchangeRate is null
            ? "Manual"
            : exchangeRateWasAdjustedManually
                ? $"{officialExchangeRate.Source} (ajustado manualmente)"
                : officialExchangeRate.Source;

        // Reuse exactly the contextual wizard projection for every new catalog
        // selection, evaluating each configured equipment type, not just the primary one.
        var costServiceIds = command.Services.Select(service => service.Id).ToArray();
        var costContainerTypes = command.Containers.Select(container => container.ContainerTypeId)
            .Append(command.ContainerTypeId).Where(id => id != Guid.Empty && id != AirRateFields.NoEquipmentId)
            .Select(id => (Guid?)id).Distinct().DefaultIfEmpty(null);
        var costContexts = costContainerTypes.Select(containerTypeId => new GetWizardCostsQuery(
            airWithoutCarrier ? null : command.CarrierId, command.AgentId, command.PolId, command.PoeId,
            command.PodId, command.IncotermId, command.ShipmentMode, costServiceIds,
            command.SourceImportFclRateId,
            command.TotalWeightKg > 0 ? command.TotalWeightKg : null,
            command.TotalPackages > 0 ? command.TotalPackages : command.TotalPallets > 0 ? command.TotalPallets : null,
            containerTypeId, command.StorageDays) { VolumeCbm = command.TotalVolumeCbm > 0 ? command.TotalVolumeCbm : null, OperationalConditions = command.OperationalConditions ?? [] }).ToArray();

        var resolvedDetails = new List<ResolvedRateExtraDetail>();
        Error? firstCostError = null;
        var payloadIndex = -1;
        // A source import rate does not authorize an extra line by itself.
        // Only an explicitly included Pantalla 7 Freight detail may be priced.
        var importedFreightOverride = command.SourceImportFclRateId.HasValue
            ? command.Details.FirstOrDefault(x => x.CostDetailType == CostDetailType.Freight)
            : null;

        foreach (var detail in command.Details)
        {
            payloadIndex++;
            if (airWithoutCarrier && AirRateFields.IsIncompatibleCost(detail.Name, detail.ChargeBasis?.ToString()))
                continue;
            if (command.SourceImportFclRateId.HasValue && detail.CostDetailType == CostDetailType.Freight)
                continue;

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

            // Las líneas pueden venir de Costos y recargos, matrices LCL/LTL o rubros manuales.
            // Si una línea no trae snapshot de moneda propio, hereda la moneda del encabezado,
            // que ya fue validada contra Config. Así una línea incompleta no invalida toda la tarifa.
            var detailCurrencyId =
                detail.CurrencyId == Guid.Empty ? command.CurrencyId : detail.CurrencyId;
            var detailCurrencyName = string.IsNullOrWhiteSpace(detail.CurrencyName)
                ? command.CurrencyName
                : detail.CurrencyName;
            var detailCurrencyCode = string.IsNullOrWhiteSpace(detail.CurrencyCode)
                ? command.CurrencyCode
                : detail.CurrencyCode;

            var resolution = await extraDetailResolver.ResolveAsync(
                new RateExtraDetailInput(
                    Id: null,
                    detail.CostId,
                    detail.Name,
                    normalizedDetailType,
                    detail.CostType,
                    detailCurrencyId,
                    detailCurrencyName,
                    detailCurrencyCode,
                    detail.CostAmount,
                    detail.SaleAmount,
                    detail.Notes,
                    normalizedQuantity,
                    normalizedChargeBasis,
                    detail.ApplyDestinationTax,
                    detail.DestinationTaxRate,
                    detail.BillToClient
                ) { CatalogContexts = costContexts, CargoValue = command.CargoValue ?? 0m },
                cancellationToken
            );

            if (!resolution.IsSuccess)
            {
                firstCostError ??= resolution.Error!;
                costValidationErrors.Add(resolution.Error!, detail.CostId, null,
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
                    continue;
                }
            }
            resolvedDetails.Add(resolved);
        }

        if (firstCostError is not null)
            return Result.Failure<Guid>(firstCostError);

        ImportFclRates? importedRate = null;
        var automaticallyApprovedImport = false;
        var automaticallyApprovedLowMargin = false;

        if (command.SourceImportFclRateId.HasValue)
        {
            if (command.ShipmentMode != ShipmentMode.Fcl)
                return Result.Failure<Guid>(PricingErrors.RateInvalidStatus);

            var sourceId = command.SourceImportFclRateId.Value;

            importedRate = await importedRates.GetByIdAsync(sourceId, cancellationToken);

            if (importedRate is null || importedRate.IsDeleted)
            {
                return Result.Failure<Guid>(PricingErrors.ImportFclRateNotFound);
            }

            // La QUO puede registrarse después de que cliente y Pricing acordaron
            // las condiciones. Su fecha de carga/embarque y vencimiento son independientes
            // de la ventana del tarifario de origen y de la fecha actual. La validación
            // cronológica de la propia QUO permanece en RateHeader.ValidateHeader.
            // Nunca modificar el estado del flete importado por la fecha de hoy
            // durante la creación de una cotización histórica.
            if (!importedRate.CanBeUsedAsQuoteFreight(command.CanApproveImportedRate))
            {
                return Result.Failure<Guid>(PricingErrors.ImportFclRateInvalidStatus);
            }

            // PreAuthorized is a machine-approved state created specifically so an active
            // imported rate can be selected by Pricing without requiring the manual
            // approve-import scope. Promote it to Approved when it is actually used.
            if (importedRate.Status == ImportStatus.PreAuthorized)
            {
                importedRate.Approve(command.CreatedBy);
                automaticallyApprovedImport = true;
            }
            else if (importedRate.Status == ImportStatus.Pending)
            {
                if (!command.CanApproveImportedRate)
                {
                    return Result.Failure<Guid>(PricingErrors.ImportFclRateInvalidStatus);
                }

                importedRate.Approve(command.CreatedBy);
                automaticallyApprovedImport = true;
            }

            // Los fletes vencidos se aceptan para registrar cotizaciones históricas.
            // La política anterior ya rechazó fuentes inactivas o rechazadas.

            if (
                command.Containers.Count != 1
                || command.Containers.First().ContainerTypeId != importedRate.ContainerTypeId
            )
            {
                return Result.Failure<Guid>(PricingErrors.RateInvalidStatus);
            }
        }

        if (!HasValidFreightDistribution(command))
        {
            return Result.Failure<Guid>(PricingErrors.RateInvalidFreightDistribution);
        }

        // Group creation reserves the parent consecutive once, then supplies
        // distinct suffixed identities for its children in the same transaction.
        await using var codeReservation = command.ReservedGroupRateCode is null
            ? await rateCodeGenerator.ReserveAsync(cancellationToken)
            : null;
        var rateCode = command.ReservedGroupRateCode ?? codeReservation!.Code;

        // Toda solicitud/tarifa nace con un QUO de seguimiento. RateCode ya utiliza
        // el consecutivo QUO del servicio; QuoNumber lo conserva como dato comercial explícito.
        if (string.IsNullOrWhiteSpace(command.QuoNumber))
        {
            command = command with { QuoNumber = rateCode };
        }

        RateHeader rate;

        try
        {
            rate = importedRate is null
                ? CreateManualRate(command, rateCode)
                : CreateFromImportedRate(command, importedRate, rateCode);

            var pickupAddress = ResolvePickupAddress(
                command.ShipmentMode,
                command.IncotermName,
                command.IncotermCode,
                command.PickupAddress,
                command.CargoLines
            );
            rate.ConfigurePickupLocation(
                command.WarehouseId,
                pickupAddress,
                command.PickupLatitude,
                command.PickupLongitude
            );
            rate.ConfigurePickupLocations(command.PickupLocationsJson);
            rate.ConfigureInlandServiceLocations(command.InlandServiceLocationsJson);
            rate.ConfigureLclGroupAgent(command.LclGroupAgentId, command.LclGroupAgentName, command.LclGroupAgentCode);
            if (command.ClientAccountId.HasValue) rate.ConfigureClientAccount(command.ClientAccountId.Value);
            if (command.ClientLeadId.HasValue) rate.ConfigureClientLead(command.ClientLeadId.Value);
            rate.ConfigureExecutive(command.ExecutiveName);
            rate.ConfigureCarrierDetails(command.CarrierRoute, command.CarrierComments, command.CreatedBy);
            if (command.OtherReferences is not null)
                rate.SetOtherReferences(command.OtherReferences, command.CreatedBy);
            rate.ConfigureManualCommercialPresentation(command.ManualAllInPresentation, command.CreatedBy);
            rate.ConfigureCommercialPresentation(command.UseAllInPresentation, command.CreatedBy);
            rate.ConfigureFinalBackupStorageIds(command.FinalBackupStorageIds);
            rate.SetOperationType(command.OperationType, command.CreatedBy);
            rate.ConfigureServices(command.Services, command.CreatedBy);
            rate.ConfigureExchangeRateSnapshot(
                resolvedExchangeRatePurchase.Value,
                resolvedExchangeRateSale.Value,
                requestedAppliedExchangeRate,
                officialExchangeRate?.RateDate,
                officialExchangeRate?.CapturedAtUtc ?? DateTime.UtcNow,
                exchangeRateSource,
                exchangeRateWasAdjustedManually,
                command.CreatedBy
            );

            var equipmentWeightKg = command.Containers.Sum(x => x.UnitWeightsKg?.Sum() ?? 0m);
            var effectiveDeclaredWeightKg = command.ShipmentMode is ShipmentMode.Fcl or ShipmentMode.Ftl && equipmentWeightKg > 0m
                ? equipmentWeightKg : command.TotalWeightKg;
            var cargoProfile = RateCargoProfileFactory.Create(
                command.ShipmentMode,
                command.KgPerCbm,
                command.CargoLines,
                command.TotalPackages,
                command.TotalPallets,
                effectiveDeclaredWeightKg,
                command.TotalVolumeCbm,
                command.ContainerTypeCode
            ).WithMeasurements(command.ShipmentMode, command.CargoMeasurements);
            rate.ConfigureCargoValue(command.CargoValue ?? 0m);
            rate.ConfigureStorageDays(command.StorageDays);
            rate.ConfigureShipment(
                command.ShipmentMode,
                cargoProfile.TotalPackages,
                cargoProfile.TotalPallets,
                cargoProfile.TotalWeightKg,
                cargoProfile.TotalVolumeCbm,
                cargoProfile.KgPerCbm,
                cargoProfile.CargoLinesJson,
                command.CreatedBy,
                cargoProfile.ChargeableVolumeCbm
            );

            // FOB export or another counterparty-paid context may link an
            // imported source without actually contracting ocean freight.
            // Never manufacture an excluded Freight line after Web omitted it.
            if (importedRate is not null
                && ImportedFreightExplicitSelectionPolicy.ShouldInclude(
                    command.SourceImportFclRateId, importedFreightOverride))
            {
                AddImportedFreight(rate, importedRate, importedFreightOverride, command.CreatedBy);
            }

            foreach (var detail in resolvedDetails)
            {
                var chargeBasis = detail.ChargeBasis ?? DefaultChargeBasis(command.ShipmentMode, detail.CostDetailType);
                var addedDetail = rate.AddRateDetail(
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
                    updatedBy: command.CreatedBy
                );
                addedDetail.ConfigureDestinationTax(
                    detail.ApplyDestinationTax,
                    detail.DestinationTaxRate
                );
                addedDetail.ConfigureBillToClient(detail.BillToClient);
            }

            // Pantalla 7 (Details) es el snapshot autoritativo de los rubros seleccionados.
            // El flete importado se agregó arriba cuando corresponde. No ejecutar aquí
            // RateFixedCostSynchronizer: añadiría cargos fijos del catálogo que el usuario
            // NO incluyó (Carta Porte, DUCA-T, Manejos, Manifiesto, etc.) y alteraría los
            // totales y el PDF al crear la tarifa. La sincronización para ediciones
            // parciales/legadas continúa bajo UpdateRateCommandHandler.

            rate.SetAmounts(command.CreatedBy);

            if (rate.RequiredApproval && command.CanApproveLowMargin)
            {
                rate.SetApprovalMargin(
                    command.CreatedBy,
                    isApproved: true,
                    openAfterAutomaticApproval: true
                );
                automaticallyApprovedLowMargin = true;
            }
        }
        catch (InvalidOperationException exception) when (
            exception.Message.StartsWith("Config.", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("Config devolvió", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("de Config", StringComparison.OrdinalIgnoreCase)
        )
        {
            return Result.Failure<Guid>(PricingErrors.ConfigServiceUnavailable);
        }
        catch (InvalidOperationException exception)
        {
            // No ocultar validaciones reales detrás de RateInvalidStatus. El mensaje de
            // dominio permite corregir el dato exacto que impidió crear la tarifa.
            return Result.Failure<Guid>(PricingErrors.RateUpdateValidationFailed(exception.Message));
        }

        await rateHeaders.AddAsync(rate, cancellationToken);

        if (importedRate is not null)
        {
            importedRate.CreatedAsRate(rate.Id, command.CreatedBy);
        }

        if (importedRate is not null && automaticallyApprovedImport)
        {
            await audit.PublishAsync(
                new PricingAuditEvent(
                    EventType: PricingAuditEventTypes.ImportFclRateApproved,
                    Action: PricingAuditActions.Approved,
                    EntityType: PricingAuditEntityTypes.ImportFclRate,
                    EntityId: importedRate.Id,
                    ActorUserId: command.CreatedBy,
                    After: PricingAuditSnapshots.From(importedRate),
                    Payload: new { importedRate.Id, AutomaticallyApproved = true }
                ),
                cancellationToken
            );
        }

        if (automaticallyApprovedLowMargin)
        {
            await audit.PublishAsync(
                new PricingAuditEvent(
                    EventType: PricingAuditEventTypes.RateHeaderApprovalChanged,
                    Action: PricingAuditActions.Approved,
                    EntityType: PricingAuditEntityTypes.RateHeader,
                    EntityId: rate.Id,
                    ActorUserId: command.CreatedBy,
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

        await audit.PublishAsync(
            new PricingAuditEvent(
                EventType: PricingAuditEventTypes.RateHeaderCreated,
                Action: PricingAuditActions.Created,
                EntityType: PricingAuditEntityTypes.RateHeader,
                EntityId: rate.Id,
                ActorUserId: command.CreatedBy,
                After: PricingAuditSnapshots.From(rate),
                Payload: new
                {
                    command.CargoTeamId,
                    rate.Id,
                    rate.SourceImportFclRateId,
                    rate.TotalCostAmount,
                    rate.TotalSaleAmount,
                    rate.TotalUtilityAmount,
                    rate.MarginPercentage,
                    rate.RequiredApproval,
                    Status = rate.Status.ToString(),
                    AutomaticallyApprovedLowMargin = automaticallyApprovedLowMargin,
                }
            ),
            cancellationToken
        );

        foreach (var detail in rate.RateDetails)
        {
            await audit.PublishAsync(
                new PricingAuditEvent(
                    EventType: PricingAuditEventTypes.RateDetailAdded,
                    Action: PricingAuditActions.Added,
                    EntityType: PricingAuditEntityTypes.RateDetail,
                    EntityId: detail.Id,
                    ActorUserId: command.CreatedBy,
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

        if (importedRate is not null)
        {
            await audit.PublishAsync(
                new PricingAuditEvent(
                    EventType: PricingAuditEventTypes.ImportFclRateCreatedAsRate,
                    Action: PricingAuditActions.CreatedAsRate,
                    EntityType: PricingAuditEntityTypes.ImportFclRate,
                    EntityId: importedRate.Id,
                    ActorUserId: command.CreatedBy,
                    After: PricingAuditSnapshots.From(importedRate),
                    Payload: new { ImportedRateId = importedRate.Id, RateHeaderId = rate.Id }
                ),
                cancellationToken
            );
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        if (codeReservation is not null)
            await codeReservation.CommitAsync(cancellationToken);

        await cache.RemoveRateHeaderCacheAsync(rate.Id, cancellationToken);

        if (importedRate is not null)
        {
            await importCache.RemoveImportRateCacheAsync(
                importedRate.Id,
                importedRate.ImportBatchId,
                cancellationToken
            );
        }

        return Result.Success(rate.Id);
    }

    private static RateHeader CreateManualRate(CreateRateCommand command, string rateCode)
    {
        var containers = command.Containers
            .Select(x => new RateContainerAllocationSpec(
                x.ContainerTypeId,
                x.ContainerTypeName,
                x.ContainerTypeCode,
                x.Quantity,
                x.UnitWeightsKg
            ))
            .ToArray();

        if (containers.Length == 0)
        {
            containers =
            [
                new RateContainerAllocationSpec(
                    command.ContainerTypeId,
                    command.ContainerTypeName,
                    command.ContainerTypeCode,
                    command.ContainerQuantity
                )
            ];
        }

        var isLcl = command.ShipmentMode == ShipmentMode.Lcl;
        var primary = isLcl
            ? new RateContainerAllocationSpec(command.ContainerTypeId, "LCL", "LCL", 0)
            : containers[0];
        // RateHeader mantiene una cantidad positiva como invariante histórica. Para LCL la
        // unidad comercial real se recalcula inmediatamente en ConfigureShipment usando CBM.
        var totalQuantity = isLcl ? 1 : containers.Sum(x => x.Quantity);

        var rate = RateHeader.Create(
            rateCode,
            sourceImportFclRateId: null,
            command.AgentId,
            command.AgentName,
            command.AgentCode,
            command.CarrierId,
            command.CarrierName,
            command.CarrierCode,
            command.PolId,
            command.PolName,
            command.PolCode,
            command.PoeId,
            command.PoeName,
            command.PoeCode,
            command.PodId,
            command.PodName,
            command.PodCode,
            primary.ContainerTypeId,
            primary.ContainerTypeName,
            primary.ContainerTypeCode,
            command.IncotermId,
            command.IncotermName,
            command.IncotermCode,
            command.CurrencyId,
            command.CurrencyName,
            command.CurrencyCode,
            command.FreeDays,
            RateValidityDateNormalizer.AsUtcCalendarDate(command.ValidFrom),
            RateValidityDateNormalizer.AsUtcCalendarDate(command.ValidTo),
            totalQuantity,
            command.ClientName,
            command.IdtraNumber,
            command.QuoNumber,
            command.Includes,
            command.SubjectTo,
            command.Excludes,
            command.TransitDays.HasValue
                ? (command.TransitDays.Value > 0 ? $"{command.TransitDays.Value} días" : null)
                : command.TransitTime,
            command.RateType,
            command.CreatedBy
        );

        if (!isLcl)
            rate.ReplaceContainerAllocations(containers, command.CreatedBy);
        return rate;
    }

    private static RateHeader CreateFromImportedRate(
        CreateRateCommand command,
        ImportFclRates importedRate,
        string rateCode
    )
    {
        return RateHeader.Create(
            rateCode,
            importedRate.Id,
            command.AgentId,
            command.AgentName,
            command.AgentCode,
            command.CarrierId,
            command.CarrierName,
            command.CarrierCode,
            command.PolId,
            command.PolName,
            command.PolCode,
            command.PoeId,
            command.PoeName,
            command.PoeCode,
            command.PodId,
            command.PodName,
            command.PodCode,
            command.Containers.First().ContainerTypeId,
            command.Containers.First().ContainerTypeName,
            command.Containers.First().ContainerTypeCode,
            command.IncotermId,
            command.IncotermName,
            command.IncotermCode,
            command.CurrencyId,
            command.CurrencyName,
            command.CurrencyCode,
            importedRate.FreeDays,
            RateValidityDateNormalizer.AsUtcCalendarDate(command.ValidFrom),
            RateValidityDateNormalizer.AsUtcCalendarDate(command.ValidTo),
            command.Containers.Sum(x => x.Quantity),
            command.ClientName,
            command.IdtraNumber,
            command.QuoNumber,
            command.Includes,
            command.SubjectTo,
            command.Excludes,
            command.TransitDays.HasValue
                ? (command.TransitDays.Value > 0 ? $"{command.TransitDays.Value} días" : null)
                : command.TransitTime,
            command.RateType,
            command.CreatedBy
        );
    }

    private static string? ResolvePickupAddress(
        ShipmentMode shipmentMode,
        string? incotermName,
        string? incotermCode,
        string? requestedPickupAddress,
        IReadOnlyCollection<RateCargoLineCommandItem> cargoLines
    )
    {
        if (!IsPickupIncoterm(incotermName, incotermCode))
            return null;

        if (!string.IsNullOrWhiteSpace(requestedPickupAddress))
            return requestedPickupAddress.Trim();

        // Legacy/current LCL clients may have carried the EXW pickup only inside
        // the cargo observation. Promote it to the dedicated pickup fields so a
        // later hydration does not lose the collection location.
        if (shipmentMode != ShipmentMode.Lcl)
            return null;

        foreach (var line in cargoLines)
        {
            var extracted = ExtractPickupAddress(line.Description);
            if (!string.IsNullOrWhiteSpace(extracted))
                return extracted;
        }

        return null;
    }

    private static bool IsPickupIncoterm(string? incotermName, string? incotermCode)
    {
        var value = $"{incotermName} {incotermCode}";
        return value.Contains("EXW", StringComparison.OrdinalIgnoreCase)
            || value.Contains("FCA", StringComparison.OrdinalIgnoreCase);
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

    private static bool HasValidFreightDistribution(CreateRateCommand command)
    {
        // A paid service is selectable under every Incoterm. Incoterms describe
        // contractual responsibility, not a prohibition on quoted freight.
        // The FCL allocation check applies only to freight actually supplied.
        IReadOnlyCollection<RateContainerCommandItem> containers = command.Containers.Count > 0
            ? command.Containers
            : [new RateContainerCommandItem(
                command.ContainerTypeId, command.ContainerTypeName,
                command.ContainerTypeCode, command.ContainerQuantity)];

        var equipmentCodes = containers.Select(item => item.ContainerTypeCode).ToArray();
        if (equipmentCodes.Any(RateFreightDistributionPolicy.IsSpecialMaritimeEquipment)
            || RateFreightDistributionPolicy.IsSpecialMaritimeEquipment(command.ContainerTypeCode))
        {
            return RateFreightDistributionPolicy.IsValidSpecialMaritime(command.ShipmentMode,
                equipmentCodes, command.Details.Where(detail => detail.CostDetailType == CostDetailType.Freight)
                    .Select(detail => detail.ChargeBasis).ToArray(), command.SourceImportFclRateId.HasValue);
        }
        if (command.SourceImportFclRateId.HasValue) return true;

        return RateFreightDistributionPolicy.IsValid(
            command.ShipmentMode,
            containers.Select(item => item.Quantity).ToArray(),
            command.Details
                .Where(detail => detail.CostDetailType == CostDetailType.Freight)
                .Select(detail => detail.Quantity)
                .ToArray());
    }

    private static void AddImportedFreight(
        RateHeader rate,
        ImportFclRates importedRate,
        CreateRateDetailCommandItem? saleOverride,
        Guid? createdBy
    )
    {
        var costAmount = importedRate.OceanFreight ?? importedRate.Freight;
        var saleAmount = saleOverride?.SaleAmount
            ?? importedRate.TotalSale
            ?? importedRate.OceanFreight
            ?? importedRate.Freight;

        var detail = rate.AddRateDetail(
            rate.Id,
            costId: null,
            name: "Flete internacional",
            CostDetailType.Freight,
            CostType.Variable,
            ChargeBasis.PerContainer,
            importedRate.CurrencyId,
            importedRate.CurrencyName,
            importedRate.CurrencyCode,
            costAmount,
            saleAmount,
            notes: saleOverride?.Notes,
            quantity: rate.ContainerQuantity,
            updatedBy: createdBy
        );
        detail.ConfigureBillToClient(saleOverride?.BillToClient);
    }
}
