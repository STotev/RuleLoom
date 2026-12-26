using static RuleLoom.Schemas.Tests.OrdersScope;

namespace RuleLoom.Schemas.Tests;

/// <summary>
/// What every <see cref="ICatalogStore"/> with versions does. Derive a class for each store.
/// </summary>
public abstract class CatalogStoreContract
{
    private static readonly EventSchemaDefinition Order = new OrderPlacedSchema().Build();
    private static readonly EventSchemaDefinition Line = new LineAddedSchema().Build();

    /// <summary>An empty store.</summary>
    protected abstract ValueTask<ICatalogStore> CreateStoreAsync();

    [Fact]
    public async Task LoadAsync_NothingSaved_ReturnsAnEmptyDocument()
    {
        var document = await (await CreateStoreAsync()).LoadAsync(TestContext.Current.CancellationToken);

        Assert.Empty(document.Events);
        Assert.Empty(document.Contexts);
        Assert.Empty(document.Operators);
        Assert.Empty(document.Actions);
    }

    [Fact]
    public async Task SaveAsync_UpsertsEntriesByKindAndName_AndNeverDeletes()
    {
        var store = await CreateStoreAsync();
        var ct = TestContext.Current.CancellationToken;

        await store.SaveAsync(new CatalogDocument { Events = [Order], Contexts = [Contexts.Account()], Operators = [new CatalogOperator("eq", null, null, 2, 2)], Actions = [new CatalogAction("send-email", "Send email", null)] }, ct);
        await store.SaveAsync(new CatalogDocument { Events = [Line, EventSchemaDefinition.Parse(Order.ToJson())], Actions = [new CatalogAction("SEND-EMAIL", "Send an email", null)] }, ct);

        var document = await store.LoadAsync(ct);

        Assert.Equal(["LineAdded", "OrderPlaced"], document.Events.Select(e => e.EventType).Order());
        Assert.Equal(["account"], document.Contexts.Select(c => c.Name));
        Assert.Equal(["eq"], document.Operators.Select(o => o.Name));
        Assert.Equal([new CatalogAction("SEND-EMAIL", "Send an email", null)], document.Actions);
    }

    [Fact]
    public async Task SaveAsync_DoesNotStoreProblems()
    {
        var store = await CreateStoreAsync();
        var ct = TestContext.Current.CancellationToken;

        await store.SaveAsync(new CatalogDocument { Problems = [new CatalogProblem(CatalogEntryKind.Context, "account", "No provider.")] }, ct);

        Assert.Empty((await store.LoadAsync(ct)).Problems);
    }

    [Fact]
    public async Task GetVersionAsync_SameEntriesSavedAgain_DoesNotChange()
    {
        var store = await CreateStoreAsync();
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
        var store = await CreateStoreAsync();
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
        var store = await CreateStoreAsync();
        var ct = TestContext.Current.CancellationToken;
        var version = await store.GetVersionAsync(ct);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.SaveAsync(new CatalogDocument { Events = [Order], Actions = [new CatalogAction(null!, null, null)] }, ct).AsTask());

