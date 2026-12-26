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

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{ "added": null, "changed": [], "removed": [], "removedWithoutDeprecation": [], "incompatibleChanges": [] }""")]
    [InlineData("""{ "added": [], "changed": [null], "removed": [], "removedWithoutDeprecation": [], "incompatibleChanges": [] }""")]
    [InlineData("""{ "added": [], "changed": [], "removed": [], "removedWithoutDeprecation": [], "incompatibleChanges": [{ "path": "total" }] }""")]
    public void Parse_AnythingElse_Throws(string json) => Assert.ThrowsAny<JsonException>(() => SchemaPublishResult.Parse(json));
}
