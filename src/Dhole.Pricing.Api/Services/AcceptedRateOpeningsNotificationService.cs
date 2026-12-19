using System.Net;
using System.Net.Mail;
using System.Text.Json;
using CustomCodeFramework.Cqrs.Dispatching;
using Dhole.Pricing.Application.Abstractions.Messaging;
using Dhole.Pricing.Application.Features.Rates.GenerateRateDocument;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Persistence.DbContexts;
using Dhole.Pricing.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Api.Services;

public enum RateAcceptanceActor { Seller, Pricing, Client }

public sealed record AcceptedOpeningQueueResult(bool Queued, string Code, string Message)
{
    public bool Suppressed => Code is "Pricing.OpeningNotificationIdtraAssigned" or "Pricing.OpeningNotificationDeferred";
    public bool Handled => Queued || Suppressed;

    public static AcceptedOpeningQueueResult IdtraAssigned() => new(false,
        "Pricing.OpeningNotificationIdtraAssigned",
        "No se envió la notificación de Apertura porque la cotización ya tiene o tuvo un IDTRA asignado.");
}
public static class AcceptedRateResendPolicy
{
    public static string NormalizeNotificationType(string? value)
        => (value ?? "opening").Trim().ToLowerInvariant();

    public static bool IsSupportedNotificationType(string? value)
        => NormalizeNotificationType(value) is "opening" or "quote" or "notice";

    public static bool CanResend(RateStatus status)
        => status == RateStatus.AcceptedByClient;

    // PostgreSQL Outbox correlation_id is varchar(100), therefore use a
    // bounded human-readable idempotency key for all accepted-rate resends.
    public static string BuildCorrelationId(
        string notificationType, Guid rateId, int revisionNumber, Guid requestId)
        => $"prn:{NormalizeNotificationType(notificationType)}:{rateId:N}:r{revisionNumber}:q{requestId:N}";
}


