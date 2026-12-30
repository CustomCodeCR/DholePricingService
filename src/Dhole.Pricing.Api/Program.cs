using CustomCodeFramework.Api.DependencyInjection;
using CustomCodeFramework.Api.Swagger;
using CustomCodeFramework.Core.Abstractions;
using Dhole.Pricing.Api.Endpoints;
using Dhole.Pricing.Api.Middleware;
using Dhole.Pricing.Api.Services;
using Dhole.Pricing.Application.DependencyInjection;
using Dhole.Pricing.Infrastructure.DependencyInjection;
using Dhole.Pricing.Infrastructure.Time;
using Dhole.Pricing.Persistence.DbContexts;
using Dhole.Pricing.Persistence.DependencyInjection;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
// Match the finite ecosystem header budget for granular JWT claims.
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestHeadersTotalSize = 128 * 1024;
    options.Limits.Http2.MaxRequestHeaderFieldSize = 128 * 1024;
});

const string CorsPolicyName = "DholeWebCors";
builder.Services.AddSingleton<IDateTimeProvider, SystemDateTimeProvider>();
builder.Services.AddCustomCodeApiWithSwagger(title: "Dhole Pricing Service", version: "v1");

var configuredOrigins = builder.Configuration["Cors:AllowedOrigins"]?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
var allowedOrigins = new[]
{
    "http://localhost:5173", "http://127.0.0.1:5173", "http://192.168.1.193:5173",
    "https://sistema.logisticacastrofallas.com", "https://dhole.customcodecr.com",
}.Concat(configuredOrigins).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

