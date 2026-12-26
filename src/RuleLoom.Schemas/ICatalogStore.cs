namespace RuleLoom.Schemas;

/// <summary>
/// Where a catalog is kept between runs (in memory, a database, ...). A catalog is built from code plus what its store
/// holds: the store can add event and context schemas that no code defines, but code always wins over stored entries of
/// the same name. The store is read when the catalog is built, and what code defines is saved to it. Producers publish
/// their scope's events with <see cref="ReplaceScopeAsync"/>.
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
}
