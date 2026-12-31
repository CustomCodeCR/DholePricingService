using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Dhole.Pricing.Domain.Costs.Enums;

namespace Dhole.Pricing.Domain.Rates.Entities;

public static class AirRateFields
{
    // The rate header requires a nonempty equipment snapshot, even without an allocation.
    public static readonly Guid NoEquipmentId = new("7f4ed7d4-60a3-4f69-90e0-e2e2b24b4c46");
    public const string NoEquipmentName = "Sin equipo aéreo";
    public const string NoEquipmentCode = "AIR-NONE";

    public static bool IsMaritimeCondition(string condition) =>
        condition is "Anticipado" or "Redestino" or "CarrierHaulage" or "EmptyReturn" or "ElectronicSeal";

    public static bool IsIncompatibleCost(string name, string? chargeBasis, IEnumerable<string>? conditions = null) =>
        conditions?.Any(IsMaritimeCondition) == true
        || chargeBasis is nameof(ChargeBasis.PerContainer) or nameof(ChargeBasis.PerTeu) or nameof(ChargeBasis.PerTruck)
        || Regex.IsMatch(name, @"\b(muellaje|redestino|naviera)\b|^anticipado\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string Normalize(string value) => string.Concat(value.Normalize(NormalizationForm.FormD)
        .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark))
        .ToLowerInvariant();
}
