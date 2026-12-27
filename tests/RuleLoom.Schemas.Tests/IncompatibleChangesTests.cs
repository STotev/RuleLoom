using System.Text.Json.Nodes;

namespace RuleLoom.Schemas.Tests;

// The orders service publishes new versions of OrderPlaced; fields that rules may use are removed or get another type.
public class IncompatibleChangesTests
{
    private const string Order = """
        "total": { "type": "number" },
        "note": { "type": "string" },
        "customer": { "type": "object", "properties": { "tier": { "type": "string" }, "email": { "type": "string" } } },
        "lines": { "type": "array", "items": { "type": "object", "properties": { "sku": { "type": "string" }, "quantity": { "type": "integer" } } } },
        "tags": { "type": "array", "items": { "type": "string" } }
        """;

    private static readonly (FieldType From, FieldType To)[] CompatibleTypes =
        [(FieldType.Integer, FieldType.Number), (FieldType.String, FieldType.Enum), (FieldType.Enum, FieldType.String)];

    public static TheoryData<FieldType, FieldType> TypePairs() =>
        [.. from a in Enum.GetValues<FieldType>() from b in Enum.GetValues<FieldType>() select (a, b)];

    [Theory]
    [MemberData(nameof(TypePairs))]
    public void ApplyTo_TypeChanged_IsReportedUnlessCompatible(FieldType from, FieldType to)
    {
        var compatible = from == to || from == FieldType.Any || CompatibleTypes.Contains((from, to));

        var changes = Current(Publish(Field(from), Field(to)));

        Assert.Equal(compatible ? [] : [("field", from, to, 2)], changes);
    }

    [Fact]
    public void IsCompatible_IsTransitive_SoStepsCantHideAChange()
    {
        var types = Enum.GetValues<FieldType>();

        Assert.All(from a in types from b in types from c in types select (a, b, c), t =>
            Assert.True(!SchemaChanges.IsCompatible(t.a, t.b) || !SchemaChanges.IsCompatible(t.b, t.c) || SchemaChanges.IsCompatible(t.a, t.c), $"{t}"));
    }

    [Fact]
    public void ApplyTo_RemovedRetypedNestedAndItemChanges_AreReported()
    {
        var replacement = Publish(Order, """
            "total": { "type": "string" },
            "customer": { "type": "object", "properties": { "tier": { "type": "integer" } } },
            "lines": { "type": "array", "items": { "type": "object", "properties": { "sku": { "type": "integer" } } } },
            "tags": { "type": "array", "items": { "type": "boolean" } }
            """);

        (string, FieldType, FieldType?, int)[] expected =
        [
            ("total", FieldType.Number, FieldType.String, 2),
            ("note", FieldType.String, null, 2),
            ("customer.tier", FieldType.String, FieldType.Integer, 2),
            ("customer.email", FieldType.String, null, 2),
            ("lines[].sku", FieldType.String, FieldType.Integer, 2),
            ("lines[].quantity", FieldType.Integer, null, 2),
            ("tags[]", FieldType.String, FieldType.Boolean, 2)
        ];
        Assert.Equal(expected, Current(replacement));
        Assert.Equal(expected, Describe(replacement.IncompatibleChanges));
        Assert.All(replacement.IncompatibleChanges, c => Assert.Equal(("OrderPlaced", "orders-service"), (c.EventType, c.Source)));
    }

    [Theory]
    [InlineData(""" "total": { "type": ["number", "null"] } """)]                                      // nullable
    [InlineData(""" "Total": { "type": "number" } """)]                                                // case only
    [InlineData(""" "total": { "type": "number", "title": "Total", "description": "With tax" } """)]
    [InlineData(""" "total": { "type": "number" }, "netTotal": { "type": "number" } """)]
    public void ApplyTo_CompatibleEdit_IsChangedButNotReported(string fields)
    {
        var replacement = Publish(""" "total": { "type": "number" } """, fields);

        Assert.Equal(["OrderPlaced"], replacement.Changed);
        Assert.Empty(replacement.IncompatibleChanges);
        Assert.Empty(Current(replacement));
    }

    [Fact]
    public void ApplyTo_RequiredChanged_IsNotReported()
    {
        var required = EventSchemaDefinition.Parse("""{ "x-ruleloom-event": "OrderPlaced", "type": "object", "properties": { "total": { "type": "number" } }, "required": ["total"] }""");
        var optional = Event(""" "total": { "type": "number" } """);

        Assert.Empty(Current(Apply(required, optional)));
        Assert.Empty(Current(Apply(optional, required)));
    }

    [Fact]
    public void ApplyTo_NameBecomesAmbiguous_IsRemoved()
    {
        var changes = Current(Publish(""" "total": { "type": "number" } """, """ "Total": { "type": "number" }, "TOTAL": { "type": "number" } """));

        Assert.Equal([("total", FieldType.Number, null, 2)], changes);
    }

