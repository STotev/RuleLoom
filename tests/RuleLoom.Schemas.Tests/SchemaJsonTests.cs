using System.Text.Json;
using System.Text.Json.Nodes;

namespace RuleLoom.Schemas.Tests;

public class SchemaJsonTests
{
    private static readonly EventSchemaDefinition Order = new OrderPlacedSchema().Build();

    [Fact]
    public void ToJson_WritesAJsonSchemaWithRuleLoomKeywords()
    {
        var document = JsonNode.Parse(Order.ToJson())!.AsObject();

        Assert.Equal("https://json-schema.org/draft/2020-12/schema", (string?)document["$schema"]);
        Assert.Equal("OrderPlaced", (string?)document["x-ruleloom-event"]);
        Assert.Equal("Order placed", (string?)document["title"]);
        Assert.Equal("object", (string?)document["type"]);
        Assert.Equal("Order total", (string?)document["properties"]!["total"]!["title"]);
        Assert.Equal("date-time", (string?)document["properties"]!["placedAt"]!["format"]);
        Assert.Equal("customerId", (string?)document["x-ruleloom-contexts"]!["customer"]!["x-ruleloom-referenced-by"]);
        Assert.Equal("address.postcode", (string?)document["x-ruleloom-contexts"]!["shipping-zone"]!["x-ruleloom-referenced-by"]!["postcode"]);
    }

    [Fact]
    public void ToJson_RepeatedTypeInTheSubject_IsAReference()
    {
        Assert.Contains("\"$ref\": \"#\"", Order.ToJson());
    }

    [Fact]
    public void Parse_RoundTripsWithoutLoss()
    {
        var parsed = EventSchemaDefinition.Parse(Order.ToJson());

        Assert.Equal(Order.ToJson(), parsed.ToJson());
        Assert.Equal((Order.EventType, Order.Label, Order.Description), (parsed.EventType, parsed.Label, parsed.Description));
        Assert.Equal(Order.Fields, parsed.Fields);
        Assert.Equal(Order.Contexts, parsed.Contexts);
    }

    [Fact]
    public void ParseMany_ReadsACollection()
    {
        var json = new SchemaCollection().Add<OrderPlacedSchema>().Add<LineAddedSchema>().ToJson();

        var schemas = CatalogDocument.Parse(json).Events;

        Assert.Equal(["OrderPlaced", "LineAdded"], schemas.Select(s => s.EventType));
    }

    [Fact]
    public void Parse_UnknownKeywords_AreIgnored()
    {
        var schema = EventSchemaDefinition.Parse("""
            { "x-ruleloom-event": "Pinged", "$comment": "hi", "type": "object",
              "properties": { "at": { "type": "string", "format": "date-time", "examples": ["2026-01-01T00:00:00Z"] } } }
            """);

        Assert.Equal(("Pinged", (string?)null), (schema.EventType, schema.Label));
        Assert.Equal((FieldType.DateTime, (string?)null), (schema.Fields[0].Type, schema.Fields[0].Label));
    }

    [Theory]
    [InlineData("""{ "type": "object" }""")]
    [InlineData("""[]""")]
    [InlineData("""{ "x-ruleloom-event": "E", "properties": { "a": { "type": "date" } } }""")]
    [InlineData("""{ "x-ruleloom-event": "E", "x-ruleloom-contexts": [] }""")]
    [InlineData("""{ "x-ruleloom-event": "E", "x-ruleloom-contexts": { "c": { "x-ruleloom-referenced-by": 1 } } }""")]
    [InlineData("""{ "x-ruleloom-event": " " }""")]
    [InlineData("""{ "x-ruleloom-event": "E", "x-ruleloom-contexts": { "c": { "x-ruleloom-provider": "" } } }""")]
    [InlineData("""{ "x-ruleloom-event": "E", "x-ruleloom-contexts": { "customer": {}, "Customer": {} } }""")]
    public void Parse_InvalidDocument_Throws(string json)
    {
        Assert.ThrowsAny<JsonException>(() => EventSchemaDefinition.Parse(json));
    }

    // Written by hand, or sent by a producer: C# schemas only refer to an ancestor.
    [Fact]
    public void Parse_FieldsThatReferToOneTarget_AreDescribedByIt_WithoutItsFields()
    {
        var schema = EventSchemaDefinition.Parse("""
            { "x-ruleloom-event": "OrderPlaced", "$defs": {
                "status": { "enum": ["Placed", null, "Paid"], "title": "Status", "deprecated": true },
                "customer": { "type": ["object", "null"], "properties": { "tier": { "type": "string" } } },
                "amount": { "anyOf": [{ "type": "number" }, { "type": "integer" }] } },
              "required": ["status"],
              "properties": {
                "status": { "$ref": "#/$defs/status" }, "previousStatus": { "$ref": "#/$defs/status", "title": "Before", "type": "integer" },
                "customer": { "$ref": "#/$defs/customer" }, "buyer": { "$ref": "#/$defs/customer" },
                "total": { "$ref": "#/$defs/amount" }, "tax": { "$ref": "#/$defs/amount" } } }
            """);

        Assert.Equal<FieldDefinition>(
        [
            new() { Name = "status", Type = FieldType.Enum, IsNullable = true, IsRequired = true, EnumValues = ["Placed", "Paid"] },
            new() { Name = "previousStatus", Type = FieldType.Enum, IsNullable = true, Label = "Before", EnumValues = ["Placed", "Paid"] },
            new() { Name = "customer", Type = FieldType.Object, IsNullable = true },
            new() { Name = "buyer", Type = FieldType.Object, IsNullable = true },
            new() { Name = "total", Type = FieldType.Integer },
            new() { Name = "tax", Type = FieldType.Integer }
        ], schema.Fields);
        Assert.Same(schema.Fields[0].EnumValues, schema.Fields[1].EnumValues);   // a copy for each field could use up the memory
    }

    [Theory]
    [InlineData("""{ "$ref": "#/$defs/missing" }""", "'second' has a '$ref'")]
    [InlineData("""{ "$ref": "#/$defs/shape" }""", "'second' has an unknown type 'shape'")]
    public void Parse_ReferenceItCannotRead_NamesTheField(string second, string message)
    {
        var error = Assert.ThrowsAny<JsonException>(() => EventSchemaDefinition.Parse($$"""
            { "x-ruleloom-event": "OrderPlaced", "$defs": { "text": { "type": "string" }, "shape": { "type": "shape" } },
              "properties": { "first": { "$ref": "#/$defs/text" }, "second": {{second}}, "third": {{second}} } }
            """));

        Assert.Contains(message, error.Message);
    }

    // Each definition refers to the next one twice. Expanded, that would be 2^40 fields.
    [Fact]
    public void Parse_ReferencesInAChain_AreNotExpanded()
    {
        var definitions = Enumerable.Range(0, 40).Select(i => $$""" "d{{i}}": { "type": "object", "properties": { "a": { "$ref": "#/$defs/d{{i + 1}}" }, "b": { "$ref": "#/$defs/d{{i + 1}}" } } } """);

        var schema = EventSchemaDefinition.Parse($$"""
            { "x-ruleloom-event": "OrderPlaced", "$defs": { {{string.Join(",", definitions)}}, "d40": { "type": "string" } },
              "properties": { "a": { "$ref": "#/$defs/d0" }, "own": { "type": "object", "properties": { "b": { "$ref": "#/$defs/d0" } } } } }
            """);

        Assert.All([schema.Fields[0], Assert.Single(schema.Fields[1].Fields)], field =>
        {
            Assert.Equal(FieldType.Object, field.Type);
            Assert.Empty(field.Fields);
        });
    }
}
