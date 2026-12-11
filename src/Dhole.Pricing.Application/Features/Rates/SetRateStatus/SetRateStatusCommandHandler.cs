using CustomCodeFramework.Core.Results;
using CustomCodeFramework.Cqrs.Commands;
using CustomCodeFramework.Persistence.Abstractions;
using Dhole.Pricing.Application.Abstractions.Auditing;
using Dhole.Pricing.Application.Abstractions.Cache;
using Dhole.Pricing.Application.Abstractions.Repositories;
using Dhole.Pricing.Application.Abstractions.Messaging;
using Dhole.Pricing.Application.Auditing;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Domain.Shared;
using Microsoft.Extensions.Logging;

namespace Dhole.Pricing.Application.Features.Rates.SetRateStatus;

public sealed class SetRateStatusCommandHandler(
    IRateHeaderRepository rateHeaders,
    IPricingAuditService audit,
    IIntegrationEventOutboxWriter integrationEvents,
    IRateHeaderCacheService cache,
    IUnitOfWork unitOfWork,
    ILogger<SetRateStatusCommandHandler> logger
) : ICommandHandler<SetRateStatusCommand, Result>
{
    public async Task<Result> HandleAsync(
        SetRateStatusCommand command,
        CancellationToken cancellationToken = default
    )
    {
        var rate = await rateHeaders.GetByIdWithDetailsAsync(command.Id, cancellationToken);

        if (rate is null || rate.IsDeleted)
        {
            return Result.Failure(PricingErrors.RateHeaderNotFound);
        }

        if (
            rate.RateType == RateType.Tariff
            && rate.ClientName?.Contains("TARIFARIO", StringComparison.OrdinalIgnoreCase) == true
            && command.Status is RateStatus.AcceptedByClient or RateStatus.RejectedByClient or RateStatus.Cancelled
        )
        {
            return Result.Failure(PricingErrors.RateInvalidStatus);
        }

        // El vínculo se valida en el servidor, nunca se confía en un texto/ID enviado por la UI.
        if (command.Status == RateStatus.QUOVinculada)
        {
            if (command.LinkedAcceptedRateId is not { } acceptedId || acceptedId == Guid.Empty || acceptedId == rate.Id)
                return Result.Failure(PricingErrors.RateInvalidStatus);

            var accepted = await rateHeaders.GetByIdWithDetailsAsync(acceptedId, cancellationToken);
            if (accepted is null || !RateAcceptedQuotationLinkPolicy.CanLink(rate, accepted))
                return Result.Failure(PricingErrors.RateInvalidStatus);
        }
        else if (command.LinkedAcceptedRateId.HasValue)
        {
            // Una relación nunca puede escribirse accidentalmente para otro estado.
            return Result.Failure(PricingErrors.RateInvalidStatus);
        }

        var advancesQuotation = command.Status is
            RateStatus.Open or
            RateStatus.Sent or
            RateStatus.RequestedByClient or
            RateStatus.AcceptedByClient;

        // Una tarifa comercial con margen inferior al 12% debe permanecer pendiente
        // hasta que un usuario con pricing.rate.approve-low-margin la apruebe.
        // Las solicitudes abiertas sin venta todavía pueden pasar a Open para que Pricing
        // complete proveedor/costos sin convertirlas en una cotización utilizable.
        if (rate.RequiredApproval && rate.TotalSaleAmount > 0m && advancesQuotation)
        {
            return Result.Failure(PricingErrors.RateLowMarginRequiresApproval);
        }

        if ((command.Status is RateStatus.Closed or RateStatus.Cancelled)
            && string.IsNullOrWhiteSpace(command.Reason))
        {
            return Result.Failure(PricingErrors.RateClosureReasonIsRequired);
        }

        var previousStatus = rate.Status;
        var withdrawsSale = rate.HasActiveCommercialAcceptance() &&
            command.Status is (RateStatus.Closed or RateStatus.Cancelled or RateStatus.RejectedByClient or RateStatus.QUOVinculada);
        // Preserve the mandatory actor, reason and explicit permission. Recipient lookup
        // belongs to durable notification delivery, not the commercial transaction.
        if (withdrawsSale)
        {
            if (command.Status == RateStatus.QUOVinculada)
                return Result.Failure(PricingErrors.RateInvalidStatus);
            if (!command.SaleWithdrawalAuthorized || command.UpdatedBy is null || command.UpdatedBy == Guid.Empty)
                return Result.Failure(PricingErrors.RateSaleWithdrawalNotAuthorized);
            if (string.IsNullOrWhiteSpace(command.Reason))
                return Result.Failure(PricingErrors.RateClosureReasonIsRequired);
        }

        // A repeated successful cancellation must not create another audit or outbox event.
        if (rate.Status == command.Status && rate.Status is RateStatus.Cancelled or RateStatus.RejectedByClient)
            return Result.Success();
        var wasAcceptedByClient = rate.Status == RateStatus.AcceptedByClient;
        if (command.Status == RateStatus.Cancelled && !withdrawsSale)
        {
            logger.LogWarning("Cancellation rejected for RateId {RateId}: persisted status {Status}, revision {Revision}, pending reapproval {PendingReapproval}, accepted at {AcceptedAt}.",
                rate.Id, rate.Status, rate.RevisionNumber, rate.PendingReapproval, rate.AcceptedAtUtc);
            return Result.Failure(new Error("Pricing.RateCancellationInvalidCurrentStatus",
                $"No se puede cancelar la cotización: estado actual {rate.Status}, revisión {rate.RevisionNumber}. No existe una aceptación comercial activa."));
        }
        var before = PricingAuditSnapshots.From(rate);

        try
        {
            if (command.Status == RateStatus.AcceptedByClient
                && !string.IsNullOrWhiteSpace(command.IdtraNumber))
            {
                rate.SetIdtraNumber(command.IdtraNumber, command.UpdatedBy);
            }

            if (command.Status == RateStatus.AcceptedByClient && command.OtherReferences is not null)
                rate.SetOtherReferences(command.OtherReferences, command.UpdatedBy);

            rate.SetCommercialStatus(
                command.Status,
                command.Reason,
                command.UpdatedBy,
                command.AllowDirectClientDecision,
                command.LinkedAcceptedRateId
            );
        }
        catch (InvalidOperationException exception)
        {
            logger.LogWarning(exception, "Commercial transition rejected for RateId {RateId}: {Status} -> {RequestedStatus}, revision {Revision}.",
                rate.Id, previousStatus, command.Status, rate.RevisionNumber);
            if (command.Status == RateStatus.Cancelled)
                return Result.Failure(new Error("Pricing.RateCancellationTransitionRejected",
                    $"No se pudo cancelar la cotización desde {previousStatus}, revisión {rate.RevisionNumber}. {exception.Message}"));
            return Result.Failure(PricingErrors.RateInvalidStatus);
        }

        await audit.PublishAsync(
            new PricingAuditEvent(
                EventType: PricingAuditEventTypes.RateHeaderUpdated,
                Action: PricingAuditActions.Updated,
                EntityType: PricingAuditEntityTypes.RateHeader,
                EntityId: rate.Id,
                ActorUserId: command.UpdatedBy,
                Before: before,
                After: PricingAuditSnapshots.From(rate),
                Payload: new
                {
                    rate.Id,
                    Status = rate.Status.ToString(),
                    rate.LinkedAcceptedRateId,
                    rate.IdtraNumber,
                    rate.ClosedReason,
                    rate.ClosedAtUtc,
                    rate.ClosedBy,
                    AcceptanceObservations = command.Status == RateStatus.AcceptedByClient
                        ? command.AcceptanceObservations : null,
                }
            ),
            cancellationToken
        );

        // Only the definitive first transition to client acceptance creates
        // the durable cross-service acceptance event. Internal margin approval,
        // drafts, Sent, and duplicate HTTP status retries must never generate IDTRA.
        // Write to the SAME EF unit of work as Pricing's commercial state.
        if (command.Status == RateStatus.AcceptedByClient && !wasAcceptedByClient)
        {
            if (rate.IdtraNumber?.Contains(',') == true)
            {
                if (!AcceptedQuoteSnapshot.TryReadHistoricalIdtras(rate.IdtraNumber, out var idtras))
                    return Result.Failure(PricingErrors.RateInvalidStatus);
                foreach (var idtra in idtras)
                    await integrationEvents.WriteAsync("pricing.quote.accepted.v1", "pricing.quote.accepted.v1",
                        AcceptedQuoteSnapshot.Build(rate, command.QuoteGroupId ?? rate.Id, command.UpdatedBy,
                            historicalIdtra: idtra, historicalIdtras: idtras),
                        correlationId: $"quote-accepted:{rate.Id:D}:{rate.RevisionNumber}:{idtra}",
                        cancellationToken: cancellationToken);
            }
            else
            {
                await integrationEvents.WriteAsync(
                    "pricing.quote.accepted.v1", "pricing.quote.accepted.v1",
                    AcceptedQuoteSnapshot.Build(rate, command.QuoteGroupId ?? rate.Id, command.UpdatedBy),
                    correlationId: $"quote-accepted:{rate.Id:D}:{rate.RevisionNumber}",
                    cancellationToken: cancellationToken);
            }
        }

        if (withdrawsSale)
        {
            const string notificationEvent = SaleWithdrawalNotificationPolicy.NotificationEvent;
            var quo = rate.QuoNumber ?? rate.RateCode;
            var occurredAt = rate.ClosedAtUtc ?? DateTime.UtcNow;
            var payload = new {
                rateId = rate.Id, quo, client = rate.ClientName, seller = rate.ExecutiveName,
                actorUserId = command.UpdatedBy, occurredAt, reason = rate.ClosedReason,
                saleAmount = rate.TotalSaleAmount, utilityAmount = rate.TotalUtilityAmount,
                currency = rate.CurrencyCode, previousStatus = previousStatus.ToString(),
                newStatus = rate.Status.ToString()
            };
            static string Html(object? value) => System.Net.WebUtility.HtmlEncode(
                Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "");
            await integrationEvents.WriteAsync(notificationEvent, notificationEvent, new {
                notificationType = SaleWithdrawalNotificationPolicy.NotificationType,
                channel = "Email", entityType = "RateHeader", entityId = rate.Id.ToString(),
                subject = $"Retiro de venta - {quo}",
                body = $"<p>Se retiró una venta previamente aceptada.</p><ul><li>QUO: {Html(quo)}</li><li>Cliente: {Html(rate.ClientName)}</li><li>Vendedor: {Html(rate.ExecutiveName)}</li><li>Usuario responsable: {Html(command.UpdatedBy)}</li><li>Fecha UTC: {Html(occurredAt.ToString("O"))}</li><li>Motivo: {Html(rate.ClosedReason)}</li><li>Venta afectada: {Html(rate.TotalSaleAmount)} {Html(rate.CurrencyCode)}</li><li>Utilidad afectada: {Html(rate.TotalUtilityAmount)} {Html(rate.CurrencyCode)}</li><li>Estado anterior: {Html(previousStatus)}</li><li>Estado nuevo: {Html(rate.Status)}</li></ul>",
                payload, maxAttempts = 5,
                recipientScope = SaleWithdrawalNotificationPolicy.RecipientScope
            }, correlationId: $"pricing-sale-withdrawn:{rate.Id:N}:r{rate.RevisionNumber}",
                cancellationToken: cancellationToken);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);

        // La transición ya está persistida: una caída temporal de Redis no debe
        // convertir una aceptación exitosa en HTTP 500 ni provocar reintentos.
        try
        {
            await cache.RemoveRateHeaderCacheAsync(rate.Id, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(
                exception,
                "Estado comercial guardado para tarifa {RateId}, pero falló la invalidación de caché.",
                rate.Id
            );
        }

        return Result.Success();
    }
}
