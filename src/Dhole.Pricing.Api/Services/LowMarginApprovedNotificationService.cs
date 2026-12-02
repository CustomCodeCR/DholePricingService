using System.Net;
using Dhole.Pricing.Application.Abstractions.Messaging;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Api.Services;

public sealed class LowMarginApprovedNotificationService(
    IIntegrationEventOutboxWriter outbox,
    ServiceDbContext db,
    AuthSellerDirectoryService authDirectory,
    ILogger<LowMarginApprovedNotificationService> logger)
{
    private const string NotificationEventName = "notifications.notification.requested";
    private const string NotificationType = "pricing.rate.low-margin-approved";
    public const string RequiredScope = "pricing.rate.approve-low-margin";

    public async Task QueueAsync(
        Guid rateId,
        Guid? approvedBy,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var rate = await db.RateHeaders
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.Id == rateId && !x.IsDeleted,
                    cancellationToken
                );

            if (rate is null)
            {
                logger.LogWarning(
                    "No se pudo notificar la aprobación de margen bajo porque la tarifa {RateId} no existe.",
                    rateId
                );
                return;
            }

            var request = await db.RateRequests
                .AsNoTracking()
                .Where(x => x.RateId == rateId)
                .OrderByDescending(x => x.RequestedAtUtc)
                .FirstOrDefaultAsync(cancellationToken);

            // Fail closed: both directories must resolve successfully. Never fall back to the
            // requesting seller, the quote creator or an email stored on the request.
            var authorized = await authDirectory.GetPricingRecipientsByScopeAsync(
                RequiredScope, cancellationToken);
            var sellers = await authDirectory.GetSalesExecutivesAsync(cancellationToken);
            var recipients = SelectAuthorizedRecipients(authorized, sellers);
            if (recipients.Count == 0)
            {
                logger.LogWarning("No hay destinatarios autorizados de Pricing para la tarifa {RateId}.", rateId);
                return;
            }

            var quoteNumber = rate.QuoNumber ?? rate.RateCode;
            var clientName = string.IsNullOrWhiteSpace(rate.ClientName)
                ? "cliente no especificado"
                : rate.ClientName.Trim();

            var systemBody =
                $"La cotización {quoteNumber} para {clientName} fue aprobada con margen bajo ({rate.MarginPercentage:0.##}%). Ya puede continuar con el proceso de cotización.";

            var emailBody = $"""
                <p>La cotización <strong>{Html(quoteNumber)}</strong> para <strong>{Html(clientName)}</strong> fue aprobada con margen bajo.</p>
                <table style="border-collapse:collapse; width:100%; max-width:680px">
                  <tr><td style="padding:5px 10px"><strong>Cotización</strong></td><td style="padding:5px 10px">{Html(quoteNumber)}</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Cliente</strong></td><td style="padding:5px 10px">{Html(clientName)}</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Margen aprobado</strong></td><td style="padding:5px 10px">{rate.MarginPercentage:0.##}%</td></tr>
                </table>
                <p>La aprobación ya quedó registrada en Pricing y puede continuar con el flujo normal de la cotización.</p>
                """;

            var payload = new
            {
                type = NotificationType,
                rateId = rate.Id,
                rateCode = rate.RateCode,
                quoNumber = quoteNumber,
                clientName = rate.ClientName,
                marginPercentage = rate.MarginPercentage,
                approvedBy,
                action = "open-rate",
                route = $"/pricing/rates/{rate.Id}/wizard",
            };

            var queued = false;

            var deliveredEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var authorizedRecipient in recipients)
            {
                var recipient = new NotificationRecipient(authorizedRecipient.UserId,
                    Normalize(authorizedRecipient.Email), DisplayName(authorizedRecipient));
                await QueueAsync(
                    channel: "System",
                    recipient,
                    subject: "Cotización aprobada con margen bajo",
                    body: systemBody,
                    payload,
                    rate.Id,
                    correlationId: $"pricing-low-margin-approved:{rate.Id:N}:rev:{rate.RevisionNumber}:system:{recipient.UserId.Value:N}",
                    cancellationToken
                );
                queued = true;

            if (!string.IsNullOrWhiteSpace(recipient.Email)
                && deliveredEmails.Add(recipient.Email)
                && CastroFallasRateEmailRecipientPolicy.CanReceive(
                    string.IsNullOrWhiteSpace(rate.ExecutiveName)
                        ? request?.ExecutiveName
                        : rate.ExecutiveName,
                    recipient.Email))
            {
                await QueueAsync(
                    channel: "Email",
                    recipient,
                    subject: $"Cotización aprobada - {quoteNumber}",
                    body: emailBody,
                    payload,
                    rate.Id,
                    correlationId: $"pricing-low-margin-approved:{rate.Id:N}:rev:{rate.RevisionNumber}:email:{recipient.Email.Trim().ToLowerInvariant()}",
                    cancellationToken
                );
                queued = true;
            }

            }

            if (!queued)
            {
                logger.LogWarning(
                    "La tarifa {RateId} fue aprobada con margen bajo, pero el destinatario no tiene UserId ni correo.",
                    rate.Id
                );
                return;
            }

            await db.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "Se encolaron notificaciones System/Email por aprobación de margen bajo para la tarifa {RateId}.",
                rate.Id
            );
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // La notificación no debe revertir una aprobación ya confirmada.
            logger.LogError(
                exception,
                "No se pudo encolar la notificación de aprobación de margen bajo para la tarifa {RateId}.",
                rateId
            );
        }
    }

    public static IReadOnlyList<SellerDirectoryUser> SelectAuthorizedRecipients(
        IEnumerable<SellerDirectoryUser> authorized,
        IEnumerable<SellerDirectoryUser> sellers)
    {
        var sellerList = sellers.ToArray();
        var sellerIds = sellerList.Select(x => x.UserId).ToHashSet();
        var sellerEmails = sellerList.Select(x => Normalize(x.Email))
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return authorized
            .Where(x => x.UserId != Guid.Empty && !sellerIds.Contains(x.UserId))
            .Select(x => Normalize(x.Email) is { } email && sellerEmails.Contains(email)
                ? x with { Email = null }
                : x)
            .DistinctBy(x => x.UserId)
            .ToArray();
    }

    private Task QueueAsync(
        string channel,
        NotificationRecipient recipient,
        string subject,
        string body,
        object payload,
        Guid rateId,
        string correlationId,
        CancellationToken cancellationToken)
        => outbox.WriteAsync(
            NotificationEventName,
            NotificationEventName,
            new
            {
                notificationType = NotificationType,
                templateCode = (string?)null,
                channel,
                entityType = "RateHeader",
                entityId = rateId.ToString(),
                subject,
                body,
                payload,
                maxAttempts = 5,
                recipients = new[]
                {
                    new
                    {
                        userId = recipient.UserId?.ToString(),
                        address = channel == "Email"
                            ? recipient.Email ?? string.Empty
                            : recipient.UserId?.ToString() ?? string.Empty,
                        displayName = recipient.DisplayName,
                    },
                },
            },
            correlationId: correlationId,
            cancellationToken: cancellationToken
        );

    private static string? Normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? DisplayName(SellerDirectoryUser? user)
    {
        if (user is null) return null;
        if (!string.IsNullOrWhiteSpace(user.DisplayName)) return user.DisplayName.Trim();
        if (!string.IsNullOrWhiteSpace(user.UserName)) return user.UserName.Trim();
        return Normalize(user.Email);
    }

    private static string Html(string? value)
        => WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(value) ? "—" : value);

    private sealed record NotificationRecipient(
        Guid? UserId,
        string? Email,
        string? DisplayName
    );
}
