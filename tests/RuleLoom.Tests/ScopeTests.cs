using System.Text.Json.Nodes;
using RuleLoom.Abstractions;
using RuleLoom.Abstractions.Action;
using RuleLoom.Abstractions.Condition;
using RuleLoom.Abstractions.Rule;
using RuleLoom.Schemas;
using RuleLoom.Validation;
using static RuleLoom.Tests.Conditions;

namespace RuleLoom.Tests;

// Two services raise an OrderPlaced event: orders (with a Total) and billing (with an Amount).
public class ScopeTests
{
    private static readonly EventSchemaDefinition OrdersPlaced = Placed("Total", "customer").WithScope("orders");
    private static readonly EventSchemaDefinition BillingPlaced = Placed("Amount").WithScope("billing");

    [Fact]
    public void Catalog_SameEventTypeInTwoScopes_KeepsBoth()
    {
        var catalog = Catalog().Build();

        Assert.True(catalog.TryGetEvent(new EventKey("ORDERS", "orderplaced"), out var orders));
        Assert.True(catalog.TryGetEvent(new EventKey("billing", "OrderPlaced"), out var billing));
        Assert.False(catalog.TryGetEvent(new EventKey(null, "OrderPlaced"), out _));
        Assert.Equal(["Total"], orders.Fields.Select(f => f.Name));
        Assert.Equal(["Amount"], billing.Fields.Select(f => f.Name));
    }

