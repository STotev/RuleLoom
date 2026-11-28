# Proposal: variables, contexts and functions as registered objects

**Status:** proposal, not scheduled. To be decided in a design review (grilling) before a spec in `docs/specs/`.
**Written:** 2026-11-28. **Replaces:** the "Path variables and functions (for consideration)" ideas in the
[roadmap](../roadmap.md) backlog.
**Breaking:** yes, for the public C# API (not for rule JSON). Belongs before 1.0.

## Summary

A path's root (`$current`, `$previous`, `$event`, `@customer`) becomes an **object found by name**, the way an
operator name finds its `IConditionOperator` today. The parser keeps only the sigil and the name, the catalog binds the
name to an object (`CurrentVariable`, `ContextVariable("customer")`, …), and evaluation calls that object. Functions
follow the same pipeline as value-returning nodes: `{ "function": "lower", "operands": [...] }` binds to a
`LowerFunction`.

The sigils stay fixed: `$` is RuleLoom's variables, `@` is contexts. Applications can't add sigils or change what one
means. What changes is how the names behind a sigil are recognised and run: by registered objects, not by an enum
and `StartsWith` checks spread over the code base.

## Problem

`RulePath.Parse` turns a path into `(PathRoot, Context, Property)`, with `PathRoot` a public enum (`Current`,
`Previous`, `Context`, `Event`). Each root kind has about six behaviours, and each lives in a different place that
switches on the enum:

| Behaviour | Hard-coded in |
|---|---|
| Recognise the sigil and name | `RulePath.Read` |
| Write the path back as text | `RulePath.ToString` |
| Whether it has a previous state (`changed`, `InState`) | `RulePath.InState`, `ChangedOperator` |
| Get the root value | `EvaluationContext.Resolve` |
| Load it before evaluation (async) | `ContextReferences`, `ActionDefinition.GetParameterAsync` |
| Describe its fields (validation, UI) | `SchemaChecks`, `Catalog.IsField` |

Adding a variable (`$rule`, say) means editing six files. This is the problem operators had before operator-specific
validation moved onto the operator (`ValidateOperands`): behaviour belongs on the extension contract, not in switches
over known kinds.

Functions don't exist yet; `#` is reserved for them in path strings. Nested condition nodes can only return booleans,
so there is no way to write `lower(Email) == "…"` or `count(Lines) > 3`. An external evaluation of 0.8.0 named both
the small operator vocabulary and the booleans-only nesting as gaps.

## Goals and non-goals

**Goals**
- One object per variable, carrying all its behaviours; built-ins implemented through the same contract.
- Contexts handled by the same mechanism (the `@` namespace), so no code asks "is this a context?".
- Functions as data-shaped nodes that authoring UIs can render and the validator can check, registered like operators.
- No change to rule JSON for variables and contexts: stored rules keep working.

**Non-goals**
- New sigils, or sigils an application can configure.
- A text expression language (`Price * 1.2 > 100`). Functions are nodes, not syntax inside strings.
- Asynchronous functions or functions with side effects.

## The model: lex, bind, evaluate

This is how small interpreted languages turn text into running code. RuleLoom already has two of the three steps; the
proposal finishes the middle one.

| Step | Interpreter term | RuleLoom today | Proposed |
|---|---|---|---|
| Text → tokens | lexer | `RulePath.Parse` (`StartsWith('$')`, `'@'`) | keeps the sigil and the **name** instead of deciding the enum |
| Name → object | binding, symbol table | the catalog, for operators and actions | the catalog, for variables, contexts and functions too |
| Run | tree-walking interpreter over an AST | `ConditionEvaluator` over `ConditionNode` | calls the bound variable or function |

### 1. Lexing (parse)

`RulePath.Parse` stays catalog-free and cached. It produces the sigil kind, the name and the property:

| Text | Sigil | Name | Property |
|---|---|---|---|
| `Price` | none (the default variable) | `current` | `Price` |
| `$previous.Status` | `$` | `previous` | `Status` |
| `$event.Metadata.region` | `$` | `event` | `Metadata.region` |
| `@customer.Tier` | `@` | `customer` | `Tier` |

The parser no longer rejects unknown `$` names (`$tenat`): it can't know them without a catalog. Binding reports them,
at save time through `RuleValidator` and at run time by failing the rule, the way unknown operators are handled today.
Purely syntactic errors (a bare `@`, an empty name, a path starting with `#` while `#` stays reserved) stay parse errors.

### 2. Binding

The catalog is the symbol table. Each sigil names a namespace:

