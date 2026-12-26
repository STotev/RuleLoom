using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using RuleLoom.Abstractions.Action;
using RuleLoom.Abstractions.Condition;
using RuleLoom.Abstractions.Context;
using RuleLoom.Abstractions.Values;
using RuleLoom.Schemas;

namespace RuleLoom.Abstractions;

/// <summary>
/// The vocabulary an application's rules are written in: its events (identified by scope and type, with the contexts
/// they declare), context providers, operators and actions. Built once (usually by <c>CatalogBuilder</c>) and fixed afterwards; the engine and
/// the validator run on it, and <see cref="ToJson"/> describes it for authoring UIs.
/// </summary>
/// <remarks>
/// A catalog is built from code, optionally merged with what a catalog store holds. Code always wins over stored
/// entries of the same name. Broken links in code (a context without a provider, a reference to a missing field,
/// duplicate or unusable names) fail the constructor; the same links broken in stored entries become
/// <see cref="Problems"/>, which fail only the rules that use them. Fields a producer removed or retyped are problems too,
/// but only to inform: the validator decides whether a rule still fits the schema.
/// </remarks>
public sealed class Catalog
{
    private readonly Dictionary<EventKey, EventSchemaDefinition> _events = [];
    private readonly Dictionary<string, ContextProviderRegistration> _providers;
    private readonly Dictionary<string, IConditionOperator> _operators;
    private readonly Dictionary<string, ActionRegistration> _actions;

    // Contexts declared by stored events whose links are broken, by event and context name (upper case): the message.
    private readonly Dictionary<(EventKey Event, string Context), string> _brokenContexts = [];

    /// <summary>
    /// Creates a catalog from code-defined entries and, optionally, what a catalog store holds.
    /// </summary>
    /// <param name="events">The event schemas defined in code.</param>
    /// <param name="contextProviders">The registered context providers.</param>
    /// <param name="operators">The operators rule conditions can use.</param>
    /// <param name="actions">The registered actions.</param>
    /// <param name="stored">What a catalog store holds: its event and context schemas are added where code defines
    /// none; its operators and actions are ignored (they can't run without code), and so is its time zone.</param>
    /// <param name="temporalRules">How date-times are read: the time zone date-times without an offset are in;
    /// <see cref="Values.TemporalRules.Utc"/> when not given.</param>
    /// <exception cref="InvalidOperationException">An entry defined in code is broken; the message lists every
    /// problem.</exception>
    public Catalog(
        IEnumerable<EventSchemaDefinition> events,
        IEnumerable<ContextProviderRegistration> contextProviders,
        IEnumerable<IConditionOperator> operators,
        IEnumerable<ActionRegistration> actions,
        CatalogDocument? stored = null,
        TemporalRules? temporalRules = null)
    {
        TemporalRules = temporalRules ?? TemporalRules.Utc;

        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(contextProviders);
        ArgumentNullException.ThrowIfNull(operators);
        ArgumentNullException.ThrowIfNull(actions);

        var errors = new List<string>();
        var problems = new List<CatalogProblem>();

        _operators = Index(operators, o => o.Name, "Operator", errors, usedInRules: true);
        _actions = Index(actions, a => a.Name, "Action", errors, usedInRules: true);
        _providers = Index(contextProviders, p => p.Name, "Context provider", errors, usedInRules: false);

        foreach (var schema in events)
        {
            ArgumentNullException.ThrowIfNull(schema, nameof(events));

            if (!_events.TryAdd(schema.Key, schema))
                errors.Add($"Event '{schema.Key}' is registered more than once (names ignore case).");
        }

        var storedEvents = new HashSet<EventKey>();
        if (stored is not null)
        {
            // An event its producer no longer publishes isn't in the catalog: rules on it get the problem as the reason.
            foreach (var schema in stored.Events.Where(e => e.RemovedAt is not null && !_events.ContainsKey(e.Key)))
            {
                problems.Add(new CatalogProblem(CatalogEntryKind.Event, schema.EventType,
                    $"Event '{schema.Key}' was removed by {(schema.Source is null ? "its producer" : $"'{schema.Source}'")} on {schema.RemovedAt:yyyy-MM-dd}.",
                    schema.Scope));
            }

            foreach (var schema in stored.Events.Where(e => e.RemovedAt is null && _events.TryAdd(e.Key, e)))
            {
                storedEvents.Add(schema.Key);
                problems.AddRange(schema.IncompatibleChanges.Select(change =>
                    new CatalogProblem(CatalogEntryKind.Event, schema.EventType, Describe(schema.Key, change), schema.Scope)));
            }

            foreach (var schema in stored.Contexts)
            {
                if (!_providers.TryGetValue(schema.Name, out var provider))
                    problems.Add(new CatalogProblem(CatalogEntryKind.Context, schema.Name, $"No context provider is registered under '{schema.Name}'."));
                else if (provider.Schema is null)
                    _providers[provider.Name] = provider with { Schema = schema };
            }
        }

        foreach (var schema in _events.Values)
        {
            if (schema.Subject is { } subject && FindBrokenLink(schema, subject) is { } subjectProblem)
            {
                if (storedEvents.Contains(schema.Key))
                    problems.Add(new CatalogProblem(CatalogEntryKind.Event, schema.EventType, subjectProblem, schema.Scope));
                else
                    errors.Add($"Event '{schema.Key}': {subjectProblem}");
            }

            foreach (var context in schema.Contexts)
            {
                if (FindBrokenLink(schema, context) is not { } message)
                    continue;

                if (storedEvents.Contains(schema.Key))
                {
                    problems.Add(new CatalogProblem(CatalogEntryKind.Event, schema.EventType, message, schema.Scope));
                    _brokenContexts[(schema.Key, context.Name.ToUpperInvariant())] = message;
                }
                else
                {
                    errors.Add($"Event '{schema.Key}': {message}");
                }
            }
        }

        if (errors.Count > 0)
            throw new InvalidOperationException($"The catalog is invalid:{Environment.NewLine}- {string.Join($"{Environment.NewLine}- ", errors)}");

        Problems = problems;
    }

