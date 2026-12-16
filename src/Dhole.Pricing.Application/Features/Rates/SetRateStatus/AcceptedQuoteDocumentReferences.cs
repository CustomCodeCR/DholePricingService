using System.Text.Json;

namespace Dhole.Pricing.Application.Features.Rates.SetRateStatus;

/// <summary>Reads only persisted quotation and seller-request attachment references.</summary>
public static class AcceptedQuoteDocumentReferences
{
    public sealed record StorageReference(Guid Id, string? FileName);

    public static IReadOnlyList<StorageReference> GatherReferences(
        IEnumerable<Guid>? quotationStorageIds,
        IEnumerable<string?>? requestPayloads)
    {
        var result = new List<StorageReference>();
        var known = new HashSet<Guid>();

        void Add(Guid id, string? fileName)
        {
            if (id != Guid.Empty && known.Add(id))
                result.Add(new StorageReference(id, fileName));
        }

        if (requestPayloads is not null)
        {
            foreach (var json in requestPayloads)
            {
                if (string.IsNullOrWhiteSpace(json)) continue;
                try
                {
                    using var payload = JsonDocument.Parse(json);
                    ReadPayload(payload.RootElement);
                }
                catch (JsonException)
                {
                    // A legacy invalid request must not block all current attachments.
                }
            }
        }

        if (quotationStorageIds is not null)
            foreach (var id in quotationStorageIds) Add(id, null);

        return result;

        void ReadPayload(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object) return;

            if (Get(element, "supportDocuments", out var documents)
                && documents.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in documents.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    if (!Get(item, "id", out var rawId)
                        && !Get(item, "storageId", out rawId)) continue;
                    if (rawId.ValueKind != JsonValueKind.String
                        || !Guid.TryParse(rawId.GetString(), out var fileId)) continue;
                    Add(fileId,
                        Get(item, "fileName", out var rawName)
                        && rawName.ValueKind == JsonValueKind.String
                            ? rawName.GetString()
                            : null);
                }
            }

            // Allow both current { supportDocuments, form } and legacy wrapped
            // { payload: { supportDocuments } } request serialization.
            if (Get(element, "payload", out var nested)
                && nested.ValueKind == JsonValueKind.Object)
                ReadPayload(nested);
            if (Get(element, "form", out var form)
                && form.ValueKind == JsonValueKind.Object)
                ReadPayload(form);
        }
    }

    private static bool Get(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var property in element.EnumerateObject())
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
        value = default;
        return false;
    }
}
