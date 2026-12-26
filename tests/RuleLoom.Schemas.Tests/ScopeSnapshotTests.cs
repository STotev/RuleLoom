using System.Text.Json;
using System.Text.Json.Nodes;

namespace RuleLoom.Schemas.Tests;

// The orders service publishes its scope; snapshots replace what the store keeps for it.
public class ScopeSnapshotTests
{
    private static readonly DateTimeOffset Monday = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Tuesday = Monday.AddDays(1);
    private static readonly DateTimeOffset Wednesday = Monday.AddDays(2);

    [Fact]
    public void Published_Removed_WriteTheirKeywords_AndRoundTrip()
    {
        var schema = Event("OrderPlaced").Published("orders-service", Monday).Removed(Tuesday);

        var parsed = EventSchemaDefinition.Parse(schema.ToJson());

        Assert.Equal(("orders-service", Monday, Tuesday), (parsed.Source, parsed.PublishedAt, parsed.RemovedAt));
        Assert.Null(parsed.Published("orders-service", Tuesday).RemovedAt);
    }

    [Fact]
    public void ContentHash_IgnoresPublishing_ButNotTheContent()
    {
        var schema = Event("OrderPlaced");

        Assert.Equal(schema.ContentHash, schema.Published("orders-service", Monday).Removed(Tuesday).ContentHash);
        Assert.NotEqual(schema.ContentHash, Event("OrderPlaced", "GrandTotal").ContentHash);
    }

    [Fact]
    public void Parse_InvalidPublishTime_Throws()
    {
        Assert.Throws<JsonException>(() => EventSchemaDefinition.Parse("""{ "x-ruleloom-event": "E", "x-ruleloom-published-at": "monday" }"""));
    }

    [Fact]
    public void Snapshot_PutsEventsInItsScope_StampedWithTheSource()
    {
        var snapshot = Snapshot("orders-service", Monday, Event("OrderPlaced"));

        var schema = Assert.Single(snapshot.Events);
        Assert.Equal(("orders", "orders-service", (DateTimeOffset?)Monday), (schema.Scope, schema.Source, schema.PublishedAt));
    }

    [Fact]
    public void Snapshot_EventOfAnotherScopeOrTwice_Throws()
    {
        Assert.Throws<ArgumentException>(() => Snapshot("orders-service", Monday, Event("OrderPlaced").WithScope("billing")));
        Assert.Throws<ArgumentException>(() => Snapshot("orders-service", Monday, Event("OrderPlaced"), Event("orderplaced")));
    }

    [Fact]
    public void ApplyTo_FirstPublish_AddsEverything()
    {
        var replacement = Snapshot("orders-service", Monday, Event("OrderPlaced"), Event("OrderShipped")).ApplyTo([]);

        Assert.Equal(["OrderPlaced", "OrderShipped"], replacement.Added);
        Assert.Empty(replacement.Changed);
        Assert.Empty(replacement.Removed);
    }

    [Fact]
    public void ApplyTo_SameContentAgain_ChangesNothing_AndKeepsThePublishTime()
    {
        var stored = Snapshot("orders-service", Monday, Event("OrderPlaced")).ApplyTo([]).Events;

        var replacement = Snapshot("orders-service", Tuesday, Event("OrderPlaced")).ApplyTo(stored);

        Assert.Empty(replacement.Added);
        Assert.Empty(replacement.Changed);
        Assert.Empty(replacement.Removed);
        Assert.Equal(Monday, Assert.Single(replacement.Events).PublishedAt);
    }

    [Fact]
    public void ApplyTo_ChangedAndMissingEvents_AreChangedAndMarkedRemoved()
    {
        var stored = Snapshot("orders-service", Monday, Event("OrderPlaced"), Event("OrderDraftSaved")).ApplyTo([]).Events;

        var replacement = Snapshot("orders-service", Tuesday, Event("OrderPlaced", "GrandTotal")).ApplyTo(stored);

        Assert.Equal(["OrderPlaced"], replacement.Changed);
        Assert.Equal(["OrderDraftSaved"], replacement.Removed);
        Assert.Equal(Tuesday, replacement.Events.Single(e => e.EventType == "OrderDraftSaved").RemovedAt);
        Assert.Equal(Tuesday, replacement.Events.Single(e => e.EventType == "OrderPlaced").PublishedAt);
    }

