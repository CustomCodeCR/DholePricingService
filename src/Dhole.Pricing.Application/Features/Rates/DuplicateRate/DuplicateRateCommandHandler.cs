using CustomCodeFramework.Core.Results;
using CustomCodeFramework.Cqrs.Commands;
using CustomCodeFramework.Persistence.Abstractions;
using Dhole.Pricing.Application.Abstractions.Auditing;
using Dhole.Pricing.Application.Abstractions.Cache;
using Dhole.Pricing.Application.Abstractions.Repositories;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Application.Auditing;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Domain.Shared;

namespace Dhole.Pricing.Application.Features.Rates.DuplicateRate;

public sealed class DuplicateRateCommandHandler(
    IRateHeaderRepository rateHeaders,
    IRateCodeGenerator rateCodeGenerator,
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

        if (command.ValidFrom is not { } validFrom || command.ValidTo is not { } validTo
            || validFrom == default || validTo == default)
        {
            return Result.Failure<Guid>(PricingErrors.RateDuplicateValidityRequired);
        }

        if (validTo.Date < validFrom.Date)
        {
            return Result.Failure<Guid>(PricingErrors.RateInvalidValidityRange);
        }

        if (command.ApplyTariff && !TariffApplicationPolicy.IsMaster(source.RateType, source.ClientName))
        {
            return Result.Failure<Guid>(PricingErrors.RateDuplicateMasterRequired);
        }

        var clientName = string.IsNullOrWhiteSpace(command.ClientName)
            ? source.ClientName
            : command.ClientName.Trim();

        if (command.ApplyTariff && string.IsNullOrWhiteSpace(command.ClientName))
        {
            return Result.Failure<Guid>(PricingErrors.RateDuplicateClientRequired);
        }

        await using var codeReservation = command.ReservedGroupRateCode is null
            ? await rateCodeGenerator.ReserveAsync(cancellationToken)
            : null;
        var rateCode = command.ReservedGroupRateCode ?? codeReservation!.Code;
        var isAir = AirCarrierPolicy.Applies(source.ShipmentMode);
        RateHeader duplicate;

        try
        {
            duplicate = RateHeader.Create(
                rateCode,
                source.SourceImportFclRateId,
                source.AgentId,
                source.AgentName,
                source.AgentCode,
                isAir ? AirCarrierPolicy.Id : source.CarrierId,
                isAir ? AirCarrierPolicy.Name : source.CarrierName,
                isAir ? AirCarrierPolicy.Code : source.CarrierCode,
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
                isAir ? 0 : source.FreeDays,
                validFrom,
                validTo,
                source.ContainerQuantity > 0 ? source.ContainerQuantity : 1,
                clientName,
                null,
                rateCode,
                source.Includes,
                source.SubjectTo,
                source.Excludes,
                source.TransitTime,
                command.ApplyTariff ? RateType.Tariff : source.RateType,
                command.CreatedBy
            );

            if (command.ApplyTariff)
                duplicate.ConfigureTariffSource(source.Id, source.RevisionNumber);
            else if (source.SourceTariffRateId is { } originId && source.SourceTariffRevisionNumber is { } originRevision)
                duplicate.ConfigureTariffSource(originId, originRevision);
            duplicate.ConfigureLclGroupAgent(source.LclGroupAgentId, source.LclGroupAgentName, source.LclGroupAgentCode);
            duplicate.ConfigureExecutive(
                string.IsNullOrWhiteSpace(command.ExecutiveName)
                    ? source.ExecutiveName
                    : command.ExecutiveName.Trim()
            );
            DuplicateRateCrmIdentity.Copy(source, duplicate, command);
            duplicate.ConfigurePickupLocation(
                source.WarehouseId,
                source.PickupAddress,
                source.PickupLatitude,
                source.PickupLongitude
            );
            duplicate.ConfigureCargoValue(source.CargoValue);
            duplicate.ConfigureStorageDays(source.StorageDays);
            duplicate.ConfigurePickupLocations(source.PickupLocationsJson);
            duplicate.ConfigureInlandServiceLocations(source.InlandServiceLocationsJson);
            duplicate.ConfigureCarrierDetails(source.CarrierRoute, source.CarrierComments, command.CreatedBy);

            var sourceAppliedExchangeRate = source.ExchangeRateApplied ?? source.ExchangeRateSale;
            if (sourceAppliedExchangeRate is > 0m)
            {
                duplicate.ConfigureExchangeRateSnapshot(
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
            duplicate.ConfigureServices(
                source.RateServices
                    .Select(x => new RateServiceSelection(
                        x.ServiceId,
                        x.ServiceName,
                        x.ServiceCode
                    ))
                    .ToArray(),
                command.CreatedBy
            );
            duplicate.ConfigureManualCommercialPresentation(source.ManualAllInPresentation, command.CreatedBy);
            duplicate.ConfigureCommercialPresentation(
                source.UseAllInPresentation,
                command.CreatedBy
            );

            foreach (var detail in source.RateDetails)
            {
                if (isAir && AirRateFields.IsIncompatibleCost(detail.Name, detail.ChargeBasis.ToString()))
                    continue;

                var copiedDetail = duplicate.AddRateDetail(
                    duplicate.Id,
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

            duplicate.SetAmounts(command.CreatedBy, asDraft: true);
        }
        catch (InvalidOperationException exception)
        {
            return Result.Failure<Guid>(new Error("Pricing.RateDuplicateInvalidData", exception.Message));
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
                    AppliedFromTariffRateHeaderId = command.ApplyTariff ? source.Id : (Guid?)null,
                    SourceTariffRevisionNumber = command.ApplyTariff ? source.RevisionNumber : source.SourceTariffRevisionNumber,
                    CopyMode = command.ApplyTariff ? "ApplyTariff" : "Snapshot",
                    CommercialStatusReset = true,
                    NewRateHeaderId = duplicate.Id,
                    SourceQuoNumber = source.QuoNumber ?? source.RateCode,
                    NewQuoNumber = duplicate.QuoNumber ?? duplicate.RateCode,
                    SnapshotCopiedExactly = true,
                    duplicate.ClientName,
                    Status = duplicate.Status.ToString(),
                }
            ),
            cancellationToken
        );

        await unitOfWork.SaveChangesAsync(cancellationToken);
        if (codeReservation is not null)
            await codeReservation.CommitAsync(cancellationToken);
        await cache.RemoveRateHeaderCacheAsync(duplicate.Id, cancellationToken);

        return Result.Success(duplicate.Id);
    }
}
