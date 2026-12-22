using RuleLoom.Abstractions.Action;
using RuleLoom.Abstractions.Condition;

namespace RuleLoom.Abstractions.Rule;

/// <summary>
/// Represents a business rule that can be evaluated and executed.
/// Rules are triggered by events and execute actions when their conditions are met.
/// </summary>
public sealed class RuleDefinition
{
    /// <summary>
    /// Identifier of this rule, stable across loads (e.g. its key in your rule store). Used to identify the rule in
    /// results and scheduled actions.
    /// </summary>
    public required string Id { get; init; }
    
    /// <summary>
    /// Human-readable name for the rule.
    /// </summary>
    public required string Name { get; init; }
    
    /// <summary>
    /// The event type this rule responds to (e.g., "OrderCreated", "PaymentReceived").
    /// Only rules matching the event type will be evaluated.
    /// </summary>
    public required string EventType { get; init; }

    /// <summary>
    /// The service or module whose events the rule is for; <c>null</c> for events without a scope. A rule runs on events
    /// with the same scope and <see cref="EventType"/> (both ignoring case).
    /// </summary>
    public string? Scope { get; init; }
    
    /// <summary>
    /// Execution priority. Higher priority rules execute first.
    /// Rules with the same priority execute in an undefined order.
    /// </summary>
    public int Priority { get; init; }

    /// <summary>
    /// The condition that must be met for this rule's actions to execute.
    /// </summary>
    public required ConditionNode Condition { get; init; }
    
    /// <summary>
    /// Actions to execute when the condition is met.
    /// Each action can have its own optional condition.
    /// </summary>
    public IReadOnlyList<ActionDefinition> Actions { get; init; } = [];
}
