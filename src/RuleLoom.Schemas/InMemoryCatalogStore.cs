using System.Globalization;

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
    private long _version;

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

        // Checked first, so a document is stored completely or not at all. Schemas always have a name.
        if (document.Operators.Any(o => o.Name is null) || document.Actions.Any(a => a.Name is null))
            throw new ArgumentException("Every operator and action needs a name.", nameof(document));

        lock (_lock)
        {
            var changed = Upsert(_events, document.Events, e => e.Key, SameSchema);
            changed |= Upsert(_contexts, document.Contexts, c => c.Name, SameSchema);
            changed |= Upsert(_operators, document.Operators, o => o.Name, (stored, saved) => stored == saved);
            changed |= Upsert(_actions, document.Actions, a => a.Name, SameAction);

            if (changed)
                _version++;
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
            if (Upsert(_events, replacement.Events, e => e.Key, SameSchema))
                _version++;

            return ValueTask.FromResult(replacement);
        }
    }

    /// <inheritdoc />
    public ValueTask<string?> GetVersionAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
            return ValueTask.FromResult<string?>(_version.ToString(CultureInfo.InvariantCulture));
    }

    // Whether anything stored changed. Replacing removes the old key first, so the stored name takes the new spelling.
    private static bool Upsert<TKey, T>(Dictionary<TKey, T> entries, IEnumerable<T> items, Func<T, TKey> name, Func<T, T, bool> same)
        where TKey : notnull
    {
        var changed = false;

        foreach (var item in items)
        {
            changed |= !entries.Remove(name(item), out var stored) || !same(stored, item);
            entries[name(item)] = item;
        }

        return changed;
    }

    private static bool SameSchema(SchemaDefinition? stored, SchemaDefinition? saved) =>
        ReferenceEquals(stored, saved) || stored?.ToJson() == saved?.ToJson();

    // Parameters are compared by content: every process builds its own.
    private static bool SameAction(CatalogAction stored, CatalogAction saved) =>
        stored with { Parameters = null } == saved with { Parameters = null } && SameSchema(stored.Parameters, saved.Parameters);
}
