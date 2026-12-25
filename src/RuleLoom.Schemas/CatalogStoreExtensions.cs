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
    /// <returns>The scope's events with their new source, none of them added, changed or removed.</returns>
    /// <exception cref="InvalidOperationException">The store has no events in <paramref name="scope"/>, not even removed
    /// ones.</exception>
    public static async ValueTask<ScopeReplacement> ReassignScopeAsync(this ICatalogStore store, string scope, string newSource,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(newSource);

        var stored = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        var events = stored.Events.Where(e => string.Equals(e.Scope, scope, StringComparison.OrdinalIgnoreCase)).ToList();

        // ApplyTo ignores the snapshot's time, events and spelling of the scope. A store that doesn't get the marker
        // publishes them, so they're what is stored: another spelling would change the schemas' content.
        var snapshot = CatalogScopeSnapshot.ForNewOwner(events.FirstOrDefault()?.Scope ?? scope, newSource, DateTimeOffset.UtcNow,
            events.Where(e => e.RemovedAt is null));
        var replacement = await store.ReplaceScopeAsync(snapshot, reassignOwner: true, cancellationToken).ConfigureAwait(false);

        // Checked on the result, so a scope first published after the load counts.
        return replacement.Events.Count > 0
            ? replacement
            : throw new InvalidOperationException($"Scope '{scope}' can't be handed over to '{newSource}': the catalog store has no events in it.");
    }
}
