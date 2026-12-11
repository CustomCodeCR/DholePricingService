using System.Net.Mail;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Pricing.Application.Abstractions.Services;

namespace Dhole.Pricing.Application.Features.Rates.SetRateStatus;

/// <summary>Deferred recipient resolution for an already authorized, durable sale withdrawal.</summary>
public static class SaleWithdrawalNotificationPolicy
{
    public const string RecipientScope = "pricing.sale.withdraw.notify";
    public const string NotificationType = "pricing.sale.withdrawn";
    public const string NotificationEvent = "notifications.notification.requested";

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

    public static async Task<string> PrepareAsync(
        string eventName, string payloadJson, IPricingNotificationRecipientProvider provider,
        CancellationToken cancellationToken = default)
    {
        if (eventName != NotificationEvent)
            return payloadJson;

        if (JsonNode.Parse(payloadJson) is not JsonObject payload ||
            payload["notificationType"]?.GetValue<string>() != NotificationType ||
            !payload.ContainsKey("recipientScope"))
            return payloadJson;

        // Never accept a scope supplied by clients or fall back to general Pricing recipients.
        if (payload["recipientScope"]?.GetValue<string>() != RecipientScope)
            throw new InvalidOperationException("Invalid sale withdrawal notification scope.");

        var recipients = ResolveRecipientEmails(
            await provider.GetRecipientsByScopeAsync(RecipientScope, cancellationToken));
        if (recipients is null)
            throw new InvalidOperationException(
                "Sale withdrawal notification requires two active, distinct authorized recipients with valid emails.");

        payload["recipients"] = JsonSerializer.SerializeToNode(recipients.Select(address => new
        {
            userId = (string?)null, address, displayName = (string?)null
        }));
        payload.Remove("recipientScope");
        return payload.ToJsonString();
    }
}
