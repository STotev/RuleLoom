using System.Diagnostics.CodeAnalysis;
using RuleLoom.Schemas;

namespace RuleLoom.Abstractions;

/// <summary>
/// A built-in variable, the root of a <c>$name</c> path (and of a path without a sigil, which reads <c>$current</c>):
/// what it reads, whether it has a current and previous state, and the fields its paths can read. The set is closed:
/// it's how RuleLoom exposes its own data to rules; applications add data through contexts (<c>@name</c>).
/// </summary>
internal abstract class RuleVariable
{
    private static readonly Dictionary<string, RuleVariable> ByName = new(StringComparer.OrdinalIgnoreCase)
    {
        [CurrentVariable.Instance.Name] = CurrentVariable.Instance,
        [PreviousVariable.Instance.Name] = PreviousVariable.Instance,
        [EventVariable.Instance.Name] = EventVariable.Instance
    };

    /// <summary>Every variable, in the order the catalog document lists them.</summary>
    public static IReadOnlyList<RuleVariable> All { get; } = [CurrentVariable.Instance, PreviousVariable.Instance, EventVariable.Instance];

    /// <summary>The name after the <c>$</c>, in lower case.</summary>
    public abstract string Name { get; }

    public abstract string Label { get; }

    public abstract string Description { get; }

    /// <summary>The variable holding the same data as it is now; <c>null</c> when it has no state.</summary>
    public virtual RuleVariable? CurrentState => null;

    /// <summary>The variable holding the same data before the event; <c>null</c> when it has no state.</summary>
    public virtual RuleVariable? PreviousState => null;

    /// <summary>The fields its paths can read; <c>null</c> when they're the event's own fields.</summary>
    public virtual ParametersSchemaDefinition? Schema => null;

    /// <summary>Reads <paramref name="path"/> (one of this variable's paths) in <paramref name="context"/>.</summary>
    public abstract object? Resolve(EvaluationContext context, RulePath path);

    public CatalogVariable ToCatalogVariable() => new(Name, Label, Description, PreviousState is not null, Schema);

    public static bool TryFind(string name, [NotNullWhen(true)] out RuleVariable? variable) => ByName.TryGetValue(name, out variable);

    // The property read on a state object: null states and missing properties read as null.
    protected static object? ResolveOn(object? root, RulePath path) =>
        root is null ? null : PathResolver.Shared.Resolve(root, path.Property);
}

/// <summary><c>$current</c>: the event's subject as it is now.</summary>
internal sealed class CurrentVariable : RuleVariable
{
    public static CurrentVariable Instance { get; } = new();

    public override string Name => "current";
    public override string Label => "Current state";
    public override string Description => "The event's subject as it is now. Paths without a '$' read it too.";
    public override RuleVariable CurrentState => this;
    public override RuleVariable PreviousState => PreviousVariable.Instance;

    public override object? Resolve(EvaluationContext context, RulePath path) => ResolveOn(context.Current, path);
}

/// <summary><c>$previous</c>: the event's subject before the change.</summary>
internal sealed class PreviousVariable : RuleVariable
{
    public static PreviousVariable Instance { get; } = new();

    public override string Name => "previous";
    public override string Label => "Previous state";
    public override string Description => "The event's subject before the change; null when the event has no previous state.";
    public override RuleVariable CurrentState => CurrentVariable.Instance;
    public override RuleVariable PreviousState => this;

    public override object? Resolve(EvaluationContext context, RulePath path) => ResolveOn(context.Previous, path);
}

/// <summary><c>$event</c>: the event's envelope (<see cref="RuleEvent"/>), which has no previous state.</summary>
internal sealed class EventVariable : RuleVariable
{
    public static EventVariable Instance { get; } = new();

    // Described from RuleEvent like any data type, so it follows its properties; the state has its own variables.
    // Metadata is a dictionary: its app-defined keys aren't described.
    private static readonly ParametersSchemaDefinition Envelope = DescribeEnvelope();

    public override string Name => "event";
    public override string Label => "Event envelope";
    public override string Description => "The event's id, subject, source, time and metadata.";
    public override ParametersSchemaDefinition Schema => Envelope;

    public override object? Resolve(EvaluationContext context, RulePath path) => EventPaths.Resolve(context.Event, path);

    private static ParametersSchemaDefinition DescribeEnvelope()
    {
        var envelope = new ParametersSchema<RuleEvent>();
        envelope.Parameter(e => e.Current).Ignore();
        envelope.Parameter(e => e.Previous).Ignore();
        return envelope.Build();
    }
}
