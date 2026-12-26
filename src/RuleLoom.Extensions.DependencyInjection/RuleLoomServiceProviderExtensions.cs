using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RuleLoom.Abstractions;
using RuleLoom.Extensions.DependencyInjection;
using RuleLoom.Schemas;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Startup and refresh for RuleLoom registered with <c>AddRuleLoom</c>.
/// </summary>
public static partial class RuleLoomServiceProviderExtensions
{
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Builds the catalog configured in <c>AddRuleLoom</c>: from code, or from code plus the configured
    /// <see cref="ICatalogStore"/>, which then gets what code defines saved to it. Hosted apps (ASP.NET Core, worker services)
    /// do this at startup automatically; call it yourself in apps without a host. Does nothing once the catalog is
    /// built.
    /// </summary>
    /// <remarks>Runs in its own scope, so a scoped store sees no request.</remarks>
    /// <exception cref="InvalidOperationException"><c>AddRuleLoom</c> wasn't called, or the catalog is broken.</exception>
    public static async Task StartRuleLoomAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var holder = GetHolder(services);

        if (holder.Current is not null)
            return;

        await holder.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (holder.Current is not null)
                return;

            await using var scope = services.CreateAsyncScope();
            var logger = GetLogger(services);
            var store = scope.ServiceProvider.GetService<ICatalogStore>();
            string? version = null;
            Catalog catalog;

            if (store is null)
            {
                catalog = holder.Builder.Build();
            }
            else
            {
                // Before the load: a change in between is then found by the next check instead of missed.
                version = await store.GetVersionAsync(cancellationToken).ConfigureAwait(false);
                catalog = await holder.Builder.BuildAsync(store, cancellationToken).ConfigureAwait(false);
            }

            LogCatalogBuilt(logger, catalog.Events.Count, catalog.ContextProviders.Count, catalog.Operators.Count, catalog.Actions.Count,
                catalog.TemporalRules.TimeZone.Id);
            LogProblems(logger, catalog.Problems);
            if (store is not null && version is null)
                LogNoVersions(logger);

            holder.Set(catalog, version);
        }
        finally
        {
            holder.Gate.Release();
        }
    }

    /// <summary>
    /// Asks the configured <see cref="ICatalogStore"/> whether it changed and, if so, replaces the catalog with one built
    /// from code plus what the store holds now. Nothing is saved to the store. Scopes that already use a catalog keep it.
    /// Hosted apps do this regularly (<see cref="RuleLoomBuilder.UseCatalogRefresh"/>); call it to refresh right away, or
    /// in apps without a host.
    /// </summary>
    /// <remarks>
    /// Runs in its own scope. Refreshes run one at a time: a call during another one waits for it, then does its own check.
    /// When it fails, the current catalog stays in use. Only <paramref name="cancellationToken"/> limits how long it takes.
    /// </remarks>
    /// <returns>Whether a new catalog replaced the current one; <c>false</c> when the store hasn't changed, doesn't report
    /// a version (<see cref="ICatalogStore.GetVersionAsync"/>) or isn't configured.</returns>
    /// <exception cref="InvalidOperationException"><c>AddRuleLoom</c> wasn't called, or RuleLoom hasn't started.</exception>
    public static Task<bool> RefreshRuleLoomAsync(this IServiceProvider services, CancellationToken cancellationToken = default) =>
        RefreshAsync(services, cancellationToken, cancellationToken);

    /// <summary>
    /// The refresh a host does regularly: like <see cref="RefreshRuleLoomAsync"/>, but it fails after
    /// <see cref="CheckTimeout"/>, so a store that hangs is reported and tried again instead of stopping refreshes silently.
    /// </summary>
    internal static async Task CheckStoreAsync(IServiceProvider services, CancellationToken stoppingToken)
    {
        using var timeout = new CancellationTokenSource(CheckTimeout, services.GetRequiredService<TimeProvider>());
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeout.Token);
        await RefreshAsync(services, either.Token, stoppingToken).ConfigureAwait(false);
    }

    // When only cancellationToken is cancelled, and not the caller's, the check timed out.
    private static async Task<bool> RefreshAsync(IServiceProvider services, CancellationToken cancellationToken, CancellationToken callerToken)
    {
        var holder = GetHolder(services);

        if (holder.Current is null)
        {
            throw new InvalidOperationException(
                "RuleLoom hasn't started, so there's no catalog to refresh: it's built when the host starts, or by StartRuleLoomAsync() in apps without a host.");
        }

        var entered = false;
        try
        {
            await holder.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            entered = true;

            var replaced = await ReplaceIfChangedAsync(services, holder, cancellationToken).ConfigureAwait(false);
            holder.LastRefreshFailure = null;
            return replaced;
        }
        catch (Exception ex) when (!callerToken.IsCancellationRequested)
        {
            var failure = cancellationToken.IsCancellationRequested
                ? new TimeoutException($"The catalog store wasn't checked within {CheckTimeout.TotalSeconds:0} seconds.", ex)
                : ex;
            holder.LastRefreshFailure = new CatalogRefreshFailure(services.GetRequiredService<TimeProvider>().GetUtcNow(), failure.Message);
            LogRefreshFailed(GetLogger(services), failure);
            throw;
        }
        finally
        {
            if (entered)
                holder.Gate.Release();
        }
    }

    private static async Task<bool> ReplaceIfChangedAsync(IServiceProvider services, CatalogHolder holder, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();

        if (scope.ServiceProvider.GetService<ICatalogStore>() is not { } store)
            return false;

        // Before the load, as at startup.
        var version = await store.GetVersionAsync(cancellationToken).ConfigureAwait(false);
        if (version is null || version == holder.StoreVersion)
            return false;

        // Built without saving: apps with different code would otherwise keep changing the store for each other.
        var catalog = holder.Builder.Build(await store.LoadAsync(cancellationToken).ConfigureAwait(false));

        var logger = GetLogger(services);
        LogCatalogRefreshed(logger, catalog.Events.Count, catalog.Problems.Count);
        LogProblems(logger, catalog.Problems.Except(holder.Current!.Problems));

        holder.Set(catalog, version);
        return true;
    }

    private static CatalogHolder GetHolder(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return services.GetService<CatalogHolder>()
            ?? throw new InvalidOperationException("RuleLoom isn't registered: call services.AddRuleLoom(...) first.");
    }

    private static ILogger GetLogger(IServiceProvider services) =>
        (services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance).CreateLogger("RuleLoom.Catalog");

    private static void LogProblems(ILogger logger, IEnumerable<CatalogProblem> problems)
    {
        foreach (var problem in problems)
            LogCatalogProblem(logger, problem.Kind, problem.Name, problem.Message);
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "RuleLoom catalog built: {Events} event types, {ContextProviders} context providers, {Operators} operators, {Actions} actions; time zone {TimeZone}")]
    private static partial void LogCatalogBuilt(ILogger logger, int events, int contextProviders, int operators, int actions, string timeZone);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "The RuleLoom catalog store doesn't report versions, so its changes are picked up only at startup")]
    private static partial void LogNoVersions(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "RuleLoom catalog refreshed from its store: {Events} event types, {Problems} problems")]
    private static partial void LogCatalogRefreshed(ILogger logger, int events, int problems);

    [LoggerMessage(Level = LogLevel.Warning, Message = "RuleLoom catalog problem in {Kind} '{Name}': {Message}")]
    private static partial void LogCatalogProblem(ILogger logger, CatalogEntryKind kind, string name, string message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The RuleLoom catalog couldn't be refreshed from its store; the current one stays in use")]
    private static partial void LogRefreshFailed(ILogger logger, Exception exception);
}
