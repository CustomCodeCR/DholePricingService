using CustomCodeFramework.Core.Results;

namespace Dhole.Pricing.Application.Services;

// Request scoped: only the failing command can attach row diagnostics.
public sealed class RateCostValidationErrors
{
    private readonly List<RateCostValidationIssue> _issues = [];
    public IReadOnlyList<RateCostValidationIssue> Issues => _issues;

    public void Add(Error error, Guid? costId, Guid? detailId, string name, int index, string field)
        => _issues.Add(new(error.Code, costId, detailId, name, index, field, error.Message));
}

public sealed record RateCostValidationIssue(
    string Code, Guid? CostId, Guid? ExtraDetailId, string Name, int Index, string Field, string Message);
