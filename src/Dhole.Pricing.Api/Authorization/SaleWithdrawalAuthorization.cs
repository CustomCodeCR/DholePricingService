using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Domain.Rates.Enums;
using Microsoft.AspNetCore.Authorization;
using System.Net.Mail;

namespace Dhole.Pricing.Api.Authorization;

public static class SaleWithdrawalAuthorization
{
    public const string Scope = "pricing.sale.withdraw";
    public const string RecipientScope = "pricing.sale.withdraw.notify";

    public static async Task<string[]?> ResolveAsync(HttpContext context, RateStatus status)
    {
        if (status is not (RateStatus.Cancelled or RateStatus.Closed or RateStatus.RejectedByClient))
            return null;
        var authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
        if (!(await authorization.AuthorizeAsync(context.User, null, $"Scope:{Scope}")).Succeeded)
            return null;

        var provider = context.RequestServices.GetRequiredService<IPricingNotificationRecipientProvider>();
        var recipients = await provider.GetRecipientsByScopeAsync(RecipientScope, context.RequestAborted);
        return ResolveRecipientEmails(recipients);
    }

    // Auth is the source of truth for active, unlocked users explicitly
    // assigned the notification scope. Never fall back to general Pricing mail.
    public static string[]? ResolveRecipientEmails(IReadOnlyCollection<PricingNotificationRecipient> recipients)
    {
        if (recipients.Count != 2 ||
            recipients.Any(user => user.UserId == Guid.Empty) ||
            recipients.Select(user => user.UserId).Distinct().Count() != 2)
            return null;

        var emails = new List<string>(2);
        foreach (var user in recipients)
        {
            var email = user.Email?.Trim();
            if (!MailAddress.TryCreate(email, out var address) ||
                !string.Equals(email, address.Address, StringComparison.OrdinalIgnoreCase))
                return null;
            emails.Add(address.Address);
        }
        return emails.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 2
            ? emails.ToArray() : null;
    }
}
