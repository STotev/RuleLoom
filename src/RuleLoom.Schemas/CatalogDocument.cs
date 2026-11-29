using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RuleLoom.Schemas;

/// <summary>
/// A catalog written as one document: its time zone, event schemas, context schemas, variables, operators, actions and problems. It is what a
/// catalog store keeps and what authoring UIs read. Every section is optional, so a document can hold only some of them
/// (e.g. the event schemas a producer defines).
/// </summary>
public sealed class CatalogDocument
{
    /// <summary>
    /// The version of the document's format this RuleLoom writes and reads (<c>formatVersion</c>). It changes only when
    /// the format changes in a way older readers can't ignore; stores can migrate documents by it.
    /// </summary>
    public const int FormatVersion = 1;

    /// <summary>Creates a document from its entries.</summary>
    /// <exception cref="InvalidOperationException">Two entries of one kind have the same name (ignoring case).</exception>
    public CatalogDocument(
        IEnumerable<EventSchemaDefinition>? events = null,
        IEnumerable<ContextSchemaDefinition>? contexts = null,
        IEnumerable<CatalogOperator>? operators = null,
        IEnumerable<CatalogAction>? actions = null,
        IEnumerable<CatalogProblem>? problems = null,
        string? timeZone = null,
        IEnumerable<CatalogVariable>? variables = null)
    {
        TimeZone = timeZone;
        Events = Distinct(events, e => e.Key, "Event");
        Contexts = Distinct(contexts, c => c.Name, "Context");
        Operators = Distinct(operators, o => o.Name, "Operator");
        Actions = Distinct(actions, a => a.Name, "Action");
        Problems = problems?.ToList() ?? [];
        Variables = Distinct(variables, v => v.Name, "Variable");
    }

    /// <summary>
    /// The id of the time zone date-times without an offset are read in (e.g. <c>Europe/Sofia</c>), so a UI shows them
    /// as the engine reads them; <c>null</c> when the document doesn't say.
    /// </summary>
    public string? TimeZone { get; }

    /// <summary>The event schemas.</summary>
    public IReadOnlyList<EventSchemaDefinition> Events { get; }

    /// <summary>The context schemas, each named after the provider it describes.</summary>
    public IReadOnlyList<ContextSchemaDefinition> Contexts { get; }

    /// <summary>The operators rule conditions can use.</summary>
    public IReadOnlyList<CatalogOperator> Operators { get; }

    /// <summary>The actions rules can run.</summary>
    public IReadOnlyList<CatalogAction> Actions { get; }

    /// <summary>The broken links found in store-contributed entries when the catalog was built.</summary>
    public IReadOnlyList<CatalogProblem> Problems { get; }

    /// <summary>The variables rule paths can start with (<c>$current</c>, <c>$previous</c>, <c>$event</c>).</summary>
    public IReadOnlyList<CatalogVariable> Variables { get; }

    /// <summary>
    /// Writes the document as JSON: an object with <c>formatVersion</c>, <c>timeZone</c> (when known), <c>events</c> and <c>contexts</c> (JSON Schema documents),
    /// <c>variables</c>, <c>operators</c>, <c>actions</c> and <c>problems</c>.
    /// </summary>
    public string ToJson()
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, SchemaJson.WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formatVersion", FormatVersion);

            if (TimeZone is not null)
                writer.WriteString("timeZone", TimeZone);

            writer.WriteStartArray("events");
            foreach (var schema in Events)
                schema.WriteTo(writer);
            writer.WriteEndArray();

            writer.WriteStartArray("contexts");
            foreach (var schema in Contexts)
                schema.WriteTo(writer);
            writer.WriteEndArray();

