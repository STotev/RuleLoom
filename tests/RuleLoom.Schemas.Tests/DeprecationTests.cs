using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace RuleLoom.Schemas.Tests;

public class DeprecationTests
{
    [Fact]
    public void Build_DeprecatedEventAndFields_RoundTripWithReasonAndReplacement()
    {
        var built = new PaymentTakenSchema().Build();

        foreach (var schema in new[] { built, EventSchemaDefinition.Parse(built.ToJson()), Assert.Single(CatalogDocument.Parse(new CatalogDocument { Events = [built] }.ToJson()).Events) })
        {
            Assert.Equal((true, "Use PaymentCaptured"), (schema.IsDeprecated, schema.DeprecationReason));
            Assert.Equal((true, "Excludes tax", "newPrice"), Deprecation(schema, "oldPrice"));
            Assert.Equal((true, null, "payer.contact.email"), Deprecation(schema, "payer", "mail"));
            Assert.Equal((true, null, null), Deprecation(schema, "payer", "fax"));
            Assert.Equal((false, null, null), Deprecation(schema, "newPrice"));
            Assert.Equal((false, null, null), Deprecation(schema, "payer"));
            Assert.Equal((false, null, null), Deprecation(schema, "payer", "contact", "email"));
        }

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            { "type": "number", "title": "Price", "deprecated": true, "x-ruleloom-deprecation-reason": "Excludes tax", "x-ruleloom-replaced-by": "newPrice" }
            """), JsonNode.Parse(built.ToJson())!["properties"]!["oldPrice"]));
    }

    [Fact]
    public void Build_Replacement_IsWrittenWithSerializedNames()
    {
        var snakeCase = new PaymentTakenSchema().Build(new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });

        Assert.Equal("new_price", Deprecation(snakeCase, "old_price").ReplacedBy);
        Assert.Equal("payer.contact.email", Deprecation(snakeCase, "payer", "mail").ReplacedBy);   // [JsonPropertyName] on Contact.EmailAddress
    }

    [Fact]
    public void Build_OrderOfCalls_DoesntMatter()
    {
        var reasonFirst = Schema(s => { s.Set(p => p.OldPrice).Deprecated("Excludes tax"); s.Replace(p => p.NewPrice, p => p.OldPrice).Label("Price"); });
        var replacementFirst = Schema(s => { s.Replace(p => p.NewPrice, p => p.OldPrice); s.Set(p => p.OldPrice).Deprecated("Excludes tax").Deprecated(); s.Set(p => p.NewPrice).Label("Price"); });

        Assert.Equal(reasonFirst.ToJson(), replacementFirst.ToJson());
        Assert.Equal((true, "Excludes tax", "newPrice"), Deprecation(reasonFirst, "oldPrice"));
        Assert.Equal("Price", Assert.Single(reasonFirst.Fields, f => f.Name == "newPrice").Label);
    }

    [Fact]
    public void Build_IgnoredDeprecatedField_IsLeftOut()
    {
        var schema = Schema(s => { s.Replace(p => p.NewPrice, p => p.OldPrice); s.Set(p => p.OldPrice).Ignore(); });

        Assert.DoesNotContain(schema.Fields, f => f.Name == "oldPrice");
        Assert.DoesNotContain("deprecated", schema.ToJson());
    }

    [Fact]
    public void Build_RetiredChain_CanIgnoreEveryReplacedField()
    {
        var schema = Schema(s =>
        {
            s.Replace(p => p.OldPrice, p => p.Note);
            s.Replace(p => p.NewPrice, p => p.OldPrice);
            s.Set(p => p.Note).Ignore();
            s.Set(p => p.OldPrice).Ignore();
        });

        Assert.DoesNotContain(schema.Fields, f => f.Name is "note" or "oldPrice" || f.IsDeprecated);
    }

    // Configuring a field inside an ignored one was always rejected; deprecating it is no different.
    [Fact]
    public void Build_DeprecatedFieldInsideAnIgnoredOne_Throws()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Schema(s => { s.Replace(p => p.Note, p => p.Payer.Mail); s.Set(p => p.Payer).Ignore(); }));

        Assert.Equal("Field 'Payer.Mail' of Payment is inside ignored field 'Payer'.", error.Message);
    }

    [Fact]
    public void ContentHash_ChangesOnlyWithDeprecation()
    {
        var plain = Schema(_ => { });
        var deprecated = Schema(s => s.Set(p => p.OldPrice).Deprecated());
        var replaced = Schema(s => s.Replace(p => p.NewPrice, p => p.OldPrice));

        Assert.DoesNotContain("deprecat", plain.ToJson());
        Assert.Equal(3, new[] { plain, deprecated, replaced }.Select(s => s.ContentHash).Distinct().Count());
        // What the released 0.9.0 package computes for the same schema class.
        Assert.Equal("4fa0514d961733cda89fd0b7968399c605c0823ba63820635175508e874fc628", plain.ContentHash);
    }

    [Fact]
    public void FieldDefinition_Deprecation_IsPartOfEquality()
    {
        var field = new FieldDefinition { Name = "total", Type = FieldType.Number, IsDeprecated = true, DeprecationReason = "Excludes tax", ReplacedBy = "grossTotal" };

        Assert.Equal(field with { }, field);
        Assert.Equal((field with { }).GetHashCode(), field.GetHashCode());
        Assert.NotEqual(field with { IsDeprecated = false }, field);
        Assert.NotEqual(field with { DeprecationReason = null }, field);
        Assert.NotEqual(field with { ReplacedBy = null }, field);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("null")]
    [InlineData("\"yes\"")]
    [InlineData("{ \"since\": 2 }")]
    public void Parse_DeprecatedByAnotherTool_OnlyTrueCounts(string value)
    {
        var keywords = $$""" "deprecated": {{value}}, "x-ruleloom-deprecation-reason": "Old", "x-ruleloom-replaced-by": "b" """;

        var schema = EventSchemaDefinition.Parse($$"""{ "x-ruleloom-event": "E", {{keywords}}, "properties": { "a": { "type": "string", {{keywords}} } } }""");

        Assert.Equal((false, null), (schema.IsDeprecated, schema.DeprecationReason));
        Assert.Equal((false, null, null), Deprecation(schema, "a"));
    }

    [Theory]
    [InlineData("5")]
    [InlineData("\" \"")]
    [InlineData("null")]
    public void Parse_ReasonOrReplacementItCantRead_IsIgnored(string value)
    {
        var schema = EventSchemaDefinition.Parse($$"""
            { "x-ruleloom-event": "E", "deprecated": true, "x-ruleloom-deprecation-reason": {{value}}, "properties": {
              "a": { "type": "string", "deprecated": true, "x-ruleloom-deprecation-reason": {{value}}, "x-ruleloom-replaced-by": {{value}} } } }
            """);

        Assert.Equal((true, null), (schema.IsDeprecated, schema.DeprecationReason));
        Assert.Equal((true, null, null), Deprecation(schema, "a"));
    }

    [Fact]
    public void Parse_FieldOfTheRepeatedEventType_IsntDeprecatedWithTheEvent()
    {
        var schema = EventSchemaDefinition.Parse("""{ "x-ruleloom-event": "E", "type": "object", "deprecated": true, "properties": { "parent": { "$ref": "#" } } }""");

        Assert.True(schema.IsDeprecated);
        Assert.False(Assert.Single(schema.Fields).IsDeprecated);
    }

    [Fact]
    public void Removed_DeprecatedEvent_StaysDeprecated()
    {
        var removed = new PaymentTakenSchema().Build().Published("payments-service", DateTimeOffset.UnixEpoch).Removed(DateTimeOffset.UnixEpoch.AddDays(1));

        Assert.Equal((true, "Use PaymentCaptured"), (removed.IsDeprecated, removed.DeprecationReason));
    }

    [Fact]
    public void ContextsAndParameters_CanDeprecateFields()
    {
        var parameters = new ParametersSchema<Payer>();
        parameters.Parameter(p => p.Fax).Deprecated("Use mail");

        Assert.Equal("Use mail", ParametersSchemaDefinition.Parse(parameters.Build().ToJson()).Fields.Single(f => f.IsDeprecated).DeprecationReason);
        Assert.Equal("fax", ContextSchemaDefinition.Parse(new PayerSchema().Build("payers", isMany: true).ToJson()).Fields.Single(f => f.IsDeprecated).Name);
    }

    public static TheoryData<string, Action<TestSchema>> InvalidReplacements() => new()
    {
        { "Field 'OldPrice' of Payment can't replace 'OldPrice': a field can't replace itself.", s => s.Replace(p => p.OldPrice, p => p.OldPrice) },
        { "Field 'NewPrice' of Payment can't replace 'OldPrice': it's ignored, so rules can't use it.", s => { s.Replace(p => p.NewPrice, p => p.OldPrice); s.Set(p => p.NewPrice).Ignore(); } },
        { "Field 'Payer.Mail' of Payment is inside ignored field 'Payer'.", s => { s.Set(p => p.Payer).Ignore(); s.Replace(p => p.Payer.Mail, p => p.Note); } },
        { "Field 'Secret' of Payment isn't serialized ('Secret' isn't written, e.g. [JsonIgnore]).", s => s.Replace(p => p.Secret, p => p.OldPrice) },
        { "Field 'Payer.Mail' of Payment can't replace 'Payer': it's inside that field or is itself replaced by it.", s => s.Replace(p => p.Payer.Mail, p => p.Payer) },
        { "Field 'OldPrice' of Payment can't replace 'NewPrice': it's inside that field or is itself replaced by it.", s => { s.Replace(p => p.NewPrice, p => p.OldPrice); s.Replace(p => p.OldPrice, p => p.NewPrice); } },
        // Note leads into the loop without being part of it.
        { "Field 'NewPrice' of Payment can't replace 'OldPrice': it's inside that field or is itself replaced by it.", s => { s.Set(p => p.Note); s.Replace(p => p.OldPrice, p => p.Note); s.Replace(p => p.NewPrice, p => p.OldPrice); s.Replace(p => p.OldPrice, p => p.NewPrice); } }
    };

    [Theory]
    [MemberData(nameof(InvalidReplacements), DisableDiscoveryEnumeration = true)]
    public void Build_InvalidReplacement_Throws(string message, Action<TestSchema> configure)
    {
        Assert.Equal(message, Assert.Throws<InvalidOperationException>(() => Schema(configure)).Message);
    }

    [Fact]
    public void Build_ReplacementNoRulePathCanName_Throws()
    {
        Assert.Equal("Field 'Price' of Dotted can't replace 'Old': no rule path can contain its JSON name 'net.price'.",
            Assert.Throws<InvalidOperationException>(() => new DottedSchema().Build()).Message);
        Assert.Equal("Field 'Payer.Mail' of Bracketed can't replace 'Old': no rule path can contain its JSON name 'payers[]'.",
            Assert.Throws<InvalidOperationException>(() => new BracketedSchema().Build()).Message);
    }

    [Fact]
    public void Build_ChainOfReplacements_IsAllowed()
    {
        var schema = Schema(s => { s.Set(p => p.Note); s.Replace(p => p.OldPrice, p => p.Note); s.Replace(p => p.NewPrice, p => p.OldPrice); });

        Assert.Equal(("oldPrice", "newPrice"), (Deprecation(schema, "note").ReplacedBy, Deprecation(schema, "oldPrice").ReplacedBy));
    }

    [Fact]
    public void Field_SecondReplacementForAField_Throws()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Schema(s => { s.Replace(p => p.NewPrice, p => p.OldPrice); s.Replace(p => p.Note, p => p.OldPrice); }));

        Assert.Contains("'OldPrice' already has another replacement", error.Message);
        Schema(s => { s.Replace(p => p.NewPrice, p => p.OldPrice); s.Replace(p => p.NewPrice, p => p.OldPrice); });   // the same one again is fine
    }

    [Fact]
    public void Deprecated_BlankReason_Throws()
    {
        Assert.Throws<ArgumentException>(() => Schema(s => s.Set(p => p.OldPrice).Deprecated(" ")));
    }

    private static (bool IsDeprecated, string? Reason, string? ReplacedBy) Deprecation(EventSchemaDefinition schema, params string[] path)
    {
        var field = path.Aggregate((Fields: schema.Fields, Found: (FieldDefinition?)null), (at, name) =>
        {
            var found = Assert.Single(at.Fields, f => f.Name == name);
            return (found.Fields, found);
        }).Found!;

        return (field.IsDeprecated, field.DeprecationReason, field.ReplacedBy);
    }

    private static EventSchemaDefinition Schema(Action<TestSchema> configure) => new TestSchema(configure).Build();

    public sealed class TestSchema : EventSchema<Payment>
    {
        internal TestSchema(Action<TestSchema> configure)
        {
            Event("PaymentTaken");
            configure(this);
        }

        internal FieldBuilder Set<TProperty>(System.Linq.Expressions.Expression<Func<Payment, TProperty>> property) => Field(property);

        internal FieldBuilder Replace<TNew, TOld>(System.Linq.Expressions.Expression<Func<Payment, TNew>> property,
            System.Linq.Expressions.Expression<Func<Payment, TOld>> deprecates) => Field(property, deprecates);
    }

    private sealed class PaymentTakenSchema : EventSchema<Payment>
    {
        public PaymentTakenSchema()
        {
            Event("PaymentTaken").Deprecated("Use PaymentCaptured");
            Field(p => p.OldPrice).Label("Price").Deprecated("Excludes tax");
            Field(p => p.NewPrice, deprecates: p => p.OldPrice);
            Field(p => p.Payer.Contact.EmailAddress, deprecates: p => p.Payer.Mail);
            Field(p => p.Payer.Fax).Deprecated();
        }
    }

    private sealed record Dotted(decimal Old, [property: JsonPropertyName("net.price")] decimal Price);

    private sealed class DottedSchema : EventSchema<Dotted>
    {
        public DottedSchema()
        {
            Event("Dotted");
            Field(d => d.Price, deprecates: d => d.Old);
        }
    }

    private sealed record Bracketed(string Old, [property: JsonPropertyName("payers[]")] Payer Payer);

    private sealed class BracketedSchema : EventSchema<Bracketed>
    {
        public BracketedSchema()
        {
            Event("Bracketed");
            Field(b => b.Payer.Mail, deprecates: b => b.Old);
        }
    }

    private sealed class PayerSchema : ContextSchema<Payer>
    {
        public PayerSchema() => Field(p => p.Fax).Deprecated();
    }

    public sealed class Payment
    {
        public decimal OldPrice { get; set; }
        public decimal NewPrice { get; set; }
        public string Note { get; set; } = "";
        public Payer Payer { get; set; } = new();
        [JsonIgnore] public string Secret { get; set; } = "";
    }

    public sealed class Payer
    {
        public string Mail { get; set; } = "";
        public string Fax { get; set; } = "";
        public Contact Contact { get; set; } = new();
    }

    public sealed class Contact
    {
        [JsonPropertyName("email")] public string EmailAddress { get; set; } = "";
    }
}
