namespace RuleLoom.Schemas.Tests;

/// <summary>
/// One process's view of an in-memory store that another process writes to right after each load. Records what is saved
/// and how often it's loaded.
/// </summary>
internal sealed class InterleavedStore(InMemoryCatalogStore inner, Func<InMemoryCatalogStore, ValueTask>? afterLoad = null) : ICatalogStore
{
    public List<CatalogDocument> Saved { get; } = [];

    public int Loads { get; private set; }

    /// <summary>Runs before the version is read, e.g. to fail or to wait.</summary>
    public Func<CancellationToken, Task>? BeforeVersion { get; set; }

    public async ValueTask<CatalogDocument> LoadAsync(CancellationToken cancellationToken = default)
    {
        Loads++;
        var document = await inner.LoadAsync(cancellationToken);
        if (afterLoad is not null)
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

    public async ValueTask<string?> GetVersionAsync(CancellationToken cancellationToken = default)
    {
        if (BeforeVersion is not null)
            await BeforeVersion(cancellationToken);
        return await inner.GetVersionAsync(cancellationToken);
    }
}
