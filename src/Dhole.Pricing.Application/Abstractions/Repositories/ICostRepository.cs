using CustomCodeFramework.Core.Pagination;
using CustomCodeFramework.Persistence.Abstractions;
using Dhole.Pricing.Contracts.Costs.Response;
using Dhole.Pricing.Domain.Costs.Entities;
using Dhole.Pricing.Domain.Costs.Enums;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.Application.Abstractions.Repositories;

public interface ICostRepository : IRepository<Cost, Guid>
{
    Task<IReadOnlyDictionary<Guid, string>> GetCatalogStatusesAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken = default
    );

    Task<IReadOnlyDictionary<Guid, Cost>> GetOperationalReferencesAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    Task<Cost?> GetByIdWithIncotermsAsync(
        Guid id,
        CancellationToken cancellationToken = default
    );

    Task<bool> ExistsByNameAsync(
        string name,
        CostType costType,
        CostDetailType costDetailType,
        Guid? portId,
        CostPortRole? portRole,
        Guid? polId,
        Guid? poeId,
        Guid? podId,
        Guid? carrierId = null,
        Guid? agentId = null,
        int shipmentModeMask = 0,
        ChargeBasis chargeBasis = ChargeBasis.PerShipment,
        Guid? excludeId = null,
        CancellationToken cancellationToken = default
    );

    Task<IReadOnlyCollection<Cost>> GetActiveCostsAsync(
        CostType? costType = null,
        CostDetailType? costDetailType = null,
        Guid? carrierId = null,
        Guid? agentId = null,
        Guid? portId = null,
        CostPortRole? portRole = null,
        Guid? currencyId = null,
        CancellationToken cancellationToken = default
    );

    Task<PagedResult<CostDto>> GetPagedAsync(
        PageRequest page,
        string? search = null,
        IReadOnlyCollection<CostType>? costTypes = null,
        IReadOnlyCollection<CostDetailType>? costDetailTypes = null,
        IReadOnlyCollection<Guid>? carrierIds = null,
        IReadOnlyCollection<Guid>? agentIds = null,
        IReadOnlyCollection<Guid>? portIds = null,
        IReadOnlyCollection<CostPortRole>? portRoles = null,
        IReadOnlyCollection<Guid>? currencyIds = null,
        IReadOnlyCollection<bool>? activeStates = null,
        IReadOnlyCollection<ShipmentMode>? shipmentModes = null,
        IReadOnlyCollection<Guid>? incotermIds = null,
        IReadOnlyCollection<Guid>? serviceIds = null,
        IReadOnlyCollection<ChargeBasis>? chargeBases = null,
        IReadOnlyCollection<string>? operationalConditions = null,
        CancellationToken cancellationToken = default
    );

    Task<IReadOnlyCollection<CostSelectDto>> GetForSelectAsync(
        string? search = null,
        CostType? costType = null,
        CostDetailType? costDetailType = null,
        Guid? carrierId = null,
        Guid? agentId = null,
        Guid? portId = null,
        CostPortRole? portRole = null,
        Guid? currencyId = null,
        bool? isActive = true,
        CancellationToken cancellationToken = default
    );
}