builder.Services.AddCors(options => options.AddPolicy(CorsPolicyName, policy => policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddGrpc();
builder.Services.AddApplication();
var insuranceSettings = builder.Configuration.GetRequiredSection("CargoInsurance")
    .Get<Dhole.Pricing.Application.Services.CargoInsuranceSettings>()
    ?? throw new InvalidOperationException("CargoInsurance configuration is required.");
if (insuranceSettings.CostPercentage < 0 || insuranceSettings.CostMinimumAmount < 0
    || insuranceSettings.SalePercentage < 0 || insuranceSettings.SaleMinimumAmount < 0)
    throw new InvalidOperationException("CargoInsurance configuration cannot be negative.");
builder.Services.AddSingleton(insuranceSettings);
builder.Services.AddPersistence(builder.Configuration);
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddScoped<SellerVisibilityService>();
builder.Services.AddScoped<AuthSellerDirectoryService>();
builder.Services.AddScoped<SellerRateAccessService>();
builder.Services.AddScoped<RateCreatorIdentityService>();
builder.Services.AddScoped<AcceptedRateOpeningsNotificationService>();
builder.Services.AddScoped<OpeningRateAttachmentReader>();
builder.Services.AddHttpClient("DholeStorageForOpenings", client =>
{
    var baseAddress = builder.Configuration["Storage:Client:BaseAddress"]
        ?? "http://192.168.1.12:5207/";
    client.BaseAddress = new Uri(baseAddress.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(
        int.TryParse(builder.Configuration["Storage:Client:TimeoutSeconds"], out var timeout)
        && timeout > 0 ? timeout : 30);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false,
});
Dhole.Pricing.Infrastructure.Crm.OperationsAccountIdentityClient.Register(builder.Services, builder.Configuration);
builder.Services.AddHttpClient("DholeCrmQuoteDelivery", client =>
{
    var baseAddress = builder.Configuration["Crm:Client:BaseAddress"] ?? "http://crm-api:8080/";
    client.BaseAddress = new Uri(baseAddress.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(15);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
// Only the fixed, internal Operations service receives the caller's bearer token.
builder.Services.AddHttpClient("DholeOperationsModification", client =>
{
    var address = builder.Configuration["Operations:Client:BaseAddress"] ?? "http://operations-api:8080/";
    client.BaseAddress = new Uri(address.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(20);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false, UseCookies = false,
});
builder.Services.AddScoped<CrmQuoteDeliveryRecipientResolver>();
builder.Services.AddScoped<CrmTariffClientIdentityResolver>();
builder.Services.AddScoped<GroupCommercialQuotePdfService>();
builder.Services.AddScoped<SentRateEmailNotificationService>();
builder.Services.AddHostedService<SellerRateExpiryReminderWorker>();
builder.Services.AddHostedService<SellerRateDeliveryRetryWorker>();
builder.Services.AddHostedService<ConfirmedOpeningNotificationWorker>();
builder.Services.AddHostedService<OperationsRevisionRecoveryWorker>();
builder.Services.AddScoped<LowMarginApprovedNotificationService>();
builder.Services.AddScoped<CompetitorTariffImportProcessor>();
builder.Services.AddHostedService<CompetitorTariffImportWorker>();
builder.Services.AddHostedService<ManualImportExtractionWorker>();
builder.Services.AddSingleton<DynamicsQuoteWorkerState>();
builder.Services.AddScoped<DynamicsOperationsBindingResolver>();
builder.Services.AddHostedService<DynamicsOperationsBindingRecoveryWorker>();
builder.Services.AddHostedService<DynamicsQuoteDeliveryWorker>();
builder.Services.AddHttpClient("DynamicsQuoteSync", client =>
{
    client.Timeout = TimeSpan.FromSeconds(45);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false
});

builder.Services.AddHttpClient("DholeAI", client =>
{
    var baseAddress = builder.Configuration["AI:Client:BaseAddress"] ?? "http://ai-api:5206/";
    if (!baseAddress.EndsWith('/')) baseAddress += "/";
    client.BaseAddress = new Uri(baseAddress);
    client.Timeout = TimeSpan.FromSeconds(int.TryParse(builder.Configuration["AI:Client:TimeoutSeconds"], out var timeoutSeconds) && timeoutSeconds > 0 ? timeoutSeconds : 180);
});

var app = builder.Build();
app.UseCustomCodeApi();
app.UseCors(CorsPolicyName);
if (app.Environment.IsDevelopment()) app.UseCustomCodeSwagger();
app.MapGet("/health", () => Results.Ok(new { service = "DholePricingService", status = "Healthy", timestamp = DateTimeOffset.UtcNow })).AllowAnonymous();

app.UseAuthentication();
// Scope-bearing API Manager service JWTs must never authorize other Pricing routes.
app.Use(async (http, next) =>
{
    if (ThirdPartyRateRequestIdentity.IsApiManagerToken(http.User) &&
        !ThirdPartyRateRequestIdentity.IsAllowedRoute(
            http.User, http.Request.Method, http.Request.Path.Value))
    {
        http.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});
app.UseMiddleware<RateCreationApprovalMiddleware>();
app.UseMiddleware<SellerRateVisibilityMiddleware>();
app.UseMiddleware<AuditExecutionContextMiddleware>();
app.UseAuthorization();
app.UseMiddleware<RateCommercialIdentityGuardMiddleware>();
app.UseMiddleware<RateEditCreateParityMiddleware>();
// Machine authorization must precede cached idempotent responses.
app.Use(async (http, next) =>
{
    if (http.GetEndpoint()?.Metadata.GetMetadata<Dhole.Pricing.Api.Authorization.OperationsScheduleMachineCapability>() is not null &&
        !Dhole.Pricing.Api.Authorization.OperationsScheduleMachineAuthorization.Allows(http, http.RequestServices.GetRequiredService<IConfiguration>()))
    {
        http.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    var capability = http.GetEndpoint()?.Metadata.GetMetadata<Dhole.Pricing.Api.Authorization.ExtractionMachineCapability>();
    if (capability is not null &&
        !Dhole.Pricing.Api.Authorization.ExtractionMachineAuthorization.Allows(http,
            http.RequestServices.GetRequiredService<IConfiguration>(), capability.Import))
    {
        http.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    await next();
});
app.UseMiddleware<IdempotencyMiddleware>();
app.UseMiddleware<AuditEndpointMiddleware>();

app.MapCostEndpoints();
app.MapCompetitorTariffEndpoints();
app.MapCompetitorAnalysisEndpoints();
app.MapFtlTariffEndpoints();
app.MapCostRoutePortEndpoints();
app.MapImportRateEndpoints();
app.MapPanamaContinuationRateEndpoints();
app.MapManualOceanFreightEndpoints();
app.MapImportRateInactivationEndpoints();
app.MapImportRateReviewQueueEndpoints();
app.MapCabysEndpoints();
app.MapRateEndpoints();
app.MapOperationsPricingReviewEndpoints();
app.MapRateIdtraEndpoints();
app.MapDynamicsQuoteDiagnosticsEndpoints();
app.MapCommercialRateReportEndpoints();
app.MapBasicRateReportEndpoints();
app.MapMarketPricingEndpoints();
app.MapRateCommentEndpoints();
app.MapRateUpdateEligibilityEndpoints();
app.MapExpiredRateUpdateApprovalEndpoints();
app.MapSellerRateEndpoints();
app.MapSellerRateStatusEndpoints();
app.MapSellerVisibilityEndpoints();
app.MapRateComparisonEndpoints();
app.MapRateRequestEndpoints();
app.MapRateRequestLeaseEndpoints();
app.MapSellerRateRequestEndpoints();
app.MapRateRequestCompletionEndpoints();
app.MapRateRequestReportingEndpoints();
app.MapRateOperationsReportEndpoints();
app.MapRateTermItemEndpoints();
app.MapPricingRuleConfigurationEndpoints();
app.MapCommercialTermEndpoints();
app.MapPricingConfigCatalogEndpoints();
app.MapDataExtractionImportEndpoints();
app.MapLogisticsNewsEndpoints();
app.MapLclEndpoints();
app.MapOwnLclConsolidationEndpoints();
app.MapConsolidationScheduleEndpoints();
app.MapOwnLclRouteMatrixV2Endpoints();
app.MapOwnLclDestinationAutomationEndpoints();
app.MapOwnLclFobScenarioEndpoints();
app.MapLclRateSourceEndpoints();

using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<ServiceDbContext>();

    await DatabaseMigrationCoordinator.MigrateAsync(dbContext);
    await TigsaFtlTariffSeeder.SeedAsync(scope.ServiceProvider);
}

// Dhole API Manager: authenticated runtime inventory, not a public proxy.
app.MapGet("/api/internal/third-party-route-catalog", (HttpContext http) =>
{
    if (!Dhole.Pricing.Api.Authorization.RouteCatalogAuthorization.Allows(http)) return (IResult)Results.StatusCode(StatusCodes.Status403Forbidden);
    var routes = new List<object>();
    foreach (var source in ((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app).DataSources)
        foreach (var endpoint in source.Endpoints.OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>())
        {
            var methods = endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods;
            if (methods is null || endpoint.RoutePattern.RawText is not { } path) continue;
            foreach (var method in methods)
                if (method is "GET" or "POST" or "PUT" or "PATCH" or "DELETE")
                    routes.Add(new { method, path = "/" + path.TrimStart('/') });
        }
    return (IResult)Results.Ok(routes);
}).RequireAuthorization().ExcludeFromDescription();




app.Run();
