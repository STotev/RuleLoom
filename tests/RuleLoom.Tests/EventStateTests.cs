using System.Text.Json;
using System.Text.Json.Nodes;
using RuleLoom.Abstractions;
using RuleLoom.Abstractions.Action;
using RuleLoom.Abstractions.Rule;
using RuleLoom.Abstractions.Scheduling;
using RuleLoom.Schemas;
using RuleLoom.Validation;
using static RuleLoom.Tests.Conditions;

namespace RuleLoom.Tests;

public class EventStateTests
{
    private static readonly JsonSerializerOptions SnakeCase = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    [Fact]
    public void Capture_ObjectChangedAfterwards_KeepsBothStates()
    {
        var order = new Order();

        var before = EventState.Capture(order);
        Change(order, "Paid", "Rome", 2);
        var after = EventState.Capture(order);
        Change(order, "Shipped", "Oslo", 3);

        AssertJson("""{ "number": "SO-1", "status": "AwaitingPayment", "totalAmount": 640.5, "address": { "city": "Paris" }, "lines": [{ "quantity": 1 }], "notes": { "gift": "1" } }""", before);
        AssertJson("""{ "number": "SO-1", "status": "Paid", "totalAmount": 640.5, "address": { "city": "Rome" }, "lines": [{ "quantity": 2 }], "notes": { "gift": "2" } }""", after);
    }

    [Fact]
    public void Capture_JsonNodeChangedAfterwards_KeepsTheState()
    {
        var node = JsonNode.Parse("""{ "Address": { "City": "Paris" } }""")!;

        var captured = EventState.Capture(node);
        node["Address"]!["City"] = "Rome";

        AssertJson("""{ "Address": { "City": "Paris" } }""", captured);
    }

    [Fact]
    public void Capture_JsonDocumentDisposedAfterwards_KeepsTheState()
    {
        JsonElement captured;
        using (var document = JsonDocument.Parse("""{ "Address": { "City": "Paris" } }"""))
            captured = EventState.Capture(document.RootElement);

        AssertJson("""{ "Address": { "City": "Paris" } }""", captured);
    }

    [Fact]
    public void Capture_DefaultOptions_WritesTheRuntimeTypeLikeToJson()
    {
        Order order = new GiftOrder { Message = "Enjoy" };

        var captured = EventState.Capture(order);
        var written = JsonNode.Parse(new RuleEvent("OrderPaid", order).ToJson())!["current"]!;

        Assert.Equal("Enjoy", captured.GetProperty("message").GetString());
        AssertJson(written.ToJsonString(), captured);
    }

    [Fact]
    public async Task Capture_CustomOptions_AgreesWithTheSchemaBuiltWithThem()
    {
        var order = new Order();
        var before = EventState.Capture(order, SnakeCase);
        order.TotalAmount = 600m;
        var updated = new RuleEvent("OrderUpdated", EventState.Capture(order, SnakeCase), before);
        var catalog = new TestCatalog().Event(new OrderUpdatedSchema().Build(SnakeCase))
            .Provider("order", new FakeContextProvider(order)).Action("notify", new NoOpAction());
        var rule = ChangedRule("OrderUpdated", "total_amount");

        var validation = new RuleValidator(catalog.Build()).Validate(rule);
        var result = await catalog.Engine().ExecuteAsync(RuleEvent.Parse(updated.ToJson()), [rule], TestContext.Current.CancellationToken);

        Assert.Empty(validation.Errors);
        Assert.Equal(RuleExecutionStatus.Matched, Assert.Single(result.Rules).Status);
        Assert.DoesNotContain("totalAmount", updated.ToJson());
    }

    [Theory]
    [InlineData("captured", "Status", RuleExecutionStatus.Matched)]
    [InlineData("captured", "Address.City", RuleExecutionStatus.Matched)]
    [InlineData("captured", "TotalAmount", RuleExecutionStatus.NotMatched)]
    [InlineData("absent", "Status", RuleExecutionStatus.NotMatched)]
    [InlineData("new", "Status", RuleExecutionStatus.Matched)]
    [InlineData("new", "TotalAmount", RuleExecutionStatus.Matched)]
    [InlineData("new", "Missing", RuleExecutionStatus.NotMatched)]
    public async Task Changed_OnCapturedState_IsTheSameAfterARoundTrip(string previous, string path, RuleExecutionStatus expected)
    {
        var order = new Order();
        var before = EventState.Capture(order);
        Change(order, "Paid", "Rome", 2);
        object? previousState = previous switch
        {
            "captured" => before,
            "new" => EventState.New(),
            _ => null
        };
        var paid = new RuleEvent("OrderPaid", EventState.Capture(order), previousState);
        Change(order, "AwaitingPayment", "Paris", 1);
        var engine = new TestCatalog().Event("OrderPaid").Action("notify", new NoOpAction()).Engine();
        RuleDefinition[] rules = [ChangedRule("OrderPaid", path)];

        var direct = await engine.ExecuteAsync(paid, rules, TestContext.Current.CancellationToken);
        var received = await engine.ExecuteAsync(RuleEvent.Parse(paid.ToJson()), rules, TestContext.Current.CancellationToken);

        Assert.Equal(expected, Assert.Single(direct.Rules).Status);
        Assert.Equal(expected, Assert.Single(received.Rules).Status);
    }

