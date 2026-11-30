namespace RuleLoom.Schemas;

/// <summary>
/// A thread-safe <see cref="ICatalogStore"/> that keeps the catalog in memory, for tests, samples and apps that don't
/// keep it elsewhere.
/// </summary>
public sealed class InMemoryCatalogStore : ICatalogStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<EventKey, EventSchemaDefinition> _events = [];
    private readonly Dictionary<string, ContextSchemaDefinition> _contexts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CatalogOperator> _operators = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CatalogAction> _actions = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public ValueTask<CatalogDocument> LoadAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
            return ValueTask.FromResult(new CatalogDocument { Events = [.. _events.Values], Contexts = [.. _contexts.Values], Operators = [.. _operators.Values], Actions = [.. _actions.Values] });
    }

    /// <inheritdoc />
    public ValueTask SaveAsync(CatalogDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        lock (_lock)
        {
            Upsert(_events, document.Events, e => e.Key);
            Upsert(_contexts, document.Contexts, c => c.Name);
            Upsert(_operators, document.Operators, o => o.Name);
            Upsert(_actions, document.Actions, a => a.Name);
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<ScopeReplacement> ReplaceScopeAsync(CatalogScopeSnapshot snapshot, bool reassignOwner = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        lock (_lock)
        {
            var replacement = snapshot.ApplyTo(_events.Values, reassignOwner);
            Upsert(_events, replacement.Events, e => e.Key);
            return ValueTask.FromResult(replacement);
        }
    }

    // Replacing removes the old key first, so the stored name takes the new spelling.
    private static void Upsert<TKey, T>(Dictionary<TKey, T> entries, IEnumerable<T> items, Func<T, TKey> name) where TKey : notnull
    {
        foreach (var item in items)
        {
            entries.Remove(name(item));
            entries[name(item)] = item;
        }
    }
}