    // Names are found as rule paths find them.
    [Theory]
    [InlineData("""  "total": { "type": "number" } """, """ "Total": { "type": "string" }, "total": { "type": "number" }, "TOTAL": { "type": "string" } """, "")]
    [InlineData("""  "total": { "type": "number" } """, """ "Total": { "type": "number" }, "total": { "type": "string" } """, "total Number String")]
    [InlineData("""  "total": { "type": "number" }, "Total": { "type": "string" } """, """ "TOTAL": { "type": "number" } """, "Total String Number")]
    [InlineData("""  "total": { "type": "number" }, "Total": { "type": "string" } """, """ "Total": { "type": "string" } """, "total Number String")]
    [InlineData("""  "o": { "type": "object", "properties": { "a": { "type": "string" } } } """, """ "O": { "type": "object", "properties": { "A": { "type": "string" }, "a": { "type": "integer" } } } """, "o.a String Integer")]
    public void ApplyTo_NamesThatDifferInCase_ExactMatchWins(string before, string after, string expected)
    {
        Assert.Equal(expected, string.Join(", ", Current(Publish(before, after)).Select(c => $"{c.Path} {c.From} {c.To}")));
    }

    [Theory]
    [InlineData("name", "name")]
    [InlineData("NAME", "NAME")]
    [InlineData("Name", null)]    // two others match it
    [InlineData("other", "Other")]
    [InlineData("twice", "twice")]
    [InlineData("Twice", null)]
    [InlineData("missing", null)]
    [InlineData("", null)]
    public void Find_ExactMatchWins_ThenASingleOneIgnoringCase(string name, string? expected)
    {
        FieldDefinition Field(string field, FieldType type = FieldType.String) => new() { Name = field, Type = type };
        FieldDefinition[] fields = [Field("NAME"), Field("name"), Field("Other"), Field("twice", FieldType.Number), Field("twice")];

        var found = FieldDefinition.Find(fields, name);

        Assert.Equal(expected, found?.Name);
        Assert.Equal(expected == "twice" ? FieldType.Number : FieldType.String, found?.Type ?? FieldType.String);   // the first of two
    }

    [Fact]
    public void ApplyTo_SeveralLevels_ReportsInTheOrderOfTheOldFields_AfterEarlierChanges()
    {
        const string first = """
            "note": { "type": "string" },
            "orders": { "type": "array", "items": { "type": "object", "properties": {
              "lines": { "type": "array", "items": { "type": "object", "properties": { "sku": { "type": "string" }, "quantity": { "type": "integer" } } } },
              "matrix": { "type": "array", "items": { "type": "array", "items": { "type": "integer" } } } } } },
            "total": { "type": "number" }
            """;
        var second = first.Replace("\"quantity\": { \"type\": \"integer\" }", "\"quantity\": { \"type\": \"string\" }");
        var third = second.Replace("\"note\": { \"type\": \"string\" },", "").Replace("\"sku\"", "\"code\"")
            .Replace("\"items\": { \"type\": \"integer\" }", "\"items\": { \"type\": \"boolean\" }");

        Assert.Equal(
        [
            ("orders[].lines[].quantity", FieldType.Integer, FieldType.String, 2),
            ("note", FieldType.String, null, 3),
            ("orders[].lines[].sku", FieldType.String, null, 3),
            ("orders[].matrix[][]", FieldType.Integer, FieldType.Boolean, 3)
        ], Current(Publish(first, second, third)));
        Assert.Equal([("note", FieldType.String, null, 3), ("orders", FieldType.Array, null, 4), ("total", FieldType.Number, null, 4)],
            Current(Publish(first, second, third, "")));
        Assert.Equal([("orders[].lines[].code", FieldType.String, null, 4)], Current(Publish(first, second, third, "", first)));   // only in the third
    }

    [Fact]
    public void ApplyTo_RetypedThenRemovedParent_HidesItsFieldsUntilTheObjectIsBack()
    {
        const string customer = """ "customer": { "type": "object", "properties": { "tier": { "type": "string" }, "email": { "type": "string" } } } """;
        const string text = """ "customer": { "type": "string" } """;
        const string withTier = """ "Customer": { "type": "object", "properties": { "tier": { "type": "string" } } } """;

        Assert.Equal([("customer", FieldType.Object, FieldType.String, 2)], Current(Publish(customer, text)));
        Assert.Equal([("customer", FieldType.Object, null, 3)], Current(Publish(customer, text, "")));
        Assert.Equal([("customer.email", FieldType.String, null, 2)], Current(Publish(customer, text, "", withTier)));
        Assert.Equal([("Customer", FieldType.Object, null, 5)], Current(Publish(customer, text, "", withTier, "")));
    }

