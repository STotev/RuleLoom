namespace RuleLoom.Schemas.Tests;

public class CatalogStoreTests
{
    private static readonly EventSchemaDefinition Order = new OrderPlacedSchema().Build();
    private static readonly EventSchemaDefinition Line = new LineAddedSchema().Build();

    [Fact]
    public async Task LoadAsync_NothingSaved_ReturnsAnEmptyDocument()
    {
        var document = await new InMemoryCatalogStore().LoadAsync(TestContext.Current.CancellationToken);

        Assert.Empty(document.Events);
        Assert.Empty(document.Contexts);
        Assert.Empty(document.Operators);
        Assert.Empty(document.Actions);
    }

    [Fact]
    public async Task SaveAsync_UpsertsEntriesByKindAndName_AndNeverDeletes()
    {
        var store = new InMemoryCatalogStore();
        var ct = TestContext.Current.CancellationToken;

        await store.SaveAsync(new CatalogDocument { Events = [Order], Contexts = [Contexts.Account()], Operators = [new CatalogOperator("eq", null, null, 2, 2)], Actions = [new CatalogAction("send-email", "Send email", null)] }, ct);
        await store.SaveAsync(new CatalogDocument { Events = [Line, EventSchemaDefinition.Parse(Order.ToJson())], Actions = [new CatalogAction("SEND-EMAIL", "Send an email", null)] }, ct);

        var document = await store.LoadAsync(ct);

        Assert.Equal(["OrderPlaced", "LineAdded"], document.Events.Select(e => e.EventType));
        Assert.NotSame(Order, document.Events[0]);
        Assert.Equal(["account"], document.Contexts.Select(c => c.Name));
        Assert.Equal(["eq"], document.Operators.Select(o => o.Name));
        Assert.Equal([new CatalogAction("SEND-EMAIL", "Send an email", null)], document.Actions);
    }

    [Fact]
    public async Task SaveAsync_DoesNotStoreProblems()
    {
        var store = new InMemoryCatalogStore();
        var ct = TestContext.Current.CancellationToken;

        await store.SaveAsync(new CatalogDocument { Problems = [new CatalogProblem(CatalogEntryKind.Context, "account", "No provider.")] }, ct);

        Assert.Empty((await store.LoadAsync(ct)).Problems);
    }

    [Fact]
    public async Task GetVersionAsync_StoreWithoutVersions_IsNull()
    {
        ICatalogStore store = new StoreWithoutVersions();

        Assert.Null(await store.GetVersionAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetVersionAsync_SameEntriesSavedAgain_DoesNotChange()
    {
        var store = new InMemoryCatalogStore();
        var ct = TestContext.Current.CancellationToken;
        var empty = await store.GetVersionAsync(ct);

        await store.SaveAsync(Document(), ct);
        var saved = await store.GetVersionAsync(ct);
        await store.SaveAsync(Document(), ct);                                          // what a restart does
        await store.SaveAsync(new CatalogDocument { Events = [Order] }, ct);            // a host that defines less
        await store.SaveAsync(new CatalogDocument { TimeZone = "Europe/Sofia" }, ct);   // not kept by this store

        Assert.NotNull(empty);
        Assert.NotEqual(empty, saved);
        Assert.Equal(saved, await store.GetVersionAsync(ct));

        // Built again each time, as every process does.
        static CatalogDocument Document() => new()
        {
            Events = [new OrderPlacedSchema().Build()],
            Contexts = [Contexts.Account()],
            Operators = [new CatalogOperator("eq", "equals", null, 2, 2)],
            Actions = [Action("number")]
        };
    }

    [Fact]
    public async Task GetVersionAsync_AnyEntryChanged_Changes()
    {
        var store = new InMemoryCatalogStore();
        var ct = TestContext.Current.CancellationToken;
        var versions = new List<string?> { await store.GetVersionAsync(ct) };

        CatalogDocument[] saves =
        [
            new() { Events = [Order] },
            new() { Events = [Order.Published("orders-service", DateTimeOffset.UnixEpoch)] },
            new() { Events = [Order] },   // back to what it was: still a new version
            new() { Contexts = [Contexts.Account()] },
            new() { Operators = [new CatalogOperator("eq", null, null, 2, 2)] },
            new() { Operators = [new CatalogOperator("eq", "equals", null, 2, 2)] },
            new() { Actions = [Action("number")] },
            new() { Actions = [Action("string")] },
            new() { Actions = [Action("string") with { Name = "SEND-EMAIL" }] }
        ];
        foreach (var document in saves)
        {
            await store.SaveAsync(document, ct);
            versions.Add(await store.GetVersionAsync(ct));
        }

        Assert.Distinct(versions);
    }

    [Fact]
    public async Task SaveAsync_EntryWithoutAName_StoresNothing()
    {
        var store = new InMemoryCatalogStore();
        var ct = TestContext.Current.CancellationToken;
        var version = await store.GetVersionAsync(ct);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.SaveAsync(new CatalogDocument { Events = [Order], Actions = [new CatalogAction(null!, null, null)] }, ct).AsTask());

        Assert.Empty((await store.LoadAsync(ct)).Events);
        Assert.Equal(version, await store.GetVersionAsync(ct));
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

    private static CatalogAction Action(string parameterType) => new("send-email", "Send email", null,
        ParametersSchemaDefinition.Parse($$"""{ "type": "object", "properties": { "to": { "type": "{{parameterType}}" } } }"""));

    // Implements only what ICatalogStore required in 0.9.
    private sealed class StoreWithoutVersions : ICatalogStore
    {
        public ValueTask<CatalogDocument> LoadAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask SaveAsync(CatalogDocument document, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ScopeReplacement> ReplaceScopeAsync(CatalogScopeSnapshot snapshot, bool reassignOwner = false,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
