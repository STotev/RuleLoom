using System.Text.Json;
using System.Text.Json.Nodes;

namespace RuleLoom.Schemas.Tests;

public class SchemaPublishResultTests
{
    // As in the spec: producers and receivers of different versions exchange it.
    private const string Json = """
        { "added": ["OrderShipped"], "changed": ["OrderPlaced"], "removed": ["OrderDraftSaved", "OrderArchived"], "removedWithoutDeprecation": ["OrderArchived"],
          "incompatibleChanges": [
            { "eventType": "OrderPlaced", "path": "total", "from": "number", "replacedBy": "grossTotal", "source": "orders-service", "changedAt": "2026-12-26T09:00:00+00:00" },
            { "eventType": "OrderPlaced", "path": "dueOn", "from": "date", "to": "dateTime", "source": "orders-service", "changedAt": "2026-12-26T09:00:00+00:00" }] }
        """;

    [Fact]
    public void Json_RoundTrips()
    {
        var result = SchemaPublishResult.Parse(Json);

        Assert.Equal(["OrderArchived"], result.RemovedWithoutDeprecation);
        Assert.Equal([(FieldType.Number, null), (FieldType.Date, FieldType.DateTime)], result.IncompatibleChanges.Select(c => (c.From, c.To)));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Json), JsonNode.Parse(result.ToJson())), result.ToJson());
    }

    [Fact]
    public void Parse_AnswerOfANewerReceiver_SkipsTheChangesItCannotRead()
    {
        var result = SchemaPublishResult.Parse("""
            { "added": ["OrderShipped"], "changed": ["OrderPlaced"], "removed": [], "removedWithoutDeprecation": [], "renamed": [{ "to": "OrderSent" }],
              "incompatibleChanges": [
                { "eventType": "OrderPlaced", "path": "total", "from": "number", "to": "money", "source": "orders-service", "changedAt": "2026-12-26T09:00:00+00:00" },
                { "path": "total" }, null, "total", [],
                { "eventType": "OrderPlaced", "path": "dueOn", "from": "date", "severity": { "level": 2 }, "source": "orders-service", "changedAt": "2026-12-26T09:00:00+00:00" }] }
            """);

        Assert.Equal(["OrderShipped"], result.Added);
        Assert.Equal("dueOn", Assert.Single(result.IncompatibleChanges).Path);
    }

    // Escaped, every letter would take six bytes, and the names are repeated for every changed field.
    [Fact]
    public void ToJson_WritesOtherAlphabetsAsTheyAre() =>
        Assert.Contains("\"added\":[\"ПоръчкаПлатена\"]", new SchemaPublishResult
        {
            Added = ["ПоръчкаПлатена"], Changed = [], Removed = [], RemovedWithoutDeprecation = [], IncompatibleChanges = []
        }.ToJson());

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{ "added": null, "changed": [], "removed": [], "removedWithoutDeprecation": [], "incompatibleChanges": [] }""")]
    [InlineData("""{ "added": [], "changed": [null], "removed": [], "removedWithoutDeprecation": [], "incompatibleChanges": [] }""")]
    [InlineData("""{ "added": [], "changed": [], "removed": [], "removedWithoutDeprecation": [] }""")]
    [InlineData("""{ "added": [], "changed": [], "removed": [], "removedWithoutDeprecation": [], "incompatibleChanges": null }""")]
    [InlineData("""{ "added": [], "changed": [], "removed": [], "removedWithoutDeprecation": [], "incompatibleChanges": {} }""")]
    public void Parse_AnythingElse_Throws(string json) => Assert.ThrowsAny<JsonException>(() => SchemaPublishResult.Parse(json));
}
