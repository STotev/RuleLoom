namespace RuleLoom.Schemas;

/// <summary>
/// An event's identity: its scope (the service or module it belongs to, if any) and its type. Two services can both have
/// an <c>OrderPlaced</c> event when their scopes differ. Both parts are matched ignoring case; an empty scope is no scope.
/// </summary>
public readonly record struct EventKey
{
    /// <summary>Creates an event's identity.</summary>
    /// <param name="scope">The service or module the event belongs to; <c>null</c> (or empty) for none.</param>
    /// <param name="eventType">The event type.</param>
    /// <exception cref="ArgumentException"><paramref name="eventType"/> is empty.</exception>
    public EventKey(string? scope, string eventType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        Scope = string.IsNullOrWhiteSpace(scope) ? null : scope;
        EventType = eventType;
    }

    /// <summary>The service or module the event belongs to; <c>null</c> for none.</summary>
    public string? Scope { get; }

    /// <summary>The event type.</summary>
    public string EventType { get; }

    /// <summary>Whether both identify the same event: scope and type equal, ignoring case.</summary>
    public bool Equals(EventKey other) =>
        string.Equals(Scope, other.Scope, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(EventType, other.EventType, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(
        Scope is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(Scope),
        EventType is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(EventType));

    /// <summary>The identity for messages: <c>OrderPlaced</c>, or <c>orders/OrderPlaced</c> with a scope. Rules write the
    /// scope in their own <c>scope</c> field, not in the event type.</summary>
    public override string ToString() => Scope is null ? EventType : $"{Scope}/{EventType}";
}