    /// <summary>The event schemas: code-defined first, then those only the store holds.</summary>
    public IReadOnlyList<EventSchemaDefinition> Events => [.. _events.Values];

    /// <summary>The registered context providers, with the schema of what they load (from code, else the store).</summary>
    public IReadOnlyList<ContextProviderRegistration> ContextProviders => [.. _providers.Values];

    /// <summary>The operators rule conditions can use.</summary>
    public IReadOnlyList<IConditionOperator> Operators => [.. _operators.Values];

    /// <summary>The registered actions.</summary>
    public IReadOnlyList<ActionRegistration> Actions => [.. _actions.Values];

    /// <summary>
    /// How the engine, the validator and actions read date-times: the catalog's time zone (UTC unless configured).
    /// </summary>
    public TemporalRules TemporalRules { get; }

    /// <summary>The broken links, removed events and incompatibly changed fields found in store-contributed entries. A
    /// broken link or removed event fails only the rules that use it; a changed field fails none by itself.</summary>
    public IReadOnlyList<CatalogProblem> Problems { get; }

    /// <summary>The variables rule paths can start with (<c>$current</c>, <c>$previous</c>, <c>$event</c>): the same for
    /// every catalog.</summary>
    public IReadOnlyList<CatalogVariable> Variables { get; } = RuleVariable.All.Select(v => v.ToCatalogVariable()).ToList();

    /// <summary>Finds the variable named <paramref name="name"/>, without the <c>$</c> (ignoring case).</summary>
    public bool TryGetVariable(string name, [NotNullWhen(true)] out CatalogVariable? variable)
    {
        variable = Variables.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
        return variable is not null;
    }

    /// <summary>Finds the schema of the event <paramref name="key"/> identifies (scope and type, ignoring case).</summary>
    public bool TryGetEvent(EventKey key, [NotNullWhen(true)] out EventSchemaDefinition? schema) =>
        _events.TryGetValue(key, out schema);

    /// <summary>Finds the context provider registered under <paramref name="name"/> (ignoring case).</summary>
    public bool TryGetContextProvider(string name, [NotNullWhen(true)] out ContextProviderRegistration? provider) =>
        _providers.TryGetValue(name, out provider);

    /// <summary>Finds the operator named <paramref name="name"/> (ignoring case).</summary>
    public bool TryGetOperator(string name, [NotNullWhen(true)] out IConditionOperator? @operator) =>
        _operators.TryGetValue(name, out @operator);

    /// <summary>Finds the action registered under <paramref name="name"/> (ignoring case).</summary>
    public bool TryGetAction(string name, [NotNullWhen(true)] out ActionRegistration? action) =>
        _actions.TryGetValue(name, out action);

    /// <summary>
    /// Finds the context <paramref name="name"/> of the event <paramref name="key"/> identifies: the event's declaration
    /// and the provider that loads it. Contexts are only found through their event's declaration.
    /// </summary>
    /// <param name="key">The event's scope and type (ignoring case).</param>
    /// <param name="name">The context name, without <c>@</c> (ignoring case).</param>
    /// <param name="context">The declaration and its provider, when found.</param>
    /// <param name="error">Why it can't be used: the event is unknown, doesn't declare it, or its link is broken.</param>
    public bool TryGetContext(EventKey key, string name,
        [NotNullWhen(true)] out CatalogContext? context, [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(name);

        context = null;

        if (!_events.TryGetValue(key, out var schema))
        {
            error = $"'@{name}' can't be loaded: event '{key}' isn't in the catalog, so it declares no contexts.";
            return false;
        }

        if (schema.Contexts.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) is not { } declaration)
        {
            error = $"'@{name}' is not a context of {schema.EventType}.";
            return false;
        }

        if (_brokenContexts.TryGetValue((schema.Key, declaration.Name.ToUpperInvariant()), out var problem))
        {
            error = problem;
            return false;
        }

        // Only stored events can get here without a provider, and they're in _brokenContexts.
        context = new CatalogContext(declaration, _providers[declaration.Provider]);
        error = null;
        return true;
    }

