using RuleLoom.Abstractions;
using RuleLoom.Abstractions.Action;
using RuleLoom.Abstractions.Condition;
using RuleLoom.Abstractions.Rule;
using RuleLoom.Schemas;
using RuleLoom.Validation;
using static RuleLoom.Tests.Conditions;

namespace RuleLoom.Tests;

public class RuleValidatorDeprecationTests
{
    private const string Total = "is deprecated; use 'grossTotal' instead. Excludes tax";

    // A scheduled action's subject is loaded with the fields of the 'order' context.
    private static readonly Catalog Orders = new TestCatalog()
        .Action("notify", new NoOpAction())
        .Provider("order", new FakeContextProvider((object?)null), ContextSchemaDefinition.Parse("""
            { "x-ruleloom-context": "order", "type": "object", "properties": {
                "number": { "type": "string" }, "grossTotal": { "type": "number" },
                "total": { "type": "number", "deprecated": true, "x-ruleloom-deprecation-reason": "Not loaded for long" },
                "level": { "type": "string" }, "tier": { "type": "string", "deprecated": true, "x-ruleloom-replaced-by": "level" },
                "status": { "type": "string", "deprecated": true } } }
            """))
        .Event(EventSchemaDefinition.Parse("""
            { "x-ruleloom-event": "OrderPlaced", "type": "object",
              "properties": {
                "number": { "type": "string" }, "grossTotal": { "type": "number" }, "status": { "type": "string" },
                "total": { "type": "number", "deprecated": true, "x-ruleloom-deprecation-reason": "Excludes tax", "x-ruleloom-replaced-by": "grossTotal" },
                "placedAt": { "type": "string", "format": "date-time", "deprecated": true },
                "customer": { "type": "object", "deprecated": true, "x-ruleloom-replaced-by": "buyer", "properties": {
                  "email": { "type": "string" }, "tier": { "type": "string", "deprecated": true, "x-ruleloom-replaced-by": "buyer.level" } } },
                "attributes": { "type": "object", "deprecated": true } },
              "x-ruleloom-contexts": { "order": {} },
              "x-ruleloom-subject": { "x-ruleloom-identity": "number", "x-ruleloom-provider": "order" } }
            """))
        .Build();

    [Theory]
    [InlineData("total", $"Field 'total' of OrderPlaced {Total}")]
    [InlineData("$current.total", "Field 'total' of OrderPlaced is deprecated; use '$current.grossTotal' instead. Excludes tax")]
    [InlineData("$previous.Total", "Field 'Total' of OrderPlaced is deprecated; use '$previous.grossTotal' instead. Excludes tax")]
    [InlineData("customer", "Field 'customer' of OrderPlaced is deprecated; use 'buyer' instead.")]
    [InlineData("customer.email", "Field 'customer' of OrderPlaced is deprecated; use 'buyer' instead.")]
    [InlineData("customer.tier", "Field 'customer.tier' of OrderPlaced is deprecated; use 'buyer.level' instead.")]   // once, about the innermost
    [InlineData("attributes.colour", "Field 'attributes' of OrderPlaced is deprecated.")]                              // below an untyped object
    [InlineData("@order.status", "Field 'status' of '@order' is deprecated.")]
    [InlineData("@order.tier", "Field 'tier' of '@order' is deprecated; use '@order.level' instead.")]
    public void Validate_DeprecatedField_IsOneWarningAtThePath(string path, string message)
    {
        var result = Validate(Rule(Op("and", Op("eq", Path("number"), Value("SO-1")), Op("eq", Path(path), Value(null)))));

        Assert.True(result.IsValid);
        Assert.Equal(new RuleValidationError("$.condition.operands[1].operands[0].path", message), Assert.Single(result.Warnings));
    }