    // Recorded by other versions or by hand: paths may differ only in case or name nothing.
    [Theory]
    [InlineData("customer:object, customer.tier", "customer, customer.tier")]                          // the object is back
    [InlineData("customer:object, CUSTOMER, Customer.tier", "customer, CUSTOMER")]           // one of them explains it
    [InlineData("customer.tier.level, customer, customer.tier:object", "customer")]
    [InlineData("customer:array, customer[].tier, customer.tier, customer[]:object", "customer, customer[].tier, customer[]")]
    [InlineData("customers.tier, customer, customer-tier", "customers.tier, customer, customer-tier")]
    [InlineData("a..b, a, .b, [x, a[", "a, .b, [x")]
    [InlineData("customer, customer.tier>buyer.tier, customer.level>CUSTOMER.tier, customer.name>customer", "customer, customer.tier")]
    [InlineData("a, a.b, a.b.c>a.d, a.b.e>f", "a, a.b.e")]
    public void Parse_RecordedChanges_ListsThoseNoOtherOneExplains(string recorded, string expected)
    {
        var changes = recorded.Split(", ").Select(text =>
        {
            var (path, replacement) = text.Split('>') is [var before, var by] ? (before, by) : (text, null);
            var entry = new JsonObject { ["path"] = path.Split(':')[0], ["from"] = "string", ["source"] = "s", ["changedAt"] = "2026-12-01T09:00:00.0000000+00:00" };
            if (path.Split(':') is [_, var to])
                entry["to"] = to;
            if (replacement is not null)
                entry["replacedBy"] = replacement;
            return (JsonNode)entry;
        });

        var schema = EventSchemaDefinition.Parse(new JsonObject { ["x-ruleloom-event"] = "OrderPlaced", ["x-ruleloom-incompatible-changes"] = new JsonArray([.. changes]) }.ToJsonString());

        Assert.Equal(expected, string.Join(", ", schema.IncompatibleChanges.Select(c => c.Path)));
        Assert.Equal(recorded.Split(", ").Length, schema.RecordedChanges.Count);
    }

    [Fact]
    public void ApplyTo_RecordedForFieldsThatNoLongerExist_AreKeptUntilTheyAreBack()
    {
        var stored = Event(""" "total": { "type": "number" } """).WithScope("orders").Published("orders-service", Day(1)).WithRecordedChanges(
        [
            Recorded("lines[].sku", null), Recorded("Total.net", null), Recorded("TOTAL", FieldType.String), Recorded("tags[][]", FieldType.Integer), Recorded("a..b", null)
        ]);

        var kept = Snapshot(2, Event(""" "total": { "type": "integer" } """)).ApplyTo([stored]).Events[0];
        var back = Snapshot(2, Event(""" "total": { "type": "string" }, "Lines": { "type": "array", "items": { "type": "object", "properties": { "SKU": { "enum": ["x"] } } } } """)).ApplyTo([stored]);

        // "TOTAL" is the field "total", so it keeps the type it was recorded from.
        Assert.Equal(["lines[].sku - 1", "Total.net - 1", "TOTAL Integer 2", "tags[][] - 2", "a..b - 1"], kept.RecordedChanges.Select(Text));
        Assert.Equal(["tags[][] - 2", "a..b - 1"], back.Events[0].RecordedChanges.Select(Text));
        Assert.Equal(["tags[][]"], back.IncompatibleChanges.Select(c => c.Path));

        static string Text(IncompatibleChange change) => $"{change.Path} {change.To?.ToString() ?? "-"} {change.ChangedAt.Day}";
        static IncompatibleChange Recorded(string path, FieldType? to) => new()
        {
            EventType = "OrderPlaced", Path = path, From = FieldType.String, To = to, Source = "orders-service", ChangedAt = Day(1)
        };
    }

    [Fact]
    public void ApplyTo_NamesNoRulePathCanContain_AreSkipped()
    {
        Assert.Empty(Current(Publish(""" "": { "type": "string" }, "a.b": { "type": "string" }, "c[]": { "type": "string" } """, "")));
    }

    [Fact]
    public void ApplyTo_ObjectLosesItsDeclaredFields_ReportsThem()
    {
        var changes = Current(Publish(""" "customer": { "type": "object", "properties": { "tier": { "type": "string" } } } """, """ "customer": { "type": "object" } """));

        Assert.Equal([("customer.tier", FieldType.String, null, 2)], changes);
    }

    [Fact]
    public void ApplyTo_UnchangedRetryAndUnrelatedPublish_KeepTheChange()
    {
        var renamed = """ "grossTotal": { "type": "number" } """;
        var unrelated = """ "grossTotal": { "type": "number" }, "note": { "type": "string" } """;

        var retry = Publish(""" "total": { "type": "number" } """, renamed, renamed);
        var later = Publish(""" "total": { "type": "number" } """, renamed, renamed, unrelated);

        Assert.Empty(retry.Changed);
        Assert.Empty(retry.IncompatibleChanges);
        Assert.Equal([("total", FieldType.Number, null, 2)], Current(retry));
        Assert.Equal(["OrderPlaced"], later.Changed);
        Assert.Empty(later.IncompatibleChanges);
        Assert.Equal([("total", FieldType.Number, null, 2)], Current(later));
    }