    /// <summary>
    /// Describes the catalog as a document: what a catalog store keeps and authoring UIs read.
    /// </summary>
    public CatalogDocument ToDocument() => Describe(Events, Problems);

    /// <summary>
    /// Describes the catalog for one scope's rule authors: only the events of <paramref name="scope"/> (ignoring case) and
    /// their problems; contexts, variables, operators and actions are shared by every scope.
    /// </summary>
    public CatalogDocument ToDocument(string scope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);

        bool InScope(string? other) => string.Equals(other, scope, StringComparison.OrdinalIgnoreCase);
        return Describe(Events.Where(e => InScope(e.Scope)), Problems.Where(p => p.Kind == CatalogEntryKind.Context || InScope(p.Scope)));
    }

    private CatalogDocument Describe(IEnumerable<EventSchemaDefinition> events, IEnumerable<CatalogProblem> problems) => new()
    {
        Events = [.. events],
        Contexts = [.. _providers.Values.Select(p => p.Schema).OfType<ContextSchemaDefinition>()],
        Variables = Variables,
        Operators = [.. _operators.Values.Select(o => new CatalogOperator(o.Name, o.Label, o.Description, o.MinOperands,
            o.MaxOperands == int.MaxValue ? null : o.MaxOperands))],
        Actions = [.. _actions.Values.Select(a => new CatalogAction(a.Name, a.Label, a.Description, a.Parameters))],
        Problems = [.. problems],
        TimeZone = TemporalRules.TimeZone.Id
    };

    /// <summary>
    /// Writes the catalog as JSON (<see cref="CatalogDocument.ToJson"/>), e.g. to generate an authoring UI.
    /// </summary>
    public string ToJson() => ToDocument().ToJson();

    private static string Describe(EventKey @event, IncompatibleChange change)
    {
        var what = change.To is { } to ? $"was changed from {change.From} to {to}" : "was removed";
        var date = change.ChangedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var advice = change.ReplacedBy is { } replacement ? $"Use '{replacement}' instead in the rules that use it" : "Change the rules that use it";

        return $"Field '{change.Path}' of event '{@event}' {what} by '{change.Source}' on {date}. " +
               $"{advice}, or publish it as {change.From} again.";
    }

    private string? FindBrokenLink(EventSchemaDefinition schema, ContextDefinition context)
    {
        if (!_providers.ContainsKey(context.Provider))
            return $"No context provider is registered under '{context.Provider}' (context '@{context.Name}').";

        return context.ReferencedBy is { } reference && MissingField(schema, reference) is { } missing
            ? $"Context '@{context.Name}' is referenced by '{missing}', which isn't a field of {schema.EventType}."
            : null;
    }

    private string? FindBrokenLink(EventSchemaDefinition schema, SubjectDefinition subject)
    {
        if (subject.Provider is { } provider && !_providers.ContainsKey(provider))
            return $"No context provider is registered under '{provider}' (the subject's loader).";

        return MissingField(schema, subject.Identity) is { } missing
            ? $"The subject is identified by '{missing}', which isn't a field of {schema.EventType}."
            : null;
    }

    private static string? MissingField(EventSchemaDefinition schema, ContextReference reference) =>
        (reference.IsComposite ? reference.Parts.Values : [reference.Path!]).FirstOrDefault(path => !IsField(schema, path));

    // Whether a reference path names a field of the event (fields without declared nested fields can't be checked).
    private static bool IsField(EventSchemaDefinition schema, string path)
    {
        if (!RulePath.TryParse(path, out var parsed, out _) || parsed.Kind == PathKind.Context || parsed.Segments.Count == 0)
            return false;

        var fields = schema.Fields;
        foreach (var segment in parsed.Segments)
        {
            if (FieldDefinition.Find(fields, segment) is not { } field)
                return false;

            if (field.Type is FieldType.Object or FieldType.Any && field.Fields.Count == 0)
                return true;

            fields = field.Fields;
        }

        return true;
    }

    private static Dictionary<string, T> Index<T>(IEnumerable<T> items, Func<T, string> name, string kind, List<string> errors, bool usedInRules)
    {
        var index = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            ArgumentNullException.ThrowIfNull(item, nameof(items));
            var key = name(item);

            if (string.IsNullOrWhiteSpace(key))
                errors.Add($"{kind} names can't be empty.");
            else if (usedInRules && key[0] is '$' or '@' or '#')
                errors.Add($"{kind} name '{key}' can't be used in rules: names starting with '$', '@' or '#' are reserved for paths.");
            else if (!index.TryAdd(key, item))
                errors.Add($"{kind} '{key}' is registered more than once (names ignore case).");
        }

        return index;
    }
}

/// <summary>
/// A context an event declares, with the provider that loads it.
/// </summary>
/// <param name="Declaration">The event's declaration (name, <c>LoadedBy</c>, <c>ReferencedBy</c>).</param>
/// <param name="Provider">The registered provider that loads it.</param>
public sealed record CatalogContext(ContextDefinition Declaration, ContextProviderRegistration Provider);