            writer.WriteStartArray("variables");
            foreach (var variable in Variables)
            {
                writer.WriteStartObject();
                WriteNames(writer, variable.Name, variable.Label, variable.Description);
                writer.WriteBoolean("previousState", variable.HasPreviousState);
                if (variable.Schema is { } schema)
                {
                    writer.WritePropertyName("schema");
                    schema.WriteTo(writer);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteStartArray("operators");
            foreach (var @operator in Operators)
            {
                writer.WriteStartObject();
                WriteNames(writer, @operator.Name, @operator.Label, @operator.Description);
                writer.WriteNumber("minOperands", @operator.MinOperands);
                if (@operator.MaxOperands is { } max)
                    writer.WriteNumber("maxOperands", max);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteStartArray("actions");
            foreach (var action in Actions)
            {
                writer.WriteStartObject();
                WriteNames(writer, action.Name, action.Label, action.Description);
                if (action.Parameters is { } parameters)
                {
                    writer.WritePropertyName("parameters");
                    parameters.WriteTo(writer);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteStartArray("problems");
            foreach (var problem in Problems)
            {
                writer.WriteStartObject();
                writer.WriteString("kind", problem.Kind == CatalogEntryKind.Event ? "event" : "context");
                writer.WriteString("name", problem.Name);
                writer.WriteString("message", problem.Message);
                if (problem.Scope is not null)
                    writer.WriteString("scope", problem.Scope);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// Reads a document written by <see cref="ToJson"/>. Missing sections are empty.
    /// </summary>
    /// <exception cref="JsonException">The JSON isn't a catalog document, or two entries of one kind have the same
    /// name.</exception>
    public static CatalogDocument Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        return SchemaJson.Read(() =>
        {
            var document = SchemaJson.ParseObject(json, "A catalog document");

            // Documents written before the format was versioned have no version: they're version 1.
            if ((int?)document["formatVersion"] is > FormatVersion and var version)
                throw new JsonException($"The catalog document has format version {version}; this RuleLoom reads up to {FormatVersion}.");

            try
            {
                return new CatalogDocument(
                    Items(document, "events").Select(item => new EventSchemaDefinition(item)).ToList(),
                    Items(document, "contexts").Select(item => new ContextSchemaDefinition(item)).ToList(),
                    Items(document, "operators").Select(item => new CatalogOperator(
                        Name(item, "An operator"), SchemaReader.String(item, "label"), SchemaReader.String(item, "description"),
                        (int?)item["minOperands"] ?? 0, (int?)item["maxOperands"])).ToList(),
                    Items(document, "actions").Select(item => new CatalogAction(
                        Name(item, "An action"), SchemaReader.String(item, "label"), SchemaReader.String(item, "description"),
                        Schema(item, "parameters", "The parameters of action"))).ToList(),
                    Items(document, "problems").Select(item => new CatalogProblem(
                        SchemaReader.String(item, "kind") switch
                        {
                            "event" => CatalogEntryKind.Event,
                            "context" => CatalogEntryKind.Context,
                            var kind => throw new JsonException($"A problem's kind must be 'event' or 'context', not '{kind}'.")
                        },
                        Name(item, "A problem"), SchemaReader.String(item, "message") ?? "", SchemaReader.String(item, "scope"))).ToList(),
                    SchemaReader.String(document, "timeZone"),
                    Items(document, "variables").Select(item => new CatalogVariable(
                        Name(item, "A variable"), SchemaReader.String(item, "label"), SchemaReader.String(item, "description"),
                        (bool?)item["previousState"] ?? false, Schema(item, "schema", "The schema of variable"))).ToList());
            }
            catch (InvalidOperationException ex)
            {
                throw new JsonException(ex.Message, ex);
            }
        });
    }

    private static List<T> Distinct<T>(IEnumerable<T>? items, Func<T, string> name, string kind) =>
        Distinct(items, name, kind, StringComparer.OrdinalIgnoreCase);

    private static List<T> Distinct<T>(IEnumerable<T>? items, Func<T, EventKey> key, string kind) =>
        Distinct(items, key, kind, EqualityComparer<EventKey>.Default);

    private static List<T> Distinct<T, TKey>(IEnumerable<T>? items, Func<T, TKey> name, string kind, IEqualityComparer<TKey> comparer)
    {
        var list = items?.ToList() ?? [];

        if (list.GroupBy(name, comparer).FirstOrDefault(g => g.Count() > 1) is { } duplicate)
            throw new InvalidOperationException($"{kind} '{duplicate.Key}' appears more than once in the catalog document.");

        return list;
    }

    // The section's objects, detached from the document so they can be kept without copying.
    private static List<JsonObject> Items(JsonObject document, string section)
    {
        switch (document[section])
        {
            case null:
                return [];
            case JsonArray array:
                var items = array.Select((node, index) => node as JsonObject
                    ?? throw new JsonException($"Item {index} of '{section}' must be a JSON object.")).ToList();
                array.Clear();
                return items;
            default:
                throw new JsonException($"'{section}' must be a JSON array.");
        }
    }

    // An entry's schema (an action's parameters, a variable's fields), detached from the document like the section items.
    private static ParametersSchemaDefinition? Schema(JsonObject item, string key, string what)
    {
        switch (item[key])
        {
            case null:
                return null;
            case JsonObject schema:
                item.Remove(key);
                return new ParametersSchemaDefinition(schema);
            default:
                throw new JsonException($"{what} '{SchemaReader.String(item, "name")}' must be a JSON object.");
        }
    }

    private static string Name(JsonObject item, string what) =>
        SchemaReader.String(item, "name") is { Length: > 0 } name ? name : throw new JsonException($"{what} needs a 'name'.");

    private static void WriteNames(Utf8JsonWriter writer, string name, string? label, string? description)
    {
        writer.WriteString("name", name);
        if (label is not null)
            writer.WriteString("label", label);
        if (description is not null)
            writer.WriteString("description", description);
    }
}
