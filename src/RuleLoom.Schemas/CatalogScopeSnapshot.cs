namespace RuleLoom.Schemas;

/// <summary>
/// Everything one scope's producer publishes: all of the scope's events, at one time. Applied to a catalog store
/// (<see cref="ICatalogStore.ReplaceScopeAsync"/>), it replaces the scope's events: new and changed events are stored,
/// events missing from it are marked removed, and only the scope's owner (the source that published it before) may
/// replace it.
/// </summary>
public sealed class CatalogScopeSnapshot
{
    /// <summary>Creates a snapshot of <paramref name="scope"/>'s events, published by <paramref name="source"/>.</summary>
    /// <param name="scope">The scope (service or module) the events belong to.</param>
    /// <param name="source">Who publishes them, e.g. the producer service; the scope's owner.</param>
    /// <param name="publishedAt">When they're published.</param>
    /// <param name="events">All of the scope's events. Events without a scope are put in it.</param>
    /// <exception cref="ArgumentException">An event belongs to another scope, or an event type appears twice.</exception>
    public CatalogScopeSnapshot(string scope, string source, DateTimeOffset publishedAt, IEnumerable<EventSchemaDefinition> events)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(events);

        // Sets here and in ApplyTo: a scope published over HTTP can have many thousands of events.
        var list = new List<EventSchemaDefinition>();
        var eventTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var schema in events)
        {
            ArgumentNullException.ThrowIfNull(schema, nameof(events));

            if (schema.Scope is not null && !string.Equals(schema.Scope, scope, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Event '{schema.Key}' belongs to another scope than '{scope}'.", nameof(events));

            if (!eventTypes.Add(schema.EventType))
                throw new ArgumentException($"Event '{schema.EventType}' appears more than once in the snapshot.", nameof(events));

            list.Add(schema.WithScope(scope).Published(source, publishedAt));
        }

        (Scope, Source, PublishedAt, Events) = (scope, source, publishedAt, list);
    }

    /// <summary>
    /// A snapshot that only makes <paramref name="source"/> the scope's owner: <see cref="ApplyTo"/> keeps the events
    /// stored by then. <paramref name="events"/> are for stores that work from <see cref="Events"/> instead.
    /// </summary>
    internal static CatalogScopeSnapshot ForNewOwner(string scope, string source, DateTimeOffset at, IEnumerable<EventSchemaDefinition> events) =>
        new(scope, source, at, events) { ChangesOnlyOwner = true };

    private bool ChangesOnlyOwner { get; init; }

    /// <summary>The scope the events belong to.</summary>
    public string Scope { get; }

    /// <summary>Who publishes them: the scope's owner.</summary>
    public string Source { get; }

    /// <summary>When they're published.</summary>
    public DateTimeOffset PublishedAt { get; }

    /// <summary>The scope's events, in the scope and stamped with the source and publish time.</summary>
    public IReadOnlyList<EventSchemaDefinition> Events { get; }

    /// <summary>
    /// Works out the scope's events after this snapshot, given those stored for it now: a store applies the result
    /// atomically. An unchanged event (same <see cref="EventSchemaDefinition.ContentHash"/>) keeps its stored version and
    /// publish time; a new, changed or previously removed one is the snapshot's; a stored event missing from the snapshot
    /// is marked removed (once). Fields that a new version removes or retypes incompatibly are recorded on it
    /// (<see cref="EventSchemaDefinition.IncompatibleChanges"/>) and stay there until they're back. When the
    /// scope is taken over, all of its events get this snapshot's source, including removed ones. The snapshot of
    /// <see cref="CatalogStoreExtensions.ReassignScopeAsync"/> changes only that source: every stored event is returned
    /// with it, and none is added, changed or removed.
    /// </summary>
    /// <param name="stored">The events stored for <see cref="Scope"/> now, including removed ones.</param>
    /// <param name="reassignOwner">Whether this snapshot may take the scope over from another source.</param>
    /// <exception cref="ScopeOwnershipException">The scope belongs to another source (or to code, when stored events have
    /// none), and <paramref name="reassignOwner"/> is false.</exception>
    public ScopeReplacement ApplyTo(IEnumerable<EventSchemaDefinition> stored, bool reassignOwner = false)
    {
        ArgumentNullException.ThrowIfNull(stored);

        var current = stored.Where(e => string.Equals(e.Scope, Scope, StringComparison.OrdinalIgnoreCase)).ToList();

        if (!reassignOwner && current.FirstOrDefault(e => !string.Equals(e.Source, Source, StringComparison.OrdinalIgnoreCase)) is { } owned)
            throw new ScopeOwnershipException(Scope, owned.Source, Source);

        if (ChangesOnlyOwner)
            return new ScopeReplacement([.. current.Select(e => e.OwnedBy(Source))], [], [], []);

        var events = new List<EventSchemaDefinition>();
        List<string> added = [], changed = [], removed = [];
        var incompatible = new List<IncompatibleChange>();

        // The first one counts if a store returns an event twice.
        var currentByKey = new Dictionary<EventKey, EventSchemaDefinition>();
        foreach (var before in current)
            currentByKey.TryAdd(before.Key, before);

        foreach (var schema in Events)
        {
            var before = currentByKey.GetValueOrDefault(schema.Key);

            if (before is null || before.RemovedAt is not null)
                added.Add(schema.EventType);
            else if (before.ContentHash != schema.ContentHash)
                changed.Add(schema.EventType);

            // An event taken over from code has no publish time to keep.
            if (before is { RemovedAt: null, PublishedAt: not null } && before.ContentHash == schema.ContentHash)
            {
                events.Add(before.OwnedBy(Source));
            }
            else if (before is null)
            {
                events.Add(schema);
            }
            else
            {
                var (changes, changedNow) = SchemaChanges.Compare(before, schema);
                var after = schema.WithRecordedChanges(changes);
                incompatible.AddRange(after.IncompatibleChanges.Where(change => changedNow.Contains(change.Path)));
                events.Add(after);
            }
        }

        var published = Events.Select(e => e.Key).ToHashSet();

        foreach (var before in current.Where(e => !published.Contains(e.Key)))
        {
            if (before.RemovedAt is null)
                removed.Add(before.EventType);

            events.Add((before.RemovedAt is null ? before.Removed(PublishedAt) : before).OwnedBy(Source));
        }

        return new ScopeReplacement(events, added, changed, removed) { IncompatibleChanges = incompatible };
    }
}

