namespace RuleLoom.Schemas.Tests;

/// <summary>
/// An in-memory store that another process writes to right after each load, and that records what is saved.
/// </summary>
internal sealed class InterleavedStore(InMemoryCatalogStore inner, Func<InMemoryCatalogStore, ValueTask> afterLoad) : ICatalogStore
{
    public List<CatalogDocument> Saved { get; } = [];

    public async ValueTask<CatalogDocument> LoadAsync(CancellationToken cancellationToken = default)
    {
        var document = await inner.LoadAsync(cancellationToken);
        await afterLoad(inner);
        return document;
    }

    public ValueTask SaveAsync(CatalogDocument document, CancellationToken cancellationToken = default)
    {
        Saved.Add(document);
        return inner.SaveAsync(document, cancellationToken);
    }

    public ValueTask<ScopeReplacement> ReplaceScopeAsync(CatalogScopeSnapshot snapshot, bool reassignOwner = false,
        CancellationToken cancellationToken = default) => inner.ReplaceScopeAsync(snapshot, reassignOwner, cancellationToken);
}
