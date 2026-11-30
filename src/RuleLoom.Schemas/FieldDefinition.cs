namespace RuleLoom.Schemas;

/// <summary>
/// A field of an event's subject or of a context.
/// </summary>
public sealed record FieldDefinition
{
    /// <summary>The field's JSON name (rule paths match it ignoring case); empty for array items.</summary>
    public required string Name { get; init; }

    /// <summary>The kind of value.</summary>
    public required FieldType Type { get; init; }

    /// <summary>Whether the field can be <c>null</c>.</summary>
    public bool IsNullable { get; init; }

    /// <summary>Whether the field must be present (listed in its object's <c>required</c>).</summary>
    public bool IsRequired { get; init; }

    /// <summary>A readable name for authoring UIs, if configured (<c>title</c>).</summary>
    public string? Label { get; init; }

    /// <summary>An optional longer explanation.</summary>
    public string? Description { get; init; }

    /// <summary>The allowed values when <see cref="Type"/> is <see cref="FieldType.Enum"/>.</summary>
    public IReadOnlyList<string> EnumValues { get; init; } = [];

    /// <summary>Nested fields when <see cref="Type"/> is <see cref="FieldType.Object"/>.</summary>
    public IReadOnlyList<FieldDefinition> Fields { get; init; } = [];

    /// <summary>The element description when <see cref="Type"/> is <see cref="FieldType.Array"/>.</summary>
    public FieldDefinition? Items { get; init; }

    /// <summary>Compares every member, including the contents of <see cref="EnumValues"/> and <see cref="Fields"/>.</summary>
    public bool Equals(FieldDefinition? other) =>
        other is not null &&
        (Name, Type, IsNullable, IsRequired, Label, Description) ==
        (other.Name, other.Type, other.IsNullable, other.IsRequired, other.Label, other.Description) &&
        EnumValues.SequenceEqual(other.EnumValues) &&
        Fields.SequenceEqual(other.Fields) &&
        Equals(Items, other.Items);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Name, Type, IsNullable, IsRequired, Label, Description, EnumValues.Count, Fields.Count);

    /// <summary>
    /// Finds the field a path segment names, like property paths do: an exact-case match wins; otherwise a single
    /// match ignoring case; an ambiguous match is <c>null</c>.
    /// </summary>
    public static FieldDefinition? Find(IReadOnlyList<FieldDefinition> fields, string name)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(name);

        if (fields.FirstOrDefault(f => f.Name == name) is { } exact)
            return exact;

        var matches = fields.Where(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }
}