    [Theory]
    [InlineData("integer")]
    [InlineData("number")]   // compatible is enough
    public void ApplyTo_FieldBackWithACompatibleType_ClearsTheChange(string type)
    {
        var removed = Publish(""" "total": { "type": "integer" } """, "", $$""" "total": { "type": "{{type}}" } """);
        var retyped = Publish(""" "total": { "type": "integer" } """, Field(FieldType.String).Replace("field", "total"), $$""" "Total": { "type": "{{type}}" } """);

        Assert.Empty(Current(removed));
        Assert.Empty(Current(retyped));
        Assert.DoesNotContain("incompatible", removed.Events[0].ToJson());
    }

    [Fact]
    public void ApplyTo_TypeChangedTwice_KeepsTheFirstTypeAndTheLatestDate()
    {
        var (text, number, flag) = (Field(FieldType.String), Field(FieldType.Integer), Field(FieldType.Boolean));

        Assert.Equal([("field", FieldType.String, FieldType.Boolean, 3)], Current(Publish(text, number, flag)));
        Assert.Equal([("field", FieldType.String, FieldType.Integer, 3)], Current(Publish(text, "", number)));
        Assert.Equal([("field", FieldType.String, null, 3)], Current(Publish(text, number, "")));
        Assert.Equal([("field", FieldType.String, FieldType.Integer, 3)], Current(Publish(text, Field(FieldType.Any), number)));
        Assert.Empty(Current(Publish(text, number, flag, text)));
    }

    // Integer to Number is compatible, but not the other way round.
    [Theory]
    [InlineData(new[] { FieldType.Number, FieldType.Integer }, FieldType.Number, FieldType.Integer, 2)]
    [InlineData(new[] { FieldType.Number, FieldType.Integer, FieldType.Number }, null, null, 0)]
    [InlineData(new[] { FieldType.Integer, FieldType.Number, FieldType.Integer }, FieldType.Number, FieldType.Integer, 3)]
    [InlineData(new[] { FieldType.Integer, FieldType.Number, FieldType.Integer, FieldType.Number }, null, null, 0)]
    [InlineData(new[] { FieldType.Number, FieldType.Any, FieldType.Integer }, FieldType.Number, FieldType.Integer, 3)]
    [InlineData(new[] { FieldType.Number, FieldType.String, FieldType.Integer }, FieldType.Number, FieldType.Integer, 3)]
    [InlineData(new[] { FieldType.Integer, FieldType.Any, FieldType.Number }, null, null, 0)]
    [InlineData(new[] { FieldType.Integer, FieldType.String, FieldType.Number }, null, null, 0)]
    [InlineData(new[] { FieldType.Integer, FieldType.String, FieldType.Number, FieldType.Integer }, FieldType.Number, FieldType.Integer, 4)]
    [InlineData(new[] { FieldType.Integer, FieldType.Number, FieldType.String, FieldType.Integer }, FieldType.Number, FieldType.Integer, 4)]
    public void ApplyTo_NumberTypesInSequence_ReportFromTheLastCompatibleType(FieldType[] types, FieldType? from, FieldType? to, int day)
    {
        var changes = Current(Publish([.. types.Select(Field)]));

        Assert.Equal(from is { } type ? [("field", type, to, day)] : [], changes);
    }

    [Fact]
    public void ApplyTo_RemovedNumberBackAsInteger_StaysReported()
    {
        Assert.Equal([("field", FieldType.Number, FieldType.Integer, 3)], Current(Publish(Field(FieldType.Number), "", Field(FieldType.Integer))));
    }

    [Fact]
    public void ApplyTo_RemovedObject_IsOneChange_AndItsFieldsAreComparedWhenItReturns()
    {
        var withoutCustomer = """ "total": { "type": "number" } """;
        var other = """ "total": { "type": "number" }, "customer": { "type": "object", "properties": { "tier": { "type": "integer" } } } """;
        var original = """ "total": { "type": "number" }, "customer": { "type": "object", "properties": { "tier": { "type": "string" }, "email": { "type": "string" } } } """;

        Assert.Equal([("customer", FieldType.Object, null, 2)], Current(Publish(original, withoutCustomer)));

        var returned = Publish(original, withoutCustomer, other);
        Assert.Equal([("customer.email", FieldType.String, null, 2), ("customer.tier", FieldType.String, FieldType.Integer, 3)],
            Current(returned).OrderBy(c => c.Path));
        Assert.Equal(["customer.tier"], returned.IncompatibleChanges.Select(c => c.Path));
        Assert.Empty(Current(Publish(original, withoutCustomer, other, original)));
    }

    [Fact]
    public void ApplyTo_RemovedList_IsOneChange_AndItsItemsAreComparedWhenItReturns()
    {
        var text = """ "tags": { "type": "array", "items": { "type": "string" } } """;
        var numbers = """ "tags": { "type": "array", "items": { "type": "integer" } } """;

        Assert.Equal([("tags", FieldType.Array, null, 2)], Current(Publish(text, "")));
        Assert.Equal([("tags[]", FieldType.String, FieldType.Integer, 3)], Current(Publish(text, "", numbers)));
    }

