using RuleLoom.Abstractions;
using RuleLoom.Abstractions.Action;

namespace RuleLoom.Tests;

/// <summary>An action that succeeds without doing anything, for tests that only need an action registered.</summary>
internal sealed class NoOpAction : IAction
{
    public Task<ActionResult> ExecuteAsync(ActionDefinition action, EvaluationContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(ActionResult.Success());
}