    [Fact]
    public void Validate_EveryUseInTheRule_IsAWarning()
    {
        var result = Validate("""
            { "id": "r", "name": "R", "eventType": "OrderPlaced",
              "condition": { "operator": "changed", "operands": [ { "path": "total" } ] },
              "actions": [ {
                "action": "notify",
                "condition": { "operator": "gt", "operands": [ { "path": "total" }, { "path": "$previous.total" } ] },
                "parameters": { "amount": { "$path": "total" }, "gross": { "$path": "grossTotal" } },
                "schedule": { "mode": "Delay", "amount": 1, "unit": "Hours", "referencePath": "placedAt" } } ] }
            """);

        Assert.Empty(result.Errors);
        Assert.Equal(
        [
            "$.condition.operands[0].path", "$.actions[0].condition.operands[0].path", "$.actions[0].condition.operands[1].path",
            "$.actions[0].parameters.amount.$path", "$.actions[0].schedule.referencePath"
        ], result.Warnings.Select(w => w.Path));
        Assert.All(result.Warnings.Take(4), w => Assert.EndsWith("Excludes tax", w.Message));   // the event's advice, not the loaded subject's
    }

    [Fact]
    public void Validate_DeprecatedOnlyInTheLoadedSubject_WarnsWhenTheActionIsScheduled()
    {
        const string scheduled = """, "schedule": { "mode": "Delay", "amount": 1, "unit": "Hours" }""";
        string Rule(string schedule) => $$"""
            { "id": "r", "name": "R", "eventType": "OrderPlaced", "condition": { "operator": "eq", "operands": [ { "path": "number" }, { "value": "SO-1" } ] },
              "actions": [ { "action": "notify", "parameters": { "status": { "$path": "status" } } {{schedule}} } ] }
            """;

        Assert.Equal(new RuleValidationError("$.actions[0].parameters.status.$path", "Field 'status' of the subject loaded by 'order' when the action runs is deprecated."),
            Assert.Single(Validate(Rule(scheduled)).Warnings));
        Assert.Empty(Validate(Rule("")).Warnings);
    }

