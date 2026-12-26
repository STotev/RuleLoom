namespace RuleLoom.Schemas;

/// <summary>
/// Where a catalog is kept between runs (in memory, a database, ...). A catalog is built from code plus what its store
/// holds: the store can add event and context schemas that no code defines, but code always wins over stored entries of
/// the same name. The store is read when the catalog is built, and what code defines is saved to it. Producers publish
/// their scope's events with <see cref="ReplaceScopeAsync"/>. Running apps read the store again when its version changes
/// (<see cref="GetVersionAsync"/>).
/// </summary>
/// <remarks>
/// Implementations must honour cancellation in every method: a store that ignores its token blocks further refreshes until
/// its call returns, and delays the app's shutdown up to the host's timeout. Keep each schema's JSON as it's written, including the order of its
/// properties, which <see cref="EventSchemaDefinition.ContentHash"/> and <see cref="SchemaDefinition.ToJson"/> depend on.
/// </remarks>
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
    /// An opaque string, compared ordinally and only for equality; never <c>null</c> in a store that supports versions, even
    /// an empty one. The contract:
    /// <list type="bullet">
    /// <item>It changes with every write that changes anything <see cref="LoadAsync"/> returns, whoever makes the write,
    /// even when only a source, a publish time or a removal changes.</item>
    /// <item>It doesn't change when a write stores what is already stored (the same <see cref="SchemaDefinition.ToJson"/>)
    /// or is rejected. Every app saves its entries when it starts, usually unchanged.</item>
    /// <item>It never repeats, even when the content returns to what it was, and concurrent writes never produce the same
    /// one for different contents.</item>
    /// <item>It changes atomically with the data: a <see cref="LoadAsync"/> that starts after a version was read returns
    /// that version's content or newer.</item>
    /// </list>
    /// A store that wraps another one has to forward this method. The guide "Schemas and contexts" explains how to
    /// implement it in a database.
    /// </remarks>
    ValueTask<string?> GetVersionAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult<string?>(null);
}
