using System.Text.Json;
using System.Text.Json.Nodes;

namespace RuleLoom.Schemas;

/// <summary>
/// An event's schema: its type, the fields of its subject and its contexts. Built by <see cref="EventSchema{T}"/> or
/// read from JSON; written as a JSON Schema 2020-12 document with RuleLoom keywords.
/// </summary>
public sealed class EventSchemaDefinition : SchemaDefinition
{
    internal EventSchemaDefinition(JsonObject document) : base(document)
    {
        EventType = SchemaReader.ReadName(document, SchemaGenerator.EventKeyword, "An event schema");
        Scope = document.ContainsKey(SchemaGenerator.ScopeKeyword)
            ? SchemaReader.ReadName(document, SchemaGenerator.ScopeKeyword, "An event schema's scope")
            : null;
        Fields = SchemaReader.ReadFields(document, document);
        Contexts = SchemaReader.ReadContexts(document);
        Subject = SchemaReader.ReadSubject(document);
    }

    /// <summary>The event type rules are written for.</summary>
    public string EventType { get; }

    /// <summary>The service or module the event belongs to (<c>x-ruleloom-scope</c>); <c>null</c> for none.</summary>
    public string? Scope { get; }

    /// <summary>The event's identity: its scope and type.</summary>
    public EventKey Key => new(Scope, EventType);

    /// <summary>The contexts the event's rules can use with <c>@name</c> paths.</summary>
    public IReadOnlyList<ContextDefinition> Contexts { get; }

    /// <summary>The entity the event is about, and how to load it now; <c>null</c> when the schema declares none.</summary>
    public SubjectDefinition? Subject { get; }

    /// <summary>The same schema in <paramref name="scope"/> (<c>null</c> or empty for none).</summary>
    public EventSchemaDefinition WithScope(string? scope)
    {
        var document = CopyDocument();

        if (string.IsNullOrWhiteSpace(scope))
            document.Remove(SchemaGenerator.ScopeKeyword);
        else
            document[SchemaGenerator.ScopeKeyword] = scope;

        return new EventSchemaDefinition(document);
    }

    /// <summary>
    /// Reads an event schema written by <see cref="SchemaDefinition.ToJson"/>.
    /// </summary>
    /// <exception cref="JsonException">The JSON isn't an event schema.</exception>
    public static EventSchemaDefinition Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        return SchemaJson.Read(() => new EventSchemaDefinition(SchemaJson.ParseObject(json, "An event schema")));
    }
}
