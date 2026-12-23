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
}
