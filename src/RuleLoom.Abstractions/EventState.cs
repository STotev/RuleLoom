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

    // Immutable and backed by no disposable document, so every caller can share it.
    private static JsonElement Empty { get; } = JsonElement.Parse("{}");

    /// <summary>
    /// The previous state of a new object: an empty one (<c>{}</c>), so <c>changed</c> is true for every field that is
    /// set. Without a previous state <c>changed</c> is false.
    /// <code>
    /// var placed = new RuleEvent("OrderPlaced", EventState.Capture(order), EventState.New());
    /// </code>
    /// </summary>
    /// <returns>An empty JSON object, for <see cref="RuleEvent.Previous"/>.</returns>
    public static JsonElement New() => Empty;

    /// <summary>
    /// Captures <paramref name="state"/> as it is now. Later changes to the object, nested values included, don't affect
    /// the result.
    /// </summary>
    /// <param name="state">The state to capture, serialized by its runtime type. Prefer the type the event's schema
    /// describes over a persistence entity.</param>
    /// <param name="options">The serializer options the event's schema is built with; <see cref="JsonSerializerDefaults.Web"/>
    /// when omitted, as in <see cref="RuleEvent.ToJson"/>. The first capture makes them read-only, as any use by
    /// System.Text.Json does.</param>
    /// <returns>The state as JSON, for <see cref="RuleEvent.Current"/> or <see cref="RuleEvent.Previous"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="state"/> is <c>null</c>. For a new object, use
    /// <see cref="New"/> as the previous state.</exception>
    /// <exception cref="JsonException">The state contains a reference cycle or is nested too deeply.</exception>
    /// <exception cref="NotSupportedException">The state contains a type System.Text.Json doesn't support.</exception>
    /// <remarks>Any other exception from the serializer, a property getter or a converter reaches the caller too, e.g. an
    /// <see cref="ArgumentException"/> for <see cref="double.NaN"/> or an <see cref="InvalidOperationException"/> for
    /// properties whose JSON names collide. RuleLoom doesn't wrap them.</remarks>
    public static JsonElement Capture(object state, JsonSerializerOptions? options = null)
    {
        if (state is null)
        {
            throw new ArgumentNullException(nameof(state),
                "There is no state to capture. For a new object, use EventState.New() as the previous state.");
        }

        return JsonSerializer.SerializeToElement(state, state.GetType(), options ?? DefaultJsonOptions);
    }
}
