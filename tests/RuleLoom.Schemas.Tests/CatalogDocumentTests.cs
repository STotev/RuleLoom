using System.Text.Json;
using System.Text.Json.Nodes;

namespace RuleLoom.Schemas.Tests;

public class CatalogDocumentTests
{
    [Fact]
    public void ToJson_Parse_RoundTripsEverySection()
    {
        var document = new CatalogDocument { Events = new SchemaCollection().Add<OrderPlacedSchema>().Build().Events, Contexts = [Contexts.Account(), Contexts.Watchers()], Operators = [new CatalogOperator("eq", "equals", "Equal values.", 2, 2), new CatalogOperator("and", null, null, 1, null)], Actions = [new CatalogAction("send-email", "Send email", null)], Problems = [new CatalogProblem(CatalogEntryKind.Event, "Shipped", "Broken."), new CatalogProblem(CatalogEntryKind.Context, "crm", "No provider.")], Variables = [new CatalogVariable("current", "Current state", "Now.", HasPreviousState: true)] };

        var json = document.ToJson();
        var parsed = CatalogDocument.Parse(json);

        Assert.Equal(["OrderPlaced"], parsed.Events.Select(e => e.EventType));
        Assert.Equal(["account", "watchers"], parsed.Contexts.Select(c => c.Name));
        Assert.Equal(document.Operators, parsed.Operators);
        Assert.Equal(document.Actions, parsed.Actions);
        Assert.Equal(document.Problems, parsed.Problems);
        Assert.Equal(document.Variables, parsed.Variables);
        Assert.Equal(json, parsed.ToJson());
    }

    [Fact]
    public void ToJson_Parse_RoundTripsAVariablesSchema()
    {
        var fields = new ParametersSchema<ParametersSchemaTests.EmailParameters>();
        var document = new CatalogDocument { Variables = [new CatalogVariable("event", "Event envelope", null, HasPreviousState: false, fields.Build())] };

        var json = document.ToJson();
        var parsed = Assert.Single(CatalogDocument.Parse(json).Variables);

        Assert.Equal(("event", false), (parsed.Name, parsed.HasPreviousState));
        Assert.Equal(["to", "subject", "cc", "priority"], parsed.Schema!.Fields.Select(f => f.Name));
        Assert.Equal(json, new CatalogDocument { Variables = [parsed] }.ToJson());
    }

    [Fact]
    public void ToJson_Parse_RoundTripsActionParameters()
    {
        var parameters = new ParametersSchema<ParametersSchemaTests.EmailParameters>();
        parameters.Parameter(p => p.To).Label("Recipient");
        var document = new CatalogDocument { Actions = [new CatalogAction("send-email", null, null, parameters.Build())] };

        var json = document.ToJson();
        var parsed = Assert.Single(CatalogDocument.Parse(json).Actions);

        Assert.Equal("Recipient", (string?)JsonNode.Parse(json)!["actions"]![0]!["parameters"]!["properties"]!["to"]!["title"]);
        Assert.Equal(["to", "subject", "cc", "priority"], parsed.Parameters!.Fields.Select(f => f.Name));
        Assert.Equal(json, new CatalogDocument { Actions = [parsed] }.ToJson());
    }

    [Fact]
    public void ToJson_WritesSectionsAndOmitsMissingValues()
    {
        var json = JsonNode.Parse(new CatalogDocument { Operators = [new CatalogOperator("and", null, null, 1, null)] }.ToJson())!;

        Assert.Equal(["formatVersion", "events", "contexts", "variables", "operators", "actions", "problems"], json.AsObject().Select(p => p.Key));
        Assert.Equal("""{"name":"and","minOperands":1}""", json["operators"]![0]!.ToJsonString());
    }

    [Fact]
    public void Parse_MissingSections_AreEmpty()
    {
        var parsed = CatalogDocument.Parse("""{ "actions": [ { "name": "notify" } ] }""");

        Assert.Empty(parsed.Events);
        Assert.Equal([new CatalogAction("notify", null, null)], parsed.Actions);
    }

    [Fact]
    public void Constructor_SameNameTwiceInAKind_Throws()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new CatalogDocument { Contexts = [Contexts.Account(), Contexts.Account()] });

        Assert.Contains("account", error.Message);
    }

    [Theory]
    [InlineData("""[]""")]
    [InlineData("""{ "events": {} }""")]
    [InlineData("""{ "events": [ { "type": "object" } ] }""")]
    [InlineData("""{ "contexts": [ { "x-ruleloom-context": "a" }, { "x-ruleloom-context": "A" } ] }""")]
    [InlineData("""{ "operators": [ { "label": "no name" } ] }""")]
    [InlineData("""{ "operators": [ { "name": "eq", "minOperands": "two" } ] }""")]
    [InlineData("""{ "problems": [ { "kind": "rule", "name": "x" } ] }""")]
    [InlineData("""{ "actions": [ { "name": "notify", "parameters": "to" } ] }""")]
    [InlineData("""{ "variables": [ { "name": "event", "schema": "envelope" } ] }""")]
    [InlineData("""{ "variables": [ { "name": "event", "previousState": "no" } ] }""")]
    [InlineData("""{ "variables": [ { "name": "current" }, { "name": "CURRENT" } ] }""")]
    public void Parse_InvalidDocuments_ThrowJsonException(string json)
    {
        Assert.Throws<JsonException>(() => CatalogDocument.Parse(json));
    }
}
