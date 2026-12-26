using RuleLoom.Abstractions;

namespace RuleLoom.Extensions.DependencyInjection;

/// <summary>
/// Whether the running app has a catalog, and whether refreshing it from the catalog store works, e.g. for health checks.
/// <c>AddRuleLoom</c> registers it as a singleton. It always shows the current state, without querying the store.
/// </summary>
public sealed class CatalogStatus
{
    private readonly CatalogHolder _holder;

    internal CatalogStatus(CatalogHolder holder) => _holder = holder;

    /// <summary>Whether the catalog is built, so <see cref="Catalog"/> can be resolved from a scope.</summary>
    public bool IsBuilt => _holder.Current is not null;

    /// <summary>Why the last refresh failed; <c>null</c> when it succeeded or there was none.</summary>
    public CatalogRefreshFailure? LastRefreshFailure => _holder.LastRefreshFailure;
}

/// <summary>A failed refresh of the catalog. The app keeps running on the catalog it had.</summary>
public sealed class CatalogRefreshFailure
{
    internal CatalogRefreshFailure(DateTimeOffset at, string message) => (At, Message) = (at, message);

    /// <summary>When it failed.</summary>
    public DateTimeOffset At { get; }

    /// <summary>The exception's message as it is. It can name hosts, databases or users, so don't show it publicly.</summary>
    public string Message { get; }
}
