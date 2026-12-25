namespace RuleLoom.Schemas;

/// <summary>
/// Operations on any <see cref="ICatalogStore"/>.
/// </summary>
public static class CatalogStoreExtensions
{
    /// <summary>
    /// Makes <paramref name="newSource"/> the owner of <paramref name="scope"/> without publishing: only the source of
    /// the scope's events changes, removed ones included. Their schemas, publish times and removal times stay. From then
    /// on <paramref name="newSource"/> publishes the scope and its previous owner is rejected.
    /// </summary>
    /// <param name="store">The store that keeps the scope.</param>
    /// <param name="scope">The scope (service or module) to hand over, ignoring case.</param>
    /// <param name="newSource">Who publishes the scope from now on.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The scope's events with their new source, none of them added, changed or removed; no events when the
    /// store has none for the scope.</returns>
    public static async ValueTask<ScopeReplacement> ReassignScopeAsync(this ICatalogStore store, string scope, string newSource,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(newSource);

        var stored = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        var live = stored.Events.Where(e => e.RemovedAt is null && string.Equals(e.Scope, scope, StringComparison.OrdinalIgnoreCase));

        // ApplyTo ignores the time: nothing is published or removed.
        var snapshot = CatalogScopeSnapshot.ForNewOwner(scope, newSource, DateTimeOffset.UtcNow, live);
        return await store.ReplaceScopeAsync(snapshot, reassignOwner: true, cancellationToken).ConfigureAwait(false);
    }
}