    [Fact]
    public void ApplyTo_RemovedEvent_IsMarkedOnce_AndAddedWhenPublishedAgain()
    {
        var removed = Snapshot("orders-service", Tuesday).ApplyTo(Snapshot("orders-service", Monday, Event("OrderDraftSaved")).ApplyTo([]).Events).Events;

        var stillMissing = Snapshot("orders-service", Tuesday.AddDays(1)).ApplyTo(removed);
        var back = Snapshot("orders-service", Tuesday.AddDays(1), Event("OrderDraftSaved")).ApplyTo(removed);

        Assert.Empty(stillMissing.Removed);
        Assert.Equal(Tuesday, Assert.Single(stillMissing.Events).RemovedAt);
        Assert.Equal(["OrderDraftSaved"], back.Added);
        Assert.Null(Assert.Single(back.Events).RemovedAt);
    }

    [Fact]
    public void ApplyTo_ScopeOwnedByAnotherSource_IsRejected_UnlessReassigned()
    {
        var stored = Snapshot("orders-service", Monday, Event("OrderPlaced")).ApplyTo([]).Events;
        var intruder = Snapshot("billing-service", Tuesday, Event("OrderPlaced"));

        var error = Assert.Throws<ScopeOwnershipException>(() => intruder.ApplyTo(stored));
        var reassigned = intruder.ApplyTo(stored, reassignOwner: true);

        Assert.Equal(("orders", "orders-service", "billing-service"), (error.Scope, error.Owner, error.Publisher));
        Assert.Equal("billing-service", Assert.Single(reassigned.Events).Source);
    }

    [Fact]
    public void ApplyTo_Reassigned_RestampsRemovedEventsToo_AndKeepsTheirTimes()
    {
        var first = Snapshot("orders-service", Monday, Event("OrderPlaced"), Event("OrderDraftSaved"), Event("OrderShipped")).ApplyTo([]).Events;
        var stored = Snapshot("orders-service", Tuesday, Event("OrderPlaced"), Event("OrderShipped")).ApplyTo(first).Events;

        var transfer = Snapshot("sales-service", Wednesday, Event("OrderPlaced")).ApplyTo(stored, reassignOwner: true);

        Assert.Equal(
        [
            ("OrderPlaced", "sales-service", Monday, null),
            ("OrderShipped", "sales-service", Monday, Wednesday),
            ("OrderDraftSaved", "sales-service", Monday, Tuesday)
        ], transfer.Events.Select(Publishing));
        Assert.Equal(["OrderShipped"], transfer.Removed);
        Assert.Empty(transfer.Added);
        Assert.Empty(transfer.Changed);
    }

    [Fact]
    public async Task ReplaceScope_AfterATransfer_OnlyTheNewOwnerPublishes()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryCatalogStore();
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
    public void ApplyTo_ReassignedFromCode_IsPublishedNow()
    {
        var transfer = Snapshot("orders-service", Monday, Event("OrderPlaced")).ApplyTo([Event("OrderPlaced").WithScope("orders")], reassignOwner: true);

        Assert.Equal(("OrderPlaced", "orders-service", Monday, null), Publishing(Assert.Single(transfer.Events)));
        Assert.Empty(transfer.Changed);
    }

    [Fact]
    public async Task ReassignScope_ChangesOnlyTheOwner()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryCatalogStore();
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
    public async Task ReassignScope_PublishedBetweenLoadAndReplace_KeepsThePublish()
    {
        var ct = TestContext.Current.CancellationToken;
        var inner = new InMemoryCatalogStore();
        await inner.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced"), Event("OrderDraftSaved")), cancellationToken: ct);
        var latest = Snapshot("orders-service", Tuesday, Event("OrderPlaced", "GrandTotal"), Event("OrderShipped"));
        var store = new InterleavedStore(inner, async s => await s.ReplaceScopeAsync(latest, cancellationToken: ct));

        await store.ReassignScopeAsync("orders", "sales-service", ct);

        var events = (await inner.LoadAsync(ct)).Events.ToDictionary(e => e.EventType);
        Assert.All(events.Values, e => Assert.Equal("sales-service", e.Source));
        Assert.Equal(latest.Events[0].ContentHash, events["OrderPlaced"].ContentHash);
        Assert.Null(events["OrderShipped"].RemovedAt);
        Assert.Equal(Tuesday, events["OrderDraftSaved"].RemovedAt);
    }

    [Fact]
    public async Task ReassignScope_WithTwoOwners_LeavesOne()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryCatalogStore();
        await store.SaveAsync(new CatalogDocument { Events = TwoOwners() }, ct);

        await store.ReassignScopeAsync("orders", "sales-service", ct);

