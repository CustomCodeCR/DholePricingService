using Dhole.Pricing.Domain.Rates.Enums;
using Dhole.Pricing.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Pricing.Api.Services;

/// <summary>Bounded read/reconciliation sweep; never submits a Dynamics offer.</summary>
public sealed class DynamicsOperationsBindingRecoveryWorker(IServiceScopeFactory scopes, IConfiguration config,
    ILogger<DynamicsOperationsBindingRecoveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!config.GetValue("Operations:PricingDynamicsBinding:RecoveryEnabled", true) ||
            string.IsNullOrWhiteSpace(config["Operations:PricingDynamicsBinding:InternalServiceKey"])) return;
        var offset = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ServiceDbContext>();
                var resolver = scope.ServiceProvider.GetRequiredService<DynamicsOperationsBindingResolver>();
                // Sweep every accepted quote with an account, including previously
                // confirmed projections. Always advance so old errors cannot starve later rows.
                var page = await db.RateHeaders.AsNoTracking()
                    .Where(r => !r.IsDeleted && r.Status == RateStatus.AcceptedByClient && r.ClientAccountId.HasValue)
                    .OrderBy(r => r.Id).Skip(offset).Take(50)
                    .Select(r => new { r.Id, r.ClientAccountId, r.ConfirmedOperationsIdtras, r.OperationsBindingVersion })
                    .ToArrayAsync(ct);
                foreach (var row in page)
                {
                    var binding = await resolver.ResolveAsync(row.Id, row.ClientAccountId, row.ConfirmedOperationsIdtras,
                        row.OperationsBindingVersion, ct);
                    if (binding.State is "Forbidden" or "Unavailable")
                    {
                        logger.LogWarning("Operations binding recovery unavailable ({State}); will retry.", binding.State);
                        break;
                    }
                    if (binding.State == "Inconsistent")
                        logger.LogWarning("Operations binding inconsistent for Pricing rate {RateId}; no automatic publication.", row.Id);
                }
                offset = page.Length < 50 ? 0 : offset + page.Length;
                await Task.Delay(offset == 0 ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(10), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Operations binding reconciliation sweep failed; retrying.");
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
        }
    }
}
