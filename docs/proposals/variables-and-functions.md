# Proposal: variables, contexts and functions as registered objects

**Status:** reviewed in a design review (grilling) on 2026-11-28; decisions below. The path model is built in **0.9.0**
([path variables](../specs/2026-11-29-path-variables-design.md), [`changed` without a previous
state](../specs/2026-11-29-changed-without-previous-design.md)); where they differ, the specs are right. Functions are
still a proposal, for a 1.x minor.
**Written:** 2026-11-28. **Replaces:** the "Path variables and functions (for consideration)" ideas in the
[roadmap](../roadmap.md) backlog.
**Breaking:** yes, for the public C# API (not for rule JSON). Ships before 1.0.

## Summary

A path's root (`$current`, `$previous`, `$event`, `@customer`) becomes an **object found by name**, the way an
operator name finds its `IConditionOperator` today. The parser keeps the sigil and the name, the name is bound to an
object (`CurrentVariable`, a context variable for `customer`, …), and evaluation calls that object. Functions follow the
same pipeline as value-returning nodes: `{ "function": "lower", "operands": [...] }` binds to a registered
`IValueFunction`.

The sigils stay fixed: `$` is RuleLoom's variables, `@` is contexts. Applications can't add sigils or change what one
means. What changes is how the names behind a sigil are recognised and run: by objects, not by an enum and
`StartsWith` checks spread over the code base.

## Decisions (design review, 2026-11-28)

