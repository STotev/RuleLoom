using RuleLoom.Samples.AspNetCore.Customers;
using RuleLoom.Samples.AspNetCore.Rules;

namespace RuleLoom.Samples.AspNetCore.Demo;

/// <summary>What the demo page reads, per shop: the customers, the activity, the emails sent and the rules as loaded.</summary>
public static class DemoEndpoints
{
    public static void MapDemo(this IEndpointRouteBuilder app)
    {
        var demo = app.MapGroup("/demo");

        demo.MapGet("/customers", (string shop, CustomerDirectory customers) => customers.All(shop));
        demo.MapGet("/activity", (string shop, ActivityFeed activity) => activity.Latest(shop));
        demo.MapGet("/emails", (string shop, Outbox outbox) => outbox.All(shop));
        demo.MapGet("/rules", async (string shop, RuleStore rules, CancellationToken cancellationToken) =>
        {
            var loaded = await rules.LoadAsync(shop, cancellationToken);
            return new
            {
                valid = loaded.Valid.Select(r => new { r.Id, r.Name, r.EventType }),
                invalid = loaded.Invalid
            };
        });
    }
}
