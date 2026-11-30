using RuleLoom.Abstractions.Condition;

namespace RuleLoom.Operators;

/// <summary>
/// True if the first operand is greater than the second.
/// Values that can't be ordered (nulls, mismatched types) evaluate to <c>false</c>.
/// </summary>
internal sealed class GreaterThanOperator : IConditionOperator
{
    public string Name => "gt";
    public string Label => "greater than";
    public string Description => "True when the first operand is greater than the second.";
    public int MinOperands => 2;
    public int MaxOperands => 2;

    public bool Evaluate(OperatorContext context) =>
        context.TryCompare(context.GetValue(0), context.GetValue(1), out var result) && result > 0;

    public void ValidateOperands(OperandValidationContext context) => ComparedOperands.Validate(context, ordering: true);
}
