using System.Text.Json;
using System.Text.RegularExpressions;
using Dhole.Pricing.Application.Abstractions.Services;
using Dhole.Pricing.Domain.Rates.Entities;
using Dhole.Pricing.Domain.Rates.Enums;

namespace Dhole.Pricing.Application.Features.Rates;

/// <summary>Air quotes have no maritime carrier. The required RateHeader snapshot
/// uses a stable internal marker, never a Config catalog reference.</summary>
public static class AirCarrierPolicy
{
    public static bool Applies(ShipmentMode mode) => mode is ShipmentMode.Air or ShipmentMode.AirConsol;
    public static readonly Guid Id = new("7f4ed7d4-60a3-4f69-90e0-e2e2b24b4c45");
    public const string Name = "No aplica (aéreo)";
    public const string Code = "AIR";

    public static bool IsAirEquipment(PricingConfigCatalogItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.MetadataJson))
        {
            try
            {
                using var document = JsonDocument.Parse(item.MetadataJson);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    var modes = new[] { "modalities", "shipmentModes" }
                        .Where(key => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Array)
                        .SelectMany(key => root.GetProperty(key).EnumerateArray())
                        .Where(value => value.ValueKind == JsonValueKind.String)
                        .Select(value => Regex.Replace(AirRateFields.Normalize(value.GetString()!), @"[\s_-]+", ""))
                        .ToArray();
                    if (modes.Length > 0)
                        return modes.Any(mode => mode is "air" or "airconsol" or "aereo" or "aereoconsol");
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        return Regex.IsMatch(AirRateFields.Normalize($"{item.Code} {item.Slug} {item.Name} {item.Value}"),
            @"\b(loose|pallet|uld|carga suelta|tarima aerea)\b");
    }
}
