using System.Text.Json;
using System.Text.Json.Nodes;
using CustomCodeFramework.Core.Domain.Entities;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.Domain.Rates.Entities;

public sealed class RateRequest : Entity<Guid>
{
    private RateRequest() { }

    private RateRequest(
        Guid id,
        RateRequestPriority priority,
        Guid? sellerUserId,
        string? sellerName,
        string? sellerEmail,
        string? clientName,
        string? executiveName,
        string? shipmentMode,
        string? originName,
        string? destinationName,
        string payloadJson
    ) : base(id)
    {
        Priority = priority;
        Status = RateRequestStatus.Open;
        RequestedAtUtc = DateTime.UtcNow;
        DueAtUtc = RequestedAtUtc.AddHours(priority switch
        {
            RateRequestPriority.Green => 72,
            RateRequestPriority.Yellow => 48,
            RateRequestPriority.Red => 24,
            _ => 72,
        });
        SellerUserId = sellerUserId;
        SellerName = Normalize(sellerName);
        SellerEmail = Normalize(sellerEmail);
        ClientName = Normalize(clientName);
        ExecutiveName = Normalize(executiveName);
        ShipmentMode = Normalize(shipmentMode);
        OriginName = Normalize(originName);
        DestinationName = Normalize(destinationName);
        PayloadJson = string.IsNullOrWhiteSpace(payloadJson) ? "{}" : payloadJson;
    }

    public RateRequestPriority Priority { get; private set; }
    public RateRequestStatus Status { get; private set; }
    // Estado operativo independiente del ciclo de vida Open/Completed/Cancelled.
    public string? WorkStatus { get; private set; }
    public DateTime? WorkStatusUpdatedAtUtc { get; private set; }
    // Set only after Pricing explicitly saves the revision for this request.
    public int? PreparedRevisionNumber { get; private set; }
    // Set only during explicit successful seller-delivery flow; ordinary lease release cannot set this.
    public DateTime? DeliveryConfirmedAtUtc { get; private set; }
    public DateTime RequestedAtUtc { get; private set; }
    public DateTime DueAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public DateTime? CancelledAtUtc { get; private set; }
    public Guid? CancelledByUserId { get; private set; }
    public string? CancelledByName { get; private set; }
    public string? CancellationReason { get; private set; }
    public string? CancellationDetails { get; private set; }
    public DateTime? SlaReminderSentAtUtc { get; private set; }
    public Guid? RateId { get; private set; }
    public Guid? SellerUserId { get; private set; }
    public string? SellerName { get; private set; }
    public string? SellerEmail { get; private set; }
    public string? ClientName { get; private set; }
    public string? ExecutiveName { get; private set; }
    public string? ShipmentMode { get; private set; }
    public string? OriginName { get; private set; }
    public string? DestinationName { get; private set; }
    public Guid? PoeId { get; private set; }
    public string? PoeName { get; private set; }
    public Guid? PodId { get; private set; }
    public string? PodName { get; private set; }
    public string PayloadJson { get; private set; } = "{}";
    public Guid? LockedByUserId { get; private set; }
    public string? LockedByName { get; private set; }
    public Guid? LockToken { get; private set; }
    public DateTime? LockedAtUtc { get; private set; }
    public DateTime? LockExpiresAtUtc { get; private set; }

    public static RateRequest Create(
        RateRequestPriority priority,
        Guid? sellerUserId,
        string? sellerName,
        string? sellerEmail,
        string? clientName,
        string? executiveName,
        string? shipmentMode,
        string? originName,
        string? destinationName,
        string payloadJson
    ) => new(
        Guid.NewGuid(),
        priority,
        sellerUserId,
        sellerName,
        sellerEmail,
        clientName,
        executiveName,
        shipmentMode,
        originName,
        destinationName,
        payloadJson
    );

