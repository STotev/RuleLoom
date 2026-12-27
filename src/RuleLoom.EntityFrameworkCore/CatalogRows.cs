using System.Text.Json;
using RuleLoom.Schemas;

namespace RuleLoom.EntityFrameworkCore;

// Not sealed: with UseLazyLoadingProxies, EF Core derives a proxy from every entity type in the application's model.

/// <summary>
/// The one row that holds the store's version. Updating it is also the lock that makes writers take turns.
/// </summary>
internal class CatalogVersion
{
    public const int OnlyId = 1;

    public int Id { get; set; }

    public long Version { get; set; }
}

/// <summary>
/// What one write changed, for SQL queries.
/// </summary>
internal class CatalogRevision
{
    /// <summary>The version the write produced.</summary>
    public long Version { get; set; }

    /// <summary>Tells this write from another one that got the same version after this one failed.</summary>
    public Guid WriteId { get; set; }

    public DateTimeOffset ChangedAt { get; set; }

    public string? Scope { get; set; }

    public string? Source { get; set; }

    public List<string> Added { get; set; } = [];

    public List<string> Changed { get; set; } = [];

    public List<string> Removed { get; set; } = [];

    /// <summary>A catalog document with the affected entries as they were.</summary>
    public string Before { get; set; } = "";
}

/// <summary>
/// An event, context, operator or action. The keys are upper case, so that names match ignoring case.
/// </summary>
internal class CatalogEntry
{
    public const int MaxNameLength = 256;
    public const string Event = "event";

    public string Kind { get; set; } = "";

    /// <summary>Empty without a scope: a key can't be null.</summary>
    public string ScopeKey { get; set; } = "";

    public string NameKey { get; set; } = "";

    public string? Scope { get; set; }

    public string Name { get; set; } = "";

    /// <summary>The entry's JSON as in a catalog document.</summary>
    public string Definition { get; set; } = "";

    public static string KeyOf(string? name) => name?.ToUpperInvariant() ?? "";

    /// <summary>The entry in a revision's lists.</summary>
    public static string Describe(string kind, EventKey key) => $"{kind} {key}";

    public override string ToString() => Describe(Kind, new EventKey(Scope, Name));

    /// <summary>The document's entries; its other sections aren't stored.</summary>
    /// <exception cref="ArgumentException">An operator or action has no name, or a name is too long or contains a NUL character.</exception>
    public static List<CatalogEntry> From(CatalogDocument document) =>
    [
        .. document.Events.Select(e => Create(Event, e.Key.Scope, e.EventType, e.ToJson())),
        .. document.Contexts.Select(c => Create("context", null, c.Name, c.ToJson())),
        .. document.Operators.Select(o => Create("operator", null, o.Name, FirstItem(new CatalogDocument { Operators = [o] }, "operators"))),
        .. document.Actions.Select(a => Create("action", null, a.Name, FirstItem(new CatalogDocument { Actions = [a] }, "actions")))
    ];

    /// <summary>The entries as a document, in a fixed order.</summary>
    public static CatalogDocument ToDocument(IEnumerable<CatalogEntry> entries)
    {
        var definitions = entries
            .OrderBy(e => e.ScopeKey, StringComparer.Ordinal).ThenBy(e => e.NameKey, StringComparer.Ordinal)
            .ToLookup(e => e.Kind, e => e.Definition);
        string Section(string kind) => string.Join(',', definitions[kind]);

        return CatalogDocument.Parse(
            $$"""
            {
              "events": [{{Section(Event)}}], "contexts": [{{Section("context")}}],
              "operators": [{{Section("operator")}}], "actions": [{{Section("action")}}]
            }
            """);
    }

    /// <summary>
    /// Whether both have the same content. Other text can still be the same JSON: line endings depend on the operating
    /// system that wrote it, and a script may have formatted it.
    /// </summary>
    public bool HasSameContent(CatalogEntry other) =>
        Definition == other.Definition || From(ToDocument([this])).Single().Definition == other.Definition;

    private static CatalogEntry Create(string kind, string? scope, string name, string definition)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Every operator and action needs a name.");

        if (name.Length > MaxNameLength || scope?.Length > MaxNameLength)
            throw new ArgumentException($"The {kind} '{new EventKey(scope, name)}' can't be stored: names and scopes can have up to {MaxNameLength} characters.");

        // PostgreSQL's text can't contain it. In the definition it's escaped.
        if (name.Contains('\0') || scope?.Contains('\0') == true)
            throw new ArgumentException($"The {kind} '{new EventKey(scope, name)}' can't be stored: names and scopes can't contain a NUL character.");

        return new CatalogEntry { Kind = kind, ScopeKey = KeyOf(scope), NameKey = KeyOf(name), Scope = scope, Name = name, Definition = definition };
    }

    private static string FirstItem(CatalogDocument document, string section)
    {
        using var json = JsonDocument.Parse(document.ToJson());
        return json.RootElement.GetProperty(section)[0].GetRawText();
    }
}
