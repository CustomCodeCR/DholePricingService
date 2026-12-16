namespace Dhole.Pricing.Api.Services;

/// <summary>One environment-local connector route for delivery and read-only diagnostics.</summary>
public static class DynamicsQuoteEndpoint
{
    public const string DefaultBaseUrl = "http://api-gateway:8080/api/dynamics-connector";

    public static string Template(IConfiguration configuration)
    {
        var configured = configuration["DynamicsQuoteSync:BaseUrl"];
        var value = string.IsNullOrWhiteSpace(configured) ? DefaultBaseUrl : configured.Trim();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidOperationException("Invalid DynamicsQuoteSync:BaseUrl.");
        return uri.AbsoluteUri.TrimEnd('/') + "/keyed/templates/crear_oferta";
    }
}