    // The amount changed and was changed back by the time the action is due, so it should be skipped.
    [Theory]
    [InlineData(true, ActionExecutionStatus.Skipped)]
    [InlineData(false, ActionExecutionStatus.Executed)]  // the names differ: total_amount reads as null on the .NET object
    public async Task Changed_WhenDue_NeedsTheSubjectInTheCapturedShape(bool loadCaptured, ActionExecutionStatus expected)
    {
        var order = new Order();
        var before = EventState.Capture(order, SnakeCase);
        order.TotalAmount = 600m;
        var updated = new RuleEvent("OrderUpdated", EventState.Capture(order, SnakeCase), before);
        order.TotalAmount = 640.5m;
        var orders = new FakeContextProvider(loadCaptured ? EventState.Capture(order, SnakeCase) : order);
        var engine = new TestCatalog().Event(new OrderUpdatedSchema().Build(SnakeCase))
            .Provider("order", orders).Action("notify", new NoOpAction()).Engine();
        var rule = ChangedRule("OrderUpdated", "total_amount",
            new ActionSchedule { Mode = ScheduleMode.Delay, Amount = 1, Unit = ScheduleUnit.Hours });
        var scheduled = new ScheduledAction("r", 0, "notify", new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero), "r:0:SO-1");

        var result = await engine.ExecuteScheduledAsync(scheduled, updated, [rule], TestContext.Current.CancellationToken);

        Assert.Equal(expected, result.Status);
        Assert.Equal(1, orders.Calls);
    }

    [Fact]
    public void Capture_Null_ThrowsAndPointsToNew()
    {
        var exception = Assert.Throws<ArgumentNullException>("state", () => EventState.Capture(null!));

        Assert.Contains("EventState.New()", exception.Message);
    }

    [Fact]
    public void Capture_StateThatCannotBeSerialized_Throws()
    {
        var cycle = new Node();
        cycle.Next = cycle;

        Assert.Throws<JsonException>(() => EventState.Capture(cycle));
        Assert.Throws<ArgumentException>(() => EventState.Capture(new { Ratio = double.NaN }));
        Assert.Throws<NotSupportedException>(() => EventState.Capture(new { Type = typeof(Order) }));
        Assert.Equal("Not loaded.", Assert.Throws<InvalidOperationException>(() => EventState.Capture(new Unloaded())).Message);
    }

    private static void Change(Order order, string status, string city, int quantity)
    {
        order.Status = status;
        order.Address.City = city;
        order.Lines[0].Quantity = quantity;
        order.Notes["gift"] = quantity.ToString();
    }

    private static RuleDefinition ChangedRule(string eventType, string path, ActionSchedule? schedule = null) => new()
    {
        Id = "r", Name = "R", EventType = eventType,
        Condition = Op("changed", Path(path)),
        Actions = [new ActionDefinition { Action = "notify", Schedule = schedule }]
    };

    private static void AssertJson(string expected, JsonElement actual) =>
        Assert.True(JsonElement.DeepEquals(JsonElement.Parse(expected), actual), $"Expected {expected}, got {actual}.");

    private class Order
    {
        public string Number { get; } = "SO-1";
        public string Status { get; set; } = "AwaitingPayment";
        public decimal TotalAmount { get; set; } = 640.5m;
        public Address Address { get; } = new();
        public List<Line> Lines { get; } = [new()];
        public Dictionary<string, string> Notes { get; } = new() { ["gift"] = "1" };
    }

    private sealed class GiftOrder : Order
    {
        public string? Message { get; init; }
    }

    private sealed class Address
    {
        public string City { get; set; } = "Paris";
    }

    private sealed class Line
    {
        public int Quantity { get; set; } = 1;
    }

    private sealed class Node
    {
        public Node? Next { get; set; }
    }

    private sealed class Unloaded
    {
        public string Customer => throw new InvalidOperationException("Not loaded.");
    }

    private sealed class OrderUpdatedSchema : EventSchema<Order>
    {
        public OrderUpdatedSchema()
        {
            Event("OrderUpdated");
            Subject(o => o.Number).LoadedBy("order");
        }
    }
}
