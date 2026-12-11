using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Application.Features.Rates.SetRateStatus;
using Dhole.Pricing.Domain.Rates.Enums;
using Microsoft.AspNetCore.Authorization;

namespace Dhole.Pricing.Api.Authorization;

public static class SaleWithdrawalAuthorization
{
    public const string Scope = "pricing.sale.withdraw";
    public const string RecipientScope = SaleWithdrawalNotificationPolicy.RecipientScope;

    public static async Task<bool> IsAuthorizedAsync(HttpContext context, RateStatus status)
    {
        if (status is not (RateStatus.Cancelled or RateStatus.Closed or RateStatus.RejectedByClient))
            return false;
        var authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
        return (await authorization.AuthorizeAsync(context.User, null, $"Scope:{Scope}")).Succeeded;
    }

    public static string[]? ResolveRecipientEmails(IReadOnlyCollection<PricingNotificationRecipient> recipients)
        => SaleWithdrawalNotificationPolicy.ResolveRecipientEmails(recipients);
}