        await store.ReplaceScopeAsync(Snapshot("sales-service", Wednesday, Event("OrderPlaced")), cancellationToken: ct);
        Assert.All((await store.LoadAsync(ct)).Events, e => Assert.Equal("sales-service", e.Source));
    }

    [Fact]
    public async Task ReassignScope_DefinedInCode_CanBePublishedAfterwards()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryCatalogStore();
        await store.SaveAsync(new CatalogDocument { Events = [Event("OrderPlaced").WithScope("orders")] }, ct);

        var reassigned = await store.ReassignScopeAsync("orders", "orders-service", ct);
        var published = await store.ReplaceScopeAsync(Snapshot("orders-service", Tuesday, Event("OrderPlaced")), cancellationToken: ct);

        Assert.Equal(("OrderPlaced", "orders-service", null, null), Publishing(Assert.Single(reassigned.Events)));
        Assert.Equal(("OrderPlaced", "orders-service", Tuesday, null), Publishing(Assert.Single(published.Events)));
        Assert.Empty(published.Changed);
    }

    [Fact]
    public async Task ReassignScope_StoreThatCopiesTheSnapshot_RemovesAndChangesNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var inner = new InMemoryCatalogStore();
        await inner.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced"), Event("OrderDraftSaved")), cancellationToken: ct);
        await inner.ReplaceScopeAsync(Snapshot("orders-service", Tuesday, Event("OrderPlaced")), cancellationToken: ct);

        var replacement = await new CopyingStore(inner).ReassignScopeAsync("ORDERS", "sales-service", ct);

        Assert.Equal(
        [
            ("OrderPlaced", "sales-service", Monday, null),
            ("OrderDraftSaved", "sales-service", Monday, Tuesday)
        ], replacement.Events.Select(Publishing));
        Assert.Empty(replacement.Added.Concat(replacement.Changed).Concat(replacement.Removed));
    }

    [Fact]
    public async Task ReassignScope_UnknownScope_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryCatalogStore();
        await store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced")), cancellationToken: ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReassignScopeAsync("ordres", "sales-service", ct).AsTask());

        Assert.Contains("'ordres'", error.Message);
        Assert.Equal("orders-service", Assert.Single((await store.LoadAsync(ct)).Events).Source);
    }

    [Fact]
    public async Task ReassignScope_FirstPublishedAfterTheLoad_IsHandedOver()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InterleavedStore(new InMemoryCatalogStore(), async s =>
            await s.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced")), cancellationToken: ct));

        var replacement = await store.ReassignScopeAsync("orders", "sales-service", ct);

        Assert.Equal(("OrderPlaced", "sales-service", Monday, null), Publishing(Assert.Single(replacement.Events)));
    }

    [Fact]
    public void ApplyTo_ReassignedThereAndBack_BelongsToTheFirstOwnerAgain()
    {
        var first = Snapshot("orders-service", Monday, Event("OrderPlaced"), Event("OrderDraftSaved")).ApplyTo([]).Events;
        var away = Snapshot("sales-service", Tuesday, Event("OrderPlaced")).ApplyTo(first, reassignOwner: true).Events;

        var back = Snapshot("orders-service", Wednesday, Event("OrderPlaced")).ApplyTo(away, reassignOwner: true).Events;

        Assert.Equal(
        [
            ("OrderPlaced", "orders-service", Monday, null),
            ("OrderDraftSaved", "orders-service", Monday, Tuesday)
        ], back.Select(Publishing));
        Assert.Throws<ScopeOwnershipException>(() => Snapshot("sales-service", Wednesday, Event("OrderPlaced")).ApplyTo(back));
    }

    [Fact]
    public void ApplyTo_ReassignedWithTwoOwners_LeavesOne()
    {
        var repaired = Snapshot("sales-service", Wednesday, Event("OrderPlaced")).ApplyTo(TwoOwners(), reassignOwner: true).Events;

        Assert.All(repaired, e => Assert.Equal("sales-service", e.Source));
        Assert.Equal(2, Snapshot("sales-service", Wednesday, Event("OrderPlaced")).ApplyTo(repaired).Events.Count);
    }

    [Fact]
    public void ApplyTo_ReassignedWithARemovedEventPublishedAgain_AddsIt()
    {
        var transfer = Snapshot("sales-service", Wednesday, Event("OrderPlaced"), Event("OrderDraftSaved")).ApplyTo(TwoOwners(), reassignOwner: true);

        Assert.Equal(["OrderDraftSaved"], transfer.Added);
        Assert.Equal(("OrderDraftSaved", "sales-service", Wednesday, null), Publishing(transfer.Events.Single(e => e.EventType == "OrderDraftSaved")));
    }

    [Fact]
    public void ApplyTo_ScopeDefinedInCode_IsRejected()
    {
        var error = Assert.Throws<ScopeOwnershipException>(() => Snapshot("orders-service", Monday).ApplyTo([Event("OrderPlaced").WithScope("orders")]));

        Assert.Null(error.Owner);
        Assert.Contains("defined in code", error.Message);
    }

    [Fact]
    public void ApplyTo_IgnoresOtherScopes()
    {
        var replacement = Snapshot("orders-service", Monday).ApplyTo([Event("OrderPlaced").WithScope("billing").Published("billing-service", Monday)]);

        Assert.Empty(replacement.Events);
        Assert.Empty(replacement.Removed);
    }

    [Fact]
    public async Task InMemoryStore_ReplaceScope_KeepsRemovedEvents_AndOtherScopes()
    {
        var store = new InMemoryCatalogStore();
        await store.SaveAsync(new CatalogDocument { Events = [Event("OrderPlaced").WithScope("billing")] }, TestContext.Current.CancellationToken);
        await store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced"), Event("OrderDraftSaved")),
            cancellationToken: TestContext.Current.CancellationToken);

        var replacement = await store.ReplaceScopeAsync(Snapshot("orders-service", Tuesday, Event("OrderPlaced")),
            cancellationToken: TestContext.Current.CancellationToken);
        var loaded = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["OrderDraftSaved"], replacement.Removed);
        Assert.Equal(["billing/OrderPlaced", "orders/OrderPlaced", "orders/OrderDraftSaved"], loaded.Events.Select(e => e.Key.ToString()));
        Assert.NotNull(loaded.Events.Single(e => e.EventType == "OrderDraftSaved").RemovedAt);
    }

    [Fact]
    public async Task InMemoryStore_RejectedSnapshot_ChangesNothing()
    {
        var store = new InMemoryCatalogStore();
        await store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced")), cancellationToken: TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ScopeOwnershipException>(() =>
            store.ReplaceScopeAsync(Snapshot("billing-service", Tuesday), cancellationToken: TestContext.Current.CancellationToken).AsTask());

        var loaded = await store.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Null(Assert.Single(loaded.Events).RemovedAt);
    }

    [Fact]
    public async Task InMemoryStore_Version_ChangesOnlyWhenAReplacementChangesWhatIsStored()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryCatalogStore();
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

    [Fact]
    public void Document_WritesItsFormatVersion_AndRejectsNewerOnes()
    {
        Assert.Equal(CatalogDocument.FormatVersion, (int?)JsonNode.Parse(new CatalogDocument().ToJson())!["formatVersion"]);
        Assert.Empty(CatalogDocument.Parse("""{ "events": [] }""").Events);   // written before versions: version 1
        Assert.Throws<JsonException>(() => CatalogDocument.Parse("""{ "formatVersion": 2 }"""));
    }

    // What a transfer to the sales service left behind in 0.9: the removed event kept its old source.
    private static EventSchemaDefinition[] TwoOwners() =>
    [
        Event("OrderPlaced").WithScope("orders").Published("sales-service", Tuesday),
        Event("OrderDraftSaved").WithScope("orders").Published("orders-service", Monday).Removed(Tuesday)
    ];

    // Rebuilds the snapshot from its public properties, as a store in another process would.
    private sealed class CopyingStore(InMemoryCatalogStore inner) : ICatalogStore
    {
        public ValueTask<CatalogDocument> LoadAsync(CancellationToken cancellationToken = default) => inner.LoadAsync(cancellationToken);

        public ValueTask SaveAsync(CatalogDocument document, CancellationToken cancellationToken = default) => inner.SaveAsync(document, cancellationToken);

        public ValueTask<ScopeReplacement> ReplaceScopeAsync(CatalogScopeSnapshot snapshot, bool reassignOwner = false,
            CancellationToken cancellationToken = default) =>
            inner.ReplaceScopeAsync(new CatalogScopeSnapshot(snapshot.Scope, snapshot.Source, snapshot.PublishedAt, snapshot.Events), reassignOwner, cancellationToken);
    }

    private static (string Type, string? Source, DateTimeOffset? PublishedAt, DateTimeOffset? RemovedAt) Publishing(EventSchemaDefinition schema) =>
        (schema.EventType, schema.Source, schema.PublishedAt, schema.RemovedAt);

    private static CatalogScopeSnapshot Snapshot(string source, DateTimeOffset at, params EventSchemaDefinition[] events) =>
        new("orders", source, at, events);

    private static EventSchemaDefinition Event(string type, string field = "Total") => EventSchemaDefinition.Parse(new JsonObject
    {
        ["x-ruleloom-event"] = type,
        ["type"] = "object",
        ["properties"] = new JsonObject { [field] = new JsonObject { ["type"] = "number" } }
    }.ToJsonString());
}
