using System.Collections.Concurrent;
using RuleLoom.Abstractions.Context;

namespace RuleLoom.Samples.AspNetCore.Orders;

/// <summary>The shops' orders; a real app has a database. Each shop numbers its own, so two shops both have an SO-1001.</summary>
public sealed class OrderStore
{
    private readonly ConcurrentDictionary<(string Shop, string Number), Order> _orders = new();
    private readonly ConcurrentDictionary<string, int> _lastNumbers = new();

    public string NextNumber(string shop) => $"SO-{_lastNumbers.AddOrUpdate(shop, 1001, (_, last) => last + 1)}";

    public void Save(string shop, Order order) => _orders[(shop, order.Number)] = order;

    public Order? Find(string shop, string number) => _orders.GetValueOrDefault((shop, number));

    public IReadOnlyList<Order> All(string shop) =>
        _orders.Where(o => o.Key.Shop == shop).Select(o => o.Value).OrderByDescending(o => o.Number).ToList();
}

/// <summary>
/// Registered as "order": loads an order as it is now. Order events declare it as their subject's loader, so a
/// scheduled action is checked against the order when it's due, not as it was when it was scheduled.
/// The number alone doesn't name an order: the event's tenant says whose it is.
/// </summary>
public sealed class OrderProvider(OrderStore orders) : ContextProvider<Order>
{
    protected override ValueTask<Order?> LoadAsync(ContextRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(orders.Find(request.Tenant!, request.GetReference<string>()!));
}
