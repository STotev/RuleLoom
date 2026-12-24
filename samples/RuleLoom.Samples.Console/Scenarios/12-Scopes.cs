using RuleLoom.Abstractions;
using RuleLoom.Abstractions.Rule;
using RuleLoom.Actions;
using RuleLoom.Engine;
using RuleLoom.Schemas;
using RuleLoom.Validation;

namespace RuleLoom.Samples.Console.Scenarios;

/// <summary>
/// Two services raise an "OrderPlaced", with different fields. Each has a scope, so one engine keeps them apart: a rule
/// names the scope whose events it's for. The marketplace publishes its schemas to a catalog store; the shop's are in code.
/// </summary>
public static class Scopes
{
    private const string Rules = """
    [
      {
        "id": "big-order",
        "name": "Big order",
        "scope": "shop",
        "eventType": "OrderPlaced",
        "condition": { "operator": "gte", "operands": [{ "path": "Total" }, { "value": 500 }] },
        "actions": [{ "action": "console-log", "parameters": { "message": "Big order: add a gift" } }]
      },
      {
        "id": "high-commission",
        "name": "High commission",
        "scope": "marketplace",
        "eventType": "OrderPlaced",
        "condition": { "operator": "gte", "operands": [{ "path": "Commission" }, { "value": 50 }] },
        "actions": [{ "action": "console-log", "parameters": { "message": "High commission: tell the seller's account manager" } }]
      },
      {
        "id": "wrong-scope",
        "name": "Wrong scope",
        "scope": "marketplace",
        "eventType": "OrderPlaced",
        "condition": { "operator": "gte", "operands": [{ "path": "Total" }, { "value": 500 }] }
      }
    ]
    """;

    public static async Task RunAsync()
    {
        Show.Scenario(12, "Scopes", "Two services' OrderPlaced events on one engine, kept apart by scope.");
        Show.Json("Rules", Rules);

        Show.Step("The marketplace publishes all of its scope's event schemas (in its own process, without the engine)");
        var store = new InMemoryCatalogStore();
        var events = new SchemaCollection().UseScope("marketplace").Add<SellerOrderPlacedSchema>().Build().Events;
        var published = await store.ReplaceScopeAsync(
            new CatalogScopeSnapshot("marketplace", "marketplace-service", DateTimeOffset.UtcNow, events));
        Show.Note($"Added: {string.Join(", ", published.Added)}");

        Show.Step("The catalog: the shop's events from code, the marketplace's from the store");
        var catalog = await new CatalogBuilder()
            .UseScope("shop")
            .AddEvent<OrderPlacedSchema>()
            .AddAction<ConsoleLogAction>()
            .BuildAsync(store);
        Show.Note($"Events: {string.Join(", ", catalog.ToDocument().Events.Select(e => e.Key))}");

        Show.Step("Each rule is validated against its own scope's OrderPlaced");
        var validator = new RuleValidator(catalog);
        var rules = new List<RuleDefinition>();
        foreach (var rule in RuleJsonParser.ParseMany(Rules))
        {
            var validation = validator.Validate(rule);
            if (validation.IsValid)
                rules.Add(rule);
            foreach (var error in validation.Errors)
                Show.Note($"{rule.Name}: {error.Message}");
        }

        var engine = new RuleEngine(catalog);

        Show.Step("Ada places an order in the shop: only the shop's rule runs");
        var order = new Order("SO-1001", OrderStatus.AwaitingPayment, 640.50m, Customers.Ada);
        Show.Result(await engine.ExecuteAsync(new RuleEvent("OrderPlaced", order) { Scope = "shop" }, rules));

        Show.Step("The marketplace's OrderPlaced arrives as JSON: only the marketplace's rule runs");
        var received = RuleEvent.Parse("""
            { "eventType": "OrderPlaced", "scope": "marketplace", "current": { "number": "MP-77", "seller": "Tea House", "commission": 64.05 } }
            """);
        Show.Result(await engine.ExecuteAsync(received, rules));
    }
}

/// <summary>The marketplace's order: another service's type, with its own fields.</summary>
public sealed record SellerOrder(string Number, string Seller, decimal Commission);

/// <summary>The marketplace's "OrderPlaced".</summary>
public sealed class SellerOrderPlacedSchema : EventSchema<SellerOrder>
{
    public SellerOrderPlacedSchema() => Event("OrderPlaced").Label("Marketplace order placed");
}