    [Fact]
    public void Catalog_SameEventTwiceInOneScope_Fails()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new TestCatalog().Event(OrdersPlaced).Event(Placed("Total").WithScope("ORDERS")).Build());

        Assert.Contains("Event 'ORDERS/OrderPlaced' is registered more than once", error.Message);
    }

    [Fact]
    public void ToDocument_ForAScope_HasOnlyItsEvents()
    {
        var catalog = Catalog().Build();

        Assert.Equal(["orders"], catalog.ToDocument("Orders").Events.Select(e => e.Scope));
        Assert.Equal(2, catalog.ToDocument().Events.Count);
        Assert.Empty(catalog.ToDocument("shipping").Events);
        Assert.NotEmpty(catalog.ToDocument("orders").Operators);
    }

    [Fact]
    public async Task ExecuteAsync_RunsOnlyTheRulesOfTheEventsScope()
    {
        var engine = Catalog().Engine();
        RuleDefinition[] rules = [Rule("orders-rule", "orders"), Rule("billing-rule", "billing"), Rule("unscoped-rule", null)];

        var orders = await engine.ExecuteAsync(new RuleEvent("OrderPlaced", new { Total = 1 }) { Scope = "Orders" }, rules, TestContext.Current.CancellationToken);
        var unscoped = await engine.ExecuteAsync(new RuleEvent("OrderPlaced", new { Total = 1 }), rules, TestContext.Current.CancellationToken);

        Assert.Equal(["orders-rule"], orders.Rules.Select(r => r.RuleId));
        Assert.Equal(["unscoped-rule"], unscoped.Rules.Select(r => r.RuleId));
    }

    [Fact]
    public async Task ExecuteAsync_ContextProviders_GetTheEventsScope()
    {
        var customers = new FakeContextProvider(new { Tier = "gold" });
        var engine = Catalog(customers).Engine();
        var rule = Rule("gold", "orders", Op("eq", Path("@customer.Tier"), Value("gold")));

        var result = await engine.ExecuteAsync(new RuleEvent("OrderPlaced", new { Total = 1 }) { Scope = "orders" }, [rule],
            TestContext.Current.CancellationToken);

        Assert.Equal(RuleExecutionStatus.Matched, Assert.Single(result.Rules).Status);
        Assert.Equal(("orders", "OrderPlaced"), (Assert.Single(customers.Requests).Scope, customers.Requests[0].EventType));
    }

    [Fact]
    public async Task ExecuteScheduledAsync_FindsTheRuleInTheEventsScope()
    {
        var engine = Catalog().Engine();
        var scheduled = new ScheduledAction("r", 0, "log", DateTimeOffset.UnixEpoch, null);
        RuleDefinition[] rules = [Rule("r", "billing", schedule: true)];

        var result = await engine.ExecuteScheduledAsync(scheduled, new RuleEvent("OrderPlaced", new { Total = 1 }) { Scope = "orders" }, rules,
            TestContext.Current.CancellationToken);

        Assert.Equal((ActionExecutionStatus.Skipped, "Rule 'r' is no longer active."), (result.Status, result.Message));
    }

    [Theory]
    [InlineData("orders", "Total", null)]
    [InlineData("billing", "Amount", null)]
    [InlineData("billing", "Total", "'Total' is not a field of OrderPlaced.")]
    public void Validate_ChecksPathsAgainstTheRulesScope(string scope, string path, string? error)
    {
        var validator = new RuleValidator(Catalog().Build());

        var result = validator.Validate(Rule("r", scope, Op("eq", Path(path), Value(1))));

        Assert.Equal(error, result.Errors.SingleOrDefault()?.Message);
    }

    [Theory]
    [InlineData("shipping", "Event type 'OrderPlaced' isn't in scope 'shipping' of the catalog.")]
    [InlineData(null, "Event type 'OrderPlaced' isn't in the catalog.")]
    public void Validate_EventNotInTheRulesScope_IsAnError(string? scope, string message)
    {
        var validator = new RuleValidator(Catalog().Build());

        var error = Assert.Single(validator.Validate(Rule("r", scope)).Errors);

        Assert.Equal(("$.eventType", message), (error.Path, error.Message));
    }

    [Fact]
    public void Catalog_EventRemovedFromItsScope_IsAProblem_AndRulesOnItSayWhy()
    {
        var stored = new CatalogDocument { Events = [BillingPlaced.Published("billing-service", DateTimeOffset.UnixEpoch).Removed(new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero))] };
        var catalog = new TestCatalog().Action("log", new NoOpAction()).Stored(stored).Build();

        Assert.False(catalog.TryGetEvent(new EventKey("billing", "OrderPlaced"), out _));
        var problem = Assert.Single(catalog.Problems);
        Assert.Equal((CatalogEntryKind.Event, "billing", "Event 'billing/OrderPlaced' was removed by 'billing-service' on 2026-11-30."),
            (problem.Kind, problem.Scope, problem.Message));
        Assert.Equal(problem.Message, Assert.Single(new RuleValidator(catalog).Validate(Rule("r", "billing")).Errors).Message);
    }

    [Fact]
    public async Task Catalog_IncompatibleChanges_AreInformationalProblems()
    {
        var ct = TestContext.Current.CancellationToken;
        var catalog = new TestCatalog().Action("log", new NoOpAction()).Stored(await RemovedAndRetypedAsync(ct));
        var built = catalog.Build();

        Assert.Equal(
        [
            new CatalogProblem(CatalogEntryKind.Event, "OrderPlaced",
                "Field 'Total' of event 'orders/OrderPlaced' was removed by 'orders-service' on 2026-12-02. Change the rules that use it, or publish it as Number again.", "orders"),
            new CatalogProblem(CatalogEntryKind.Event, "OrderPlaced",
                "Field 'Count' of event 'orders/OrderPlaced' was changed from Integer to String by 'orders-service' on 2026-12-02. Change the rules that use it, or publish it as Integer again.", "orders")
        ], built.Problems);
        Assert.Equal(built.Problems, CatalogDocument.Parse(built.ToDocument("orders").ToJson()).Problems);
        Assert.Empty(built.ToDocument("billing").Problems);
        Assert.Equal(built.Problems.Count, built.Events.Sum(e => e.IncompatibleChanges.Count));   // how the guide tells them apart

        // Only the rule that uses the removed field is invalid; the others validate and run.
        var usesNote = Rule("note", "orders", Op("eq", Path("Note"), Value("gift")));
        var validator = new RuleValidator(built);
        Assert.Equal("'Total' is not a field of OrderPlaced.",
            Assert.Single(validator.Validate(Rule("total", "orders", Op("gte", Path("Total"), Value(100)))).Errors).Message);
        var validation = validator.Validate(usesNote);
        Assert.Empty(validation.Errors);
        Assert.Empty(validation.Warnings);

        var result = await catalog.Engine().ExecuteAsync(new RuleEvent("OrderPlaced", new { Count = "2", Note = "gift" }) { Scope = "orders" }, [usesNote], ct);
        Assert.Equal(RuleExecutionStatus.Matched, Assert.Single(result.Rules).Status);
        Assert.Equal(ActionExecutionStatus.Executed, Assert.Single(result.Rules[0].ActionResults).Status);
    }

    [Fact]
    public async Task Catalog_IncompatibleChanges_OfRemovedAndCodeDefinedEvents_ArentProblems()
    {
        var stored = await RemovedAndRetypedAsync(TestContext.Current.CancellationToken);
        var removed = new CatalogDocument { Events = [stored.Events[0].Removed(Day(3))] };

        Assert.Empty(new TestCatalog().Provider("customer", new FakeContextProvider(new { })).Event(OrdersPlaced).Stored(stored).Build().Problems);
        Assert.Contains("was removed by 'orders-service' on 2026-12-03", Assert.Single(new TestCatalog().Stored(removed).Build().Problems).Message);
    }

    // Rules on these fields may mean something else now, which only the catalog problem says.
    [Theory]
    [InlineData("""{ "type": "number" }""", """{ "type": "integer" }""", 100)]
    [InlineData("""{ "type": "string", "format": "date" }""", """{ "type": "string", "format": "date-time" }""", "2026-12-01")]
    [InlineData("""{ "type": "string", "format": "date-time" }""", """{ "type": "string", "format": "date" }""", "2026-12-01T12:00:00Z")]
    [InlineData("""{ "type": "number" }""", "true", 100)]
    public async Task Validate_FieldRetypedWithinWhatTheRuleAccepts_IsOnlyACatalogProblem(string before, string after, object value)
    {
        var stored = await RepublishedAsync($"\"Field\": {before}", $"\"Field\": {after}", TestContext.Current.CancellationToken);
        var catalog = new TestCatalog().Action("log", new NoOpAction()).Stored(stored).Build();

        var validation = new RuleValidator(catalog).Validate(Rule("r", "orders", Op("gte", Path("Field"), Value(value))));

        Assert.Contains("Field 'Field' of event 'orders/OrderPlaced' was changed from", Assert.Single(catalog.Problems).Message);
        Assert.Empty(validation.Errors);
        Assert.Empty(validation.Warnings);
    }

    // The orders service removed OrderPlaced's Total and made its Count text.
    private static Task<CatalogDocument> RemovedAndRetypedAsync(CancellationToken cancellationToken) => RepublishedAsync(
        """ "Total": { "type": "number" }, "Count": { "type": "integer" }, "Note": { "type": "string" } """,
        """ "Count": { "type": "string" }, "Note": { "type": "string" } """, cancellationToken);

    private static async Task<CatalogDocument> RepublishedAsync(string before, string after, CancellationToken cancellationToken)
    {
        var store = new InMemoryCatalogStore();
        await PublishAsync(1, before);
        await PublishAsync(2, after);
        return await store.LoadAsync(cancellationToken);

        async Task PublishAsync(int day, string fields) => await store.ReplaceScopeAsync(new CatalogScopeSnapshot("orders", "orders-service", Day(day),
            [EventSchemaDefinition.Parse($$"""{ "x-ruleloom-event": "OrderPlaced", "type": "object", "properties": { {{fields}} } }""")]), cancellationToken: cancellationToken);
    }

    private static DateTimeOffset Day(int day) => new(2026, 12, day, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CatalogBuilder_UseScope_PutsCodeDefinedEventsInIt()
    {
        var catalog = new CatalogBuilder().UseScope("orders").AddEvent<OrderPlacedSchema>().Build();

        Assert.Equal(new EventKey("orders", "OrderPlaced"), Assert.Single(catalog.Events).Key);
    }

    [Fact]
    public void ParseRule_Scope_IsRead()
    {
        var rule = RuleJsonParser.Parse("""{ "id": "r", "name": "R", "eventType": "OrderPlaced", "scope": "orders", "condition": { "operator": "and" } }""");

        Assert.Equal("orders", rule.Scope);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"  \"")]
    [InlineData("5")]
    public void ParseRule_EmptyOrNonTextScope_IsAnError(string scope)
    {
        var json = $$"""{ "id": "r", "name": "R", "eventType": "OrderPlaced", "scope": {{scope}}, "condition": { "operator": "and" } }""";

        Assert.Equal("$.scope", Assert.Throws<RuleParseException>(() => RuleJsonParser.Parse(json)).Path);
    }

    [Fact]
    public async Task ExecuteAsync_ContextProviders_GetTheEventsTenant()
    {
        var customers = new FakeContextProvider(new { Tier = "gold" });
        var rule = Rule("gold", "orders", Op("eq", Path("@customer.Tier"), Value("gold")));

        await Catalog(customers).Engine().ExecuteAsync(new RuleEvent("OrderPlaced", new { Total = 1 }) { Scope = "orders", Tenant = "acme" }, [rule],
            TestContext.Current.CancellationToken);

        Assert.Equal("acme", Assert.Single(customers.Requests).Tenant);
    }

    [Fact]
    public void RuleEvent_Tenant_RoundTripsThroughJson_AndIsAnEventPath()
    {
        var placed = new RuleEvent("OrderPlaced", new { Total = 1 }) { Tenant = "acme" };

        Assert.Equal("acme", RuleEvent.Parse(placed.ToJson()).Tenant);
        Assert.DoesNotContain("tenant", new RuleEvent("OrderPlaced", new { }).ToJson());
        Assert.Equal("acme", new EvaluationContext(placed, Catalog().Build(), new TestCatalog()).Resolve("$event.Tenant"));
    }

    [Fact]
    public void RuleEvent_Scope_RoundTripsThroughJson()
    {
        var placed = new RuleEvent("OrderPlaced", new { Total = 1 }) { Scope = "orders" };

        Assert.Equal("orders", RuleEvent.Parse(placed.ToJson()).Scope);
        Assert.Null(RuleEvent.Parse(new RuleEvent("OrderPlaced", new { }).ToJson()).Scope);
        Assert.DoesNotContain("scope", new RuleEvent("OrderPlaced", new { }).ToJson());
    }

    private static TestCatalog Catalog(FakeContextProvider? customers = null) => new TestCatalog()
        .Action("log", new NoOpAction())
        .Provider("customer", customers ?? new FakeContextProvider(new { Tier = "gold" }))
        .Event(OrdersPlaced)
        .Event(BillingPlaced);

    private static RuleDefinition Rule(string id, string? scope, ConditionNode? condition = null, bool schedule = false) => new()
    {
        Id = id, Name = id, EventType = "OrderPlaced", Scope = scope, Condition = condition ?? Op("eq", Value(1), Value(1)),
        Actions = [new ActionDefinition
        {
            Action = "log",
            Schedule = schedule ? new() { Mode = Abstractions.Scheduling.ScheduleMode.Delay, Amount = 1, Unit = Abstractions.Scheduling.ScheduleUnit.Hours } : null
        }]
    };

    private static EventSchemaDefinition Placed(string field, params string[] contexts) => EventSchemaDefinition.Parse(new JsonObject
    {
        ["x-ruleloom-event"] = "OrderPlaced",
        ["type"] = "object",
        ["properties"] = new JsonObject { [field] = new JsonObject { ["type"] = "number" } },
        ["x-ruleloom-contexts"] = new JsonObject(contexts.Select(name => KeyValuePair.Create(name, (JsonNode?)new JsonObject())))
    }.ToJsonString());

    public sealed record Order(decimal Total);

    public sealed class OrderPlacedSchema : EventSchema<Order>
    {
        public OrderPlacedSchema() => Event("OrderPlaced");
    }
}
