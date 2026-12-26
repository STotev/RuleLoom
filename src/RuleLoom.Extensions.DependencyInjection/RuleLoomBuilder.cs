using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RuleLoom.Engine;
using RuleLoom.Schemas;

namespace RuleLoom.Extensions.DependencyInjection;

/// <summary>
/// Configures RuleLoom for <c>AddRuleLoom</c>: the catalog (events, context providers, operators, actions) and where it
/// is kept.
/// </summary>
public sealed class RuleLoomBuilder
{
    private readonly CatalogHolder _holder;

    internal RuleLoomBuilder(IServiceCollection services, CatalogHolder holder)
    {
        Services = services;
        _holder = holder;
    }

    /// <summary>
    /// The service collection being configured.
    /// </summary>
    public IServiceCollection Services { get; }

    /// <summary>
    /// Configures the catalog. Every call (also from other <c>AddRuleLoom</c> calls) configures the same builder,
    /// before startup: the catalog is built then, and again when the catalog store changes.
    /// </summary>
    public RuleLoomBuilder AddCatalog(Action<CatalogBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(_holder.Builder);
        return this;
    }

    /// <summary>
    /// Configures how the engine runs rules, e.g. skipping overdue actions. Every call (also from other
    /// <c>AddRuleLoom</c> calls) configures the same options, which every engine uses; configure them at startup.
    /// </summary>
    public RuleLoomBuilder Configure(Action<RuleEngineOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(_holder.EngineOptions);
        return this;
    }

    /// <summary>
    /// Keeps the catalog in <typeparamref name="TStore"/> (Scoped, e.g. over a <c>DbContext</c>): it is built from code
    /// plus what the store holds, and what code defines is saved to the store, at startup. When the store reports a version
    /// (<see cref="ICatalogStore.GetVersionAsync"/>), its changes are picked up while the app runs; see
    /// <see cref="UseCatalogRefresh"/>.
    /// </summary>
    public RuleLoomBuilder UseCatalogStore<TStore>() where TStore : class, ICatalogStore
    {
        Services.Replace(ServiceDescriptor.Scoped<ICatalogStore, TStore>());
        return this;
    }

    /// <summary>
    /// Keeps the catalog in <paramref name="store"/> (e.g. an <see cref="InMemoryCatalogStore"/>, which must be one
    /// instance to keep its contents).
    /// </summary>
    public RuleLoomBuilder UseCatalogStore(ICatalogStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        Services.Replace(ServiceDescriptor.Singleton(store));
        return this;
    }

    /// <summary>
    /// How often the running app asks the catalog store whether it changed: every 10 seconds unless configured, plus up to
    /// 10% at random. When it did, a new catalog is built and used from the next scope on. <c>null</c> turns the checks
    /// off; <c>RefreshRuleLoomAsync()</c> still refreshes on demand. The last call wins.
    /// </summary>
    /// <param name="interval">Between a second and a day, or <c>null</c> for off.</param>
    public RuleLoomBuilder UseCatalogRefresh(TimeSpan? interval)
    {
        if (interval is { } value && (value < TimeSpan.FromSeconds(1) || value > TimeSpan.FromDays(1)))
        {
            throw new ArgumentOutOfRangeException(nameof(interval), interval,
                "The catalog can be refreshed every second at the most and every day at the least; pass null to turn it off.");
        }

        _holder.RefreshInterval = interval;
        return this;
    }
}
