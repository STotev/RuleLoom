namespace RuleLoom.Schemas;

/// <summary>
/// Where a catalog is kept between runs (in memory, a database, ...). A catalog is built from code plus what its store
/// holds: the store can add event and context schemas that no code defines, but code always wins over stored entries of
/// the same name. The store is read when the catalog is built, and what code defines is saved to it. Producers publish
/// their scope's events with <see cref="ReplaceScopeAsync"/>. Running apps read the store again when its version changes
/// (<see cref="GetVersionAsync"/>).
/// </summary>
public interface ICatalogStore
{
    /// <summary>
    /// Loads everything stored; an empty document when nothing is.
    /// </summary>
    ValueTask<CatalogDocument> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves <paramref name="document"/>'s entries: each event (by scope and type), context, operator and action replaces
    /// the stored entry of the same kind and name (ignoring case) or is added. Nothing is deleted or marked removed, and
    /// problems aren't stored (they're found again by every build).
    /// </summary>
    ValueTask SaveAsync(CatalogDocument document, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the events of <paramref name="snapshot"/>'s scope with it, atomically, as
    /// <see cref="CatalogScopeSnapshot.ApplyTo"/> works out: new and changed events are stored, events missing from the
    /// snapshot are marked removed (never deleted), and a scope owned by another source is rejected unless
    /// <paramref name="reassignOwner"/> is true.
    /// </summary>
    /// <remarks>
    /// Call <see cref="CatalogScopeSnapshot.ApplyTo"/> on the given <paramref name="snapshot"/>, not on a copy built from
    /// its properties, and store every event in <see cref="ScopeReplacement.Events"/>, even when nothing was added,
    /// changed or removed: <see cref="CatalogStoreExtensions.ReassignScopeAsync"/> changes only the events' source.
    /// </remarks>
    /// <returns>What changed.</returns>
    /// <exception cref="ScopeOwnershipException">The scope belongs to another source and <paramref name="reassignOwner"/>
    /// is false; nothing is changed.</exception>
    ValueTask<ScopeReplacement> ReplaceScopeAsync(CatalogScopeSnapshot snapshot, bool reassignOwner = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The version of what's stored, so running apps know when to load it again; <c>null</c>, the default, when the store
    /// doesn't support versions: its changes are then picked up only at startup.
    /// </summary>
    /// <remarks>
    /// <para>The version is an opaque string, compared ordinally and only for equality. A store that supports versions
    /// never returns <c>null</c>, not even when it's empty.</para>
    /// <para><b>It changes</b> with every <see cref="SaveAsync"/> or <see cref="ReplaceScopeAsync"/> that changes anything
    /// <see cref="LoadAsync"/> returns, including only a source, a publish time or a removal. Compare the entries
    /// themselves: <see cref="ScopeReplacement.Added"/>, <see cref="ScopeReplacement.Changed"/> and
    /// <see cref="ScopeReplacement.Removed"/> are all empty when a scope only gets another owner.</para>
    /// <para><b>It doesn't change</b> when a write stores what is already stored (the same
    /// <see cref="SchemaDefinition.ToJson"/>), or is rejected. Every app saves its entries when it starts, usually
    /// unchanged; a new version each time would make every running app load the store again.</para>
    /// <para><b>It never repeats</b>, even when the content returns to what it was: use a counter or a unique value, not a
    /// hash of the content.</para>
    /// <para><b>It changes atomically with the data</b>: a <see cref="LoadAsync"/> that starts after a version was read
    /// returns that version's content or newer. Don't read one of them from a replica that may lag behind.</para>
    /// <para>A store that wraps another one has to forward this method, or its changes aren't picked up.</para>
    /// </remarks>
    ValueTask<string?> GetVersionAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult<string?>(null);
}