    [Fact]
    public void ApplyTo_FieldBackToItsFirstType_DropsWhatItHeldInBetween()
    {
        var text = """ "customer": { "type": "string" } """;
        var two = """ "customer": { "type": "object", "properties": { "tier": { "type": "string" }, "email": { "type": "string" } } } """;
        var one = """ "customer": { "type": "object", "properties": { "tier": { "type": "string" } } } """;

        // Rules written for the object lost a field too, which the change from text doesn't explain.
        Assert.Equal([("customer", FieldType.String, FieldType.Object, 2), ("customer.email", FieldType.String, null, 3)], Current(Publish(text, two, one)));
        Assert.Empty(Current(Publish(text, two, one, text)));

        // Once the object is gone too, the change from text covers everything.
        Assert.Equal([("customer", FieldType.String, null, 3)], Current(Publish(text, two, "")));
        Assert.Equal([("customer", FieldType.String, FieldType.Integer, 3)], Current(Publish(text, two, """ "customer": { "type": "integer" } """)));
        Assert.Equal(["customer"], Publish(text, two, "").IncompatibleChanges.Select(c => c.Path));
    }

    [Fact]
    public void ApplyTo_ListBackAfterAnObject_ComparesItsItems()
    {
        var text = """ "tags": { "type": "array", "items": { "type": "string" } } """;
        var labels = """ "tags": { "type": "object", "properties": { "label": { "type": "string" } } } """;
        var numbers = """ "tags": { "type": "array", "items": { "type": "integer" } } """;

        Assert.Equal([("tags", FieldType.Array, FieldType.Object, 2)], Current(Publish(text, labels)));
        Assert.Equal([("tags[]", FieldType.String, FieldType.Integer, 3)], Current(Publish(text, labels, numbers)));
        Assert.Empty(Current(Publish(text, labels, text)));
    }

    [Fact]
    public void ApplyTo_ParentRenamedOnlyInCase_KeepsItsNestedChanges()
    {
        var text = """ "customer": { "type": "object", "properties": { "tier": { "type": "string" } } } """;
        var number = """ "customer": { "type": "object", "properties": { "tier": { "type": "integer" } } } """;

        Assert.Equal([("customer.tier", FieldType.String, FieldType.Integer, 2)], Current(Publish(text, number, number.Replace("customer", "Customer"))));
        Assert.Equal([("Customer", FieldType.Object, null, 4)], Current(Publish(text, number, number.Replace("customer", "Customer"), "")));
        Assert.Empty(Current(Publish(text, number, text.Replace("customer", "Customer"))));
    }

    [Fact]
    public void ApplyTo_RemovedEventBackWithAnotherShape_ReportsItsFields()
    {
        var first = Apply(Event(""" "total": { "type": "number" }, "note": { "type": "string" } """), Event(""" "total": { "type": "number" } """));
        var removed = Snapshot(3).ApplyTo(first.Events);
        var back = Snapshot(4, Event(""" "total": { "type": "string" } """)).ApplyTo(removed.Events);

        Assert.Empty(removed.IncompatibleChanges);
        Assert.Equal(["OrderPlaced"], back.Added);
        Assert.Equal([("note", FieldType.String, null, 2), ("total", FieldType.Number, FieldType.String, 4)], Current(back));
        Assert.Equal(["total"], back.IncompatibleChanges.Select(c => c.Path));
    }

    [Fact]
    public void ApplyTo_TakenOverFromCodeWithAnotherShape_ReportsItsFields()
    {
        var code = Event(""" "total": { "type": "number" } """).WithScope("orders");

        var transfer = Snapshot(2, Event("")).ApplyTo([code], reassignOwner: true);

        Assert.Equal([("total", FieldType.Number, null, 2)], Current(transfer));
        Assert.Equal("orders-service", Assert.Single(transfer.IncompatibleChanges).Source);
    }

    [Fact]
    public void ApplyTo_TransferWithAnotherShape_NamesWhoMadeEachChange()
    {
        var stored = Publish(""" "total": { "type": "number" }, "note": { "type": "string" } """, """ "note": { "type": "string" } """).Events;

        var transfer = new CatalogScopeSnapshot("orders", "sales-service", Day(3), [Event("")]).ApplyTo(stored, reassignOwner: true);

        Assert.Equal([("total", "orders-service"), ("note", "sales-service")], transfer.Events[0].IncompatibleChanges.Select(c => (c.Path, c.Source)));
        Assert.Equal(["note"], transfer.IncompatibleChanges.Select(c => c.Path));
    }

    [Fact]
    public void ApplyTo_DeprecatedField_IsChangedButNotReported()
    {
        var replacement = Publish(Total, Deprecated);

        Assert.Equal(["OrderPlaced"], replacement.Changed);
        Assert.Empty(replacement.IncompatibleChanges);
    }

