namespace RuleLoom.Samples.AspNetCore.Shops;

/// <summary>
/// A shop on the platform: RuleLoom's tenant. Its id goes on every event (<c>RuleEvent.Tenant</c>), and its orders,
/// customers and rules are its own.
/// </summary>
public sealed record Shop(string Id, string Name)
{
    public static readonly IReadOnlyList<Shop> All = [new("tea-house", "Tea House"), new("book-nook", "Book Nook")];
}

public static class ShopEndpoints
{
    /// <summary>
    /// Maps <c>GET /shops</c> and returns the group <c>/shops/{shop}</c>, which answers 404 for an unknown shop. A real app
    /// takes the tenant from the signed-in user, never from what a caller can type.
    /// </summary>
    public static RouteGroupBuilder MapShops(this IEndpointRouteBuilder app)
    {
        app.MapGet("/shops", () => Shop.All);

        var group = app.MapGroup("/shops/{shop}");
        group.AddEndpointFilter(async (context, next) =>
        {
            var id = context.HttpContext.GetRouteValue("shop") as string;
            return Shop.All.Any(s => s.Id == id) ? await next(context) : Results.NotFound(new { error = $"No shop '{id}'." });
        });

        return group;
    }
}
