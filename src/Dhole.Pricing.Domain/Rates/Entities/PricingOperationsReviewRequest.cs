using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dhole.Pricing.Domain.Rates.Entities;

/// <summary>
/// Operations-originated commercial review. It is not a quotation revision and
/// never implicitly modifies commercial tariffs, sales or margins.
/// </summary>
public sealed class PricingOperationsReviewRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OperationsRequestId { get; set; }
    public Guid CaseId { get; set; }
    public Guid CompanyId { get; set; }
    public string Idtra { get; set; } = "";
    public Guid ServiceId { get; set; }
    public Guid? QuoteId { get; set; }
    public Guid? AcceptedOptionId { get; set; }
    public string ServiceCode { get; set; } = "";
    public string Reason { get; set; } = "";
    public string? EvidenceJson { get; set; }
    public string Status { get; set; } = "PENDING_REVIEW";
    public Guid RequestedBy { get; set; }
    public Guid? SubmittedBy { get; set; }
    public string? SubmittedByName { get; set; }
    public string? SubmittedByTeam { get; set; }
    public DateTimeOffset? SubmittedAtUtc { get; set; }

    public bool RecordRequester(Guid? userId, string? name, string? team, DateTimeOffset? sentAt)
    {
        if (userId is null && name is null && team is null && sentAt is null) return false;
        if (userId is null || userId == Guid.Empty || sentAt is null || sentAt == DateTimeOffset.MinValue ||
            name?.Length > 255)
            throw new ArgumentException("Invalid Operations requester snapshot.");
        if (SubmittedBy.HasValue) return false;

        SubmittedBy = userId;
        SubmittedByName = name;
        SubmittedByTeam = team;
        SubmittedAtUtc = sentAt;
        return true;
    }

    public DateTimeOffset RequestedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public Guid? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAtUtc { get; set; }
    public string? DecisionReason { get; set; }
    public int? PreparedRevisionNumber { get; set; }

    public static string PreparedMarker(int revision) => $"Revisión {revision} guardada; pendiente de envío y reaprobación.";
    public static string ApprovedMarker(int revision) => $"Revisión {revision} reaprobada; conciliación operativa pendiente.";
    public long Version { get; set; } = 1;
    public long WorkVersion { get; set; }
    public Guid? LockedByUserId { get; set; }
    public string? LockedByName { get; set; }
    public Guid? LockToken { get; set; }
    public DateTimeOffset? LockExpiresAtUtc { get; set; }
    public string? WorkStatus { get; set; }

    public const string LegacyExwReason = "Servicio de recolección requerido por cambio operativo a EXW.";
    public bool IsLegacyExwPickup => ServiceCode != "QUOTE_DISCREPANCY" && ServiceId != Guid.Empty &&
        ServiceId != OperationsRequestId && QuoteId.HasValue && AcceptedOptionId.HasValue &&
        string.Equals(Reason, LegacyExwReason, StringComparison.Ordinal);
    public bool CanRecoverLegacyExw => IsLegacyExwPickup && Status == "PENDING_REVIEW" &&
        DecidedAtUtc is null && PreparedRevisionNumber is null && string.IsNullOrWhiteSpace(EvidenceJson);
    // A persisted discrepancy from an older producer may not yet have its
    // immutable evidence. Recover it by request identity, never by comparing the
    // current quote or inventing a new request.
    public bool CanRecoverMissingEvidence => ServiceCode == "QUOTE_DISCREPANCY" &&
        ServiceId != Guid.Empty && ServiceId == OperationsRequestId && QuoteId.HasValue &&
        AcceptedOptionId.HasValue && Status == "PENDING_REVIEW" && DecidedAtUtc is null &&
        PreparedRevisionNumber is null && string.IsNullOrWhiteSpace(EvidenceJson);

    public void SetApplication(JsonElement row)
    {
        var evidence = JsonNode.Parse(EvidenceJson!)!.AsObject();
        var fields = evidence["pricingApplications"] as JsonObject ?? new JsonObject();
        var field = row.GetProperty("Field").GetString()!;
        fields[field] = ApplicationValues(JsonNode.Parse(row.GetRawText())!);
        if (evidence["pricingApplications"] is null) evidence["pricingApplications"] = fields;
        if (PreparedRevisionNumber.HasValue) evidence["pricingRevisionNeedsUpdate"] = true;
        EvidenceJson = evidence.ToJsonString();
    }

    public void RemoveApplications(IEnumerable<string> fields)
    {
        var evidence = JsonNode.Parse(EvidenceJson!)!.AsObject();
        if (evidence["pricingApplications"] is not JsonObject applications) return;
        foreach (var field in fields)
            if (applications.Remove(field) && PreparedRevisionNumber.HasValue)
                evidence["pricingRevisionNeedsUpdate"] = true;
        EvidenceJson = evidence.ToJsonString();
    }

    public void RecordApplication(JsonElement row, Guid reviewer, DateTimeOffset at)
    {
        if (HasApplication(row)) return;
        SetApplication(row);
        var evidence = JsonNode.Parse(EvidenceJson!)!.AsObject();
        var decisions = evidence["pricingDecisions"] as JsonArray;
        if (decisions is null) evidence["pricingDecisions"] = decisions = new JsonArray();
        decisions.Add(JsonSerializer.SerializeToNode(new
        {
            Field = row.GetProperty("Field").GetString(), Label = row.GetProperty("Label").GetString(),
            Quoted = row.GetProperty("Quoted"), Current = row.GetProperty("Current"),
            Change = row.TryGetProperty("Change", out var change) ? change : (JsonElement?)null,
            outcome = "APPLY", DecidedBy = reviewer, DecidedAtUtc = at, pricingDecisionVersion = Version + 1
        }));
        EvidenceJson = evidence.ToJsonString();
    }

    public void RequireRevisionUpdateForRemovedApplications(PricingOperationsReviewRequest projection)
    {
        if (!PreparedRevisionNumber.HasValue || EvidenceJson is null || projection.EvidenceJson is null ||
            JsonNode.Parse(EvidenceJson)?["pricingApplications"] is not JsonObject previous) return;
        var evidence = JsonNode.Parse(projection.EvidenceJson)!.AsObject();
        if (!previous.Any(item => evidence["pricingApplications"]?[item.Key] is null)) return;
        evidence["pricingRevisionNeedsUpdate"] = true;
        projection.EvidenceJson = evidence.ToJsonString();
    }

    public bool RevisionNeedsUpdate() => EvidenceJson is not null &&
        JsonNode.Parse(EvidenceJson)?["pricingRevisionNeedsUpdate"]?.GetValue<bool>() == true;

    public void ClearRevisionUpdate()
    {
        if (!RevisionNeedsUpdate()) return;
        var evidence = JsonNode.Parse(EvidenceJson!)!.AsObject();
        evidence.Remove("pricingRevisionNeedsUpdate");
        EvidenceJson = evidence.ToJsonString();
    }

    public void SetPendingFieldDecision(string[]? fields)
    {
        var evidence = JsonNode.Parse(EvidenceJson!)!.AsObject();
        evidence.Remove("pricingPendingNoApply");
        evidence.Remove("pricingPendingDecisionVersion");
        if (fields is not null)
        {
            evidence["pricingPendingDecisionVersion"] = Version + 1;
            if (fields.Length > 0) evidence["pricingPendingNoApply"] = JsonSerializer.SerializeToNode(fields);
        }
        EvidenceJson = evidence.ToJsonString();
    }

    public bool AwaitsFieldDecision(long version) => EvidenceJson is not null &&
        JsonNode.Parse(EvidenceJson)?["pricingPendingDecisionVersion"]?.GetValue<long>() == version;

    public static JsonElement[] ActiveDiscrepancies(JsonElement evidence) =>
        evidence.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array
            ? rows.EnumerateArray().Where(row => row.TryGetProperty("Field", out var field) &&
                field.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(field.GetString()))
                .GroupBy(row => row.GetProperty("Field").GetString(), StringComparer.Ordinal)
                .Select(group => group.Last()).Where(row => row.TryGetProperty("Status", out var status) &&
                    status.ValueKind == JsonValueKind.String && status.GetString() == "CHANGED").ToArray()
            : [];

    public sealed record DiscrepancyDecision(string Field, string Label, string? Outcome);

    public static DiscrepancyDecision[] CurrentDecisions(string? evidenceJson)
    {
        if (string.IsNullOrWhiteSpace(evidenceJson)) return [];
        using var evidence = JsonDocument.Parse(evidenceJson);
        if (evidence.RootElement.ValueKind != JsonValueKind.Object) return [];
        var raw = JsonNode.Parse(evidenceJson)!;
        var applications = raw["pricingApplications"] as JsonObject;
        var history = (raw["pricingDecisions"] as JsonArray)?.OfType<JsonObject>().Reverse()
            .OrderByDescending(item => item["pricingDecisionVersion"]?.GetValue<long>() ?? 0)
            .ToLookup(item => item["Field"]?.GetValue<string>(), StringComparer.Ordinal);
        return ActiveDiscrepancies(evidence.RootElement).Select(row =>
        {
            var field = row.GetProperty("Field").GetString()!;
            var values = ApplicationValues(JsonNode.Parse(row.GetRawText())!);
            var latest = history?[field].FirstOrDefault(item =>
                item["outcome"]?.GetValue<string>() is "APPLY" or "NO_PRICE_CHANGE_REQUIRED" or "PARTIAL_VALIDATION");
            var outcome = latest?["outcome"]?.GetValue<string>() is ("NO_PRICE_CHANGE_REQUIRED" or "PARTIAL_VALIDATION") &&
                latest["row"] is JsonObject authorized && SameApplication(field, ApplicationValues(authorized), values)
                ? "DOES_NOT_APPLY"
                : applications?[field] is JsonObject applied && SameApplication(field, applied, values) ? "APPLY" : null;
            var label = row.TryGetProperty("Label", out var name) ? name.GetString() : null;
            return new DiscrepancyDecision(field, label ?? field, outcome);
        }).ToArray();
    }

    public bool HasUndecidedFields() => CurrentDecisions(EvidenceJson).Any(row => row.Outcome is null);

    public bool HasApplication(JsonElement row)
    {
        var applications = JsonNode.Parse(EvidenceJson!)?["pricingApplications"];
        return applications?[row.GetProperty("Field").GetString()!] is JsonObject previous &&
            SameApplication(row.GetProperty("Field").GetString()!, previous, ApplicationValues(JsonNode.Parse(row.GetRawText())!));
    }

    private static JsonObject ApplicationValues(JsonNode row) => new()
    {
        ["Quoted"] = row["Quoted"]?.DeepClone(),
        ["Current"] = row["Current"]?.DeepClone(),
        ["ReferenceFingerprint"] = row["ReferenceFingerprint"]?.DeepClone(),
        ["CatalogChange"] = row["CatalogChange"]?.DeepClone(),
        ["CostValue"] = row["CostValue"]?.DeepClone(),
        ["MeasurementValue"] = row["MeasurementValue"]?.DeepClone(),
        ["AdditionalCost"] = row["AdditionalCost"]?.DeepClone(),
        ["SourceCostId"] = row["SourceCostId"]?.DeepClone()
    };

    private static bool SameApplication(string field, JsonNode previous, JsonNode current)
    {
        if (previous["CatalogChange"] is JsonNode oldCatalog && current["CatalogChange"] is JsonNode catalog)
            return SameText(oldCatalog, catalog, "OriginalId") && SameText(oldCatalog, catalog, "RequestedId");
        if (previous["ReferenceFingerprint"] is not null || current["ReferenceFingerprint"] is not null)
            return JsonNode.DeepEquals(previous["ReferenceFingerprint"], current["ReferenceFingerprint"]);
        if (field is "packageCount" or "volumeValue" or "weightValue" or "cargoChargeableKg" or "cargoChargeableCbm")
        {
            string? Quantity(JsonNode value, string key)
            {
                var parts = value[key]?.GetValue<string>().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts is not { Length: 2 } || !decimal.TryParse(parts[0].Replace(',', '.'),
                    System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var quantity))
                    return value[key]?.GetValue<string>()?.Trim().ToUpperInvariant();
                var unit = parts[1].ToUpperInvariant();
                if (unit is "M3" or "M³") unit = "CBM";
                if (unit is "BULTO") unit = "BULTOS";
                if (unit is "LB" or "LBS") { quantity *= 0.45359237m; unit = "KG"; }
                return Math.Round(quantity, 6).ToString("G29", System.Globalization.CultureInfo.InvariantCulture) + " " + unit;
            }
            return Quantity(previous, "Quoted") == Quantity(current, "Quoted") &&
                (previous["MeasurementValue"] is not null && current["MeasurementValue"] is not null
                    ? Math.Round(previous["MeasurementValue"]!.GetValue<decimal>(), 6) ==
                      Math.Round(current["MeasurementValue"]!.GetValue<decimal>(), 6)
                    : Quantity(previous, "Current") == Quantity(current, "Current"));
        }
        if (field.StartsWith("service:", StringComparison.Ordinal))
            return (previous["Quoted"] is null) == (current["Quoted"] is null) &&
                (previous["Current"] is null) == (current["Current"] is null);
        if (previous["AdditionalCost"] is JsonNode oldExtra && current["AdditionalCost"] is JsonNode extra &&
            (!new[] { "Description", "SupplierName", "Area", "CurrencyCode", "CostDetailType", "ChargeBasis" }
                .All(key => SameText(oldExtra, extra, key)) ||
                !SameAmount(oldExtra, extra, "Quantity") || !SameAmount(oldExtra, extra, "UnitCost")))
            return false;
        if ((previous["AdditionalCost"] is null) != (current["AdditionalCost"] is null) ||
            previous["SourceCostId"] is not null && !SameText(previous, current, "SourceCostId")) return false;
        if (previous["CostValue"] is JsonNode oldCost && current["CostValue"] is JsonNode cost)
            return SameText(oldCost, cost, "CurrencyCode") && SameText(oldCost, cost, "QuotedCurrencyCode") &&
                SameAmount(oldCost, cost, "Quoted") &&
                SameAmount(oldCost, cost, "Actual");
        string? Text(JsonNode value, string key)
        {
            var text = value[key]?.GetValue<string>()?.Trim();
            return field.StartsWith("cost:", StringComparison.Ordinal)
                ? text?.Split("; motivo: ", 2, StringSplitOptions.None)[0] : text;
        }
        return (previous["MeasurementValue"] is null || current["MeasurementValue"] is null ||
                SameAmount(previous, current, "MeasurementValue")) &&
            string.Equals(Text(previous, "Quoted"), Text(current, "Quoted"), StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Text(previous, "Current"), Text(current, "Current"), StringComparison.OrdinalIgnoreCase);

        static bool SameText(JsonNode left, JsonNode right, string key) =>
            string.Equals(left[key]?.GetValue<string>()?.Trim(), right[key]?.GetValue<string>()?.Trim(), StringComparison.OrdinalIgnoreCase);
        static bool SameAmount(JsonNode left, JsonNode right, string key) =>
            left[key]?.GetValue<decimal>() == right[key]?.GetValue<decimal>();
    }

    public string? IncomingEvidence()
    {
        if (EvidenceJson is null) return null;
        var node = JsonNode.Parse(EvidenceJson)!.AsObject();
        var hasDecisions = node.Remove("pricingDecisions");
        var hasApplications = node.Remove("pricingApplications");
        var hasPending = node.Remove("pricingPendingNoApply");
        var hasPendingVersion = node.Remove("pricingPendingDecisionVersion");
        return hasDecisions || hasApplications || hasPending || hasPendingVersion ? node.ToJsonString() : EvidenceJson;
    }

    public void PreservePricingDecisions(PricingOperationsReviewRequest incoming)
    {
        if (EvidenceJson is null || incoming.EvidenceJson is null) return;
        var old = JsonNode.Parse(EvidenceJson)!;
        var decisions = old["pricingDecisions"];
        var applications = old["pricingApplications"] as JsonObject;
        var node = JsonNode.Parse(incoming.EvidenceJson)!.AsObject();
        foreach (var key in new[] { "pricingPendingNoApply", "pricingPendingDecisionVersion", "pricingRevisionNeedsUpdate" })
            if (old[key] is JsonNode pending) node[key] = pending.DeepClone();
        if (decisions is not null) node["pricingDecisions"] = decisions.DeepClone();
        if (applications is not null && node["rows"] is JsonArray rows)
        {
            var current = new JsonObject();
            foreach (var row in rows.OfType<JsonObject>())
            {
                var field = row["Field"]?.GetValue<string>();
                if (field is not null && applications[field] is JsonNode previous &&
                    SameApplication(field, previous, ApplicationValues(row))) current[field] = previous.DeepClone();
            }
            if (current.Count > 0) node["pricingApplications"] = current;
        }
        incoming.EvidenceJson = node.ToJsonString();
    }

    public bool TrySupersedePickupWith(PricingOperationsReviewRequest canonical, DateTimeOffset now)
    {
        if (OperationsRequestId == canonical.OperationsRequestId || CaseId != canonical.CaseId ||
            CompanyId != canonical.CompanyId || Idtra != canonical.Idtra || QuoteId != canonical.QuoteId ||
            AcceptedOptionId != canonical.AcceptedOptionId || !canonical.IsOpen || canonical.ServiceCode != "QUOTE_DISCREPANCY")
            return false;
        if (Status == "SUPERSEDED") return DecisionReason == $"Consolidada en la solicitud {canonical.Id:D}.";
        if (!CanRecoverLegacyExw) return false;
        Status = "SUPERSEDED";
        DecisionReason = $"Consolidada en la solicitud {canonical.Id:D}.";
        DecidedAtUtc = now;
        ClearLease();
        WorkStatus = null;
        WorkVersion++;
        Version++;
        return true;
    }

    public bool IsOpen => Status is "PENDING_REVIEW" or "REVISION_REQUIRED";

    // Pure read projection. Historical evidence remains immutable and old
    // service-only requests must not be mistaken for structured cost changes.
    public static int? PreferredPricingStepFor(string? serviceCode, string? evidenceJson)
    {
        if (serviceCode != "QUOTE_DISCREPANCY" || string.IsNullOrWhiteSpace(evidenceJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(evidenceJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("schemaVersion", out var schema) || schema.ValueKind != JsonValueKind.Number ||
                !schema.TryGetInt32(out var schemaVersion) || schemaVersion != 1 ||
                !root.TryGetProperty("commercialRevision", out var revision) || revision.ValueKind != JsonValueKind.Number ||
                !revision.TryGetInt32(out var revisionNumber) || revisionNumber < 1 ||
                !root.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array ||
                rows.GetArrayLength() == 0) return null;
            var costOnly = true;
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object ||
                    !row.TryGetProperty("Field", out var field) || field.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(field.GetString()) ||
                    !row.TryGetProperty("Status", out var status) || status.ValueKind != JsonValueKind.String ||
                    status.GetString() != "CHANGED") return null;
                costOnly &= field.GetString()!.StartsWith("cost:", StringComparison.Ordinal);
            }
            return costOnly ? 7 : 5;
        }
        catch (JsonException) { return null; }
    }

    private bool MatchesBusinessIdentity(PricingOperationsReviewRequest other) =>
        OperationsRequestId == other.OperationsRequestId && CaseId == other.CaseId &&
        CompanyId == other.CompanyId && QuoteId == other.QuoteId && AcceptedOptionId == other.AcceptedOptionId &&
        RequestedBy == other.RequestedBy && string.Equals(Idtra, other.Idtra, StringComparison.Ordinal);

    private (Guid ServiceId, string ServiceCode)? RecoveredLegacyIdentity()
    {
        if (string.IsNullOrWhiteSpace(EvidenceJson)) return null;
        using var doc = JsonDocument.Parse(EvidenceJson);
        var root = doc.RootElement;
        if (!root.TryGetProperty("recoveredLegacyServiceId", out var id) || id.ValueKind != JsonValueKind.String ||
            !id.TryGetGuid(out var legacyId) || !root.TryGetProperty("recoveredLegacyServiceCode", out var code) ||
            code.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(code.GetString())) return null;
        return (legacyId, code.GetString()!);
    }

    public bool IsRecoveredLegacyReplay(PricingOperationsReviewRequest incoming)
    {
        var legacy = RecoveredLegacyIdentity();
        return ServiceCode == "QUOTE_DISCREPANCY" && legacy.HasValue && incoming.IsLegacyExwPickup &&
            MatchesBusinessIdentity(incoming) && legacy.Value.ServiceId == incoming.ServiceId &&
            legacy.Value.ServiceCode == incoming.ServiceCode;
    }

    public void PreserveRecoveredLegacyIdentity(PricingOperationsReviewRequest incoming)
    {
        var legacy = RecoveredLegacyIdentity();
        if (legacy is null || string.IsNullOrWhiteSpace(incoming.EvidenceJson)) return;
        var node = JsonNode.Parse(incoming.EvidenceJson)!.AsObject();
        node["recoveredLegacyServiceId"] = legacy.Value.ServiceId.ToString("D");
        node["recoveredLegacyServiceCode"] = legacy.Value.ServiceCode;
        incoming.EvidenceJson = node.ToJsonString();
    }

    public bool TryRecoverLegacyExw(PricingOperationsReviewRequest canonical, Guid legacyId, string legacyCode, long expectedVersion)
    {
        if (!CanRecoverLegacyExw || Version != expectedVersion || ServiceId != legacyId || ServiceCode != legacyCode ||
            !MatchesBusinessIdentity(canonical) || canonical.ServiceId != OperationsRequestId ||
            canonical.ServiceCode != "QUOTE_DISCREPANCY" || string.IsNullOrWhiteSpace(canonical.EvidenceJson)) return false;
        var node = JsonNode.Parse(canonical.EvidenceJson)?.AsObject();
        if (node?["rows"] is not JsonArray rows) return false;
        var terms = rows.OfType<JsonObject>().Where(row =>
            row["Field"]?.ToString() == "incoterm" && row["Current"]?.ToString() == "EXW" &&
            row["Status"]?.ToString() == "CHANGED").ToArray();
        if (terms.Length != 1 || (!rows.OfType<JsonObject>().Any(row => row["Field"]?.ToString() == "pickupAddress" &&
                row["Status"]?.ToString() == "CHANGED" && !string.IsNullOrWhiteSpace(row["Current"]?.ToString())) &&
            string.IsNullOrWhiteSpace(terms[0]["ConfirmedPickupAddress"]?.ToString()))) return false;
        node["recoveredLegacyServiceId"] = ServiceId.ToString("D");
        node["recoveredLegacyServiceCode"] = ServiceCode;
        ServiceId = canonical.ServiceId;
        ServiceCode = canonical.ServiceCode;
        Reason = canonical.Reason;
        EvidenceJson = node.ToJsonString();
        Version++;
        // Preserve Pricing ID, requester, original receipt/SLA anchor and active lease.
        return true;
    }
    public int SlaHours => Reason.StartsWith("Recotización integral requerida:", StringComparison.Ordinal) ? 24 : 48;
    public DateTimeOffset DueAtUtc => RequestedAtUtc.AddHours(SlaHours);

    public bool CanClaim(Guid actor, Guid? token, DateTimeOffset now, bool recoverOwnLease = false) =>
        IsOpen && actor != Guid.Empty &&
        (LockExpiresAtUtc is null || LockExpiresAtUtc <= now ||
         (LockedByUserId == actor && (recoverOwnLease || (token.HasValue && LockToken == token))));

    public bool OwnsLease(Guid actor, Guid token, DateTimeOffset now) =>
        IsOpen && actor != Guid.Empty && token != Guid.Empty && LockedByUserId == actor &&
        LockToken == token && LockExpiresAtUtc > now;

    public void ClearLease()
    {
        LockedByUserId = null;
        LockedByName = null;
        LockToken = null;
        LockExpiresAtUtc = null;
    }

    /// <summary>Only an identical immutable request may be acknowledged as a
    /// replay. Decision fields and timestamps generated by the consumer are
    /// intentionally not part of the identity.</summary>
    public long EvidenceAmendmentVersion()
    {
        if (string.IsNullOrWhiteSpace(EvidenceJson)) return 0;
        using var doc = JsonDocument.Parse(EvidenceJson);
        return doc.RootElement.TryGetProperty("amendmentVersion", out var version) && version.TryGetInt64(out var number) ? number : 0;
    }

    public bool ResetSupersededPreparation(int acceptedRevision)
    {
        if (Status != "REVISION_REQUIRED" || PreparedRevisionNumber is not int prepared ||
            acceptedRevision < prepared || WorkStatus is "AwaitingOperations" or "CorrectionRequested" ||
            string.IsNullOrWhiteSpace(EvidenceJson)) return false;
        using var doc = JsonDocument.Parse(EvidenceJson);
        if (!doc.RootElement.TryGetProperty("commercialRevision", out var baseline) ||
            !baseline.TryGetInt32(out var revision) || revision < prepared || revision > acceptedRevision ||
            !doc.RootElement.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array ||
            !rows.EnumerateArray().Any(row => row.TryGetProperty("Status", out var status) && status.GetString() == "CHANGED"))
            return false;

        Status = "PENDING_REVIEW";
        PreparedRevisionNumber = null;
        DecisionReason = null;
        DecidedAtUtc = null;
        DecidedBy = null;
        ClearLease();
        WorkStatus = null;
        WorkVersion++;
        Version++;
        return true;
    }

    public DateTimeOffset? EvidenceAmendedAtUtc()
    {
        if (string.IsNullOrWhiteSpace(EvidenceJson)) return null;
        using var doc = JsonDocument.Parse(EvidenceJson);
        return doc.RootElement.TryGetProperty("amendedAtUtc", out var value) && value.ValueKind == JsonValueKind.String &&
            value.TryGetDateTimeOffset(out var timestamp) ? timestamp : null;
    }

    public bool MatchesRequest(PricingOperationsReviewRequest other, bool includeReason = true) =>
        OperationsRequestId == other.OperationsRequestId && CaseId == other.CaseId &&
        CompanyId == other.CompanyId && ServiceId == other.ServiceId &&
        QuoteId == other.QuoteId && AcceptedOptionId == other.AcceptedOptionId &&
        RequestedBy == other.RequestedBy &&
        string.Equals(Idtra, other.Idtra, StringComparison.Ordinal) &&
        string.Equals(ServiceCode, other.ServiceCode, StringComparison.Ordinal) &&
        (!includeReason || string.Equals(Reason, other.Reason, StringComparison.Ordinal));
}