    public void UpdateSubmission(
        RateRequestPriority priority,
        string? clientName,
        string? executiveName,
        string? shipmentMode,
        string? originName,
        string? destinationName,
        string payloadJson)
    {
        var resubmitting = Status == RateRequestStatus.Returned;
        var editableModification = Status == RateRequestStatus.Open && RateId.HasValue
            && IsSellerModification() && PreparedRevisionNumber is null
            && (LockExpiresAtUtc is null || LockExpiresAtUtc <= DateTime.UtcNow);
        if (Status is not (RateRequestStatus.Open or RateRequestStatus.Returned)
            || (RateId.HasValue && !editableModification))
            throw new InvalidOperationException("La solicitud ya no está disponible para edición.");
        if (editableModification)
        {
            using var document = JsonDocument.Parse(payloadJson);
            if (!document.RootElement.TryGetProperty("kind", out var kind)
                || kind.ValueKind != JsonValueKind.String || kind.GetString() != "Modification")
                throw new InvalidOperationException("La edición debe conservar el tipo de modificación.");
        }

        if (Priority != priority)
        {
            Priority = priority;
            // Keep the original submission date so editing cannot reset the SLA clock.
            DueAtUtc = RequestedAtUtc.AddHours(priority switch
            {
                RateRequestPriority.Green => 72,
                RateRequestPriority.Yellow => 48,
                RateRequestPriority.Red => 24,
                _ => 72,
            });
            SlaReminderSentAtUtc = null;
        }

        ClientName = Normalize(clientName);
        ExecutiveName = Normalize(executiveName);
        ShipmentMode = Normalize(shipmentMode);
        OriginName = Normalize(originName);
        DestinationName = Normalize(destinationName);
        if (resubmitting)
        {
            // Preserve the reason and every previous review while Sales corrects its form.
            var corrected = JsonNode.Parse(payloadJson) as JsonObject
                ?? throw new ArgumentException("La solicitud corregida debe contener un objeto JSON.", nameof(payloadJson));
            var previous = JsonNode.Parse(PayloadJson) as JsonObject;
            if (previous?["pricingReturnHistory"] is { } history)
                corrected["pricingReturnHistory"] = history.DeepClone();
            if (previous?["pricingReturn"] is { } review)
                corrected["pricingReturn"] = review.DeepClone();
            PayloadJson = corrected.ToJsonString();
            RequestedAtUtc = DateTime.UtcNow;
            DueAtUtc = RequestedAtUtc.AddHours(priority switch
            {
                RateRequestPriority.Red => 24,
                RateRequestPriority.Yellow => 48,
                _ => 72,
            });
            SlaReminderSentAtUtc = null;
            Status = RateRequestStatus.Open;
        }
        else
        {
            PayloadJson = string.IsNullOrWhiteSpace(payloadJson) ? "{}" : payloadJson;
        }
    }

    public void SetRoute(Guid? poeId, string? poeName, Guid? podId, string? podName)
    {
        PoeId = poeId;
        PoeName = Normalize(poeName);
        PodId = podId;
        PodName = Normalize(podName);
    }