- `$` → the catalog's **variables**, by name (ignoring case, like all names).
- `@` → the **contexts the event's schema declares**: the same contexts the validator and engine use today
  (`Catalog.TryGetContext(eventType, name)`).

Binding a path gives a **bound path**: the `IRuleVariable` plus the property. The validator binds every path once when a
rule is saved and reports problems with their JSONPath. The engine binds before running a rule and caches bound paths
per catalog, so evaluation does no name lookups.

### 3. Evaluating

```csharp
var root = bound.Variable.GetValue(context);              // CurrentVariable → context.Current
return PathResolver.Shared.Resolve(root, bound.Property); // unchanged
```

## Variables

### Contract (sketch; names open)

```csharp
public interface IRuleVariable
{
    /// <summary>The name after the sigil: "current" for $current.</summary>
    string Name { get; }

    /// <summary>The variable holding the same data before the event, for changed; null when there's none.</summary>
    IRuleVariable? Previous { get; }

    /// <summary>The root value the property path is read from.</summary>
    object? GetValue(VariableContext context);

    /// <summary>The fields a path may read from it, for RuleValidator and the catalog document; null if unknown.</summary>
    SchemaDefinition? Describe(EventSchemaDefinition @event);
}
```

### Built-ins

```csharp
public sealed class CurrentVariable : IRuleVariable
{
    public string Name => "current";
    public IRuleVariable? Previous => PreviousVariable.Instance;
    public object? GetValue(VariableContext context) => context.Current;
    public SchemaDefinition? Describe(EventSchemaDefinition @event) => @event;
}

public sealed class PreviousVariable : IRuleVariable
{
    public string Name => "previous";
    public IRuleVariable? Previous => null;
    public object? GetValue(VariableContext context) => context.Previous;
    public SchemaDefinition? Describe(EventSchemaDefinition @event) => @event;
}

public sealed class EventVariable : IRuleVariable
{
    public string Name => "event";
    public IRuleVariable? Previous => null;
    public object? GetValue(VariableContext context) => context.Event;
    public SchemaDefinition? Describe(EventSchemaDefinition @event) => EnvelopeSchema; // from RuleEvent's type, as today
}
```

What this replaces:

- **`changed`** asks `bound.Variable.Previous`. When it's `null`, the rule is invalid ("'$event' has no previous
  state"). The checks for contexts, the envelope and whole states in `ChangedOperator` go away; the whole-state check
  ("needs a property") stays, because it is about the path, not the variable.
- **`RulePath.InState`** becomes "the same property on `Variable.Previous`". The `PathRoot` enum goes away.
- **`ToString`** is the sigil plus `Name` plus the property, with `current` written without a prefix.
- **Combinations** such as `$previous.@customer` and `$current.$event` stay parse errors: a sigil can only start a path.

### Who can register variables

This is open decision 1 (below). The proposal works either way: the symbol table can be closed (the built-ins only, so
the code loses its switches but apps add nothing) or open (`CatalogBuilder.AddVariable<T>()`).

## Contexts: the `@` namespace

A context becomes a variable whose symbol table is per event (the contexts its schema declares) and whose value is
loaded first:

```csharp
internal sealed class ContextVariable(string name, ContextProviderRegistration provider) : IRuleVariable, ILoadedVariable
{
    public string Name => name;
    public IRuleVariable? Previous => null;                    // contexts have no previous state
    public object? GetValue(VariableContext context) => context.GetLoadedContext(name);
    public SchemaDefinition? Describe(EventSchemaDefinition @event) => provider.Schema;
    // ILoadedVariable: the engine prefetches it once per event, in parallel, as it does today
}
```

