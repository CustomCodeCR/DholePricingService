using CustomCodeFramework.Core.Results;
using CustomCodeFramework.Cqrs.Commands;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.Application.Features.Rates.SetRateStatus;

public sealed record SetRateStatusCommand(
    Guid Id,
    RateStatus Status,
    string? Reason,
    string? IdtraNumber,
    Guid? UpdatedBy,
    bool AllowDirectClientDecision = false,
    string? OtherReferences = null,
    string? AcceptanceObservations = null,
    Guid? LinkedAcceptedRateId = null,
    Guid? QuoteGroupId = null,
    bool SaleWithdrawalAuthorized = false,
    Guid? ExpectedOperationalIdtraCaseId = null, int? ExpectedRevisionNumber = null, bool OperationsRevision = false
) : ICommand<Result>;
