using Dhole.Pricing.Domain.Rates.Entities;

namespace Dhole.Pricing.Application.Features.Rates.DuplicateRate;

/// <summary>Preserve the source identity when the caller leaves the client unchanged.</summary>
public static class DuplicateRateCrmIdentity
{
    public static void Copy(RateHeader source, RateHeader target, DuplicateRateCommand command)
    {
        var useSelectedClient = command.ApplyTariff || command.ClientAccountId.HasValue || command.ClientLeadId.HasValue
            || (!string.IsNullOrWhiteSpace(command.ClientName)
                && !string.Equals(command.ClientName.Trim(), source.ClientName, StringComparison.OrdinalIgnoreCase));
        var accountId = useSelectedClient ? command.ClientAccountId : source.ClientAccountId;
        var leadId = useSelectedClient ? command.ClientLeadId : source.ClientLeadId;
        if (accountId is Guid account) target.ConfigureClientAccount(account);
        if (leadId is Guid lead) target.ConfigureClientLead(lead);
    }
}