The scattered `Root == PathRoot.Context` checks become "is the bound variable an `ILoadedVariable`?": prefetching
(`ContextReferences`), loading before a `$path` parameter is read, and the validator's context checks. Whether
`ILoadedVariable` is public (so an application's own variables could be loaded asynchronously) depends on decision 1.

## Functions

### Shape: a node, not text

```json
{ "operator": "eq", "operands": [
    { "function": "lower", "operands": [{ "path": "Email" }] },
    { "value": "ada@example.com" } ] }
```

```json
{ "operator": "gt", "operands": [
    { "function": "count", "operands": [{ "path": "Lines" }] },
    { "value": 3 } ] }
```

A `FunctionCall` node (a new `ConditionNode`) has a name and operands, like `OperatorCondition`. The parser and
validator handle it without parsing strings, and authoring UIs render it as a widget from the catalog. This follows
the evaluation's point that data-shaped rules beat expression strings.

### Contract (sketch)

```csharp
public interface IRuleFunction
{
    string Name { get; }
    int MinOperands { get; }
    int MaxOperands { get; }

    /// <summary>What it returns, for the validator (comparisons that can't match) and UIs (a new type; decision 5).</summary>
    ValueKind Returns { get; }

    object? Evaluate(OperatorContext context);   // operands read as operators read them: GetValue(i), Resolve(...)

    void ValidateOperands(OperandValidationContext context) { }
}
```

This is `IConditionOperator` with a value instead of a bool. Functions are registered like operators
(`CatalogBuilder.AddFunction<T>()`), listed in the catalog document with their operand counts and return kind, and
found by name at binding.

### Built-in candidates

Strings (`lower`, `upper`, `length`, `contains`, `startsWith`), lists (`count`, `sum`, `any`/`all` with a nested
condition), arithmetic (`add`, `subtract`, `multiply`), time (`now`, `today`, `dateOf`, `timeOf`, `addDays`). Time
functions use the injected `TimeProvider` (deterministic in tests) and the catalog's `TemporalRules`; that's where times
of day (`TimeOnly`, "after 18:00"), deferred by the time-semantics review, get a home.

### Rules for functions

- **Pure and synchronous:** no I/O, no side effects; the same operands give the same result within an event. Data that
  needs loading belongs in a context.
- **A closed set per catalog:** rule authors can only call registered functions, so end-user rules stay safe by
  construction.
- **`#`:** functions don't need a sigil inside paths. Either `#` is released, or it stays reserved in case path-level
  calls are wanted later (decision 3).

## Catalog document

Two new sections, so UIs can offer them like operators:

- `variables`: name, whether it has a previous state, and its fields (or a reference to the event schema).
- `functions`: name, operand counts, return kind, label and description.

## Public API impact

Rule JSON for paths doesn't change. The C# API does:

| Today | Proposed |
|---|---|
| `PathRoot` enum, `RulePath.Root`, `RulePath.Context` | `RulePath.Sigil` and `RulePath.Name`; bound paths carry the `IRuleVariable` |
| `RulePath.InState(PathRoot)` | the same property on `Variable.Previous` |
| `EvaluationContext.Resolve` switching on the root | binds, then calls `GetValue` |
| `OperandValidationContext` (path operands only) | also function operands |
| (none) | `IRuleVariable`, `IRuleFunction`, `FunctionCall`, catalog sections |

Custom operators that use `RulePath.Root` or `InState` need to change. That's the reason to do this **before 1.0**,
together with the other breaking changes (#165), in one minor release, with migration notes in
`docs/guides/upgrading.md`.

## Guardrails for 1.0

- `Microsoft.CodeAnalysis.PublicApiAnalyzers`: the public surface is tracked in `PublicAPI.Shipped.txt`, so every
  change to it shows up in review.
- Package validation (`EnablePackageValidation` with `PackageValidationBaselineVersion`): CI compares each build with
  the last release and fails on breaking changes.
- `[Experimental]` on parts that aren't settled (functions in their first release, for example), so they can still
  change after 1.0.
- Contracts that can grow: new interface members get default implementations, as `ValidateOperands` already does.

## Open decisions

1. **Can applications register `$` variables?** Data defined by an app already has a home: contexts (`@`). One clean
   split is `$` as RuleLoom's closed set (`current`, `previous`, `event`, maybe `rule`) and `@` for everything the
   app defines. The alternative opens `AddVariable<T>()`, which overlaps with contexts. Leaning: closed.
2. **Names.** `IRuleVariable` / `IRuleFunction` / `FunctionCall`, matching the words "variable" and "function", or more
   technical ones (`IPathRoot`). A **Variable** and a **Function** entry go into `GLOSSARY.md` either way.
3. **Functions as nodes or inside paths.** Leaning: nodes only; release `#` or keep it reserved.
4. **Reading into a function's result.** Does a function node take a `path` to continue on its result
   (`{ "function": "first", "operands": [...], "path": "Email" }`), or do results stay single values?
5. **Return kinds.** A small fixed set (string, number, boolean, date, date-time, list, object), or JSON Schema like
   fields and parameters?
6. **Operators and functions.** Keep two contracts, or treat operators as functions that return a boolean? Two
   contracts are simpler to explain; one would let any function stand as a condition when it returns a boolean.

## Relation to the evaluation of 0.8.0

- "Small operator vocabulary" and "nested nodes yield only booleans" → functions.
- "Custom operators don't get schema knowledge" for paths written inside their own values → partly: a function
  operand is a real path operand, so the validator checks it; paths hidden inside an operator's string still aren't.
- "Safety by construction" → variables and functions are closed, registered sets that the catalog can list.
