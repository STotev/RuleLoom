using System.Text.Json;
using System.Text.Json.Nodes;

namespace RuleLoom.Schemas.Tests;

// The orders service publishes its scope; snapshots replace what the store keeps for it.
public class ScopeSnapshotTests
{
    private static readonly DateTimeOffset Monday = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Tuesday = Monday.AddDays(1);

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
    public void Document_WritesItsFormatVersion_AndRejectsNewerOnes()
    {
        Assert.Equal(CatalogDocument.FormatVersion, (int?)JsonNode.Parse(new CatalogDocument().ToJson())!["formatVersion"]);
        Assert.Empty(CatalogDocument.Parse("""{ "events": [] }""").Events);   // written before versions: version 1
        Assert.Throws<JsonException>(() => CatalogDocument.Parse("""{ "formatVersion": 2 }"""));
    }

    private static CatalogScopeSnapshot Snapshot(string source, DateTimeOffset at, params EventSchemaDefinition[] events) =>
        new("orders", source, at, events);

    private static EventSchemaDefinition Event(string type, string field = "Total") => EventSchemaDefinition.Parse(new JsonObject
    {
        ["x-ruleloom-event"] = type,
        ["type"] = "object",
        ["properties"] = new JsonObject { [field] = new JsonObject { ["type"] = "number" } }
    }.ToJsonString());
}
