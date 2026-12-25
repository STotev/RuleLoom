using System.Text.Json;

namespace RuleLoom.Abstractions;

/// <summary>
/// Captures an object's state as JSON, so that an event keeps the values from before and after a change:
/// <code>
/// var before = EventState.Capture(order);
/// order.Pay();
/// var paid = new RuleEvent("OrderPaid", EventState.Capture(order), before);
/// </code>
/// </summary>
public static class EventState
{
    /// <summary>How state is written unless the producer says otherwise; shared with <see cref="RuleEvent.ToJson"/>.</summary>
    internal static JsonSerializerOptions DefaultJsonOptions { get; } = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Captures <paramref name="state"/> as it is now. Later changes to the object, nested values included, don't affect
    /// the result.
    /// </summary>
    /// <param name="state">The state to capture, serialized by its runtime type. Prefer the type the event's schema
    /// describes over a persistence entity.</param>
    /// <param name="options">The serializer options the event's schema is built with; <see cref="JsonSerializerDefaults.Web"/>
    /// when omitted, as in <see cref="RuleEvent.ToJson"/>.</param>
    /// <returns>The state as JSON, for <see cref="RuleEvent.Current"/> or <see cref="RuleEvent.Previous"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="state"/> is <c>null</c>.</exception>
    /// <exception cref="JsonException">The state can't be written as JSON, e.g. it contains a reference cycle.</exception>
    /// <exception cref="NotSupportedException">The state contains a type System.Text.Json doesn't support.</exception>
    /// <remarks>An exception thrown by a property getter or a converter reaches the caller unchanged.</remarks>
    public static JsonElement Capture(object state, JsonSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(state);

        return JsonSerializer.SerializeToElement(state, state.GetType(), options ?? DefaultJsonOptions);
    }
}
