using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RuleLoom.Abstractions;
using RuleLoom.Engine;

namespace RuleLoom.Extensions.DependencyInjection;

/// <summary>
/// The service collection's catalog: the builder <c>AddCatalog</c> configures, and the catalog built from it at startup,
/// which a refresh replaces. Scopes resolve <see cref="Catalog"/> from <see cref="Current"/> and keep it. Also the
/// engine's options, which <c>Configure</c> sets. <c>RuleLoom.AspNetCore</c>'s readiness check reads
/// <see cref="Current"/> and <see cref="LastRefreshFailure"/>.
/// </summary>
internal sealed class CatalogHolder
{
    private Catalog? _current;
    private RefreshFailure? _lastRefreshFailure;

    public CatalogBuilder Builder { get; } = new();

    public RuleEngineOptions EngineOptions { get; } = new();

    /// <summary>How often the store is checked; <c>null</c> for never.</summary>
    public TimeSpan? RefreshInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Held while the catalog is built or refreshed, so that happens once at a time.</summary>
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public Catalog? Current => Volatile.Read(ref _current);

    /// <summary>
    /// The store's version read before <see cref="Current"/> was loaded; <c>null</c> without a store or when it has no
    /// versions. Written while holding <see cref="Gate"/>.
    /// </summary>
    public string? StoreVersion { get; private set; }

    /// <summary>Why the last check or reload failed; <c>null</c> when it didn't.</summary>
    public RefreshFailure? LastRefreshFailure
    {
        get => Volatile.Read(ref _lastRefreshFailure);
        set => Volatile.Write(ref _lastRefreshFailure, value);
    }

    /// <summary>Replaces the catalog. Call it while holding <see cref="Gate"/>.</summary>
    public void Set(Catalog catalog, string? storeVersion)
    {
        StoreVersion = storeVersion;
        Volatile.Write(ref _current, catalog);
    }
}

/// <summary>A failed refresh: when, and the exception's message.</summary>
internal sealed record RefreshFailure(DateTimeOffset At, string Message);

/// <summary>
/// Builds the catalog when the host starts, then checks its store for changes until the host stops.
/// </summary>
internal sealed class CatalogHostedService(IServiceProvider services, CatalogHolder holder, TimeProvider time) : BackgroundService
{
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await services.StartRuleLoomAsync(cancellationToken).ConfigureAwait(false);
        await base.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (holder.RefreshInterval is not { } interval || holder.StoreVersion is null)
            return;

        while (true)
        {
            // The random part spreads out instances that started together.
            await Task.Delay(interval * (1 + Random.Shared.NextDouble() * 0.1), time, stoppingToken)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            if (stoppingToken.IsCancellationRequested)
                return;

            try
            {
                await services.RefreshRuleLoomAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Logged and kept by the refresh. The next check tries again, unless the host is stopping.
            }
        }
    }
}