    [Fact]
    public void Validate_NothingDeprecatedUsed_HasNoWarnings()
    {
        var result = Validate(Rule(Op("gte", Path("grossTotal"), Value(100))));

        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Validate_UnknownFieldOfADeprecatedObject_IsOnlyAnError()
    {
        var result = Validate(Rule(Op("eq", Path("customer.name"), Value("Ada"))));

        Assert.Equal("'name' is not a field of 'customer'.", Assert.Single(result.Errors).Message);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Validate_DeprecatedEvent_IsAWarningAtTheEventType()
    {
        var catalog = new TestCatalog()
            .Event(EventSchemaDefinition.Parse("""{ "x-ruleloom-event": "OrderPlaced", "x-ruleloom-scope": "orders", "deprecated": true, "x-ruleloom-deprecation-reason": "Use OrderConfirmed" }"""))
            .Event(EventSchemaDefinition.Parse("""{ "x-ruleloom-event": "OrderPlaced", "x-ruleloom-scope": "billing" }"""))
            .Build();

        var orders = new RuleValidator(catalog).Validate(Rule(Op("eq", Value(1), Value(1)), "orders"));
        var billing = new RuleValidator(catalog).Validate(Rule(Op("eq", Value(1), Value(1)), "billing"));

        Assert.True(orders.IsValid);
        Assert.Equal(new RuleValidationError("$.eventType", "Event 'orders/OrderPlaced' is deprecated. Use OrderConfirmed"), Assert.Single(orders.Warnings));
        Assert.Empty(billing.Warnings);
    }

    [Fact]
    public void Validate_DeprecatedActionParameters_AreWarnings()
    {
        var validator = new RuleValidator(new CatalogBuilder()
            .AddEvent<PlainOrderSchema>().AddAction<ReceiptAction, ReceiptDescriptor>("receipt").Build());
        RuleDefinition Receipt(params (string Name, object? Value)[] parameters) => Rule(Op("eq", Path("number"), Value("SO-1")), null,
            new ActionDefinition { Action = "receipt", Parameters = parameters.ToDictionary(p => p.Name, p => p.Value) });

        var result = validator.Validate(Receipt(("to", "a@example.com"), ("copy", new Dictionary<string, object?> { ["fax"] = "1" })));

        Assert.Empty(result.Errors);
        Assert.Equal(
        [
            new RuleValidationError("$.actions[0].parameters.to", "'to' is deprecated. Use recipient"),
            new RuleValidationError("$.actions[0].parameters.copy.fax", "'fax' is deprecated.")
        ], result.Warnings);
        Assert.Empty(validator.Validate(Receipt(("recipient", "a@example.com"))).Warnings);
    }

    [Fact]
    public async Task DeprecateMigrateRemove_WarnsFirst_ThenTheProblemNamesTheReplacement()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryCatalogStore();
        var old = Rule(Op("gte", Path("total"), Value(100)), "orders");
        var migrated = Rule(Op("gte", Path("grossTotal"), Value(100)), "orders");

        await PublishAsync(1, new OrderSchema(deprecate: false, remove: false));
        Assert.Empty(Validate(old, await CatalogAsync()).Warnings);

        await PublishAsync(2, new OrderSchema(deprecate: true, remove: false));
        var transition = await CatalogAsync();
        Assert.Empty(transition.Problems);
        Assert.True(Validate(old, transition).IsValid);
        Assert.Equal("Field 'total' of OrderPlaced is deprecated; use 'grossTotal' instead.", Assert.Single(Validate(old, transition).Warnings).Message);
        Assert.Empty(Validate(migrated, transition).Warnings);

        await PublishAsync(3, new OrderSchema(deprecate: false, remove: true));
        var final = await CatalogAsync();
        Assert.Equal("Field 'total' of event 'orders/OrderPlaced' was removed by 'orders-service' on 2026-12-03. " +
                     "Use 'grossTotal' instead in the rules that use it, or publish it as Number again.", Assert.Single(final.Problems).Message);
        Assert.Equal("'total' is not a field of OrderPlaced.", Assert.Single(Validate(old, final).Errors).Message);
        Assert.True(Validate(migrated, final).IsValid);
        Assert.Empty(Validate(migrated, final).Warnings);

        async Task PublishAsync(int day, OrderSchema schema) => await store.ReplaceScopeAsync(new CatalogScopeSnapshot("orders", "orders-service",
            new DateTimeOffset(2026, 12, day, 9, 0, 0, TimeSpan.Zero), [schema.Build()]), cancellationToken: ct);

        async Task<Catalog> CatalogAsync() => new TestCatalog().Stored(await store.LoadAsync(ct)).Build();
    }

    private static RuleValidationResult Validate(string json) => Validate(RuleJsonParser.Parse(json));

    private static RuleValidationResult Validate(RuleDefinition rule, Catalog? catalog = null) => new RuleValidator(catalog ?? Orders).Validate(rule);

    private static RuleDefinition Rule(OperatorCondition condition, string? scope = null, params ActionDefinition[] actions) =>
        new() { Id = "r", Name = "R", Scope = scope, EventType = "OrderPlaced", Condition = condition, Actions = [.. actions] };

    public sealed record Order(string Number, decimal Total, decimal GrossTotal);

    private sealed class PlainOrderSchema : EventSchema<Order>
    {
        public PlainOrderSchema() => Event("OrderPlaced");
    }

    private sealed class OrderSchema : EventSchema<Order>
    {
        public OrderSchema(bool deprecate, bool remove)
        {
            Event("OrderPlaced");
            if (deprecate)
                Field(o => o.GrossTotal, deprecates: o => o.Total);
            if (remove)
                Field(o => o.Total).Ignore();
        }
    }

    public sealed record Copy(string? Fax = null);

    public sealed record ReceiptParameters(string? To = null, string? Recipient = null, Copy? Copy = null);

    private sealed class ReceiptAction : IAction<ReceiptParameters>
    {
        public Task<ActionResult> ExecuteAsync(ReceiptParameters parameters, ActionDefinition action, EvaluationContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(ActionResult.Success());
    }

    private sealed class ReceiptDescriptor : ActionDescriptor<ReceiptAction, ReceiptParameters>
    {
        public ReceiptDescriptor()
        {
            Parameter(p => p.To).Deprecated("Use recipient");
            Parameter(p => p.Copy!.Fax).Deprecated();
        }
    }
}
