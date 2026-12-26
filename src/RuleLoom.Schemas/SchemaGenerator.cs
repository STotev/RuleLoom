using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace RuleLoom.Schemas;

/// <summary>
/// Generates event and context documents with System.Text.Json's schema exporter and applies RuleLoom's layer: the
/// document kind, configured titles and descriptions, ignored fields and the contexts an event relates to.
/// </summary>
internal static class SchemaGenerator
{
    public const string SchemaUri = "https://json-schema.org/draft/2020-12/schema";
    public const string EventKeyword = "x-ruleloom-event";
    public const string ScopeKeyword = "x-ruleloom-scope";
    public const string SourceKeyword = "x-ruleloom-source";
    public const string PublishedAtKeyword = "x-ruleloom-published-at";
    public const string RemovedAtKeyword = "x-ruleloom-removed-at";
    public const string IncompatibleChangesKeyword = "x-ruleloom-incompatible-changes";
    public const string ContextsKeyword = "x-ruleloom-contexts";
    public const string ReferencedByKeyword = "x-ruleloom-referenced-by";
    public const string ProviderKeyword = "x-ruleloom-provider";
    public const string ContextKeyword = "x-ruleloom-context";
    public const string SubjectKeyword = "x-ruleloom-subject";
    public const string IdentityKeyword = "x-ruleloom-identity";

    public const string DeprecatedKeyword = "deprecated";
    public const string DeprecationReasonKeyword = "x-ruleloom-deprecation-reason";
    public const string ReplacedByKeyword = "x-ruleloom-replaced-by";

    private static readonly JsonSerializerOptions WebDefaults = Freeze(new JsonSerializerOptions(JsonSerializerDefaults.Web));

    // Prepared once per read-only options instance, so System.Text.Json's metadata cache is shared by every schema built
    // with them. Options that can still change are prepared on each build, so later changes aren't missed.
    private static readonly ConditionalWeakTable<JsonSerializerOptions, JsonSerializerOptions> Prepared = new();

    /// <summary>
    /// A read-only copy of <paramref name="options"/> (or the options themselves if they're read-only already), so
    /// several builds can share its prepared form.
    /// </summary>
    public static JsonSerializerOptions Freeze(JsonSerializerOptions options)
    {
        if (options.IsReadOnly)
            return options;

        var frozen = new JsonSerializerOptions(options);
        frozen.MakeReadOnly(populateMissingResolver: true);
        return frozen;
    }

    public static EventSchemaDefinition Generate(
        EventBuilder @event,
        Type subjectType,
        FieldConfigurations fields,
        IReadOnlyList<ContextDeclaration> contexts,
        SubjectDeclaration? subject,
        JsonSerializerOptions? options)
    {
        var serializer = Serializer(options);
        var document = Document(EventKeyword, @event.EventType, @event.ConfiguredLabel, @event.ConfiguredDescription);
        if (@event.IsDeprecated)
            Deprecate(document, @event.DeprecationReason);

        MoveMembers(GenerateType(subjectType, fields, serializer, subjectType.Name), document);

        if (contexts.Count > 0)
        {
            var contextNodes = new JsonObject();

            foreach (var context in contexts)
                contextNodes[context.Name] = DescribeContext(context, subjectType, serializer);

            document[ContextsKeyword] = contextNodes;
        }

        if (subject is not null)
        {
            var node = new JsonObject { [IdentityKeyword] = Reference(subject.Identity, subjectType, serializer, "the subject's identity") };
            if (subject.Provider is { } provider)
                node[ProviderKeyword] = provider;

            document[SubjectKeyword] = node;
        }

        return new EventSchemaDefinition(document);
    }

    public static ContextSchemaDefinition GenerateContext(
        string name,
        string? label,
        string? description,
        bool isMany,
        Type type,
        FieldConfigurations fields,
        JsonSerializerOptions? options)
    {
        var document = Document(ContextKeyword, name, label, description);
        var schema = GenerateType(type, fields, Serializer(options), $"context '{name}'");

        if (isMany)
        {
            // The element's references to itself now sit under "items".
            Rebase(schema, "#", "#/items");
            document["type"] = "array";
            document["items"] = schema;
        }
        else
        {
            MoveMembers(schema, document);
        }

        return new ContextSchemaDefinition(document);
    }