    [Fact]
    public void ApplyTo_DeprecatedFieldRemoved_KeepsItsReplacementAcrossPublishes()
    {
        var published = Publish(Total, Deprecated, GrossTotal);
        var republished = Publish(Total, Deprecated, GrossTotal, $"{GrossTotal}, {Field(FieldType.String)}");
        var returnedAsText = Publish(Total, Deprecated, GrossTotal, TextTotal, GrossTotal);

        Assert.Equal([("total", "grossTotal")], Replacements(published.IncompatibleChanges));
        Assert.Equal([("total", "grossTotal")], Replacements(republished));
        Assert.Equal([("total", "grossTotal")], Replacements(returnedAsText));
        Assert.Empty(Current(Publish(Total, Deprecated, GrossTotal, Total)));   // the field is back
    }

    [Fact]
    public void ApplyTo_RetypedField_NamesTheLastDeclaredReplacement()
    {
        var deprecatedText = Deprecated.Replace("number\", \"dep", "string\", \"dep");

        Assert.Equal([("total", "grossTotal")], Replacements(Publish(Deprecated, TextTotal)));
        Assert.Equal([("total", "grossTotal")], Replacements(Publish(Total, deprecatedText)));

        // Retyped first, deprecated later: that publish changes no field, but the entry gets the replacement.
        var later = Publish(Total, TextTotal, deprecatedText);
        Assert.Empty(later.IncompatibleChanges);
        Assert.Equal([("total", "grossTotal")], Replacements(later));
        Assert.Equal([("total", FieldType.Number, FieldType.String, 2)], Current(later));
        Assert.Equal([("total", "netTotal")], Replacements(Publish(Total, deprecatedText, deprecatedText.Replace("by\": \"grossTotal", "by\": \"netTotal"), GrossTotal)));
    }

    [Fact]
    public void ApplyTo_RemovedObject_AlsoListsItsFieldsWithTheirOwnReplacement()
    {
        var customer = """ "customer": { "type": "object", "properties": { "email": { "type": "string" }, "tier": { "type": "string", "deprecated": true, "x-ruleloom-replaced-by": "customerTier" } } } """;

        var removed = Publish(customer, """ "customerTier": { "type": "string" } """);

        Assert.Equal([("customer", null), ("customer.tier", "customerTier")], Replacements(removed));
        Assert.Equal(["customer", "customer.tier"], removed.IncompatibleChanges.Select(c => c.Path));
        Assert.Empty(Current(Publish(customer, "", customer)));
    }

    [Theory]
    [InlineData("customer.level", "")]
    [InlineData("Customer.Level", "")]   // paths ignore case
    [InlineData("customer", "")]
    [InlineData("customer.level", """ "customer": { "type": "string" } """)]
    public void ApplyTo_ReplacementGoneWithTheSameObject_ListsOnlyTheObject(string replacement, string after)
    {
        Assert.Equal([("customer", null)], Replacements(Publish(Customer(replacement), after)));
        Assert.Equal(["customer"], Publish(Customer(replacement), after).IncompatibleChanges.Select(c => c.Path));
    }

    [Fact]
    public void ApplyTo_RemovedObjectWithItsOwnReplacement_ListsOnlyFieldsReplacedElsewhere()
    {
        const string objectReplaced = """ "deprecated": true, "x-ruleloom-replaced-by": "buyer", """;

        Assert.Equal([("customer", "buyer")], Replacements(Publish(Customer("customer.level", objectReplaced), "")));
        Assert.Equal([("customer", "buyer"), ("customer.tier", "buyer.level")], Replacements(Publish(Customer("buyer.level", objectReplaced), "")));
    }

    [Fact]
    public void ApplyTo_RemovedObjects_AtSeveralLevels_ListAFieldWhenItsReplacementIsOutsideThem()
    {
        string Order(string replacement) => $$""" "order": { "type": "object", "properties": { "level": { "type": "string" }, {{Customer(replacement)}} } } """;
        const string withoutCustomer = """ "order": { "type": "object", "properties": { "level": { "type": "string" } } } """;

        Assert.Equal([("order.customer", null), ("order.customer.tier", "order.level")], Replacements(Publish(Order("order.level"), withoutCustomer)));
        Assert.Equal([("order", null)], Replacements(Publish(Order("order.level"), "")));
        Assert.Equal([("order", null)], Replacements(Publish(Order("order.level"), withoutCustomer, "")));
        Assert.Equal([("order", null), ("order.customer.tier", "orderLevel")], Replacements(Publish(Order("orderLevel"), "")));   // not inside "order"
    }

