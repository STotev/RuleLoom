namespace RuleLoom.Schemas.Tests;

public class InMemoryCatalogStoreTests : CatalogStoreContract
{
    protected override ValueTask<ICatalogStore> CreateStoreAsync() => ValueTask.FromResult<ICatalogStore>(new InMemoryCatalogStore());

    [Fact]
    public async Task SaveAsync_EqualEntry_ReplacesTheStoredOne_AndKeepsItsPlace()
    {
        var store = new InMemoryCatalogStore();
        var ct = TestContext.Current.CancellationToken;
        var (order, line) = (new OrderPlacedSchema().Build(), new LineAddedSchema().Build());
        var again = EventSchemaDefinition.Parse(order.ToJson());

        await store.SaveAsync(new CatalogDocument { Events = [order] }, ct);
        await store.SaveAsync(new CatalogDocument { Events = [line, again] }, ct);

        Assert.Equal([again, line], (await store.LoadAsync(ct)).Events);
    }
}

public class CatalogStoreTests
{
    [Fact]
    public async Task GetVersionAsync_StoreWithoutVersions_IsNull()
    {
        ICatalogStore store = new StoreWithoutVersions();

        Assert.Null(await store.GetVersionAsync(TestContext.Current.CancellationToken));
    }

    // What makes checking names enough in SaveAsync: a document can't hold null entries.
    [Fact]
    public void Document_NullEntry_CannotBeCreated()
    {
        Assert.ThrowsAny<Exception>(() => new CatalogDocument { Events = [null!] });
        Assert.ThrowsAny<Exception>(() => new CatalogDocument { Contexts = [null!] });
        Assert.ThrowsAny<Exception>(() => new CatalogDocument { Operators = [null!] });
        Assert.ThrowsAny<Exception>(() => new CatalogDocument { Actions = [null!] });
    }

    // Implements only what ICatalogStore required in 0.9.
    private sealed class StoreWithoutVersions : ICatalogStore
    {
        public ValueTask<CatalogDocument> LoadAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask SaveAsync(CatalogDocument document, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ScopeReplacement> ReplaceScopeAsync(CatalogScopeSnapshot snapshot, bool reassignOwner = false,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