    public static ParametersSchemaDefinition GenerateParameters(Type type, FieldConfigurations fields)
    {
        var document = new JsonObject { ["$schema"] = SchemaUri };
        MoveMembers(GenerateType(type, fields, Serializer(ParametersSchemaDefinition.JsonOptions), "the action parameters"), document);
        return new ParametersSchemaDefinition(document);
    }

    /// <summary>The start of a schema document: its kind and name, title and description.</summary>
    private static JsonObject Document(string keyword, string name, string? label, string? description)
    {
        var document = new JsonObject
        {
            ["$schema"] = SchemaUri,
            [keyword] = name
        };

        if (label is not null)
            document["title"] = label;
        if (description is not null)
            document["description"] = description;

        return document;
    }

    private static JsonSerializerOptions Serializer(JsonSerializerOptions? options)
    {
        var source = options ?? WebDefaults;
        return source.IsReadOnly ? Prepared.GetValue(source, PrepareOptions) : PrepareOptions(source);
    }

    private static JsonObject DescribeContext(ContextDeclaration context, Type subjectType, JsonSerializerOptions serializer)
    {
        var node = new JsonObject();

        if (context.Label is { } label)
            node["title"] = label;
        if (context.Description is { } description)
            node["description"] = description;
        node[ProviderKeyword] = context.Provider ?? context.Name;

        if (context.Reference is { } reference)
            node[ReferencedByKeyword] = Reference(reference, subjectType, serializer, $"the reference of context '{context.Name}'");

        return node;
    }

    // A reference to the subject's fields: one JSON path, or named paths for a composite (anonymous object) reference.
    private static JsonNode Reference(LambdaExpression reference, Type subjectType, JsonSerializerOptions serializer, string owner)
    {
        var parts = PropertyChains.FromReference(reference)
            .Select(part => (Name: part.Name is null ? null : serializer.PropertyNamingPolicy?.ConvertName(part.Name) ?? part.Name,
                Path: string.Join('.', JsonPath(subjectType, part.Properties, serializer, owner))))
            .ToList();

        if (parts.GroupBy(part => part.Name).FirstOrDefault(group => group.Key is not null && group.Count() > 1) is { } duplicate)
            throw new InvalidOperationException($"Part '{duplicate.Key}' of {owner} appears more than once (after the naming policy).");

        return parts is [(null, var path)]
            ? JsonValue.Create(path)
            : new JsonObject(parts.Select(part => KeyValuePair.Create(part.Name!, (JsonNode?)part.Path)));
    }

    private static JsonObject GenerateType(Type type, FieldConfigurations fields, JsonSerializerOptions serializer, string owner)
    {
        var schema = serializer.GetJsonSchemaAsNode(type, new JsonSchemaExporterOptions { TreatNullObliviousAsNonNullable = true })
            as JsonObject ?? throw new InvalidOperationException($"{type.Name} can't be described as a JSON object.");

        if (!IsObject(schema))
            throw new InvalidOperationException($"{type.Name} ({owner}) must serialize as a JSON object.");

        schema["type"] = "object";
        InlineSiblingReferences(schema);

        var configured = fields.All
            .Select(entry => new ConfiguredField(JsonPath(type, entry.Properties, serializer, owner), entry.Properties, entry.Configuration))
            .ToList();

        var ignored = configured.Where(entry => entry.Configuration.Ignored).ToList();
        foreach (var entry in configured)
        {
            if (ignored.FirstOrDefault(i => i != entry && entry.IsAtOrInside(i)) is { } parent)
                throw new InvalidOperationException($"Field '{entry.Name}' of {owner} is inside ignored field '{parent.Name}'.");
        }

        // An ignored field isn't in the schema, so its replacement doesn't matter.
        var replacements = configured.Where(entry => entry.Configuration is { ReplacedBy: not null, Ignored: false })
            .ToDictionary(entry => entry, entry => configured.Single(other => other.Configuration == entry.Configuration.ReplacedBy));

        foreach (var entry in replacements.Keys)
            CheckReplacement(entry, replacements, owner);

        // Labels and descriptions first, then removals, so the order of configuration calls doesn't matter.
        foreach (var entry in configured.OrderBy(entry => entry.Configuration.Ignored))
            Apply(schema, entry, replacements.GetValueOrDefault(entry), owner);

        return schema;
    }

