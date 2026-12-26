using System.Text.Json.Nodes;

namespace RuleLoom.Schemas.Tests;

/// <summary>
/// What the orders service publishes on a few days, for the tests of snapshots and of the stores that apply them.
/// </summary>
internal static class OrdersScope
{
    public static readonly DateTimeOffset Monday = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset Tuesday = Monday.AddDays(1);
    public static readonly DateTimeOffset Wednesday = Monday.AddDays(2);

    // What a transfer to the sales service left behind in 0.9: the removed event kept its old source.
    public static EventSchemaDefinition[] TwoOwners() =>
    [
        Event("OrderPlaced").WithScope("orders").Published("sales-service", Tuesday),
        Event("OrderDraftSaved").WithScope("orders").Published("orders-service", Monday).Removed(Tuesday)
    ];

    public static (string Type, string? Source, DateTimeOffset? PublishedAt, DateTimeOffset? RemovedAt) Publishing(EventSchemaDefinition schema) =>
        (schema.EventType, schema.Source, schema.PublishedAt, schema.RemovedAt);

    public static CatalogScopeSnapshot Snapshot(string source, DateTimeOffset at, params EventSchemaDefinition[] events) =>
        new("orders", source, at, events);

    public static EventSchemaDefinition Event(string type, string field = "Total") => EventSchemaDefinition.Parse(new JsonObject
    {
        ["x-ruleloom-event"] = type,
        ["type"] = "object",
        ["properties"] = new JsonObject { [field] = new JsonObject { ["type"] = "number" } }
    }.ToJsonString());
}
