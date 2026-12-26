using RuleLoom.Abstractions;
using RuleLoom.Abstractions.Action;
using RuleLoom.Abstractions.Condition;
using RuleLoom.Abstractions.Rule;
using RuleLoom.Abstractions.Scheduling;
using RuleLoom.Schemas;

namespace RuleLoom.Validation;

/// <summary>
/// One kind of check, given each part of a rule by <see cref="RuleWalker"/>; it overrides the parts it checks.
/// </summary>
internal abstract class RuleCheck
{
    public virtual void Rule(RuleDefinition rule, ValidationProblems problems)
    {
    }

    /// <summary>A rule's or an action's condition, which must be an operator.</summary>
    public virtual void RootCondition(ConditionNode? condition, string location, string description, ValidationProblems problems)
    {
    }

    /// <summary>An operator node, with the registered operator of that name (<c>null</c> when there is none).</summary>
    public virtual void Operator(OperatorCondition condition, IConditionOperator? @operator, string location, ValidationProblems problems)
    {
    }

    /// <summary>
    /// An operator node again, after its operands were visited, with the path operands (<c>null</c> for other operands).
    /// </summary>
    public virtual void Operands(OperatorCondition condition, IConditionOperator? @operator, IReadOnlyList<PathNode?> paths,
        string location, ValidationProblems problems)
    {
    }

    public virtual void Path(PathNode path, ValidationProblems problems)
    {
    }

    public virtual void Action(ActionDefinition action, string location, ValidationProblems problems)
    {
    }

    /// <summary>
    /// An action's parameters, after their paths were visited, with those paths by parameter name; <c>location</c> is the
    /// action's.
    /// </summary>
    public virtual void Parameters(ActionDefinition action, IReadOnlyDictionary<string, PathNode> paths, string location,
        ValidationProblems problems)
    {
    }

    /// <summary>An action's schedule; <c>location</c> is the action's, the schedule is at <c>{location}.schedule</c>.</summary>
    public virtual void Schedule(ActionSchedule schedule, string location, ValidationProblems problems)
    {
    }
}

/// <summary>
/// A path in a rule (an operand, a parameter or a schedule's reference path), parsed once.
/// </summary>
/// <param name="Text">The path as written.</param>
/// <param name="Parsed">The parsed path, or <c>null</c> when it isn't valid.</param>
/// <param name="Error">Why it isn't valid.</param>
/// <param name="Location">Its JSONPath in the rule.</param>
internal sealed record PathNode(string Text, RulePath? Parsed, string? Error, string Location);

/// <summary>
/// The errors and warnings found so far, in document order.
/// </summary>
internal sealed class ValidationProblems
{
    private readonly HashSet<string> _deprecatedPaths = [];

    public List<RuleValidationError> Errors { get; } = [];
    public List<RuleValidationError> Warnings { get; } = [];

    public void Error(string location, string message) => Errors.Add(new(location, message));
    public void Warning(string location, string message) => Warnings.Add(new(location, message));

    /// <summary>
    /// Warns that a path uses the deprecated <paramref name="field"/>, once per path: a scheduled action's paths are
    /// resolved on the event's schema and again on its loaded subject's. The replacement is named as the rule would write
    /// it, with the path's own <c>@customer.</c> or <c>$previous.</c>.
    /// </summary>
    public void Deprecated(PathNode path, string what, FieldDefinition field)
    {
        if (!_deprecatedPaths.Add(path.Location))
            return;

        var root = path.Text[..^path.Parsed!.Property.Length];
        Deprecated(path.Location, what, field.DeprecationReason, field.ReplacedBy is { } replacement ? root + replacement : null);
    }

    public void Deprecated(string location, string what, string? reason, string? replacedBy = null) => Warning(location,
        $"{what} is deprecated{(replacedBy is null ? "." : $"; use '{replacedBy}' instead.")}{(reason is null ? "" : $" {reason}")}");

    public RuleValidationResult ToResult() => new(Errors) { Warnings = Warnings };
}