    /// <summary>Rules must be able to move to a deprecated field's replacement, and it must outlive that field.</summary>
    private static void CheckReplacement(ConfiguredField field, Dictionary<ConfiguredField, ConfiguredField> replacements, string owner)
    {
        var replacement = replacements[field];
        var problem = replacement == field ? "a field can't replace itself"
            : replacement.Configuration.Ignored ? "it's ignored, so rules can't use it"
            : replacement.Path.FirstOrDefault(name => !FieldDefinition.IsAddressable(name)) is { } name ? $"no rule path can contain its JSON name '{name}'"
            : LeadsBack() ? "it's inside that field or is itself replaced by it"
            : null;

        if (problem is not null)
            throw new InvalidOperationException($"Field '{replacement.Name}' of {owner} can't replace '{field.Name}': {problem}.");

        bool LeadsBack()
        {
            var visited = new HashSet<ConfiguredField>();   // a loop further on is reported for its own fields
            for (var next = replacement; next is not null && visited.Add(next); next = replacements.GetValueOrDefault(next))
            {
                if (next.IsAtOrInside(field))
                    return true;
            }

            return false;
        }
    }

    /// <summary>
    /// The exporter writes a <c>$ref</c> for every repeat of a type, also to a sibling property. Copies those targets in
    /// place, so the only references left point at an ancestor (a real cycle): removing an ignored field can't leave a
    /// reference to it, and readers only meet references for cycles.
    /// </summary>
    private static void InlineSiblingReferences(JsonObject root)
    {
        Visit(root, "#");

        void Visit(JsonNode? node, string pointer)
        {
            switch (node)
            {
                case JsonObject obj:
                    if (obj["$ref"] is JsonValue reference && reference.TryGetValue<string>(out var target) &&
                        !IsAncestor(target, pointer) && Resolve(root, target) is JsonObject resolved)
                    {
                        var copy = (JsonObject)resolved.DeepClone();
                        Rebase(copy, target, pointer);
                        obj.Remove("$ref");
                        foreach (var (name, value) in copy.ToList())
                        {
                            copy.Remove(name);
                            obj[name] ??= value;
                        }
                    }

                    foreach (var (name, value) in obj.ToList())
                        Visit(value, $"{pointer}/{name.Replace("~", "~0").Replace("/", "~1")}");
                    break;
                case JsonArray array:
                    for (var i = 0; i < array.Count; i++)
                        Visit(array[i], $"{pointer}/{i}");
                    break;
            }
        }

    }

    private static bool IsAncestor(string target, string pointer) =>
        target == "#" || pointer == target || pointer.StartsWith(target + "/", StringComparison.Ordinal);

    /// <summary>
    /// Makes references that pointed at or into <paramref name="from"/> point at or into <paramref name="to"/>.
    /// </summary>
    private static void Rebase(JsonNode? node, string from, string to)
    {
        switch (node)
        {
            case JsonObject obj:
                if (obj["$ref"] is JsonValue value && value.TryGetValue<string>(out var target) && IsAncestor(from, target))
                    obj["$ref"] = to + target[from.Length..];
                foreach (var (_, child) in obj)
                    Rebase(child, from, to);
                break;
            case JsonArray array:
                foreach (var child in array)
                    Rebase(child, from, to);
                break;
        }
    }

    internal static JsonNode? Resolve(JsonNode root, string pointer)
    {
        if (!pointer.StartsWith('#'))
            return null;

        JsonNode? node = root;
        foreach (var segment in pointer[1..].Split('/', StringSplitOptions.RemoveEmptyEntries))
            node = node is JsonObject obj ? obj[segment.Replace("~1", "/").Replace("~0", "~")] : null;

        return node;
    }

