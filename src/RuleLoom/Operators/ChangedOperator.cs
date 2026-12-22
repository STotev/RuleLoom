using RuleLoom.Abstractions;
using RuleLoom.Abstractions.Condition;
using RuleLoom.Abstractions.Values;

namespace RuleLoom.Operators;

internal sealed class ChangedOperator : IConditionOperator
{
    public string Name => "changed";
    public string Label => "changed";
    public string Description => "True when the path's value differs between the previous and the current state; false when the event has no previous state.";
    public int MinOperands => 1;
    public int MaxOperands => 1;

    public bool Evaluate(OperatorContext context)
    {
        var text = context.GetPath(0);

        if (!RulePath.TryParse(text, out var path, out var error))
            throw new InvalidOperationException(error);

        if (Problem(path, text) is { } problem)
            throw new InvalidOperationException(problem);

        // Without a previous state nothing can be compared, so no change is known. A producer that means "this is new"
        // sends an empty previous state ({}), whose fields read as null.
        if (context.EvaluationContext.Previous is null)
            return false;

        // The operand may already name a state ("$current.Price"); changed always compares both.
        return !context.AreEqual(context.Resolve(path.InCurrentState()!), context.Resolve(path.InPreviousState()!));
    }

    public void ValidateOperands(OperandValidationContext context)
    {
        if (context.RequirePath(0) is { } path && Problem(path, ((PathOperand)context.GetOperand(0)).Path) is { } problem)
            context.Error(0, problem);
    }

    // changed compares a property's current and previous value: contexts and stateless variables ($event) have no
    // previous state, a whole state no property.
    private static string? Problem(RulePath path, string text) =>
        path.Kind == PathKind.Context ? $"'changed' can't be used on a context ('{text}'): contexts have no previous state."
        : path.InPreviousState() is null ? $"'changed' can't be used on '{text}': ${path.Name} has no previous state."
        : path.Property.Length == 0 ? $"'changed' needs a property, not the whole state: '{text}'."
        : null;
}
