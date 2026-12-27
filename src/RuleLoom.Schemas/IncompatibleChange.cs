namespace RuleLoom.Schemas;

/// <summary>
/// A field that a publish removed or gave a type existing rules may not work with. It's recorded on the event schema
/// (<see cref="EventSchemaDefinition.IncompatibleChanges"/>) until the field has a compatible type again. Informational:
/// it doesn't fail any rule.
/// </summary>
public sealed record IncompatibleChange
{
    /// <summary>The event type whose schema changed.</summary>
    public required string EventType { get; init; }

    /// <summary>The field's path: <c>total</c>, <c>customer.tier</c>, and <c>lines[].sku</c> or <c>tags[]</c> for the
    /// items of a list.</summary>
    public required string Path { get; init; }

    /// <summary>The field's type before its first incompatible change.</summary>
    public required FieldType From { get; init; }

    /// <summary>The field's type now; <c>null</c> when it was removed.</summary>
    public FieldType? To { get; init; }

    /// <summary>The path of the field to use instead, when the field was deprecated with a replacement
    /// (<see cref="FieldDefinition.ReplacedBy"/>); <c>null</c> otherwise.</summary>
    public string? ReplacedBy { get; init; }

    /// <summary>Who published the change.</summary>
    public required string Source { get; init; }

    /// <summary>When the field was removed or got its current type.</summary>
    public required DateTimeOffset ChangedAt { get; init; }
}
