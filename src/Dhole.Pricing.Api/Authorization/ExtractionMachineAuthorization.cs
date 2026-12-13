using System.Security.Cryptography;
using System.Text;

namespace Dhole.Pricing.Api.Authorization;

public sealed record ExtractionMachineCapability(bool Import);

public static class ExtractionMachineAuthorization
{
    public const string ImportScope = "dhole.pricing.internal.extraction-import.create";
    public const string LearningScope = "dhole.pricing.internal.extraction-learning.view";
    public const string ImportHeader = "X-Pricing-Extraction-Import-Key";
    public const string LearningHeader = "X-Pricing-Extraction-Learning-Key";
    private const string ImportKey = "Pricing:Internal:ExtractionImportKey";
    private const string LearningKey = "Pricing:Internal:ExtractionLearningKey";

    public static bool Allows(HttpContext http, IConfiguration config, bool import)
    {
        if (http.User.Identity?.IsAuthenticated == true ||
            http.Request.Headers.ContainsKey("Authorization") ||
            http.Request.Headers.ContainsKey("X-Internal-Service-Key") ||
            http.Request.Headers.ContainsKey(import ? LearningHeader : ImportHeader))
            return false;
        var expected = config[import ? ImportKey : LearningKey];
        var provided = http.Request.Headers[import ? ImportHeader : LearningHeader];
        if (string.IsNullOrWhiteSpace(expected) || expected.Length < 32 ||
            provided.Count != 1 || string.IsNullOrWhiteSpace(provided[0]) ||
            new[] { config[import ? LearningKey : ImportKey], config["INTERNAL_SERVICE_KEY"], config["InternalServices:ServiceKey"] }
                .Any(key => string.Equals(key, expected, StringComparison.Ordinal)))
            return false;
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)),
            SHA256.HashData(Encoding.UTF8.GetBytes(provided[0]!)));
    }
}