    /// <summary>
    /// Pricing can replace ONLY POL, POE and POD while the request is open.
    /// Seller's original form and request context remain immutable in PayloadJson.
    /// Each replacement is recorded independently for traceability.
    /// </summary>
    public void OverridePricingRoute(
        Guid polId, string polName, Guid poeId, string poeName,
        Guid? podId, string? podName, string? updatedBy)
    {
        if (Status != RateRequestStatus.Open)
            throw new InvalidOperationException("Solo puede cambiarse la ruta de una solicitud abierta.");

        if (polId == Guid.Empty || poeId == Guid.Empty
            || string.IsNullOrWhiteSpace(polName) || string.IsNullOrWhiteSpace(poeName)
            || (podId.HasValue && (podId == Guid.Empty || string.IsNullOrWhiteSpace(podName)))
            || (!podId.HasValue && !string.IsNullOrWhiteSpace(podName)))
            throw new ArgumentException("POL, POE y POD deben referirse a ubicaciones válidas.");

        var payload = JsonNode.Parse(PayloadJson) as JsonObject
            ?? throw new InvalidOperationException("La solicitud no contiene un contexto de Ventas válido.");
        // Preserve the exact seller-selected route once, even when requests
        // created before requestContext was introduced are edited.
        if (payload["sellerRouteOriginal"] is null)
        {
            var sellerForm = payload["form"] as JsonObject;
            payload["sellerRouteOriginal"] = JsonSerializer.SerializeToNode(new
            {
                polId = sellerForm?["originId"]?.ToString(),
                polName = OriginName,
                poeId = sellerForm?["destinationId"]?.ToString(),
                poeName = PoeName ?? DestinationName,
                podId = sellerForm?["podId"]?.ToString(),
                podName = PodName,
            });
        }

        var previous = payload["pricingRouteOverride"]?.DeepClone();
        if (previous is not null)
        {
            if (payload["pricingRouteHistory"] is JsonArray history)
                history.Add(previous);
            else
                payload["pricingRouteHistory"] = new JsonArray(previous);
        }

        payload["pricingRouteOverride"] = JsonSerializer.SerializeToNode(new
        {
            polId, polName = polName.Trim(),
            poeId, poeName = poeName.Trim(),
            podId, podName = Normalize(podName),
            updatedAtUtc = DateTime.UtcNow,
            updatedBy = Normalize(updatedBy),
        });

        // The displayed/current request route follows Pricing, never the Sales payload.
        OriginName = polName.Trim();
        DestinationName = poeName.Trim();
        SetRoute(poeId, poeName, podId, podName);
        PayloadJson = payload.ToJsonString();
    }

    /// <summary>
    /// Align the current CRM display identity of a linked request with its rate.
    /// Historical seller payloads, requested modification differences and workflow
    /// state must never be rewritten by administrative QUO reconciliation.
    /// </summary>
    public bool SyncCrmClientIdentity(string? clientName, string? executiveName)
    {
        var normalizedClient = Normalize(clientName);
        var normalizedExecutive = Normalize(executiveName);
        var changed = false;
        if (normalizedClient is not null &&
            !string.Equals(ClientName, normalizedClient, StringComparison.Ordinal))
        {
            ClientName = normalizedClient;
            changed = true;
        }
        if (normalizedExecutive is not null &&
            !string.Equals(ExecutiveName, normalizedExecutive, StringComparison.Ordinal))
        {
            ExecutiveName = normalizedExecutive;
            changed = true;
        }
        return changed;
    }

    public void AttachRate(Guid rateId)
    {
        if (rateId == Guid.Empty)
            throw new InvalidOperationException("La tarifa asociada es requerida.");

        RateId = rateId;
    }

    public void MarkCompleted(DateTime completedAtUtc)
    {
        if (Status != RateRequestStatus.Open) return;
        if (IsSellerModification())
            throw new InvalidOperationException("Las modificaciones requieren enviar expresamente la revisión al vendedor.");
        Status = RateRequestStatus.Completed;
        CompletedAtUtc = completedAtUtc;
        ClearWorkState();
    }

    // Saving a seller-requested revision completes Pricing's work even if the
    // margin still needs approval. Delivery is tracked separately and retried.
    public void MarkSellerModificationReadyForDelivery(DateTime completedAtUtc)
    {
        if (Status != RateRequestStatus.Open || !IsSellerModification()
            || PreparedRevisionNumber is null or <= 0 || !RateId.HasValue)
            throw new InvalidOperationException("La modificación necesita una revisión preparada y vinculada.");

        Status = RateRequestStatus.Completed;
        CompletedAtUtc = completedAtUtc;
        ClearWorkState();
    }

    // Confirmation here means the email was placed in the durable Notifications
    // outbox, not that the downstream SMTP provider has already delivered it.
    public void MarkDeliveryQueued(DateTime queuedAtUtc)
    {
        if (Status != RateRequestStatus.Completed || !RateId.HasValue)
            throw new InvalidOperationException("La solicitud debe estar completada y asociada a una tarifa.");

        DeliveryConfirmedAtUtc ??= queuedAtUtc;
    }

