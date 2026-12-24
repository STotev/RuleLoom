using RuleLoom.Abstractions.Context;
using RuleLoom.Schemas;

namespace RuleLoom.Samples.AspNetCore.Customers;

// The contexts order events declare: what a shop knows about a customer, loaded only when a rule or an action asks.
// Providers get the event's tenant with the request, so one shop's rules never see another's customers.

public sealed record CustomerProfile(string Name, string Email, string Tier, DateOnly MemberSince);

public sealed record PastOrder(string Number, decimal Total, DateOnly PlacedOn);

/// <summary>Describes <see cref="CustomerProfile"/> to rule authors; found next to the type by the catalog.</summary>
public sealed class CustomerProfileSchema : ContextSchema<CustomerProfile>
{
    public CustomerProfileSchema()
    {
        Label("Customer");
        Description("The customer's loyalty profile.");
        Field(c => c.Tier).Label("Loyalty tier").Description("bronze, silver or gold");
        Field(c => c.MemberSince).Label("Member since");
    }
}

/// <summary>
/// Each shop's customers; a real app has a database. At the Tea House, Ada is gold with three earlier orders and Bob is
/// bronze with none; the Book Nook knows only Ada, as a bronze customer.
/// </summary>
public sealed class CustomerDirectory
{
    private readonly Dictionary<string, CustomerProfile[]> _profiles = new()
    {
        ["tea-house"] =
        [
            new("Ada", "ada@example.com", "gold", new DateOnly(2021, 3, 14)),
            new("Bob", "bob@example.com", "bronze", new DateOnly(2026, 9, 1))
        ],
        ["book-nook"] = [new("Ada", "ada@example.com", "bronze", new DateOnly(2026, 11, 2))]
    };

    private readonly Dictionary<(string Shop, string Email), PastOrder[]> _orders = new()
    {
        [("tea-house", "ada@example.com")] =
        [
            new("SO-0871", 120.00m, new DateOnly(2026, 2, 3)),
            new("SO-0934", 89.90m, new DateOnly(2026, 6, 21)),
            new("SO-0988", 410.00m, new DateOnly(2026, 9, 30))
        ]
    };

    public IReadOnlyList<CustomerProfile> All(string shop) => _profiles.GetValueOrDefault(shop) ?? [];

    public CustomerProfile? FindProfile(string shop, string email) =>
        All(shop).FirstOrDefault(c => c.Email.Equals(email, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<PastOrder> FindOrders(string shop, string email) =>
        _orders.GetValueOrDefault((shop, email.ToLowerInvariant())) ?? [];
}

/// <summary>Registered as "customer": the profile of the customer an order refers to (by email), or <c>null</c> for a guest.</summary>
public sealed class CustomerProvider(CustomerDirectory customers) : ContextProvider<CustomerProfile>
{
    protected override ValueTask<CustomerProfile?> LoadAsync(ContextRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(customers.FindProfile(request.Tenant!, request.GetReference<string>()!));
}

/// <summary>Registered as "orderHistory": the customer's earlier orders.</summary>
public sealed class OrderHistoryProvider(CustomerDirectory customers) : CollectionContextProvider<PastOrder>
{
    protected override ValueTask<IReadOnlyList<PastOrder>> LoadAsync(ContextRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(customers.FindOrders(request.Tenant!, request.GetReference<string>()!));
}