public sealed class AcceptedRateOpeningsNotificationService(
    ICommandDispatcher dispatcher,
    IIntegrationEventOutboxWriter outbox,
    ServiceDbContext db,
    SentRateEmailNotificationService sellerEmailNotifications,
    OpeningRateAttachmentReader attachmentReader,
    ILogger<AcceptedRateOpeningsNotificationService> logger, IConfiguration configuration, AuthSellerDirectoryService directory)
{
    private const string OpeningRecipient = "aperturatramites@grupocastrofallas.com";
    private const string SellerAcceptanceCc = "pricingcf@castrofallas.com";
    private const string NotificationEventName = "notifications.notification.requested";

    public static string RecipientFor(RateAcceptanceActor actor) => actor switch
    {
        RateAcceptanceActor.Seller or RateAcceptanceActor.Pricing or RateAcceptanceActor.Client => SellerAcceptanceCc,
        _ => throw new ArgumentOutOfRangeException(nameof(actor), actor, null),
    };

    public static string[] CopyRecipientsFor(
        RateAcceptanceActor actor,
        IEnumerable<string>? sellerEmails = null)
    {
        IEnumerable<string> recipients = actor switch
        {
            RateAcceptanceActor.Seller => new[] { SellerAcceptanceCc }.Concat(sellerEmails ?? []),
            RateAcceptanceActor.Pricing or RateAcceptanceActor.Client => new[] { SellerAcceptanceCc }.Concat(sellerEmails ?? []),
            _ => throw new ArgumentOutOfRangeException(nameof(actor), actor, null),
        };

        return recipients
            .Where(email => !string.IsNullOrWhiteSpace(email))
            .Select(email => email.Trim().ToLowerInvariant())
            .Where(email => MailAddress.TryCreate(email, out var address)
                && string.Equals(address.Address, email, StringComparison.OrdinalIgnoreCase))
            .Where(email => !string.Equals(email, OpeningRecipient, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// Use the agent and carrier persisted on the accepted quotation, never
    /// the latest request or an unselected A/B alternative.
    /// </summary>
    public static (string Agent, string ShippingLine) ResolveOpeningPartners(
        string? agentName, string? lclGroupAgentName, string? carrierName, string? transportType)
    {
        static string? Valid(string? value)
            => string.IsNullOrWhiteSpace(value) || value.Trim() == "—" ? null : value.Trim();

        var agent = Valid(agentName) ?? Valid(lclGroupAgentName) ?? "Pendiente de confirmar";
        var maritime = (transportType ?? string.Empty).Contains("marítim", StringComparison.OrdinalIgnoreCase)
            || (transportType ?? string.Empty).Contains("maritim", StringComparison.OrdinalIgnoreCase)
            || (transportType ?? string.Empty).Contains("multimodal", StringComparison.OrdinalIgnoreCase);
        var shippingLine = maritime
            ? Valid(carrierName) ?? "Pendiente de confirmar"
            : "No aplica";
        return (agent, shippingLine);
    }

    public static bool HasPendingIdtra(
        RateStatus status,
        string? idtraNumber,
        string? idtraProvidedOnAcceptance = null)
        => status == RateStatus.AcceptedByClient
           && string.IsNullOrWhiteSpace(idtraNumber)
           && string.IsNullOrWhiteSpace(idtraProvidedOnAcceptance);

    public async Task<bool> QueueAsync(
        Guid rateId,
        RateAcceptanceActor actor,
        CancellationToken cancellationToken = default,
        string? acceptanceObservations = null,
        string? manualResendCorrelationId = null)
        => (await QueueDetailedAsync(rateId, actor, cancellationToken,
            acceptanceObservations, manualResendCorrelationId)).Handled;

    // Supports an explicit no-PDF emergency notice without changing the normal opening mail.
    public async Task<AcceptedOpeningQueueResult> QueueDetailedAsync(
        Guid rateId,
        RateAcceptanceActor actor,
        CancellationToken cancellationToken = default,
        string? acceptanceObservations = null,
        string? manualResendCorrelationId = null,
        bool includePdf = true,
        DynamicsOperationsBindingResolver.Link? confirmed = null,
        Guid? acceptedActorId = null,
        bool reusedExisting = false)
    {
        // All public acceptance/resend paths wait for the durable job.
        if (confirmed is null)
            return new(false, "Pricing.OpeningNotificationDeferred",
                "La notificación se enviará tras confirmar el expediente en Operations.");
        var stage = "load-rate";
        try
        {
            var rate = await db.RateHeaders
                .AsNoTracking()
                .Include(x => x.RateContainers)
                .Include(x => x.RateServices)
                .FirstOrDefaultAsync(x => x.Id == rateId && !x.IsDeleted, cancellationToken);

            if (rate is null)
            {
                logger.LogError(
                    "No se pudo preparar la solicitud de apertura porque la tarifa {RateId} no existe.",
                    rateId
                );
                return new(false, "Pricing.AcceptanceRateNotFound", "No se encontró la cotización.");
            }

            if (rate.Status != RateStatus.AcceptedByClient)
                return new(false, "Pricing.AcceptanceRequiresAcceptedQuote", "La QUO no está aceptada.");
            var idtraLabel = confirmed.Idtra;
            var linked = confirmed.Linked || reusedExisting;
            if (confirmed.CaseId == Guid.Empty || string.IsNullOrWhiteSpace(idtraLabel)
                || string.IsNullOrWhiteSpace(confirmed.Team) || confirmed.TeamEmails is not { Length: > 0 }
                || confirmed.OpenedAtUtc is null)
                return new(false, "Pricing.OpeningConfirmationIncomplete", "Operations aún no confirma equipo y expediente.");
            var recipientEmail = confirmed.TeamEmails[0];
            var recipientName = confirmed.Team;

            var requests = await db.RateRequests
                .AsNoTracking()
                .Where(x => x.RateId == rateId)
                .OrderByDescending(x => x.RequestedAtUtc)
                .ToListAsync(cancellationToken);
            var request = requests.FirstOrDefault();

            byte[] pdfContent = [];
            var pdfFileName = string.Empty;
            var pdfContentType = "application/pdf";
            if (includePdf)
            {
                stage = "generate-pdf";
                var documentResult = await dispatcher.DispatchAsync(
                    new GenerateRateDocumentCommand(rate.Id, null, "pdf"),
                    cancellationToken);
                if (!documentResult.IsSuccess)
                {
                    logger.LogError("Reports no pudo generar PDF para RateId={RateId}", rate.Id);
                    return new(false, "Pricing.AcceptancePdfUnavailable",
                        "No se generó el PDF en Reports. Elija «Aviso sin PDF» si necesita informar la aceptación ahora.");
                }

                pdfContent = documentResult.Value.Content;
                pdfFileName = documentResult.Value.FileName;
                pdfContentType = documentResult.Value.ContentType;
                if (pdfContent.Length == 0)
                    return new(false, "Pricing.AcceptancePdfEmpty",
                        "Reports devolvió un PDF vacío. Puede enviar un aviso sin PDF.");
                if (pdfContent.Length > OpeningRateAttachmentReader.MaxCombinedBytes)
                    return new(false, "Pricing.AcceptancePdfTooLarge",
                        "El PDF supera el tamaño admitido para correo. Envíe un aviso sin PDF o reduzca el documento.");
            }

            // Tanto Pricing como Ventas reciben copia auditable de la aceptación.
            var ccRecipients = CopyRecipientsFor(actor, confirmed.TeamEmails.Skip(1));
            if (actor is RateAcceptanceActor.Seller or RateAcceptanceActor.Pricing or RateAcceptanceActor.Client)
            {
                // El ejecutivo elegido en la tarifa es la fuente de verdad.
                // Solo si falta, usar los datos del último requerimiento ligado a la tarifa.
                var executiveName = new[]
                    {
                        rate.ExecutiveName,
                        request?.ExecutiveName,
                        request?.SellerName,
                    }
                    .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name))?.Trim();

                if (!string.IsNullOrWhiteSpace(executiveName))
                {
                    try
                    {
                        var sellerEmails = await sellerEmailNotifications.ResolveRecipientsAsync(
                            executiveName, request?.SellerName, request?.SellerEmail,
                            cancellationToken);
                        ccRecipients = CopyRecipientsFor(actor, sellerEmails.Concat(confirmed.TeamEmails.Skip(1)));

                        if (sellerEmails.Count == 0)
                            logger.LogWarning(
                                "No se encontró correo del vendedor {ExecutiveName} para la tarifa {RateId}; se mantiene CC a Pricing.",
                                executiveName, rate.Id);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        // El fallo de Auth/Config no impide notificar a Apertura y Pricing.
                        logger.LogWarning(
                            exception,
                            "No se pudo resolver el correo del vendedor para la tarifa {RateId}; se mantiene CC a Pricing.",
                            rate.Id);
                    }
                }
                else
                {
                    logger.LogWarning(
                        "La tarifa {RateId} no tiene ejecutivo asociado; se mantiene CC a Pricing.",
                        rate.Id);
                }
            }

            ccRecipients = ccRecipients.Concat(configuration.GetSection("Pricing:OpeningNotifications:AdditionalRecipients").Get<string[]>() ?? [])
                .Where(email => MailAddress.TryCreate(email, out _))
                .Where(email => !string.Equals(email, recipientEmail, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var payload = ReadRequestPayload(request?.PayloadJson);
            var sellerText = request?.SellerName
                ?? request?.ExecutiveName
                ?? rate.ExecutiveName
                ?? "Ventas";
            var clientText = rate.ClientName ?? request?.ClientName ?? "Cliente";
            var quoteNumber = rate.QuoNumber ?? rate.RateCode;
            var acceptanceOrigin = acceptedActorId?.ToString("D") ?? actor.ToString();
            if (acceptedActorId is Guid actorId)
            {
                var users = (await directory.GetPricingUsersAsync(cancellationToken))
                    .Concat(await directory.GetSalesExecutivesAsync(cancellationToken));
                var user = users.FirstOrDefault(u => u.UserId == actorId);
                acceptanceOrigin = user?.DisplayName ?? user?.UserName ?? acceptanceOrigin;
            }
            var openingLabel = linked ? "Vinculación" : "Automática";
            var caseUrl = $"https://sistema.logisticacastrofallas.com/operations/cases/{confirmed.CaseId:D}";
            var instructions = string.Join("\n", confirmed.Instructions ?? []);
            var rateUrl = $"https://sistema.logisticacastrofallas.com/pricing/rates/{rate.Id:D}/wizard?mode=view";
            var polText = string.IsNullOrWhiteSpace(rate.PolName) ? "—" : rate.PolName;
            var poeText = string.IsNullOrWhiteSpace(rate.PoeName) ? "—" : rate.PoeName;
            var podText = rate.PodName ?? request?.PodName ?? "—";
            var routeText = $"{polText} → {poeText} → {podText}";
            var incotermText = rate.IncotermName ?? rate.IncotermCode ?? "—";
            var operationTypeText = OperationTypeLabel(rate.OperationType);

            var cargoTypeSource = request?.ShipmentMode;
            if (string.IsNullOrWhiteSpace(cargoTypeSource) || cargoTypeSource == "—")
                cargoTypeSource = payload.ShipmentMode;
            if (string.IsNullOrWhiteSpace(cargoTypeSource) || cargoTypeSource == "—")
                cargoTypeSource = rate.ShipmentMode.ToString();

            var cargoTypeText = ShipmentLabel(cargoTypeSource);
            var transportTypeText = ResolveTransportType(payload.Modality, cargoTypeText);
            var (agentText, shippingLineText) = ResolveOpeningPartners(
                rate.AgentName, rate.LclGroupAgentName, rate.CarrierName, transportTypeText);

            var equipmentLines = rate.RateContainers.Count == 0
                ? new[]
                {
                    new
                    {
                        quantity = payload.EquipmentQuantity == "—"
                            ? rate.ContainerQuantity.ToString()
                            : payload.EquipmentQuantity,
                        size = payload.EquipmentSize == "—"
                            ? EquipmentSize(rate.ContainerTypeName, rate.ContainerTypeCode)
                            : payload.EquipmentSize,
                        type = payload.EquipmentType == "—"
                            ? EquipmentType(rate.ContainerTypeName, rate.ContainerTypeCode)
                            : payload.EquipmentType,
                    },
                }
                : rate.RateContainers
                    .OrderBy(x => x.ContainerTypeName)
                    .Select(x => new
                    {
                        quantity = x.Quantity.ToString(),
                        size = EquipmentSize(x.ContainerTypeName, x.ContainerTypeCode),
                        type = EquipmentType(x.ContainerTypeName, x.ContainerTypeCode),
                    })
                    .ToArray();

            var equipmentHtml = string.Join(
                "<br />",
                equipmentLines.Select(x =>
                    $"Cantidad: {Html(x.quantity)} · Tamaño: {Html(x.size)} · Tipo: {Html(x.type)}")
            );

            var serviceValues = rate.RateServices.Count == 0
                ? new[] { payload.Services }
                : rate.RateServices
                    .OrderBy(x => x.ServiceName)
                    .Select(x => string.IsNullOrWhiteSpace(x.ServiceCode)
                        ? x.ServiceName
                        : $"{x.ServiceName} ({x.ServiceCode})")
                    .ToArray();

            var servicesText = string.Join(
                ", ",
                serviceValues.Where(x => !string.IsNullOrWhiteSpace(x) && x != "—")
            );
            if (string.IsNullOrWhiteSpace(servicesText))
                servicesText = "—";

            stage = "attachments";
            var storedReferences = OpeningRateAttachmentReader.GatherReferences(
                rate.FinalBackupStorageIds, requests.Select(x => x.PayloadJson));
            var storedDocuments = includePdf
                ? await attachmentReader.ReadAsync(storedReferences, pdfContent.Length, cancellationToken)
                : new OpeningRateAttachmentReader.ReadResult(
                    Array.Empty<OpeningRateAttachmentReader.EmailDocument>(),
                    Array.Empty<string>());
            var emailAttachments = storedDocuments.Documents.Select(file => new
            {
                fileName = file.FileName,
                contentType = file.ContentType,
                contentBase64 = Convert.ToBase64String(file.Content),
            }).ToList();
            if (includePdf)
                emailAttachments.Insert(0, new
                {
                    fileName = pdfFileName,
                    contentType = pdfContentType,
                    contentBase64 = Convert.ToBase64String(pdfContent),
                });
            var unavailableDocumentsHtml = storedDocuments.UnavailableDocuments.Count == 0
                ? string.Empty
                : "<p><strong>Documentos que requieren revisión manual en Dhole:</strong> "
                    + string.Join(", ", storedDocuments.UnavailableDocuments.Select(WebUtility.HtmlEncode))
                    + ".</p>";

            // Store escaped text in the outbox email at acceptance time, so
            // retries never depend on a later edit or request context.
            var observations = acceptanceObservations?.Trim();
            if (observations?.Length > 2000) observations = observations[..2000];
            var observationsRow = string.IsNullOrWhiteSpace(observations)
                ? string.Empty
                : $"<tr><td style=\"padding:5px 10px\"><strong>Observaciones del vendedor para apertura</strong></td><td style=\"padding:5px 10px\">{WebUtility.HtmlEncode(observations).Replace("\r\n", "\n").Replace("\n", "<br />")}</td></tr>";

            var emailBody = $"""
                <p><strong>{Html(idtraLabel)} — {Html(quoteNumber)}</strong></p>
                <p>{Html(clientText)}</p>
                <p>{(linked ? "La cotización ha sido vinculada al expediente existente." : "La cotización ha sido aceptada y el expediente operativo ha sido generado automáticamente en Dhole.")}</p>
                <p>El trámite se encuentra disponible para su gestión por el equipo operativo correspondiente.</p>
                <table style="border-collapse:collapse; width:100%; max-width:820px">
                  <tr><td style="padding:5px 10px"><strong>QUO</strong></td><td style="padding:5px 10px">{Html(quoteNumber)}</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Código de tarifa</strong></td><td style="padding:5px 10px">{Html(rate.RateCode)}</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Revisión</strong></td><td style="padding:5px 10px">{rate.RevisionNumber}</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Aceptada por</strong></td><td style="padding:5px 10px">{Html(acceptanceOrigin)}</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Vendedor</strong></td><td style="padding:5px 10px">{Html(sellerText)}</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Cliente</strong></td><td style="padding:5px 10px">{Html(clientText)}</td></tr>
                   <tr><td style="padding:5px 10px"><strong>Agente de carga</strong></td><td style="padding:5px 10px">{Html(agentText)}</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Ruta (POL → POE → POD)</strong></td><td style="padding:5px 10px">{Html(routeText)}</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Tipo de transporte</strong></td><td style="padding:5px 10px">{Html(transportTypeText)}</td></tr>
                   <tr><td style="padding:5px 10px"><strong>Naviera</strong></td><td style="padding:5px 10px">{Html(shippingLineText)}</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Tipo de carga</strong></td><td style="padding:5px 10px">{Html(cargoTypeText)}</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Equipo</strong></td><td style="padding:5px 10px">{equipmentHtml}</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Incoterm</strong></td><td style="padding:5px 10px">{Html(incotermText)}</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Servicios</strong></td><td style="padding:5px 10px">{Html(servicesText)}</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Tipo de operación</strong></td><td style="padding:5px 10px">{Html(operationTypeText)}</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Vigencia</strong></td><td style="padding:5px 10px">{rate.ValidFrom:dd/MM/yyyy} - {rate.ValidTo:dd/MM/yyyy}</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Peso / volumen</strong></td><td style="padding:5px 10px">{rate.TotalWeightKg:0.###} kg / {rate.TotalVolumeCbm:0.###} m³</td></tr>
                  <tr><td style="padding:5px 10px"><strong>Estado</strong></td><td style="padding:5px 10px">Aceptada por el cliente</td></tr>
                  <tr><td><strong>Equipo operativo</strong></td><td>{Html(confirmed.Team)}</td></tr>
                  <tr><td><strong>Fecha de apertura (UTC)</strong></td><td>{confirmed.OpenedAtUtc:dd/MM/yyyy HH:mm:ss}</td></tr>
                  <tr><td><strong>Tipo de apertura</strong></td><td>{Html(openingLabel)}</td></tr>
                  <tr><td><strong>Estado de apertura</strong></td><td>Completada</td></tr>
                  <tr><td><strong>Instrucciones especiales</strong></td><td>{Html(instructions)}</td></tr>
                  {observationsRow}
                  <tr><td style="padding:5px 10px"><strong>IDTRA</strong></td><td style="padding:5px 10px"><strong>{Html(idtraLabel)}</strong></td></tr>
                </table>
                <p><a href="{Html(caseUrl)}">Consultar expediente IDTRA</a></p>
                <p><strong>Adjuntos:</strong> {(includePdf ? $"PDF comercial y {storedDocuments.Documents.Count} documento(s) del expediente." : "Aviso preliminar sin PDF ni respaldos adjuntos.")}</p>
                {unavailableDocumentsHtml}
                """;

            var correlation = $"opening-confirmed:{rate.Id:N}:r{rate.RevisionNumber}:{confirmed.CaseId:N}";
            if (await db.OutboxMessages.AsNoTracking().AnyAsync(x => x.CorrelationId == correlation && x.EventName == NotificationEventName, cancellationToken))
                return new(true, "Pricing.AcceptanceEmailQueued", "Notificación ya registrada.");
            stage = "write-outbox";
            await outbox.WriteAsync(
                NotificationEventName,
                NotificationEventName,
                new
                {
                    notificationType = linked ? "pricing.rate.accepted.idtra-linked" : "pricing.rate.accepted.idtra-confirmed",
                    channel = "Email",
                    entityType = "RateHeader",
                    entityId = rate.Id.ToString(),
                    subject = $"{(linked ? "Cotización vinculada" : "Apertura automática")} - {idtraLabel} - {quoteNumber} - {clientText}",
                    body = emailBody,
                    payload = new
                    {
                        rateId = rate.Id,
                        rateCode = rate.RateCode,
                        revisionNumber = rate.RevisionNumber,
                        acceptanceOrigin,
                        acceptedActorId,
                        acceptanceObservations = observations,
                        caseId = confirmed.CaseId,
                        openingType = openingLabel,
                        team = confirmed.Team,
                        pdfAttached = includePdf,
                        idtraNumber = idtraLabel,
                        rateUrl,
                        caseUrl,
                        cc = ccRecipients,
                        quo = quoteNumber,
                        seller = sellerText,
                        client = clientText,
                        route = new
                        {
                            pol = polText,
                            poe = poeText,
                            pod = podText,
                        },
                        agentName = agentText,
                        shippingLineName = shippingLineText,
                        transportType = transportTypeText,
                        cargoType = cargoTypeText,
                        equipment = equipmentLines,
                        incoterm = incotermText,
                        services = serviceValues,
                        operationType = operationTypeText,
                        attachments = emailAttachments,
                    },
                    maxAttempts = 5,
                    recipients = new[]
                    {
                        new
                        {
                            userId = (string?)null,
                            address = recipientEmail,
                            displayName = recipientName,
                        },
                    },
                },
                $"opening-confirmed:{rate.Id:N}:r{rate.RevisionNumber}:{confirmed.CaseId:N}",
                cancellationToken
            );

            stage = "save-outbox";
            await db.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "Se encoló correo de IDTRA confirmado para tarifa {RateId} / {QuoteNumber}, origen {AcceptanceOrigin}, destinatario {Recipient}.",
                rate.Id,
                quoteNumber,
                acceptanceOrigin,
                recipientEmail
            );
            return new(true, "Pricing.AcceptanceEmailQueued",
                includePdf ? "Correo de expediente confirmado encolado." :
                    "Aviso de expediente confirmado encolado.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception,
                "No se pudo preparar el correo de aceptación de RateId={RateId}, etapa={Stage}",
                rateId, stage);
            return stage switch
            {
                "generate-pdf" => new(false, "Pricing.AcceptancePdfUnavailable",
                    "Reports no está generando el PDF; elija un aviso sin PDF si es urgente."),
                "attachments" => new(false, "Pricing.AcceptanceAttachmentsUnavailable",
                    "No se pudieron preparar los adjuntos. Reintente o elija un aviso sin PDF."),
                "write-outbox" or "save-outbox" => new(false, "Pricing.AcceptanceOutboxUnavailable",
                    "No fue posible registrar la notificación en Outbox. Revise la conexión de Notifications/Pricing."),
                _ => new(false, "Pricing.AcceptanceNotificationPreparationFailed",
                    "Error al preparar la notificación. Revise los registros de Pricing para esta QUO."),
            };
        }
    }

    private static RequestPayload ReadRequestPayload(string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
            return RequestPayload.Empty;

        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            var root = document.RootElement;
            var form = TryGet(root, "form", out var nestedForm)
                && nestedForm.ValueKind == JsonValueKind.Object
                    ? nestedForm
                    : root;

            var equipmentQuantity =
                Text(form, "equipmentQuantity")
                ?? Text(form, "containerQuantity")
                ?? Text(form, "quantity");

            var services =
                ArrayText(form, "serviceNames")
                ?? ArrayText(form, "services")
                ?? Text(form, "serviceName")
                ?? Text(form, "services");

            return new RequestPayload(
                Text(form, "modality") ?? "—",
                Text(form, "shipmentMode") ?? "—",
                Text(form, "equipmentSize") ?? "—",
                Text(form, "equipmentType") ?? "—",
                equipmentQuantity ?? "1",
                services ?? "—"
            );
        }
        catch (JsonException)
        {
            return RequestPayload.Empty;
        }
    }

    private static string ResolveTransportType(string? modality, string cargoType)
    {
        var explicitType = ModalityLabel(modality);
        if (!string.Equals(explicitType, "—", StringComparison.Ordinal))
            return explicitType;

        return cargoType switch
        {
            "FCL" or "LCL" => "Marítimo",
            "FTL" or "LTL" => "Terrestre",
            "AIR" => "Aéreo",
            _ => "—",
        };
    }

    private static string EquipmentSize(string? name, string? code)
    {
        foreach (var value in new[] { code, name })
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;

            var match = System.Text.RegularExpressions.Regex.Match(
                value,
                @"(?<!\d)(20|40|45)(?!\d)",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant
            );

            if (match.Success)
                return $"{match.Groups[1].Value}'";
        }

        return "—";
    }

    private static string EquipmentType(string? name, string? code)
    {
        var candidate = !string.IsNullOrWhiteSpace(name) ? name.Trim() : code?.Trim();
        if (string.IsNullOrWhiteSpace(candidate))
            return "—";

        candidate = System.Text.RegularExpressions.Regex.Replace(
            candidate,
            @"(?<!\d)(20|40|45)(?!\d)\s*['’]?",
            string.Empty,
            System.Text.RegularExpressions.RegexOptions.CultureInvariant
        ).Trim(' ', '-', '/', '·');

        return string.IsNullOrWhiteSpace(candidate)
            ? (string.IsNullOrWhiteSpace(code) ? "—" : code.Trim())
            : candidate;
    }

    private static string ModalityLabel(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "land" or "terrestrial" or "terrestre" => "Terrestre",
        "maritime" or "sea" or "maritimo" or "marítimo" => "Marítimo",
        "air" or "aereo" or "aéreo" => "Aéreo",
        _ => string.IsNullOrWhiteSpace(value) ? "—" : value,
    };

    private static string ShipmentLabel(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "FCL" => "FCL",
        "LCL" => "LCL",
        "FTL" => "FTL",
        "LTL" => "LTL",
        "AIR" => "AIR",
        _ => string.IsNullOrWhiteSpace(value) ? "—" : value.ToUpperInvariant(),
    };

    private static string? Text(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !TryGet(element, name, out var value))
            return null;

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim(),
            JsonValueKind.Number => value.ToString(),
            JsonValueKind.True => "Sí",
            JsonValueKind.False => "No",
            _ => null,
        };
    }

    private static string? ArrayText(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !TryGet(element, name, out var value)
            || value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return string.Join(
            ", ",
            value.EnumerateArray()
                .Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString())
                .Where(x => !string.IsNullOrWhiteSpace(x))
        );
    }

    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    continue;

                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string OperationTypeLabel(RateOperationType operationType) => operationType switch
    {
        RateOperationType.Import => "Importación",
        RateOperationType.Export => "Exportación",
        RateOperationType.TransitDomestic => "Tránsito / doméstico",
        _ => operationType.ToString(),
    };

    private static string Html(string? value)
        => WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(value) ? "—" : value);

    private sealed record RequestPayload(
        string Modality,
        string ShipmentMode,
        string EquipmentSize,
        string EquipmentType,
        string EquipmentQuantity,
        string Services
    )
    {
        public static RequestPayload Empty { get; } =
            new("—", "—", "—", "—", "1", "—");
    }
}
