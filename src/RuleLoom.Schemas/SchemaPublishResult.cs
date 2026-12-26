using System.Text.Json;
using System.Text.Json.Serialization;

namespace RuleLoom.Schemas;

/// <summary>
/// What publishing a scope to another service changed there: the answer to <c>PUT {prefix}/scopes/{scope}</c>. Every list is
/// empty when the same schemas were already published.
/// </summary>
public sealed class SchemaPublishResult
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>Event types that are new, or published again after being removed.</summary>
    public required IReadOnlyList<string> Added { get; init; }

    /// <summary>Event types whose schema changed.</summary>
    public required IReadOnlyList<string> Changed { get; init; }

    /// <summary>Event types that were published before and are marked removed now.</summary>
    public required IReadOnlyList<string> Removed { get; init; }

    /// <summary>Those of <see cref="Removed"/> whose last published version wasn't deprecated, so rule authors had no
    /// warning.</summary>
    public required IReadOnlyList<string> RemovedWithoutDeprecation { get; init; }

    /// <summary>The fields that this publish removed or gave another type, in ways that existing rules may not work
    /// with.</summary>
    public required IReadOnlyList<IncompatibleChange> IncompatibleChanges { get; init; }

    /// <summary>Writes the result as JSON, read back with <see cref="Parse"/>.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>Reads a result written by <see cref="ToJson"/>.</summary>
    /// <exception cref="JsonException">The JSON isn't the result of a publish.</exception>
    public static SchemaPublishResult Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        var result = JsonSerializer.Deserialize<SchemaPublishResult>(json, JsonOptions);

        // The serializer doesn't check the items for null.
        return result is not null &&
            !new IReadOnlyList<object?>[] { result.Added, result.Changed, result.Removed, result.RemovedWithoutDeprecation, result.IncompatibleChanges }
                .Any(list => list.Contains(null))
            ? result
            : throw new JsonException("The JSON isn't the result of a publish.");
    }
}
