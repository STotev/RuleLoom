using System.Text.Json.Nodes;

namespace RuleLoom.Schemas.Tests;

/// <summary>
/// Test data: what an imaginary orders service publishes on three days, for the tests of snapshots and stores.
/// </summary>
internal static class ScopeTestData
{
    public static readonly DateTimeOffset Monday = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset Tuesday = Monday.AddDays(1);
    public static readonly DateTimeOffset Wednesday = Monday.AddDays(2);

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
