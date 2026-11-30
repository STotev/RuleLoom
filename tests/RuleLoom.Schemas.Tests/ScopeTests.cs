using System.Text.Json;
using System.Text.Json.Nodes;

namespace RuleLoom.Schemas.Tests;

public class ScopeTests
{
    [Theory]
    [InlineData("orders", "OrderPlaced", "ORDERS", "orderplaced", true)]
    [InlineData(null, "OrderPlaced", "", "OrderPlaced", true)]   // an empty scope is no scope
    [InlineData("orders", "OrderPlaced", null, "OrderPlaced", false)]
    [InlineData("orders", "OrderPlaced", "billing", "OrderPlaced", false)]
    public void EventKey_EqualsByScopeAndTypeIgnoringCase(string? scope, string type, string? otherScope, string otherType, bool equal)
    {
        var key = new EventKey(scope, type);
        var other = new EventKey(otherScope, otherType);

        Assert.Equal(equal, key.Equals(other));
        if (equal)
            Assert.Equal(key.GetHashCode(), other.GetHashCode());
    }

    [Theory]
    [InlineData(null, "OrderPlaced")]
    [InlineData("orders", "orders/OrderPlaced")]
    public void EventKey_ToString_NamesTheScopeWhenThereIsOne(string? scope, string expected)
    {
        Assert.Equal(expected, new EventKey(scope, "OrderPlaced").ToString());
    }

    [Fact]
    public void WithScope_WritesTheScopeKeyword_AndLeavesTheOriginalAlone()
    {
        var schema = new OrderPlacedSchema().Build();

        var scoped = schema.WithScope("orders");

        Assert.Equal(("orders", (string?)null), (scoped.Scope, schema.Scope));
        Assert.Equal("orders", (string?)JsonNode.Parse(scoped.ToJson())!["x-ruleloom-scope"]);
        Assert.Equal(new EventKey("orders", "OrderPlaced"), EventSchemaDefinition.Parse(scoped.ToJson()).Key);
        Assert.Null(scoped.WithScope(null).Scope);
    }

    [Fact]
    public void Parse_EmptyScope_Throws()
    {
        Assert.Throws<JsonException>(() => EventSchemaDefinition.Parse("""{ "x-ruleloom-event": "OrderPlaced", "x-ruleloom-scope": "" }"""));
    }

    [Fact]
    public void SchemaCollection_UseScope_PutsEveryEventInIt()
    {
        var document = new SchemaCollection().UseScope("orders").Add<OrderPlacedSchema>().Build();

        Assert.Equal("orders", Assert.Single(document.Events).Scope);
    }

    [Fact]
    public void CatalogDocument_SameEventTypeInTwoScopes_IsAllowed_TwiceInOneScopeIsNot()
    {
        var orders = new OrderPlacedSchema().Build().WithScope("orders");
        var billing = new OrderPlacedSchema().Build().WithScope("billing");

        Assert.Equal(2, new CatalogDocument { Events = [orders, billing] }.Events.Count);
        Assert.Throws<InvalidOperationException>(() => new CatalogDocument { Events = [orders, new OrderPlacedSchema().Build().WithScope("Orders")] });
    }

    [Fact]
    public void CatalogDocument_ProblemScope_RoundTrips()
    {
        var document = new CatalogDocument { Problems = [new CatalogProblem(CatalogEntryKind.Event, "OrderPlaced", "Broken.", "orders")] };

        Assert.Equal(document.Problems, CatalogDocument.Parse(document.ToJson()).Problems);
    }

    [Fact]
    public async Task InMemoryStore_KeepsEventsOfTwoScopesApart()
    {
        var store = new InMemoryCatalogStore();
        var orders = new OrderPlacedSchema().Build().WithScope("orders");
        var billing = new OrderPlacedSchema().Build().WithScope("billing");

        await store.SaveAsync(new CatalogDocument { Events = [orders] }, TestContext.Current.CancellationToken);
        await store.SaveAsync(new CatalogDocument { Events = [billing] }, TestContext.Current.CancellationToken);

        var loaded = await store.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["orders", "billing"], loaded.Events.Select(e => e.Scope));
    }
}
