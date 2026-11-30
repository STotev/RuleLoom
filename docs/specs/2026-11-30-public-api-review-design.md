# Public-API review before 1.0

**Issue:** [#175](https://github.com/STotev/RuleLoom/issues/175) (PRD [#170](https://github.com/STotev/RuleLoom/issues/170)).
**From:** [road to 1.0](../proposals/road-to-1.0.md), decision 11 (C2–C5).
**Breaking:** yes.

## Method

An audit of all 111 public types in the five packages, each checked against its uses outside its own package (other
packages, samples, the integration, DI, ASP.NET Core and schemas test projects, guides). The checklist and the
maintainer's decisions are on the issue
([audit](https://github.com/STotev/RuleLoom/issues/175#issuecomment-7258390073)). The three core packages stay; no
types move between packages.

## Decisions

| # | Change | Why |
|---|---|---|
| 1 | Internal: `PathResolver`, the built-in operator classes, `ServiceProviderActionFactory`, `ServiceProviderContextProviderFactory` | Nothing outside their package uses them. Operators read paths through `OperatorContext`/`EvaluationContext.Resolve` (an arbitrary object: `new EvaluationContext(item).Resolve(path)`); a subset of built-ins comes from `BuiltInOperators.Create()` by name |
| 2 | Sealed: `ConditionEvaluator`, `EvaluationContext`, `RuleDefinition`, `ActionDefinition`, `OperatorCondition`, `PathOperand`, `ValueOperand`; `ConditionNode` gets a `private protected` constructor | Not designed for inheritance; the set of node kinds is RuleLoom's (the parser, validator and UIs must know each) |
| 3 | `ActionDefinition.Action` is `required` | It was `= null!` |
| 4 | `RuleDefinition.Actions` and `OperatorCondition.Operands` are `IReadOnlyList<>`, `ActionDefinition.Parameters` is `IReadOnlyDictionary<string, object?>` | A rule can't change after validation or while shared across threads; collection expressions still work for lists |
| 5 | `CatalogDocument` and `FieldDefinition` take init properties instead of positional constructors (`CatalogDocument`'s sections validate duplicates in their `init` accessors) | Both will grow after 1.0 (a `functions` section; `Deprecated`/`RenamedFrom`); a new constructor parameter is a binary break. Other positional records have no planned growth and stay |
| 6 | Async rule, documented: **work returns `Task`** (`IAction.ExecuteAsync`, `RuleEngine.ExecuteAsync`/`ExecuteScheduledAsync`, `CatalogBuilder.BuildAsync`, `RuleJsonParser.ParseAsync`); **lookups return `ValueTask`** (`IContextProvider.GetAsync`, `ICatalogStore`, `EvaluationContext.GetContextAsync`, `ActionDefinition.GetParameter(s)Async`). `ParseAsync` gains a `CancellationToken` | Lookups often complete synchronously (cache, memory), where `ValueTask` avoids an allocation; work usually does I/O, where `Task` is simpler |
| 7 | Renames: `ScheduleMetadata` → `ActionSchedule`; `RuleLoomBuilder.UseStore` → `UseCatalogStore` | "Metadata" is vague and not a glossary term; "store" will be ambiguous once rule, history and tracking stores exist |

Kept public after review: `RuleJsonParser`, `RuleLoomDiagnostics`, `BuiltInOperators`, `ConditionEvaluator` and
`IConditionEvaluator` (unit-testing operators with nested operands), `ActionNames`, `IActionDescriptor`/`IContextSchema`/
`IEventSchema` (used across packages), `SubjectIdentity`, `OperandProblem`, `CatalogContext`, `PreviousState`,
`ConsoleLogAction`, `EventKey`, the schema builders, the catalog entries and the snapshot types.

## Deviations

None.