    private static void Apply(JsonObject schema, ConfiguredField configured, ConfiguredField? replacement, string owner)
    {
        var (path, configuration) = (configured.Path, configured.Configuration);
        var parent = schema;
        JsonObject? field = null;

        for (var i = 0; i < path.Count; i++)
        {
            var reason = parent switch
            {
                _ when parent["$ref"] is not null => "it's below a repeated type",
                _ when parent["properties"] is not JsonObject => "it's inside a dictionary or an object without fields",
                _ when parent["properties"]![path[i]] is null => $"'{path[i]}' isn't serialized, e.g. [JsonIgnore]",
                _ => null
            };

            if (reason is not null)
            {
                throw new InvalidOperationException(
                    $"Field '{configured.Name}' of {owner} has no place in the schema: {reason}.");
            }

            // An untyped property (object, JsonElement) is the schema `true`: make it an object to describe it.
            if (parent["properties"]![path[i]] is not JsonObject member)
                parent["properties"]![path[i]] = member = new JsonObject();

            field = member;
            if (i < path.Count - 1)
                parent = field;
        }

        if (configuration.Ignored)
        {
            ((JsonObject)parent["properties"]!).Remove(path[^1]);
            if (parent["required"] is JsonArray required)
                required.Remove(required.FirstOrDefault(name => name?.GetValue<string>() == path[^1]));
            return;
        }

        if (configuration.Label is { } label)
            field!["title"] = label;
        if (configuration.Description is { } description)
            field!["description"] = description;
        if (configuration.IsDeprecated)
            Deprecate(field!, configuration.DeprecationReason, replacement?.Path);
    }

    private static void Deprecate(JsonObject node, string? reason, IReadOnlyList<string>? replacement = null)
    {
        node[DeprecatedKeyword] = true;
        if (reason is not null)
            node[DeprecationReasonKeyword] = reason;
        if (replacement is not null)
            node[ReplacedByKeyword] = string.Join('.', replacement);
    }

    /// <summary>
    /// Maps a property chain to JSON property names through the serializer's contract (naming policy, renames).
    /// </summary>
    private static IReadOnlyList<string> JsonPath(Type type, IReadOnlyList<PropertyInfo> properties, JsonSerializerOptions serializer, string owner)
    {
        var path = new List<string>();
        var current = type;

        foreach (var property in properties)
        {
            // Properties the serializer never writes ([JsonIgnore]) are listed without a getter.
            var member = serializer.GetTypeInfo(current).Properties
                .FirstOrDefault(p => p.AttributeProvider is PropertyInfo info && info.Name == property.Name && p.Get is not null);

            if (member is null)
            {
                throw new InvalidOperationException(
                    $"Field '{PropertyChains.Describe(properties)}' of {owner} isn't serialized " +
                    $"('{property.Name}' isn't written, e.g. [JsonIgnore]).");
            }

            path.Add(member.Name);
            current = Nullable.GetUnderlyingType(member.PropertyType) ?? member.PropertyType;
        }

        return path;
    }

    private static bool IsObject(JsonObject schema) => schema["type"] switch
    {
        JsonValue value => value.GetValue<string>() == "object",
        JsonArray types => types.Any(t => t?.GetValue<string>() == "object"),
        _ => schema["properties"] is not null
    };

    private static void MoveMembers(JsonObject from, JsonObject to)
    {
        foreach (var name in from.Select(p => p.Key).ToList())
        {
            var value = from[name];
            from.Remove(name);
            to[name] = value;
        }
    }

    /// <summary>
    /// Describes what is written: numbers aren't typed as strings (reading leniency), and the exporter needs a resolver.
    /// </summary>
    private static JsonSerializerOptions PrepareOptions(JsonSerializerOptions options)
    {
        var prepared = new JsonSerializerOptions(options);
        prepared.NumberHandling &= ~JsonNumberHandling.AllowReadingFromString;
        prepared.TypeInfoResolver ??= new DefaultJsonTypeInfoResolver();
        prepared.MakeReadOnly();
        return prepared;
    }
}

/// <summary>
/// A configured field of the type being described: its JSON path, its property chain and its configuration.
/// </summary>
internal sealed class ConfiguredField(IReadOnlyList<string> path, IReadOnlyList<PropertyInfo> properties, FieldConfiguration configuration)
{
    public IReadOnlyList<string> Path => path;

    /// <summary>The C# property chain, for messages.</summary>
    public string Name { get; } = PropertyChains.Describe(properties);

    public FieldConfiguration Configuration => configuration;

    public bool IsAtOrInside(ConfiguredField other) => Path.Take(other.Path.Count).SequenceEqual(other.Path);
}

/// <summary>
/// A context declared by an event schema: its name, label, description, reference expression and provider name.
/// </summary>
internal sealed record ContextDeclaration(string Name, string? Label, string? Description, LambdaExpression? Reference, string? Provider);

internal sealed record SubjectDeclaration(LambdaExpression Identity, string? Provider);
