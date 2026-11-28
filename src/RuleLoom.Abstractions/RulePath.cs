using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace RuleLoom.Abstractions;

/// <summary>
/// What a rule path starts with: the meaning of its sigil. The sigils are fixed, so this never grows.
/// </summary>
public enum PathKind
{
    /// <summary>A variable RuleLoom provides: <c>$current</c>, <c>$previous</c> or <c>$event</c>; a path without a sigil
    /// (<c>Price</c>) reads <c>$current</c>.</summary>
    Variable,

    /// <summary>A context: related data loaded by a provider, <c>@customer.Tier</c>.</summary>
    Context
}

/// <summary>
/// A parsed rule path: what it starts with (<see cref="Kind"/> and <see cref="Name"/>) and the property it reads from
/// there. The grammar: <c>Address.City</c> reads the current state; <c>$current.</c> and <c>$previous.</c> (ignoring
/// case) pick a state, alone they mean the whole state; <c>$event.</c> reads the event's envelope (no state);
/// <c>@name.</c> reads a context (no state, so not after <c>$current</c>/<c>$previous</c>); other <c>$</c> names are
/// unknown; <c>#</c> (functions) and <c>[</c>/<c>]</c> (lists) are reserved. Parse a
/// <see cref="Condition.PathOperand"/>'s path with <see cref="Parse"/>.
/// </summary>
public sealed class RulePath : IEquatable<RulePath>
{
    // Valid paths are parsed once. Paths can come from rules submitted at run time, so the cache starts over when it
    // reaches about MaxCached entries (the count is approximate under concurrency).
    private const int MaxCached = 10_000;
    private static readonly ConcurrentDictionary<string, RulePath> Cache = new();
    private static int _cachedCount;

    private static readonly string KnownVariables =
        string.Join(", ", RuleVariable.All.SkipLast(1).Select(v => $"${v.Name}")) + $" or ${RuleVariable.All[^1].Name}";

    private IReadOnlyList<string>? _segments;
    private RulePath? _otherState;

    private RulePath(RuleVariable variable, string property) =>
        (Kind, Name, Variable, Property) = (PathKind.Variable, variable.Name, variable, property);

    private RulePath(string context, string property) => (Kind, Name, Property) = (PathKind.Context, context, property);

    /// <summary>Whether the path starts with a variable or a context.</summary>
    public PathKind Kind { get; }

    /// <summary>The variable's name in lower case (<c>current</c>, <c>previous</c>, <c>event</c>), or the context's name
    /// as written, without the sigil.</summary>
    public string Name { get; }

    /// <summary>The variable a <see cref="PathKind.Variable"/> path reads; <c>null</c> for a context.</summary>
    internal RuleVariable? Variable { get; }

    /// <summary>The dotted property path read from the root (e.g. <c>Customer.Tier</c>); empty for the whole state or
    /// context.</summary>
    public string Property { get; }

    /// <summary>The property's segments; empty for the whole state or context.</summary>
    public IReadOnlyList<string> Segments => _segments ??= Property.Length == 0 ? [] : Array.AsReadOnly(Property.Split('.'));

    /// <summary>
    /// The same property in the current state, e.g. to compare both states (<c>changed</c>): this path when it already
    /// reads the current state.
    /// </summary>
    /// <returns><c>null</c> when the path has no state (<c>$event</c>, contexts).</returns>
    public RulePath? InCurrentState() => InState(Variable?.CurrentState);

    /// <summary>
    /// The same property in the previous state, e.g. to compare both states (<c>changed</c>): this path when it already
    /// reads the previous state.
    /// </summary>
    /// <returns><c>null</c> when the path has no state (<c>$event</c>, contexts).</returns>
    public RulePath? InPreviousState() => InState(Variable?.PreviousState);

    private RulePath? InState(RuleVariable? state) =>
        state is null ? null
        : state == Variable ? this
        : _otherState ??= new RulePath(state, Property);

    /// <summary>Parses <paramref name="path"/>.</summary>
    /// <exception cref="FormatException">The path isn't valid; the message says why.</exception>
    public static RulePath Parse(string path) =>
        TryParse(path, out var result, out var error) ? result : throw new FormatException(error);

    /// <summary>Parses <paramref name="path"/>, or returns why it isn't valid.</summary>
    public static bool TryParse(string path, [NotNullWhen(true)] out RulePath? result, [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (Cache.TryGetValue(path, out result))
        {
            error = null;
            return true;
        }

        (result, error) = Read(path);

        if (result is not null)
        {
            if (Interlocked.Increment(ref _cachedCount) > MaxCached)
            {
                Cache.Clear();
                Interlocked.Exchange(ref _cachedCount, 1);
            }

            Cache.TryAdd(path, result);
        }

        return result is not null;
    }

    /// <summary>Paths are equal when they read the same property from the same variable or context.</summary>
    public bool Equals(RulePath? other) =>
        other is not null && (Kind, Name, Property) == (other.Kind, other.Name, other.Property);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as RulePath);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Kind, Name, Property);

    /// <summary>The path in its canonical form, e.g. <c>Price</c>, <c>$previous.Price</c> or <c>@customer.Tier</c>.</summary>
    public override string ToString()
    {
        var root = Kind == PathKind.Context ? $"@{Name}"
            : Variable == CurrentVariable.Instance && Property.Length > 0 ? null
            : $"${Name}";

        return root is null ? Property : Property.Length == 0 ? root : $"{root}.{Property}";
    }

    private static (RulePath? Path, string? Error) Read(string path)
    {
        var dot = path.IndexOf('.');
        var (first, rest) = dot < 0 ? (path, string.Empty) : (path[..dot], path[(dot + 1)..]);

        if (first.StartsWith('#'))
            return (null, $"Paths starting with '#' are reserved for functions: '{path}'.");

        if (path.AsSpan().IndexOfAny('[', ']') >= 0)
            return (null, $"'[' and ']' are reserved in paths (for list syntax): '{path}'.");

        if (first.StartsWith('@'))
        {
            return first.Length == 1
                ? (null, $"A context path needs a name after '@', e.g. '@customer.Tier': '{path}'.")
                : (new RulePath(first[1..], rest), null);
        }

        if (!first.StartsWith('$'))
            return (new RulePath(CurrentVariable.Instance, path), null);

        if (!RuleVariable.TryFind(first[1..], out var variable))
            return (null, $"Unknown variable '{first}' in path '{path}'. Use {KnownVariables}.");

        if (variable.PreviousState is null)
            return (new RulePath(variable, rest), null);

        // A state is read through its own properties: contexts and stateless variables don't belong to it.
        if (rest.StartsWith('@'))
            return (null, $"Contexts have no current or previous state; use '{rest}' instead of '{path}'.");

        var next = rest.Split('.')[0];
        return next.StartsWith('$') && RuleVariable.TryFind(next[1..], out var inner) && inner.PreviousState is null
            ? (null, $"${inner.Name} has no current or previous state; use '{rest}' instead of '{path}'.")
            : (new RulePath(variable, rest), null);
    }
}
