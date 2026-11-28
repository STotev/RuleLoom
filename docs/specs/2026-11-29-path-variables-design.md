# Path roots as registered variables

**Issue:** [#171](https://github.com/STotev/RuleLoom/issues/171) (PRD [#170](https://github.com/STotev/RuleLoom/issues/170)).
**From:** [variables, contexts and functions as registered objects](../proposals/variables-and-functions.md), decisions
1, 2, 8, 12 and 13.
**Breaking:** yes (C# API; paths containing `[` or `]`).

## Goal

A path's root stops being a public enum that six places switch on. The built-in variables (`$current`, `$previous`,
`$event`) become internal objects that carry their own behaviour; `RulePath` exposes the sigil's meaning and the name.
Rule JSON is unchanged, except that `[` and `]` are reserved.

## Public API

```csharp
public enum PathKind { Variable, Context }   // the sigils' meanings: $ (or none) and @; fixed, so it can't grow

public sealed class RulePath
{
    public PathKind Kind { get; }
    public string Name { get; }              // "current", "previous", "event" (lower case) or the context name as written
    public string Property { get; }
    public IReadOnlyList<string> Segments { get; }
    public RulePath? InCurrentState();       // the same property in the current state; null when the root has no state
    public RulePath? InPreviousState();      // the same property in the previous state; null when the root has no state
    // Parse, TryParse, Equals, GetHashCode, ToString as before
}
```

Removed: `PathRoot`, `RulePath.Root`, `RulePath.Context` (now `Name` with `Kind == Context`), `RulePath.InState(PathRoot)`.

`InCurrentState()`/`InPreviousState()` return the path itself when it's already in that state (as `InState` did) and
`null` for `$event` and contexts (where `InState` threw). Equality stays `(Kind, Name, Property)`, ordinal.

New in `RuleLoom.Schemas`: `CatalogVariable(Name, Label, Description, HasPreviousState, Schema)`, and
`CatalogDocument.Variables`. New in `Catalog`: `Variables` and `TryGetVariable(name, out CatalogVariable)`.

## Internal model

```csharp
internal abstract class RuleVariable
{
    string Name; string Label; string Description;
    RuleVariable? CurrentState; RuleVariable? PreviousState;   // the state links changed and InXState use
    ParametersSchemaDefinition? Schema;                        // its own fields; null = the event's fields
    object? Resolve(EvaluationContext context, RulePath path);
    static bool TryFind(string name, out RuleVariable variable); static IReadOnlyList<RuleVariable> All;
}
```

| Variable | `CurrentState` | `PreviousState` | `Resolve` | `Schema` |
|---|---|---|---|---|
| `CurrentVariable` (`current`) | itself | `PreviousVariable` | property on `Current` | `null` (the event's fields) |
| `PreviousVariable` (`previous`) | `CurrentVariable` | itself | property on `Previous` | `null` |
| `EventVariable` (`event`) | `null` | `null` | `EventPaths` on `Event` | `RuleEvent`'s properties without `Current`/`Previous` (moved here from the validator) |

`RulePath` keeps the bound `RuleVariable` (internal) for variable paths. The set is closed (decision 1), so the parser
checks `$` names against it without a catalog: unknown variables stay parse errors.

## Parsing

In order: `#` at the start → reserved (as today); `[` or `]` anywhere → *"'[' and ']' are reserved in paths (for list
syntax): '…'."*; `@name` → context; no `$` → `current` with the whole text as property; `$name` → the variable, or
*"Unknown variable '$x' in path '…'. Use $current, $previous or $event."* (the list comes from the table). After a
variable with a state, `@…` is rejected as today, and so is a variable without a state (`$current.$event`).

## Behaviour moved onto the variable

| Site | Before | After |
|---|---|---|
| `EvaluationContext.Resolve` | switch on `Root` | context: the loaded context; variable: `Variable.Resolve` |
| `changed` | context/envelope/whole-state checks by root | context check by `Kind`; no state when `InPreviousState()` is `null`; compares `InCurrentState()` with `InPreviousState()` |
| `ContextReferences`, `ActionDefinition` (`$path` loading) | `Root == Context` | `Kind == Context` |
| `Catalog.IsField` (reference paths) | `Root == Context` | `Kind == Context` |
| `SchemaPaths` (validator) | envelope fields kept in the validator | the variable's `CatalogVariable.Schema` from the catalog, or the event's fields |
| `SubjectPathCheck` | `Root == Current` | a current-state path (`InCurrentState()` equals the path) |

Contexts stay identified by `Kind` rather than by a context-variable object (the proposal's sketch): `PathKind` is fixed
by the sigils, the four remaining checks are one comparison each, and a context variable would need catalog binding
objects for no behavioural gain.

## Catalog document: `variables`

```json
"variables": [
  { "name": "current", "label": "Current state", "description": "…", "previousState": true },
  { "name": "previous", "label": "Previous state", "description": "…", "previousState": true },
  { "name": "event", "label": "Event envelope", "description": "…", "previousState": false, "schema": { … } }
]
```

`schema` (JSON Schema, like action parameters) is absent when the variable reads the event's own fields. The proposal's
"where it's allowed" is left out until a variable is restricted (all are allowed everywhere today); adding it then is
additive. Producer documents (`SchemaCollection`) have no variables.

## Messages that change

- `'changed' can't be used on '$event.Subject': $event has no previous state.` (was "…on the event's envelope…").
- `$event has no current or previous state; use '$event.Subject' instead of '$previous.$event.Subject'.`
- Validator: `'Subjct' is not a field of $event.` (was "…of the event's envelope ($event).").

## Tests

- `RulePathTests`: kind/name/property matrix for every sigil; reserved `#`, `[`, `]`; unknown variables; combinations;
  `InCurrentState`/`InPreviousState` for each root; equality and `ToString` unchanged.
- Existing evaluation, `changed`, validator and engine path tests keep passing (only the messages above change).
- Catalog document round trip with `variables`; `Catalog.TryGetVariable`; the validator's `$event` checks read the
  catalog's description.

## Deviations

None yet.
