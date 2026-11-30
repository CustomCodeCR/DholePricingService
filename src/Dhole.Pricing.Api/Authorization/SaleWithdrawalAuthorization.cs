using Dhole.Pricing.Domain.Rates.Enums;
using Microsoft.AspNetCore.Authorization;
using System.Net.Mail;

namespace Dhole.Pricing.Api.Authorization;

internal static class SaleWithdrawalAuthorization
{
    public const string Scope = "pricing.sale.withdraw";

    public static async Task<string[]?> ResolveAsync(HttpContext context, RateStatus status)
    {
        if (status is not (RateStatus.Cancelled or RateStatus.Closed or RateStatus.RejectedByClient))
            return null;
        var authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
        if (!(await authorization.AuthorizeAsync(context.User, null, $"Scope:{Scope}")).Succeeded)
            return null;
        var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
        var royner = configuration["PricingSales:WithdrawalRecipients:Royner"]?.Trim();
        var josePablo = configuration["PricingSales:WithdrawalRecipients:JosePablo"]?.Trim();
        if (!MailAddress.TryCreate(royner, out var first) ||
            !MailAddress.TryCreate(josePablo, out var second) ||
            string.Equals(first.Address, second.Address, StringComparison.OrdinalIgnoreCase))
            return null;
        return [first.Address, second.Address];
    }
}
