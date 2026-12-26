using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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
        Source = document.ContainsKey(SchemaGenerator.SourceKeyword)
            ? SchemaReader.ReadName(document, SchemaGenerator.SourceKeyword, "An event schema's source")
            : null;
        PublishedAt = ReadInstant(document, SchemaGenerator.PublishedAtKeyword);
        RemovedAt = ReadInstant(document, SchemaGenerator.RemovedAtKeyword);
        IsDeprecated = SchemaReader.IsDeprecated(document);
        DeprecationReason = IsDeprecated ? SchemaReader.Text(document, SchemaGenerator.DeprecationReasonKeyword) : null;
        RecordedChanges = SchemaChanges.Read(document, EventType);
        IncompatibleChanges = SchemaChanges.Reported(RecordedChanges);
        ContentHash = HashContent(document);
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

    /// <summary>Who published the schema (e.g. the producer service), <c>x-ruleloom-source</c>; <c>null</c> for a schema
    /// defined in code where the catalog is built.</summary>
    public string? Source { get; }

    /// <summary>When this version of the schema was published (<c>x-ruleloom-published-at</c>); <c>null</c> when it wasn't.</summary>
    public DateTimeOffset? PublishedAt { get; }

    /// <summary>
    /// When the event disappeared from its producer's published scope (<c>x-ruleloom-removed-at</c>); <c>null</c> while
    /// it's published. A removed event is kept, so rules on it can be reported as broken instead of silently never firing.
    /// </summary>
    public DateTimeOffset? RemovedAt { get; }

    /// <summary>Whether the event is going away (<c>deprecated</c>): rules on it stay valid, with a warning. A removed event
    /// keeps it, so it tells whether the removal was announced.</summary>
    public bool IsDeprecated { get; }

    /// <summary>Why it's deprecated, if given (<c>x-ruleloom-deprecation-reason</c>).</summary>
    public string? DeprecationReason { get; }

    /// <summary>
    /// The fields that publishes removed or gave another type, in ways that existing rules may not work with, and that
    /// aren't back yet (<c>x-ruleloom-incompatible-changes</c>). <see cref="CatalogScopeSnapshot.ApplyTo"/> records them.
    /// While an object or list is gone or has another type, the fields that were inside it aren't listed separately, except
    /// those with a replacement of their own.
    /// </summary>
    public IReadOnlyList<IncompatibleChange> IncompatibleChanges { get; }

    // Every recorded change, including those inside a removed or changed object or list.
    internal IReadOnlyList<IncompatibleChange> RecordedChanges { get; }

    /// <summary>
    /// A hash of the schema's content (everything but its source, publish time, removal and incompatible changes), so a
    /// store can tell a changed schema from the same one published again.
    /// </summary>
    public string ContentHash { get; }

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

    /// <summary>The same schema as published by <paramref name="source"/> at <paramref name="publishedAt"/>: no longer
    /// removed, and without recorded <see cref="IncompatibleChanges"/>.</summary>
    public EventSchemaDefinition Published(string source, DateTimeOffset publishedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        var document = CopyDocument();
        document[SchemaGenerator.SourceKeyword] = source;
        document[SchemaGenerator.PublishedAtKeyword] = WriteInstant(publishedAt);
        document.Remove(SchemaGenerator.RemovedAtKeyword);
        document.Remove(SchemaGenerator.IncompatibleChangesKeyword);
        return new EventSchemaDefinition(document);
    }

    /// <summary>The same schema marked removed from its producer's scope at <paramref name="removedAt"/>.</summary>
    public EventSchemaDefinition Removed(DateTimeOffset removedAt)
    {
        var document = CopyDocument();
        document[SchemaGenerator.RemovedAtKeyword] = WriteInstant(removedAt);
        return new EventSchemaDefinition(document);
    }

    // The same schema with another source and nothing else changed; itself when the source already owns it.
    internal EventSchemaDefinition OwnedBy(string source)
    {
        if (string.Equals(Source, source, StringComparison.OrdinalIgnoreCase))
            return this;

        var document = CopyDocument();
        document[SchemaGenerator.SourceKeyword] = source;
        return new EventSchemaDefinition(document);
    }

    // The same schema with these recorded changes instead of its own.
    internal EventSchemaDefinition WithRecordedChanges(IReadOnlyList<IncompatibleChange> changes)
    {
        var document = CopyDocument();
        document.Remove(SchemaGenerator.IncompatibleChangesKeyword);
        if (changes.Count > 0)
            document[SchemaGenerator.IncompatibleChangesKeyword] = SchemaChanges.Write(changes);
        return new EventSchemaDefinition(document);
    }

    internal static string WriteInstant(DateTimeOffset instant) =>
        instant.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset? ReadInstant(JsonObject document, string keyword) =>
        !document.ContainsKey(keyword) ? null
        : TryReadInstant(SchemaReader.String(document, keyword), out var instant) ? instant
        : throw new JsonException($"'{keyword}' must be a round-trip ISO 8601 date-time.");

    internal static bool TryReadInstant(string? text, out DateTimeOffset instant) =>
        DateTimeOffset.TryParseExact(text, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out instant);

    private static string HashContent(JsonObject document)
    {
        var content = (JsonObject)document.DeepClone();
        content.Remove(SchemaGenerator.SourceKeyword);
        content.Remove(SchemaGenerator.PublishedAtKeyword);
        content.Remove(SchemaGenerator.RemovedAtKeyword);
        content.Remove(SchemaGenerator.IncompatibleChangesKeyword);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content.ToJsonString())));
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
