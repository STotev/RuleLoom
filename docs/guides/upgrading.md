# Upgrading RuleLoom

RuleLoom is pre-1.0, so minor versions can contain breaking changes. This page lists every breaking change, newest
first, with what to change. Each version's GitHub release notes link the pull requests with the full details.

- [0.9 → 0.10](#09--010): building with a store saves only what code defines; transferring a scope changes the owner of all its events; running apps pick up changes in the catalog store; removed and retyped fields are catalog problems; optionally, the catalog in PostgreSQL, publishing schemas over HTTP, deprecated events and fields
- [0.8 → 0.9](#08--09): `PathRoot`/`InState` are `PathKind`/`Name`/`InPreviousState()`; `[` and `]` are reserved in paths; some `$event` messages changed; `changed` is false without a previous state; catalog lookups take an `EventKey`; scheduled-action keys include the tenant; `CatalogProblem` has a scope; `ICatalogStore` has `ReplaceScopeAsync`; public-API review (renames, read-only definitions, init-property documents, internal and sealed types); optionally, scopes and tenants
- [0.7 → 0.8](#07--08): `ValueComparer` and `ValueConverter` take `TemporalRules`; impossible `Local` times are rejected; `ExecutedImmediately` is `Executed`; `ScheduledAction` is a keyed reference; past due times run immediately; dates are calendar days; optionally, a time zone, the envelope, scheduled actions run by RuleLoom, observability
- [0.6 → 0.7](#06--07): a parameter `{ "$path": ... }` is a path; `FieldDefinition` has `IsRequired`; optionally, typed actions, path parameters and `MapRuleLoom`
- [0.5 → 0.6](#05--06): the engine, validator and DI run on a catalog; paths starting with `@` or `#` are no longer property names
- [0.4 → 0.5](#04--05): rule ids are required; `LogAction` is `ConsoleLogAction`; ISO date strings and `changed` compare by meaning; rules on JSON state
- [0.3 → 0.4](#03--04): actions are named by registration, `IAction`, dependency injection
- [0.2 → 0.3](#02--03): API hardening (results, operators, validation, paths, parameters)
- [0.1 → 0.2](#01--02): action results, action factory, scheduling

---

## 0.9 → 0.10

### Building with a store saves only what code defines

`BuildAsync` (and `UseCatalogStore` at startup) used to save the whole catalog, including entries it had only read from
the store, which could revert a publish made at the same time
([#197](https://github.com/STotev/RuleLoom/issues/197)). It now saves only what your code defines.

- **Custom stores:** `SaveAsync` has to add or update entries, as its contract says. A store that overwrites one whole
  document instead now loses the entries only the store holds.
- **Rolling upgrades:** a host still on 0.9 can revert a publish or a transfer when it starts, until it's upgraded.

### Transferring a scope changes the owner of all its events

`ReplaceScopeAsync` with `reassignOwner: true` used to leave removed events with their old source, so afterwards neither
service could publish the scope. If that happened to you, call `store.ReassignScopeAsync("orders", "sales-service")`
once with the new owner. A transfer now also keeps the publish time of events whose schema didn't change.

### Running apps pick up changes in the catalog store

A hosted app now asks its catalog store for changes every 10 seconds and replaces its catalog when there are any
([#198](https://github.com/STotev/RuleLoom/issues/198)).

- **Custom stores** compile and work as before, read only at startup, until they implement
  `ICatalogStore.GetVersionAsync`. A store that wraps another one has to forward it.
- **`InMemoryCatalogStore`** supports it. To keep the catalog fixed after startup, call `UseCatalogRefresh(null)`.
- **Resolve `Catalog`, `RuleEngine` and `RuleValidator` from a scope**, as before: one kept for the app's lifetime keeps
  its old catalog.

### Optional: the catalog in PostgreSQL

The new package `RuleLoom.EntityFrameworkCore` keeps the catalog in your database with EF Core and your own migrations
([guide](schemas-and-contexts.md#12-the-catalog-in-postgresql-with-ef-core)). It can replace a store you wrote: each app
saves its code's entries when it starts, and producers publish their scopes again.

### Optional: publish schemas over HTTP

`AddRuleLoomPublishing` sends a service's event schemas to an application that maps `MapRuleLoomPublishing`
([guide](publishing-schemas.md)). They can replace a client and an endpoint you wrote around `ReplaceScopeAsync`: return the
source that already owns each scope, or [hand it over](schemas-and-contexts.md#10-keeping-the-catalog-in-a-store) first.
`RuleLoom.Extensions.DependencyInjection` now depends on `Microsoft.Extensions.Http`.

### Removed and retyped fields are catalog problems

`Catalog.Problems` and the catalog document now also list fields that a producer removed or retyped
([incompatible changes](schemas-and-contexts.md#10-keeping-the-catalog-in-a-store)). They fail no rule by themselves, so
don't treat every problem as fatal. To tell them apart, use `IncompatibleChanges` on the catalog's `Events`: each is exactly
one problem, so if `Problems` has more entries than those lists together, something else is wrong. They're also logged as
warnings each time a host starts, until they're reversed. Upgrade every host that publishes into a store: a 0.9 host drops the recorded
changes of the events it publishes.

### Optional: deprecate events and fields

Instead of announcing a removal in a field's description, declare it with `.Deprecated("reason")` or
`Field(o => o.New, deprecates: o => o.Old)`. Rules that use it get a validator warning
([guide](evolving-event-schemas.md#deprecate-a-field-or-an-event)). If a schema you wrote by hand already has the JSON Schema
keyword `deprecated: true`, rules that use it now get that warning too.

---

## 0.8 → 0.9

### `RulePath` exposes the kind and the name

`PathRoot` and `RulePath.Root`, `RulePath.Context` and `RulePath.InState(PathRoot)` are gone ([#171](https://github.com/STotev/RuleLoom/issues/171)):

| Before | After |
|---|---|
| `path.Root == PathRoot.Context`, `path.Context` | `path.Kind == PathKind.Context`, `path.Name` |
| `path.Root == PathRoot.Current` / `Previous` / `Event` | `path.Kind == PathKind.Variable` and `path.Name` is `"current"` / `"previous"` / `"event"` |
| `path.InState(PathRoot.Previous)` | `path.InPreviousState()` |
| `path.InState(PathRoot.Current)` | `path.InCurrentState()` |
| `InState` throwing for contexts and `$event` | `InPreviousState()` / `InCurrentState()` returning `null` |

Paths in rules don't change.

### `[` and `]` are reserved in paths

A path containing `[` or `]` (`Lines[0]`, `Payload.items[]`) is now a parse error ("reserved for list syntax"). Such paths
resolved to `null` before; rename the property in the data, or read it through a context.

### `changed` is false without a previous state

Without a previous state, `changed` used to be true for every field that has a value, so producers that don't send
previous state fired every `changed` rule on every event ([#165](https://github.com/STotev/RuleLoom/issues/165)). It's
now false. If a rule should fire when something is created, have the producer send an empty previous state
(`previous: {}` in `RuleEvent` JSON, or an empty object as `previous`): fields that are set now count as changed.
`$previous.X` still reads `null` without a previous state.

### Catalog lookups take an `EventKey`

Events are identified by scope and type ([#172](https://github.com/STotev/RuleLoom/issues/172)), so
`catalog.TryGetEvent(eventType, out schema)` is `catalog.TryGetEvent(new EventKey(scope, eventType), out schema)` and
`catalog.TryGetContext(eventType, name, …)` is `catalog.TryGetContext(new EventKey(scope, eventType), name, …)`. Without
scopes, pass `null` as the scope. Rules, events and schemas without a scope behave as before; a rule with a scope runs
only on events of that scope.

`CatalogProblem` has the event's `Scope`, an optional last parameter: creating one compiles unchanged, but deconstructing
one now gives four values (`var (kind, name, message, scope) = problem;`).

### Scheduled-action keys include the tenant

Events have a first-class, optional `RuleEvent.Tenant` ([#173](https://github.com/STotev/RuleLoom/issues/173)); when
it's set, `ScheduledAction.Key` starts with it: `acme-shop:payment-reminder:0:SO-1001`. If you put the tenant in
`Metadata` and prefixed keys yourself (`$"{tenantId}/{scheduled.Key}"`), set `Tenant` instead and drop the prefix.
Jobs already scheduled under the old keys keep running; only new keys change. Rules read the tenant as `$event.Tenant`
and context providers as `ContextRequest.Tenant`. `ScheduledAction.CreateKey` takes the tenant as an optional last
parameter: pass it if you create keys yourself; existing calls compile unchanged.

### `ICatalogStore` has `ReplaceScopeAsync`

Catalog stores gain `ReplaceScopeAsync(snapshot, reassignOwner)` ([#174](https://github.com/STotev/RuleLoom/issues/174)),
which replaces one scope's events with a producer's snapshot. A custom store implements it by applying
`snapshot.ApplyTo(storedEvents, reassignOwner)` atomically: upsert `replacement.Events` (removed events are kept, marked
`RemovedAt`), and return the replacement. The catalog document now starts with `"formatVersion": 1`; documents without
it still read.

### Public-API review

Before 1.0 the public surface was reviewed ([#175](https://github.com/STotev/RuleLoom/issues/175)):

| Before | After |
|---|---|
| `ScheduleMetadata` | `ActionSchedule` (the JSON is unchanged) |
| `rules.UseStore<T>()` / `UseStore(store)` | `rules.UseCatalogStore<T>()` / `UseCatalogStore(store)` |
| `Parameters = { ["to"] = … }` (a mutable `Dictionary`) | `Parameters = new Dictionary<string, object?> { ["to"] = … }` (an `IReadOnlyDictionary`) |
| `rule.Actions.Add(…)`, `condition.Operands.Add(…)` | build the list first: `Actions = [a, b]` (they're `IReadOnlyList`) |
| `new ActionDefinition { … }` without `Action` | `Action` is required |
| `new CatalogDocument(events, contexts, …)` | `new CatalogDocument { Events = …, Contexts = … }` |
| `new FieldDefinition(name, type, …)` | `new FieldDefinition { Name = …, Type = …, … }` |
| `new EqualsOperator()` and the other built-in operator classes | `BuiltInOperators.Create().Single(o => o.Name == "eq")` |
| `PathResolver` | `new EvaluationContext(value).Resolve(path)` |
| deriving from `EvaluationContext`, `ConditionEvaluator`, `RuleDefinition`, `ActionDefinition` or the condition nodes | not possible (sealed) |
| `ServiceProviderActionFactory`, `ServiceProviderContextProviderFactory` | registered by `AddRuleLoom`; implement `IActionFactory`/`IContextProviderFactory` for your own |

`RuleJsonParser.ParseAsync(stream)` also accepts a `CancellationToken`.

Some of these changes keep your source working but not your compiled code, so rebuild everything that references RuleLoom
(including your own packages of actions, operators or schemas) against 0.9.

### Messages about `$event`

Errors about the envelope name it as `$event`: `'changed' can't be used on '$event.Subject': $event has no previous
state.`, `'Subjct' is not a field of $event.` and `$event has no current or previous state; use … instead of …`.

### Optional: scopes and tenants

Nothing else has to change. If you run one service for one customer organisation, you need neither. Otherwise:

- **Several services on one engine: scopes.** Where you prefixed event types to keep services apart
  (`"eventType": "orders.OrderPlaced"`), give the events a scope instead: `UseScope("orders")` on the catalog (or on the
  producer's `SchemaCollection`), `Scope = "orders"` on each `RuleEvent`, and `"scope": "orders"` in the rules. Change
  all three together: a rule runs only when its scope matches the event's.
- **Several customer organisations: tenants.** Set `RuleEvent.Tenant` where you put a tenant id in `Metadata`, change
  rules that read `$event.Metadata.tenantId` to `$event.Tenant`, and pass the tenant's own rules to `ExecuteAsync`.

The [ASP.NET Core sample](../../samples/RuleLoom.Samples.AspNetCore/) does both.

---

## 0.7 → 0.8

### `ValueComparer` and `ValueConverter` take `TemporalRules`

Date-times without an offset are now read in the catalog's time zone (`CatalogBuilder.UseTimeZone`, UTC by default), so
the comparison and conversion methods need to know it: `ValueComparer.AreEqual(left, right, temporalRules)`,
`ValueComparer.TryCompare(left, right, temporalRules, out result)` and `ValueConverter.TryConvert(value, type,
temporalRules, out result)` (and `TryConvert<T>(value, temporalRules, out result)`). In operators, keep using
`ctx.AreEqual`/`ctx.TryCompare`, which pass the evaluation's rules; elsewhere pass `context.TemporalRules`,
`catalog.TemporalRules`, or `TemporalRules.Utc` for the old behaviour. Without `UseTimeZone`, results don't change.

### Date-times the clocks skip are invalid

A wall-clock time that can't exist in its zone (skipped when daylight saving starts) now fails the rule or action
that reads it with an `InvalidTemporalValueException`, instead of being read with a guessed offset. For `Unspecified`
values and text this only happens once a time zone is configured; `DateTime` values with `Kind = Local` are checked
against the machine's time zone, so such values are rejected now. Typed actions also read date-time parameters without
an offset in the catalog's time zone (they used to be read in the machine's own offset for `DateTimeOffset`).

### Dates are calendar days

A date (a `DateOnly`, or text like `"2026-05-01"`) used to mean midnight UTC. It's now a day: two dates compare by day,
and a date with a date-time compares by the date-time's calendar date in the catalog's time zone. So
`"2026-05-01T10:00:00Z" eq "2026-05-01"` is now true (it was false), and `gt "2026-05-01"` now means "from 2 May" (10:00
on 1 May used to be greater). `DateOnly` values compare as dates, also with date-times. Converting a date to a
`DateTime`/`DateTimeOffset` (a parameter, a schedule's reference) still gives the start of its day, now in the
catalog's time zone. `RuleValidator` also reports date-time literals and parameter values that can't exist in the
catalog's time zone.

### `ExecutedImmediately` is `Executed`

`ActionExecutionStatus.ExecutedImmediately` is renamed `Executed`: an action that ran, right away or later when it was
due. Replace the name; nothing else changes.

### `ScheduledAction` is a keyed reference

`result.ScheduledActions` lists references to the rules' actions instead of copies: `ScheduledAction(RuleId,
ActionIndex, ActionName, ScheduledFor, Key)`. `RuleName`, `Action` (the definition) and `Result` are gone:

| Before | After |
|---|---|
| `scheduled.Result.ScheduledFor` | `scheduled.ScheduledFor` (not nullable) |
| `scheduled.Result.ActionIndex` | `scheduled.ActionIndex` |
| `scheduled.Action` | `engine.ExecuteScheduledAsync(scheduled, storedEvent, rules)` when it's due: it finds the rule's current action and checks it again |
| your own job key | `scheduled.Key` (`{ruleId}:{actionIndex}:{subject}`), prefixed with your tenant if rule ids repeat |

Run it with `ExecuteScheduledAsync` when the job fires, which replaces a job that looked up and ran the action itself:
edits to a rule apply to its pending actions, and its conditions are checked again. `Key` needs a
subject: declare it in the event's schema (`Subject(o => o.Number)`) or set `RuleEvent.Subject`. Store a scheduled
action with `ToJson()` and read it back with `ScheduledAction.Parse`.

### Due times in the past run immediately

An action whose calculated due time has already passed used to come back as `Scheduled` with that time, leaving it to
your scheduler (which usually fired it at once). `ExecuteAsync` now runs it immediately (`Executed`), and it isn't in
`ScheduledActions`. To skip actions that are too late instead, set `RuleEngineOptions.SkipOverdueActions` and an
`OverdueGracePeriod`. `RuleValidator` now rejects a zero or negative schedule `amount`, and warns about `Advance`
without a `referencePath`.

### Optional: the envelope, scheduled actions run by RuleLoom, a time zone, observability

Nothing else has to change, but 0.8 can replace code apps wrote themselves:

- **A time zone.** If your data has date-times without an offset (a database's `DateTime`s), set the catalog's
  `UseTimeZone("Europe/Sofia")`; dates then compare as calendar days there, and schedules count `Days` as calendar
  days.
- **The envelope.** Run rules on a `RuleEvent` (`ExecuteAsync(ruleEvent, rules)`) to carry an event id, subject, time and
  metadata such as a tenant id; rules read them with `$event.` paths.
- **Running scheduled actions.** A job that looked up the action and ran it itself becomes one call,
  `ExecuteScheduledAsync(scheduled, storedEvent, rules)`; store both with `ToJson()`. Declare the event's subject with
  a loader (`Subject(o => o.Number).LoadedBy("order")`) so a pending action is checked against current data when it's
  due. See [dispatching scheduled actions](dispatching-scheduled-actions.md).
- **Observability.** Add `RuleLoomDiagnostics.Name` to your OpenTelemetry tracing and metrics; `AddRuleLoom` passes your
  logger factory to the engine (see [observability](observability.md)).

## 0.6 → 0.7

### A parameter `{ "$path": ... }` is a path

An action parameter whose value is an object with a `$path` key is now a path, read when the action runs
(`"to": { "$path": "@customer.Email" }`). `$path` with other keys, or inside a parameter's value, is rejected when
the rule is parsed. Rules are affected only if they pass such an object as a literal value; there's no escape for it
yet, so pass it under another key. Other parameters are unchanged, and actions that resolve path strings themselves
keep working.

### `FieldDefinition` has `IsRequired`

`FieldDefinition` gained `IsRequired` (the field is listed in its object's `required`), a positional parameter after
`IsNullable`. Code that creates or deconstructs a `FieldDefinition` passes or receives it there; code that reads its
properties is unaffected.

### Optional: typed actions, path parameters and `MapRuleLoom`

Nothing else has to change, but an action that took a path as text and resolved it can now let RuleLoom do it. Before:

```csharp
public sealed class SendEmailAction : IAction
{
    public Task<ActionResult> ExecuteAsync(ActionDefinition action, EvaluationContext context, CancellationToken ct = default)
    {
        var to = context.Resolve(action.GetParameter<string>("to")) as string;   // "to": "Customer.Email"
        var subject = action.GetParameter<string>("subject");
        // ...
    }
}
```

After: a typed action, and rules that mark the path:

```csharp
public sealed record SendEmailParameters(string To, string Subject);

public sealed class SendEmailAction : IAction<SendEmailParameters>
{
    public Task<ActionResult> ExecuteAsync(SendEmailParameters parameters, ActionDefinition action, EvaluationContext context,
        CancellationToken ct = default)
    {
        // parameters.To is the address: RuleLoom resolved { "$path": "Customer.Email" }
    }
}
```

```json
{ "action": "send-email", "parameters": { "to": { "$path": "Customer.Email" }, "subject": "Your order has shipped" } }
```

Change the action and its rules together: a typed action reads `"to": "Customer.Email"` as the text itself. What you
get:

- the catalog document describes the parameters (label them with `ActionDescriptor<TAction, TParameters>`), and
  `RuleValidator` reports unknown, missing and wrongly typed parameters and checks the paths;
- paths can read contexts (`{ "$path": "@customer.Email" }`), loaded with the rule's other contexts.

If you run scheduled actions yourself, create their `EvaluationContext` with the event type, the catalog and an
`IContextProviderFactory` (as the engine does), so paths into contexts resolve when the action runs; with
`new EvaluationContext(current, previous)` they fail as undeclared.

An endpoint you wrote to serve `catalog.ToJson()` can be replaced by the `RuleLoom.AspNetCore` package:
`app.MapRuleLoom("/rules")` maps `GET /rules/catalog` and `POST /rules/validate`.

## 0.5 → 0.6

### The engine, the validator and `AddRuleLoom` run on a catalog

What rules can use (event schemas, context providers, operators and actions) now lives in one `Catalog`, built once
with `CatalogBuilder` and fixed afterwards. Names are looked up in the catalog; factories only create instances from
the catalog's registrations.

Without DI:

```csharp
// 0.5
var engine = new RuleEngine(
    new ConditionEvaluator(BuiltInOperators.Create()),
    new DirectActionFactory().Add(new SendEmailAction(mailer), "notify"));
var validator = new RuleValidator(BuiltInOperators.Create(), actionFactory);

// 0.6
var catalog = new CatalogBuilder()                 // starts with the built-in operators
    .AddAction<SendEmailAction>("notify")
    .Build();
var engine = new RuleEngine(catalog, new DirectActionFactory().Add(new SendEmailAction(mailer)));
var validator = new RuleValidator(catalog);
```

With DI, the registration methods move into `AddCatalog`:

```csharp
// 0.5
services.AddRuleLoom(rules => rules.AddAction<SendEmailAction>().AddOperator<ContainsOperator>());

// 0.6
services.AddRuleLoom(rules => rules.AddCatalog(catalog => catalog
    .AddAction<SendEmailAction>()
    .AddOperator<ContainsOperator>()));
```

| 0.5 | 0.6 |
|---|---|
| `new RuleEngine(evaluator, actionFactory, timeProvider)` | `new RuleEngine(catalog, actions?, contextProviders?, timeProvider?)` |
| `new ConditionEvaluator(operators)` | `new ConditionEvaluator(catalog)`; the engine builds its own |
| `new RuleValidator(operators, actionFactory)` | `new RuleValidator(catalog)` |
| `IActionFactory.TryGetAction(name, out action)`, `ActionNames` | `IActionFactory.Create(ActionRegistration)`; names are in `catalog.Actions` / `catalog.TryGetAction(name, ...)` |
| `DirectActionFactory.Add(action, name?)` | `DirectActionFactory.Add(action)`: an instance per type; types with a parameterless constructor need none. The name goes on `CatalogBuilder.AddAction<T>(name)` |
| `RuleLoomBuilder.AddAction`/`AddOperator`/`RemoveOperator`/`RemoveBuiltInOperators` | the same methods on `CatalogBuilder`, inside `AddCatalog(...)` |
| `IConditionEvaluator` registered by `AddRuleLoom` | not registered; resolve `RuleEngine` (or `Catalog`) |
| Operators created by DI (`AddOperator<T>()` with constructor dependencies) | operators need a parameterless constructor, or add an instance: `AddOperator(new MyOperator(...))` |

Other changes:

- **The catalog is built when the host starts.** A broken catalog (two actions with the same name, an event declaring a
  context without a provider) stops the app from starting. In an app without a host, call
  `await serviceProvider.StartRuleLoomAsync()` once at startup; resolving `RuleEngine` before that throws.
- **Actions are no longer registered as services by `AddRuleLoom`.** They're created in each scope with their
  dependencies, or resolved as registered when you register the type yourself. Register disposable actions yourself,
  so the scope disposes them.
- **Rules on an event type that isn't in the catalog are invalid.** `RuleValidator.Validate` reports
  `Event type 'X' isn't in the catalog.` at `$.eventType`. The engine still runs them. Add an `EventSchema<T>` for
  each event you validate rules for (`AddEvent<T>()` or `AddFromAssemblyOf<T>()`).

What to change: build a catalog (or move registrations into `AddCatalog`), pass it to the engine and the validator,
and add event schemas for the events your rules are validated against.

### Paths starting with `@` or `#` are no longer property names

`@name` now reads a [context](json-rules.md#contexts) (related data loaded by a provider), and `#` is reserved for
functions. Before, `"@type"` or `"#tag"` at the start of a path read a property with that name.

- `@name...` at the start of a path, on an event whose schema doesn't declare the context `name`, now fails the rule.
- Paths starting with `#`, and `@` right after `$current.`/`$previous.`, are rejected when the rule is parsed.
- `@` and `#` later in a path (`Payload.@type`) still read properties.

What to change: rules whose first path segment is a property starting with `@` or `#` must reach it from a parent
property, or the property must be renamed.

---

## 0.4 → 0.5

### Rules need an `id`

A rule's `id` is required: it used to default to a new GUID on every parse, so a rule without one got a different
identity each time it was loaded. JSON rules without an `id` (or with an empty or non-string one) now throw
`RuleParseException` at `$.id`, and `new RuleDefinition { ... }` without `Id` doesn't compile.

```json
{ "id": "vip-order", "name": "VIP order", "eventType": "OrderPlaced", "condition": { ... } }
```

What to change: give every rule a stable `id`, for example its key in your rule store. Results
(`RuleExecutionResult.RuleId`) and scheduled actions (`ScheduledAction.RuleId`) carry it, so it can identify the rule
in your logs and job keys.

### `LogAction` is now `ConsoleLogAction` (`console-log`)

The built-in action that writes `message` to the console is renamed to say what it does; it's meant for development
and testing. Its default name follows: `console-log` instead of `log`. It's still not registered by `AddRuleLoom`.

```csharp
// 0.4
services.AddRuleLoom(rules => rules.AddAction<LogAction>());            // "log"

// 0.5
services.AddRuleLoom(rules => rules.AddAction<ConsoleLogAction>());     // "console-log"
services.AddRuleLoom(rules => rules.AddAction<ConsoleLogAction>("log")); // or keep the old name
```

What to change: rename the type, and either change `"action": "log"` to `"console-log"` in your rules or register it
under `"log"` as above (`new DirectActionFactory().Add(new ConsoleLogAction(), "log")` without DI).

### Two ISO 8601 strings compare as dates

When **both** values are strict ISO 8601 strings (typical for JSON state, where dates are strings), `eq`, `gt`, `gte`,
`lt` and `lte` compare them as instants instead of as text:

| Comparison | 0.4 | 0.5 |
|---|---|---|
| `"2026-05-01T14:00:00+02:00"` eq `"2026-05-01T12:00:00Z"` | false | **true** |
| `"2026-01-01"` eq `"2026-01-01T00:00:00Z"` | false | **true** (date-only means UTC midnight) |
| `"2026-06-01T01:30:00+02:00"` lt `"2026-06-01"` | false (text order) | **true** (23:30Z on 31 May) |
| `"2026-05-01"` lt `"May 1st"` | true (text order) | **false**: a date against other text can't be ordered |

What to check: rules that compare string properties holding dates. If you relied on text order, compare against a
`DateTime`/`DateTimeOffset` property or an ISO value instead.

### `changed` compares by meaning

`changed` now uses the same equality as `eq`, so it no longer fires when only the type or format differs:

- `100` → `100.0` (e.g. `long` vs `decimal`), or `"2026-05-01T14:00:00+02:00"` → `"2026-05-01T12:00:00Z"`: not a change.
- JSON objects and arrays (paths ending at an object, since rules can run on JSON state) compare by content,
  ignoring property order.
- Other objects are compared with `Equals`, as before.

What to check: rules using `changed` on properties whose type differs between current and previous state.

### New: rules on JSON state (not breaking)

Rules can run on a `JsonElement` or `JsonNode` instead of a .NET class, and paths follow the runtime value of
properties declared as `object` or an interface (they used to resolve to `null`). See
[Rules on JSON State](json-rules.md#rules-on-json-state).

---

## 0.3 → 0.4

### `IActionExecutor` is now `IAction`, and actions no longer declare their name

Rules refer to an action by the name it's **registered** under. By default that's the class name without an `Action`
suffix, in kebab-case (`SendEmailAction` → `send-email`). `[ActionName("...")]` on the class changes the default, and
a name given at registration overrides both.

```csharp
// Before
public class SendEmailAction : IActionExecutor
{
    public string Type => "send-email";
    public Task<ActionResult> ExecuteAsync(ActionDefinition action, EvaluationContext context, CancellationToken ct = default) { ... }
}

// After: "send-email" by convention
public class SendEmailAction : IAction
{
    public Task<ActionResult> ExecuteAsync(ActionDefinition action, EvaluationContext context, CancellationToken ct = default) { ... }
}

// If the old Type doesn't match the class name, keep it with the attribute...
[ActionName("email")]
public class SendEmailAction : IAction { ... }

// ...or choose the name where you register it
var actions = new DirectActionFactory().Add(new SendEmailAction(), "email");
```

| Before | After |
|---|---|
| `IActionExecutor` | `IAction` |
| `IActionExecutorFactory` | `IActionFactory` |
| `DirectActionExecutorFactory` | `DirectActionFactory` (`new DirectActionFactory(actions)` still works; `.Add(action, name?)` is new) |
| `factory.TryGetExecutor(name, out executor)` | `factory.TryGetAction(name, out action)` |
| `factory.ActionTypes` | `factory.ActionNames` |

### Rules reference actions with `"action"` instead of `"type"`

```json
// Before
{ "type": "send-email", "parameters": { "to": "ada@example.com" } }

// After
{ "action": "send-email", "parameters": { "to": "ada@example.com" } }
```

In code: `ActionDefinition.Type` → `ActionDefinition.Action`, and `ActionResult.ActionType` → `ActionResult.ActionName`.

### New: dependency injection (not breaking)

```csharp
services.AddRuleLoom(rules => rules.AddAction<SendEmailAction>());
```

See the [quick start](quick-start.md#dependency-injection).

---

## 0.2 → 0.3

### `ExecuteAsync` returns a `RuleEngineResult`

```csharp
// Before
IReadOnlyList<RuleExecutionResult> results = await engine.ExecuteAsync(eventType, current, previous, rules);

// After
RuleEngineResult result = await engine.ExecuteAsync(eventType, current, previous, rules);
foreach (var rule in result.Rules) { ... }   // rule.Status: Matched, NotMatched or Failed
```

- Rules whose condition is false now appear with `Status == NotMatched` (they used to be left out). Check `Status` if
  you assumed every entry matched.
- A rule whose condition can't be evaluated has `Status == Failed` and `Error`, instead of disappearing.
- A failing action condition fails only that action; other actions still run.
- Every action result has `ActionName` (0.4; `ActionType` in 0.3) and `ActionIndex`. `result.ScheduledActions` lists
  scheduled actions with their definitions; `result.HasFailures` tells you if anything failed.
- Nothing is written to `Console.Error` any more.

### Operators implement `Evaluate(OperatorContext)`

```csharp
// Before
public bool Evaluate(EvaluationContext ctx, IReadOnlyList<ConditionNode> operands, IConditionEvaluator evaluator)
{
    var left = evaluator.ResolveValue(ctx, operands[0]);
    var right = evaluator.ResolveValue(ctx, operands[1]);
    return Equals(left, right);
}

// After
public bool Evaluate(OperatorContext ctx) => ctx.AreEqual(ctx.GetValue(0), ctx.GetValue(1));
```

| Before | After |
|---|---|
| `evaluator.ResolveValue(ctx, operands[i])` | `ctx.GetValue(i)` |
| `evaluator.Evaluate(ctx, operands[i])` | `ctx.Test(i)` |
| `operands.Count` | `ctx.OperandCount` |
| `((PathOperand)operands[i]).Path` | `ctx.GetPath(i)` |
| `Equals(a, b)` | `ctx.AreEqual(a, b)` (shared comparison rules) |
| `IConditionEvaluator.ResolveValue` | removed |

### Paths select the previous state with `$previous.`

```json
// Before
{ "path": "previous.Price" }

// After
{ "path": "$previous.Price" }
```

`current.`/`previous.` without `$` are now ordinary property names, and other names starting with `$` are reserved.

### Rules are validated when parsed

`RuleJsonParser` rejects invalid rules with a `RuleParseException` (a `JsonException`) whose `Path` says where the
problem is. Rules that used to parse but are now rejected:

| Before | After |
|---|---|
| `"condition": { "path": "IsActive" }` | `"condition": { "operator": "eq", "operands": [{ "path": "IsActive" }, { "value": true }] }` |
| missing or empty `name` / `eventType` | required (also `required` members in C#) |
| `{}` as a condition node | `{ "value": null }` |
| `{ "operator": "eq", "path": "X" }` | one of `operator`, `path`, `value` per node |

To check operators and actions before saving a rule, use `RuleValidator` (new).

### Values are compared by meaning; names ignore case

- `eq` (and the new `gt`, `gte`, `lt`, `lte`) compare across types: `Price eq 100` matches a `decimal`, `"active"`
  matches an enum, and ISO 8601 strings match dates. Rules that silently didn't match before may match now.
- Operator names, action names, event types and property paths ignore case. Registering two operators or actions whose
  names differ only in case now throws.

### Action parameters are plain values

Parameters parsed from JSON are no longer `JsonElement`. Read them with `GetParameter<T>`:

```csharp
// Before
var amount = ((JsonElement)action.Parameters["amount"]!).GetDecimal();

// After
var amount = action.GetParameter<decimal>("amount");
```

### Schedule reference dates must be ISO 8601

A `ReferencePath` that resolves to a string must be ISO 8601 (`2026-05-01T09:00:00Z`, `2026-05-01`). Other formats
(`04/02/2026`) now give a `Failed` action result.

---

## 0.1 → 0.2

### Actions return a result

```csharp
// Before
public Task ExecuteAsync(ActionDefinition action, EvaluationContext context) { ...; return Task.CompletedTask; }

// After (0.4 names shown)
public Task<ActionResult> ExecuteAsync(ActionDefinition action, EvaluationContext context, CancellationToken ct = default)
{
    ...
    return Task.FromResult(ActionResult.Success());
}
```

### `RuleEngine` takes an action factory

```csharp
// Before
var engine = new RuleEngine(evaluator, new IActionExecutor[] { new LogAction() });

// After (0.4 names shown)
var engine = new RuleEngine(evaluator, new DirectActionFactory([new LogAction()]));
```

### `ExecuteAsync` returns results

`ExecuteAsync` returned `Task`; it now returns the results (a `RuleEngineResult` since 0.3, see above).

### Scheduled actions aren't executed

Actions with a `Delay` or `Advance` schedule return a `Scheduled` result with `ScheduledFor` instead of running.
Dispatching them at that time is up to your scheduler.
