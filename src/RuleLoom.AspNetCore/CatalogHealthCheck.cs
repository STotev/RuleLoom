using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using RuleLoom.Abstractions;
using RuleLoom.Extensions.DependencyInjection;

namespace RuleLoom.AspNetCore;

/// <summary>Whether the catalog is built, from what's in memory: the store isn't queried.</summary>
internal sealed class CatalogHealthCheck(IServiceProvider services) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var status = services.GetService<CatalogStatus>()
            ?? throw new InvalidOperationException("RuleLoom isn't registered: call services.AddRuleLoom(...) first.");

        if (!status.IsBuilt)
            return Task.FromResult(new HealthCheckResult(context.Registration.FailureStatus, "The catalog isn't built yet."));

        var catalog = services.GetRequiredService<Catalog>();   // checks run in a scope
        var data = new Dictionary<string, object>();

        if (catalog.Problems.Count > 0)
            data["problems"] = catalog.Problems;

        if (status.LastRefreshFailure is { } failure)
        {
            data["refreshFailure"] = failure.Message;
            data["refreshFailedAt"] = failure.At;
        }

        return Task.FromResult(HealthCheckResult.Healthy("The catalog is built.", data));
    }
}
