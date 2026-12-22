using System.Security.Cryptography;
using System.Text;

namespace Dhole.Pricing.Api.Authorization;

/// <summary>Machine-only, endpoint-specific credential. No human grant or shared key can authorize this path.</summary>
public sealed record OperationsScheduleMachineCapability;

public static class OperationsScheduleMachineAuthorization
{
    public const string Header = "X-Dhole-Operations-Schedule-Key";
    public static bool Allows(HttpContext http, IConfiguration config)
    {
        if (http.User.Identity?.IsAuthenticated == true || http.Request.Headers.ContainsKey("Authorization") ||
            http.Request.Headers.ContainsKey("X-Internal-Service-Key") ||
            http.Request.Headers.ContainsKey("X-Dhole-Service-Key")) return false;
        var expected = config["Pricing:OperationsScheduleKey"];
        var provided = http.Request.Headers[Header];
        if (string.IsNullOrWhiteSpace(expected) || expected.Length < 32 ||
            provided.Count != 1 || string.IsNullOrWhiteSpace(provided[0]) ||
            expected == config["INTERNAL_SERVICE_KEY"] ||
            expected == config["InternalServices:ServiceKey"] ||
            expected == config["Operations:PricingDynamicsBinding:InternalServiceKey"] ||
            expected == config["Pricing:Internal:ExtractionImportKey"] ||
            expected == config["Pricing:Internal:ExtractionLearningKey"]) return false;
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)),
            SHA256.HashData(Encoding.UTF8.GetBytes(provided[0]!)));
    }
}