/// <summary>
/// A scope's events after a <see cref="CatalogScopeSnapshot"/>, and what changed.
/// </summary>
/// <param name="Events">Every event the store keeps for the scope, removed ones included.</param>
/// <param name="Added">Event types that are new, or published again after being removed.</param>
/// <param name="Changed">Event types whose schema changed.</param>
/// <param name="Removed">Event types that are no longer published and were marked removed now.</param>
public sealed record ScopeReplacement(
    IReadOnlyList<EventSchemaDefinition> Events,
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Changed,
    IReadOnlyList<string> Removed)
{
    /// <summary>
    /// The fields this snapshot removed or gave another type, in ways that existing rules may not work with. Those of
    /// earlier publishes are on their event (<see cref="EventSchemaDefinition.IncompatibleChanges"/>).
    /// </summary>
    public IReadOnlyList<IncompatibleChange> IncompatibleChanges { get; init; } = [];
}

/// <summary>
/// A snapshot came from another source than the one that owns its scope.
/// </summary>
public sealed class ScopeOwnershipException(string scope, string? owner, string publisher) : InvalidOperationException(
    owner is null
        ? $"Scope '{scope}' holds events defined in code; '{publisher}' can't publish into it unless ownership is re-assigned explicitly."
        : $"Scope '{scope}' is published by '{owner}'; '{publisher}' can't replace it unless ownership is re-assigned explicitly.")
{
    /// <summary>The scope.</summary>
    public string Scope { get; } = scope;

    /// <summary>The source that owns it; <c>null</c> when its events were defined in code.</summary>
    public string? Owner { get; } = owner;

    /// <summary>The source that tried to replace it.</summary>
    public string Publisher { get; } = publisher;
}
