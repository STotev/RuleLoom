namespace RuleLoom.Abstractions.Condition;

/// <summary>
/// Base class for all condition nodes in the condition tree.
/// Condition nodes can be operators, path operands, or value operands; the set of node kinds is RuleLoom's.
/// </summary>
public abstract class ConditionNode
{
    // Only RuleLoom adds node kinds: the parser, the validator and UIs must know every one.
    private protected ConditionNode()
    {
    }
}