| # | Question | Decision |
|---|---|---|
| 1 | Can applications register `$` variables? | **No: closed.** `$` is how RuleLoom exposes its own internals to rules; `@` (contexts) is the application's extension point. The variable contract is `internal`; making it public later would be additive |
| 2 | What does `RulePath` expose? | **Sigil and name:** `Kind` (`PathKind.Variable` / `PathKind.Context`, fixed because the sigils are), `Name`, `Property`, `Segments`, `InPreviousState()` / `InCurrentState()`. `PathRoot` and `InState(PathRoot)` go away |
| 3 | Are functions a public extension point? | **Yes, `[Experimental]`** until the contract settles |
| 4 | One contract or two? | **Two independent contracts.** `IConditionOperator` unchanged; `IValueFunction` separate (no shared base, so the experimental contract doesn't leak into the stable one). A check is an operator, a value is a function; they nest freely |
| 5 | Functions as nodes or inside path strings? | **Nodes only.** `#` stays reserved (releasing it later is additive) |
| 6 | Functions in action parameters? | **Not in the first release.** If added later, through a general marker that generalises `$path` (e.g. `$operand`) |
| 7 | Functions over list items? | **Deferred** (see [Explored and deferred](#explored-and-deferred-list-operations)); `count(Lines)` on a whole list stays |
| 8 | Reserve `[` and `]` in paths? | **Yes, now**, in the same release: a parse error, like `#`, keeping list syntax possible later |
| 9 | How does a function describe what it returns? | **`FieldType Returns`**, reusing the schemas' type vocabulary; **`FieldType.Time`** is added for times of day |
| 10 | Do functions describe their operands? | **Yes, declaratively:** `IReadOnlyList<OperandSlot> Operands` (label, accepted `FieldType`s, last slot may repeat); counts follow from the list. Operators may get the same later as an additive member |
| 11 | When is `now` evaluated? | **Once per execution:** the engine reads `TimeProvider` when `ExecuteAsync` / `ExecuteScheduledAsync` starts; every `now`/`today` in it sees that instant. "When it happened" is `$event.OccurredAt`, written explicitly |
| 12 | Names | `IValueFunction`, `FunctionOperand` (JSON key `"function"`), `OperandSlot`, `PathKind`, `RulePath.Kind`/`Name`, internal `IRuleVariable`; glossary entries **Variable** and **Function** |
| 13 | Does the catalog document list variables? | **Yes:** a `variables` section (name, label, has a previous state, where it's allowed, fields); the envelope's fields move there from the validator |
| 14 | How does it ship? | **0.9.0:** the variables refactor, the bracket reservation, [#165](https://github.com/STotev/RuleLoom/issues/165), the `variables` section, public API tracking in CI. **Functions:** originally 0.10.0; moved to a 1.x minor by the [road to 1.0](road-to-1.0.md) (0.10.0 is schema publishing) |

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
validation moved onto the operator (`ValidateOperands`): behaviour belongs on the contract, not in switches over known
kinds.

Functions don't exist yet; `#` is reserved for them in path strings. Nested condition nodes can only return booleans,
so there is no way to write `lower(Email) == "…"`. An external evaluation of 0.8.0 named both the small operator
vocabulary and the booleans-only nesting as gaps.

## Goals and non-goals

**Goals**
- One object per variable, carrying all its behaviours; the closed set of built-ins implemented through that contract.
- Contexts handled by the same mechanism (the `@` namespace), so no code asks "is this a context?".
- Functions as data-shaped nodes that authoring UIs can render and the validator can check, registered like operators.
- No change to rule JSON for variables and contexts: stored rules keep working (except paths with `[` or `]`).

**Non-goals**
- New sigils, sigils an application can configure, or application-defined `$` variables.
- A text expression language (`Price * 1.2 > 100`). If revisited, it needs its own proposal that argues against
  decision 5.
- Asynchronous functions, functions with side effects, functions in action parameters, list operations.

## The model: lex, bind, evaluate

This is how small interpreted languages turn text into running code.

| Step | Interpreter term | RuleLoom today | Proposed |
|---|---|---|---|
| Text → tokens | lexer | `RulePath.Parse` (`StartsWith('$')`, `'@'`) | keeps the sigil kind and the **name** |
| Name → object | binding, symbol table | the catalog, for operators and actions | an internal table for `$`; the event's declared contexts for `@`; the catalog for functions |
| Run | tree-walking interpreter over an AST | `ConditionEvaluator` over `ConditionNode` | calls the bound variable or function |

### 1. Lexing (parse)

`RulePath.Parse` stays catalog-free and cached. It produces the kind, the name and the property:

| Text | Kind | Name | Property |
|---|---|---|---|
| `Price` | `Variable` | `current` | `Price` |
| `$previous.Status` | `Variable` | `previous` | `Status` |
| `$event.Metadata.region` | `Variable` | `event` | `Metadata.region` |
| `@customer.Tier` | `Context` | `customer` | `Tier` |

Because the `$` set is closed (decision 1), the parser checks `$` names against the internal table without a catalog:
`$tenat` stays a parse error, as today. Paths starting with `#`, and paths containing `[` or `]` (decision 8), are
parse errors ("reserved"). `@` names need the catalog, as they do today.

### 2. Binding

- `$` → the internal table of built-in variables, by name (ignoring case).
- `@` → the contexts the event's schema declares (`Catalog.TryGetContext(eventType, name)`, as today).

Binding a path gives a bound path: the variable plus the property. The validator binds every path when a rule is saved
and reports problems with their JSONPath; the engine binds before running a rule and caches bound paths, so
evaluation does no name lookups.

### 3. Evaluating

```csharp
var root = bound.Variable.GetValue(context);              // CurrentVariable → context.Current
return PathResolver.Shared.Resolve(root, bound.Property); // unchanged
```

## Variables (internal)

```csharp
internal interface IRuleVariable
{
    string Name { get; }                                      // "current" for $current
    IRuleVariable? Previous { get; }                          // the same data before the event; null when there's none
    object? GetValue(VariableContext context);                // the root the property path is read from
    SchemaDefinition? Describe(EventSchemaDefinition @event); // fields, for RuleValidator and the catalog document
}

internal sealed class CurrentVariable : IRuleVariable
{
    public string Name => "current";
    public IRuleVariable? Previous => PreviousVariable.Instance;
    public object? GetValue(VariableContext context) => context.Current;
    public SchemaDefinition? Describe(EventSchemaDefinition @event) => @event;
}
// PreviousVariable (Previous => null), EventVariable (Previous => null, Describe => the envelope)
```

What this replaces:

- **`changed`** asks `bound.Variable.Previous`; `null` makes the rule invalid ("'$event' has no previous state").
  The context and envelope checks in `ChangedOperator` go away; the whole-state check ("needs a property") stays.
- **`RulePath.InState(PathRoot)`** becomes `InPreviousState()` / `InCurrentState()` (decision 2), answered by the
  internal `Previous` link; `InPreviousState()` returns `null` when there's no previous state.
- **`ToString`** is the sigil plus `Name` plus the property, with `current` written without a prefix.
- **Combinations** such as `$previous.@customer` and `$current.$event` stay parse errors: a sigil only starts a path.

### Requirements recorded for later variables

Action chaining may later expose results as a built-in (e.g. `$actions[0].Status`), and list operations may need a
scoped variable (`$item`). Both fit decision 2 (a new name, no API change) and put two requirements on the internal
contract, to be added when needed:

- **A variable may depend on the execution, not only the event:** `VariableContext` must be able to carry per-rule
  state (results exist only while a rule's actions run).
- **A variable may be allowed only in some places:** `$actions` in action conditions but not the rule's condition or a
  scheduled action; `$item` only inside its list operation. The validator checks a "where it's allowed" property; the
  catalog document lists it (decision 13).

## Contexts: the `@` namespace

A context becomes a variable whose names come from the event's declared contexts and whose value is loaded first:

```csharp
internal sealed class ContextVariable(string name, ContextProviderRegistration provider) : IRuleVariable, ILoadedVariable
{
    public string Name => name;
    public IRuleVariable? Previous => null;                   // contexts have no previous state
    public object? GetValue(VariableContext context) => context.GetLoadedContext(name);
    public SchemaDefinition? Describe(EventSchemaDefinition @event) => provider.Schema;
}
```

The `Root == PathRoot.Context` checks become "is the bound variable an `ILoadedVariable`?": prefetching
(`ContextReferences`), loading before a `$path` parameter is read, and the validator's context checks. Both
interfaces stay internal.

## Functions (1.x, `[Experimental]`)

### Shape

A function is a node with exactly one of `operator`, `path`, `value` or `function`, like the other nodes:

```json
{
  "id": "big-evening-order",
  "name": "Big evening order from a gold customer",
  "eventType": "OrderPlaced",
  "condition": {
    "operator": "and",
    "operands": [
      { "operator": "gte", "operands": [
          { "function": "count", "operands": [{ "path": "Lines" }] },
          { "value": 3 } ] },
      { "operator": "gt", "operands": [
          { "function": "multiply", "operands": [{ "path": "Total" }, { "value": 1.2 }] },
          { "value": 500 } ] },
      { "operator": "eq", "operands": [
          { "function": "lower", "operands": [{ "path": "@customer.Tier" }] },
          { "value": "gold" } ] },
      { "operator": "gte", "operands": [
          { "function": "timeOf", "operands": [{ "path": "$event.OccurredAt" }] },
          { "value": "18:00" } ] }
    ]
  },
  "actions": [
    {
      "action": "send-email",
      "condition": { "operator": "not", "operands": [
          { "operator": "is-business-day", "operands": [
              { "function": "dateOf", "operands": [{ "path": "$event.OccurredAt" }] } ] } ] },
      "parameters": { "to": { "$path": "@customer.Email" }, "template": "evening-thanks" }
    }
  ]
}
```

`is-business-day` is an application's operator (a check); `dateOf` is a function (a value). Functions take paths,
contexts, the envelope, values and other functions as operands; operators take functions (`OperatorContext.GetValue`
gains a `FunctionOperand` case); a rule's root condition stays an operator.

### Contract

```csharp
[Experimental("RULELOOM001")]
public interface IValueFunction
{
    string Name { get; }
    string? Label => null;
    string? Description => null;

    /// <summary>What it returns, for the validator (comparisons that can't match) and UIs.</summary>
    FieldType Returns { get; }

    /// <summary>The operand slots; the operand counts follow from them.</summary>
    IReadOnlyList<OperandSlot> Operands { get; }

    object? Evaluate(OperatorContext context);

    void ValidateOperands(OperandValidationContext context) { }
}

public sealed class TimeOfFunction : IValueFunction
{
    public string Name => "timeOf";
    public FieldType Returns => FieldType.Time;
    public IReadOnlyList<OperandSlot> Operands { get; } = [new("Date-time", FieldType.DateTime)];
    public object? Evaluate(OperatorContext context) => /* TemporalRules: the time of day in the catalog's zone */;
}

// multiply: two or more numbers
// Operands = [new("Number", FieldType.Integer, FieldType.Number) { Repeats = true }]
```

The validator checks each operand against its slot's types, and a function's result against what it's compared with,
using the same type rules as fields. Functions are registered like operators (`CatalogBuilder.AddFunction<T>()`) and
listed in the catalog document's `functions` section with their slots and return type.

### Rules for functions

- **Pure and synchronous:** no I/O, no side effects. Data that needs loading belongs in a context. (Documented; code
  can't enforce it.)
- **A closed set per catalog:** rule authors call only registered functions.
- **One "now" per execution** (decision 11): `now` and `today` use the instant read when the execution started, in the
  catalog's `TemporalRules`.
- **Errors:** a function that throws fails the rule or action that uses it, like an operator.

### Built-in candidates (scalar)

Strings (`lower`, `upper`, `length`), arithmetic (`add`, `subtract`, `multiply`), time (`now`, `today`, `dateOf`,
`timeOf`, `addDays`), and `count` on a whole list. `timeOf` gives times of day (`TimeOnly`, "after 18:00") the home the
time-semantics review deferred to functions.

## Catalog document

Two new sections, both additive (readers ignore unknown sections):

- `variables`: name, label, whether it has a previous state, where it's allowed, and its fields (a reference to the
  event schema for `$current`/`$previous`, the envelope's fields for `$event`). The envelope's fields move here from the
  validator's `EnvelopeFields`, so the validator and UIs read one description.
- `functions` (1.x): name, label, description, operand slots and return type.

## Public API impact (0.9.0)

| Today | Proposed |
|---|---|
| `PathRoot` enum, `RulePath.Root`, `RulePath.Context` | `PathKind { Variable, Context }`, `RulePath.Kind`, `RulePath.Name` |
| `RulePath.InState(PathRoot)` | `RulePath.InPreviousState()` / `InCurrentState()` |
| `[` and `]` allowed in property names | reserved: a parse error |
| `changed` true for every field without a previous state | false ([#165](https://github.com/STotev/RuleLoom/issues/165)) |

Custom operators that use `RulePath.Root`, `RulePath.Context` or `InState` need to change; the migration goes in
`docs/guides/upgrading.md`. Functions (1.x) add `IValueFunction`, `FunctionOperand`, `OperandSlot`, `FieldType.Time` and
`AddFunction<T>()`; it breaks nothing (adding `FieldType.Time` can affect exhaustive switches over `FieldType`).

## Guardrails for 1.0 (switched on at the end of 0.9.0)

- `Microsoft.CodeAnalysis.PublicApiAnalyzers`: the public surface is tracked in `PublicAPI.Shipped.txt`, so every change
  to it shows up in review.
- Package validation (`EnablePackageValidation` with `PackageValidationBaselineVersion`): CI compares each build with the
  last release and fails on breaking changes.
- `[Experimental]` on unsettled parts (functions), so they can still change after 1.0.
- Contracts that can grow: new interface members get default implementations, as `ValidateOperands` does.

## Explored and deferred: list operations

Explored on 2026-11-28 and deferred (decision 7), so a later design doesn't start over:

- **Projection with an explicit `[]`:** `Lines[].Price` yields the list of prices (`sum`, `min`, `max`, `contains`),
  with `Lines.Price` staying an error. Explicit because `Lines.Count` would otherwise be ambiguous (the list's `Count`
  or each line's `Count` field), and because a path that yields a list should look different. Comparing a list with a
  scalar would be a validation error, not XPath's "true if any item matches". `FieldDefinition.Items` already describes
  item fields for the validator.
- **Filtering with a scoped `$item`:** a path node with an optional `where`, in which `$item` is the element at the
  innermost `[]`: `any({ "path": "Lines[]", "where": and(eq($item.Category, "tv"), gt($item.Price, 1000)) })` for "a
  line that is a TV and costs over 1000", which projection alone can't express. Rejected shapes: `$item` as a second
  operand of `any` (reads as "Lines or …"), a dedicated `any`/`where` node kind (only quantifiers could use it), and
  JSONPath filters in strings (decision 5).
- **Open:** the semantics of `all` with a filter, nulls inside lists, `changed` on a projected list, nested lists.

Decision 8 keeps `[` and `]` free for this.

## Left for the specs

- Whether a function returning `Boolean` can stand directly as an operand of `and`/`or` (`OperatorContext.Test`).
- Caching a function's result within an execution.
- Reading into a function's result (`first(...)` then `.Email`): deferred with list operations; results are single values.
- The exact shape of the `variables` and `functions` sections, and of `OperandSlot`.

## Relation to the evaluation of 0.8.0

- "Small operator vocabulary" and "nested nodes yield only booleans" → functions (1.x).
- "Custom operators don't get schema knowledge" for paths inside their own values → partly: a function operand is a
  real path, so the validator checks it; paths hidden inside an operator's string still aren't.
- "Safety by construction" → variables are a closed set and functions a registered set, both listed in the catalog.