        Assert.Empty((await store.LoadAsync(ct)).Events);
        Assert.Equal(version, await store.GetVersionAsync(ct));
    }

    [Fact]
    public async Task ReplaceScope_AfterATransfer_OnlyTheNewOwnerPublishes()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await CreateStoreAsync();
        await store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced"), Event("OrderDraftSaved"), Event("OrderShipped")), cancellationToken: ct);
        await store.ReplaceScopeAsync(Snapshot("orders-service", Tuesday, Event("OrderPlaced"), Event("OrderShipped")), cancellationToken: ct);
        await store.ReplaceScopeAsync(Snapshot("sales-service", Wednesday, Event("OrderPlaced")), reassignOwner: true, ct);

        var published = await store.ReplaceScopeAsync(Snapshot("sales-service", Wednesday.AddDays(1), Event("OrderPlaced", "GrandTotal")), cancellationToken: ct);
        var error = await Assert.ThrowsAsync<ScopeOwnershipException>(() =>
            store.ReplaceScopeAsync(Snapshot("orders-service", Wednesday.AddDays(1), Event("OrderPlaced")), cancellationToken: ct).AsTask());

        Assert.Equal(["OrderPlaced"], published.Changed);
        Assert.Equal(("sales-service", "orders-service"), (error.Owner, error.Publisher));
    }

    [Fact]
    public async Task ReassignScope_ChangesOnlyTheOwner()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await CreateStoreAsync();
        await store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced"), Event("OrderDraftSaved")), cancellationToken: ct);
        await store.ReplaceScopeAsync(Snapshot("orders-service", Tuesday, Event("OrderPlaced")), cancellationToken: ct);
        await store.ReplaceScopeAsync(new CatalogScopeSnapshot("payments", "payments-service", Monday, [Event("PaymentTaken")]), cancellationToken: ct);
        var before = (await store.LoadAsync(ct)).Events.ToDictionary(e => e.Key);

        var replacement = await store.ReassignScopeAsync("ORDERS", "sales-service", ct);

        var after = (await store.LoadAsync(ct)).Events.ToDictionary(e => e.Key);
        Assert.Equal(3, after.Count);
        Assert.Equal(before[new("payments", "PaymentTaken")].ToJson(), after[new("payments", "PaymentTaken")].ToJson());
        Assert.Equal(("OrderPlaced", "sales-service", Monday, null), Publishing(after[new("orders", "OrderPlaced")]));
        Assert.Equal(("OrderDraftSaved", "sales-service", Monday, Tuesday), Publishing(after[new("orders", "OrderDraftSaved")]));
        Assert.All(after, e => Assert.Equal(before[e.Key].ContentHash, e.Value.ContentHash));
        Assert.Equal(2, replacement.Events.Count);
        Assert.Empty(replacement.Added.Concat(replacement.Changed).Concat(replacement.Removed));

        await store.ReplaceScopeAsync(Snapshot("sales-service", Wednesday, Event("OrderPlaced", "GrandTotal")), cancellationToken: ct);
        await Assert.ThrowsAsync<ScopeOwnershipException>(() =>
            store.ReplaceScopeAsync(Snapshot("orders-service", Wednesday, Event("OrderPlaced")), cancellationToken: ct).AsTask());
    }

    [Fact]
    public async Task ReassignScope_WithTwoOwners_LeavesOne()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await CreateStoreAsync();
        await store.SaveAsync(new CatalogDocument { Events = TwoOwners() }, ct);

        await store.ReassignScopeAsync("orders", "sales-service", ct);

        await store.ReplaceScopeAsync(Snapshot("sales-service", Wednesday, Event("OrderPlaced")), cancellationToken: ct);
        Assert.All((await store.LoadAsync(ct)).Events, e => Assert.Equal("sales-service", e.Source));
    }

    [Fact]
    public async Task ReassignScope_DefinedInCode_CanBePublishedAfterwards()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await CreateStoreAsync();
        await store.SaveAsync(new CatalogDocument { Events = [Event("OrderPlaced").WithScope("orders")] }, ct);

        var reassigned = await store.ReassignScopeAsync("orders", "orders-service", ct);
        var published = await store.ReplaceScopeAsync(Snapshot("orders-service", Tuesday, Event("OrderPlaced")), cancellationToken: ct);

        Assert.Equal(("OrderPlaced", "orders-service", null, null), Publishing(Assert.Single(reassigned.Events)));
        Assert.Equal(("OrderPlaced", "orders-service", Tuesday, null), Publishing(Assert.Single(published.Events)));
        Assert.Empty(published.Changed);
    }

    [Fact]
    public async Task ReassignScope_UnknownScope_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await CreateStoreAsync();
        await store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced")), cancellationToken: ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReassignScopeAsync("ordres", "sales-service", ct).AsTask());

        Assert.Contains("'ordres'", error.Message);
        Assert.Equal("orders-service", Assert.Single((await store.LoadAsync(ct)).Events).Source);
    }

    [Fact]
    public async Task ReplaceScope_KeepsRemovedEvents_AndOtherScopes()
    {
        var store = await CreateStoreAsync();
        await store.SaveAsync(new CatalogDocument { Events = [Event("OrderPlaced").WithScope("billing")] }, TestContext.Current.CancellationToken);
        await store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced"), Event("OrderDraftSaved")),
            cancellationToken: TestContext.Current.CancellationToken);

        var replacement = await store.ReplaceScopeAsync(Snapshot("orders-service", Tuesday, Event("OrderPlaced")),
            cancellationToken: TestContext.Current.CancellationToken);
        var loaded = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["OrderDraftSaved"], replacement.Removed);
        Assert.Equal(["billing/OrderPlaced", "orders/OrderDraftSaved", "orders/OrderPlaced"], loaded.Events.Select(e => e.Key.ToString()).Order());
        Assert.NotNull(loaded.Events.Single(e => e.EventType == "OrderDraftSaved").RemovedAt);
    }

    [Fact]
    public async Task ReplaceScope_RejectedSnapshot_ChangesNothing()
    {
        var store = await CreateStoreAsync();
        await store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced")), cancellationToken: TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ScopeOwnershipException>(() =>
            store.ReplaceScopeAsync(Snapshot("billing-service", Tuesday), cancellationToken: TestContext.Current.CancellationToken).AsTask());

        var loaded = await store.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Null(Assert.Single(loaded.Events).RemovedAt);
    }

    [Fact]
    public async Task GetVersionAsync_ChangesOnlyWhenAReplacementChangesWhatIsStored()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await CreateStoreAsync();
        async Task<bool> ChangesAsync(Func<Task> write)
        {
            var before = await store.GetVersionAsync(ct);
            await write();
            return before != await store.GetVersionAsync(ct);
        }
        Task Publish(DateTimeOffset at, params EventSchemaDefinition[] events) =>
            store.ReplaceScopeAsync(Snapshot("orders-service", at, events), cancellationToken: ct).AsTask();

        Assert.True(await ChangesAsync(() => Publish(Monday, Event("OrderPlaced"), Event("OrderDraftSaved"))));
        Assert.False(await ChangesAsync(() => Publish(Tuesday, Event("OrderPlaced"), Event("OrderDraftSaved"))));   // a retry
        Assert.True(await ChangesAsync(() => Publish(Tuesday, Event("OrderPlaced"))));                              // a removal
        Assert.False(await ChangesAsync(() => Publish(Wednesday, Event("OrderPlaced"))));                           // still removed
        Assert.True(await ChangesAsync(() => Publish(Wednesday, Event("OrderPlaced", "GrandTotal"))));
        Assert.False(await ChangesAsync(() => Assert.ThrowsAsync<ScopeOwnershipException>(() =>
            store.ReplaceScopeAsync(Snapshot("billing-service", Wednesday), cancellationToken: ct).AsTask())));
        // A transfer lists nothing as added, changed or removed, but the stored sources change.
        Assert.True(await ChangesAsync(() => store.ReassignScopeAsync("orders", "sales-service", ct).AsTask()));
        Assert.False(await ChangesAsync(() => store.ReassignScopeAsync("orders", "sales-service", ct).AsTask()));
    }

    private static CatalogAction Action(string parameterType) => new("send-email", "Send email", null,
        ParametersSchemaDefinition.Parse($$"""{ "type": "object", "properties": { "to": { "type": "{{parameterType}}" } } }"""));
}