    public void MarkSellerModificationDelivered(DateTime deliveredAtUtc)
    {
        if (Status != RateRequestStatus.Open
            || PreparedRevisionNumber is null or <= 0)
            throw new InvalidOperationException("No se puede cerrar una modificación sin revisión preparada.");
        DeliveryConfirmedAtUtc = deliveredAtUtc;
        Status = RateRequestStatus.Completed;
        CompletedAtUtc = deliveredAtUtc;
        ClearWorkState();
    }

    public void ReturnToSeller(string reason, Guid actorId, string actorName, DateTime returnedAtUtc)
    {
        if (Status != RateRequestStatus.Open || RateId.HasValue)
            throw new InvalidOperationException("Solo se pueden devolver solicitudes abiertas sin tarifa vinculada.");
        reason = reason.Trim();
        if (reason.Length is < 10 or > 1000 || actorId == Guid.Empty)
            throw new ArgumentException("El motivo de devolución debe contener entre 10 y 1000 caracteres.", nameof(reason));

        var payload = JsonNode.Parse(PayloadJson) as JsonObject
            ?? throw new InvalidOperationException("La solicitud no contiene un formulario válido.");
        if (payload["pricingReturnHistory"] is not JsonArray)
            payload["pricingReturnHistory"] = new JsonArray();
        var history = (JsonArray)payload["pricingReturnHistory"]!;
        var review = JsonSerializer.SerializeToNode(new
        {
            reason,
            returnedAtUtc,
            returnedByUserId = actorId,
            returnedByName = Normalize(actorName),
            revision = history.Count + 1,
        })!;
        history.Add(review);
        payload["pricingReturn"] = review.DeepClone();
        PayloadJson = payload.ToJsonString();
        Status = RateRequestStatus.Returned;
        ClearWorkState();
    }

    public void MarkCancelled(string reason, string? details, Guid actorId, string actorName, DateTime cancelledAtUtc)
    {
        if (Status != RateRequestStatus.Open)
            throw new InvalidOperationException("Sólo pueden cancelarse solicitudes abiertas.");

        Status = RateRequestStatus.Cancelled;
        CancelledAtUtc = cancelledAtUtc;
        CancelledByUserId = actorId;
        CancelledByName = Normalize(actorName);
        CancellationReason = reason;
        CancellationDetails = Normalize(details);

        // A cancelled or completed request can never retain active work state.
        ClearWorkState();
    }

    public void PrepareModification(int revisionNumber)
    {
        if (Status != RateRequestStatus.Open || revisionNumber <= 0)
            throw new InvalidOperationException("La solicitud debe estar abierta y tener una revisión guardada.");
        PreparedRevisionNumber = revisionNumber;
    }

    private void ClearWorkState()
    {
        WorkStatus = null;
        WorkStatusUpdatedAtUtc = null;
        LockedByUserId = null;
        LockedByName = null;
        LockToken = null;
        LockedAtUtc = null;
        LockExpiresAtUtc = null;
    }

    public void SetWorkStatus(string workStatus, DateTime updatedAtUtc)
    {
        if (Status != RateRequestStatus.Open)
            throw new InvalidOperationException("Sólo puede actualizarse el avance de una solicitud abierta.");
        if (workStatus is not ("Working" or "RequestedFromProvider"))
            throw new ArgumentException("Estado de trabajo inválido.", nameof(workStatus));
        WorkStatus = workStatus;
        WorkStatusUpdatedAtUtc = updatedAtUtc;
    }

    public void MarkSlaReminderSent(DateTime sentAtUtc)
    {
        SlaReminderSentAtUtc = sentAtUtc;
    }

    public bool IsSellerModificationRequest => IsSellerModification();

    private bool IsSellerModification()
    {
        try
        {
            using var document = JsonDocument.Parse(PayloadJson);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("kind", out var kind)
                && kind.ValueKind == JsonValueKind.String
                && kind.GetString() == "Modification";
        }
        catch (JsonException)
        {
            // Never permit completing an unrecognizable request via the
            // ordinary path. It must first be repaired or re-submitted.
            return true;
        }
    }

    private static string? Normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
