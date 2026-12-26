namespace RuleLoom.Schemas;

/// <summary>
/// An operator in a <see cref="CatalogDocument"/>: what rule conditions can use.
/// </summary>
/// <param name="Name">The name rules use (matched ignoring case).</param>
/// <param name="Label">A readable name for authoring UIs, if the operator has one.</param>
/// <param name="Description">An optional longer explanation.</param>
/// <param name="MinOperands">The fewest operands it takes.</param>
/// <param name="MaxOperands">The most operands it takes; <c>null</c> when unlimited.</param>
public sealed record CatalogOperator(string Name, string? Label, string? Description, int MinOperands, int? MaxOperands);

/// <summary>
/// A variable in a <see cref="CatalogDocument"/>: a value RuleLoom provides to rules, written with <c>$</c>
/// (<c>$current</c>, <c>$previous</c>, <c>$event</c>).
/// </summary>
/// <param name="Name">The name after the <c>$</c>, e.g. <c>event</c> (matched ignoring case).</param>
/// <param name="Label">A readable name for authoring UIs.</param>
/// <param name="Description">An optional longer explanation.</param>
/// <param name="HasPreviousState">Whether it has a previous state, so <c>changed</c> can be used on its paths.</param>
/// <param name="Schema">The fields its paths can read; <c>null</c> when they're the event's own fields.</param>
public sealed record CatalogVariable(string Name, string? Label, string? Description, bool HasPreviousState,
    ParametersSchemaDefinition? Schema = null);

/// <summary>
/// An action in a <see cref="CatalogDocument"/>: what rules can run.
/// </summary>
/// <param name="Name">The name rules use (matched ignoring case).</param>
/// <param name="Label">A readable name for authoring UIs, if the action's descriptor gives one.</param>
/// <param name="Description">An optional longer explanation.</param>
/// <param name="Parameters">The parameters it takes, for an action with typed parameters; <c>null</c> when they aren't
/// described.</param>
public sealed record CatalogAction(string Name, string? Label, string? Description, ParametersSchemaDefinition? Parameters = null);

/// <summary>
/// The kind of catalog entry a <see cref="CatalogProblem"/> is about.
/// </summary>
public enum CatalogEntryKind
{
    /// <summary>An event schema.</summary>
    Event,

    /// <summary>A context schema.</summary>
    Context
}

/// <summary>
/// Something wrong with an entry that a catalog store contributed. A broken link (e.g. a context with no provider) or a
/// removed event affects only the rules that use the entry; the same mistake in code fails the catalog's build instead. A
/// removed or retyped field (<see cref="IncompatibleChange"/>) is informational: it fails no rule by itself.
/// </summary>
/// <param name="Kind">The kind of entry.</param>
/// <param name="Name">The entry's event type or context name.</param>
/// <param name="Message">What's wrong.</param>
/// <param name="Scope">The event's scope, for an event in one; <c>null</c> otherwise.</param>
public sealed record CatalogProblem(CatalogEntryKind Kind, string Name, string Message, string? Scope = null);