    [Fact]
    public void ApplyTo_RemovedList_ListsAnItemFieldOnlyWhenItsReplacementIsOutside()
    {
        string Lines(string replacement) => $$""" "lines": { "type": "array", "items": { "type": "object", "properties": { "sku": { "type": "string", "deprecated": true, "x-ruleloom-replaced-by": "{{replacement}}" } } } } """;

        Assert.Equal([("lines", null)], Replacements(Publish(Lines("lines[].code"), "")));
        Assert.Equal([("lines", null), ("lines[].sku", "skus")], Replacements(Publish(Lines("skus"), "")));
    }

    [Fact]
    public async Task Transfers_KeepTheReplacement()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryCatalogStore();
        await store.ReplaceScopeAsync(Snapshot(1, Event(Deprecated)), cancellationToken: ct);
        await store.ReplaceScopeAsync(Snapshot(2, Event(GrossTotal)), cancellationToken: ct);

        var reassigned = await store.ReassignScopeAsync("orders", "sales-service", ct);
        var published = await store.ReplaceScopeAsync(new CatalogScopeSnapshot("orders", "billing-service", Day(4),
            [Event($"{GrossTotal}, {Field(FieldType.String)}")]), reassignOwner: true, ct);

        Assert.Equal([("total", "grossTotal")], Replacements(reassigned));
        Assert.Equal([("total", "grossTotal")], Replacements(published));
    }

    [Fact]
    public async Task Transfers_KeepTheChangeAndWhoMadeIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryCatalogStore();
        await store.ReplaceScopeAsync(Snapshot(1, Event(Order)), cancellationToken: ct);
        await store.ReplaceScopeAsync(Snapshot(2, Event("")), cancellationToken: ct);
        var before = Assert.Single((await store.LoadAsync(ct)).Events).IncompatibleChanges;

        var reassigned = await store.ReassignScopeAsync("orders", "sales-service", ct);
        var published = await store.ReplaceScopeAsync(new CatalogScopeSnapshot("orders", "billing-service", Day(4), [Event("")]), reassignOwner: true, ct);

        Assert.Equal(5, before.Count);
        Assert.Empty(reassigned.IncompatibleChanges);
        Assert.Empty(published.IncompatibleChanges);
        var stored = Assert.Single((await store.LoadAsync(ct)).Events);
        Assert.Equal("billing-service", stored.Source);
        Assert.Equal(before, stored.IncompatibleChanges);
        Assert.All(before, c => Assert.Equal("orders-service", c.Source));
    }

    [Fact]
    public void Snapshot_ProducerSendsRecordedChanges_AreIgnored()
    {
        // The producer publishes what it read from the store, or makes a change up.
        var stored = Publish(""" "total": { "type": "number" } """, "").Events[0];
        var claimed = EventSchemaDefinition.Parse("""
            {
              "x-ruleloom-event": "OrderPlaced", "type": "object",
              "x-ruleloom-incompatible-changes": [{ "path": "price", "from": "number", "source": "someone", "changedAt": "2026-12-01T09:00:00.0000000+00:00" }]
            }
            """);

        Assert.Single(claimed.IncompatibleChanges);
        Assert.Empty(Snapshot(3, stored).Events[0].IncompatibleChanges);
        Assert.Empty(Current(Snapshot(3, claimed).ApplyTo([])));
        Assert.Equal([("total", FieldType.Number, null, 2)], Current(Snapshot(3, claimed, Event("", "OrderPaid")).ApplyTo([stored])));
    }

    [Fact]
    public void Document_RoundTripsTheReplacement_AndIgnoresOneItCantRead()
    {
        var json = Publish(Deprecated, GrossTotal).Events[0].ToJson();

        Assert.Equal([("total", "grossTotal")], Replacements(EventSchemaDefinition.Parse(json).IncompatibleChanges));
        Assert.Equal([("total", null)], Replacements(EventSchemaDefinition.Parse(json.Replace("\"replacedBy\": \"grossTotal\"", "\"replacedBy\": 5")).IncompatibleChanges));
    }

    [Fact]
    public void Document_RoundTripsTheChanges_OutsideTheContentHash()
    {
        var schema = Publish(Order, """ "total": { "type": "string" } """).Events[0];

        var parsed = Assert.Single(CatalogDocument.Parse(new CatalogDocument { Events = [schema] }.ToJson()).Events);

        Assert.Equal(schema.IncompatibleChanges, parsed.IncompatibleChanges);
        Assert.Equal(schema.RecordedChanges, parsed.RecordedChanges);
        Assert.Equal(Snapshot(2, Event(""" "total": { "type": "string" } """)).Events[0].ContentHash, parsed.ContentHash);
        Assert.Equal(1, (int?)JsonNode.Parse(new CatalogDocument { Events = [schema] }.ToJson())!["formatVersion"]);
    }

    [Fact]
    public void Document_WrittenBy09_LoadsWithTheSameHash()
    {
        // What InMemoryCatalogStore of the released 0.9.0 package wrote after a publish, and the hash it computed.
        var document = CatalogDocument.Parse("""
            {
              "formatVersion": 1,
              "events": [
                {
                  "x-ruleloom-event": "OrderPlaced",
                  "type": "object",
                  "properties": { "total": { "type": "number" } },
                  "x-ruleloom-scope": "orders",
                  "x-ruleloom-source": "orders-service",
                  "x-ruleloom-published-at": "2026-12-01T09:00:00.0000000+00:00"
                }
              ],
              "contexts": [], "variables": [], "operators": [], "actions": [], "problems": []
            }
            """);

        var schema = Assert.Single(document.Events);
        Assert.Empty(schema.IncompatibleChanges);
        Assert.Equal("8e4bf1a54e07816258e568181b618833f4a88219f574d844cda025d70623d702", schema.ContentHash);
    }

    [Theory]
    [InlineData("\"none\"")]
    [InlineData("[1, {}]")]
    [InlineData("""[{ "path": "total", "from": "money", "source": "s", "changedAt": "2026-12-01T09:00:00.0000000+00:00" }]""")]
    [InlineData("""[{ "path": "total", "from": "number", "to": "money", "source": "s", "changedAt": "2026-12-01T09:00:00.0000000+00:00" }]""")]
    [InlineData("""[{ "path": "total", "from": "number", "source": "s", "changedAt": "monday" }]""")]
    [InlineData("""[{ "path": "total", "path": "total", "from": "number", "source": "s", "changedAt": "2026-12-01T09:00:00.0000000+00:00" }]""")]
    public void Parse_ChangesItCantRead_AreIgnored(string changes)
    {
        var schema = EventSchemaDefinition.Parse($$"""{ "x-ruleloom-event": "OrderPlaced", "x-ruleloom-incompatible-changes": {{changes}} }""");

        Assert.Empty(schema.IncompatibleChanges);
        Assert.Empty(EventSchemaDefinition.Parse(schema.ToJson()).IncompatibleChanges);
        Assert.Equal(Event("").Fields, schema.Fields);
    }

    private const string Total = """ "total": { "type": "number" }, "grossTotal": { "type": "number" } """;
    private const string TextTotal = """ "total": { "type": "string" }, "grossTotal": { "type": "number" } """;
    private const string GrossTotal = """ "grossTotal": { "type": "number" } """;
    private const string Deprecated = """ "total": { "type": "number", "deprecated": true, "x-ruleloom-replaced-by": "grossTotal" }, "grossTotal": { "type": "number" } """;

    // A customer whose tier is replaced by another field.
    private static string Customer(string replacement, string keywords = "") => $$"""
        "customer": { "type": "object", {{keywords}} "properties": {
          "level": { "type": "string" }, "tier": { "type": "string", "deprecated": true, "x-ruleloom-replaced-by": "{{replacement}}" } } }
        """;

    private static IEnumerable<(string Path, string? ReplacedBy)> Replacements(ScopeReplacement replacement) => Replacements(replacement.Events[0].IncompatibleChanges);

    private static IEnumerable<(string Path, string? ReplacedBy)> Replacements(IEnumerable<IncompatibleChange> changes) => changes.Select(c => (c.Path, c.ReplacedBy));

    // The last of these versions of OrderPlaced, published one day after another from December 1st.
    private static ScopeReplacement Publish(params string[] versions) => Apply([.. versions.Select(fields => Event(fields))]);

    private static ScopeReplacement Apply(params EventSchemaDefinition[] versions)
    {
        var replacement = new ScopeReplacement([], [], [], []);
        for (var index = 0; index < versions.Length; index++)
            replacement = Snapshot(index + 1, versions[index]).ApplyTo(replacement.Events);

        return replacement;
    }

    private static CatalogScopeSnapshot Snapshot(int day, params EventSchemaDefinition[] events) => new("orders", "orders-service", Day(day), events);

    private static DateTimeOffset Day(int day) => new(2026, 12, day, 9, 0, 0, TimeSpan.Zero);

    private static IEnumerable<(string Path, FieldType From, FieldType? To, int Day)> Current(ScopeReplacement replacement) =>
        Describe(replacement.Events.Single(e => e.EventType == "OrderPlaced").IncompatibleChanges);

    private static IEnumerable<(string Path, FieldType From, FieldType? To, int Day)> Describe(IEnumerable<IncompatibleChange> changes) =>
        changes.Select(c => (c.Path, c.From, c.To, c.ChangedAt.Day));

    private static EventSchemaDefinition Event(string fields, string type = "OrderPlaced") =>
        EventSchemaDefinition.Parse($$"""{ "x-ruleloom-event": "{{type}}", "type": "object", "properties": { {{fields}} } }""");

    private static string Field(FieldType type) => "\"field\": " + type switch
    {
        FieldType.DateTime => """{ "type": "string", "format": "date-time" }""",
        FieldType.Date => """{ "type": "string", "format": "date" }""",
        FieldType.Enum => """{ "enum": ["Placed", "Paid"] }""",
        FieldType.Any => "true",
        _ => $$"""{ "type": "{{type.ToString().ToLowerInvariant()}}" }"""
    };
}
