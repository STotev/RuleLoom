using RuleLoom.Abstractions;
using RuleLoom.Samples.AspNetCore.Customers;
using RuleLoom.Samples.AspNetCore.Rules;

namespace RuleLoom.Samples.AspNetCore.Orders;

/// <summary>What a customer sends to place an order. Payment is due a minute later by default, so a demo stays short.</summary>
public sealed record PlaceOrder(string CustomerEmail, decimal Total, int ItemCount = 1, int PaymentDueInSeconds = 60);

/// <summary>
/// A shop's own API, under <c>/shops/{shop}</c>. Each change saves the order and raises an event (the order before and after) to the rules,
/// in-process; the response is the order and what the rules did.
/// </summary>
public static class OrderEndpoints
{
    public static void MapOrders(this IEndpointRouteBuilder app)
    {
        var orders = app.MapGroup("/orders");

        orders.MapGet("/", (string shop, OrderStore store) => store.All(shop));

        orders.MapPost("/", async (string shop, PlaceOrder request, OrderStore store, CustomerDirectory customers, RuleRunner rules,
            TimeProvider time, CancellationToken cancellationToken) =>
        {
            var customer = new Customer(customers.FindProfile(shop, request.CustomerEmail)?.Name ?? "Guest", request.CustomerEmail);
            var order = new Order(store.NextNumber(shop), OrderStatus.AwaitingPayment, request.Total, request.ItemCount,
                time.GetUtcNow().AddSeconds(request.PaymentDueInSeconds), customer);
            store.Save(shop, order);

            return Results.Ok(await rules.RunAsync(shop, new RuleEvent("OrderPlaced", order), cancellationToken));
        });

        orders.MapPost("/{number}/pay", (string shop, string number, OrderStore store, RuleRunner rules, CancellationToken cancellationToken) =>
            UpdateAsync(shop, number, OrderStatus.Paid, store, rules, cancellationToken));

        orders.MapPost("/{number}/ship", (string shop, string number, OrderStore store, RuleRunner rules, CancellationToken cancellationToken) =>
            UpdateAsync(shop, number, OrderStatus.Shipped, store, rules, cancellationToken));
    }

    private static async Task<IResult> UpdateAsync(string shop, string number, OrderStatus status, OrderStore store, RuleRunner rules,
        CancellationToken cancellationToken)
    {
        if (store.Find(shop, number) is not { } before)
            return Results.NotFound(new { error = $"No order '{number}'." });

        var after = before with { Status = status };
        store.Save(shop, after);

        return Results.Ok(await rules.RunAsync(shop, new RuleEvent("OrderUpdated", after, before), cancellationToken));
    }
}
