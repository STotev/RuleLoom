# Scope: one engine for several services' events

**Issue:** [#172](https://github.com/STotev/RuleLoom/issues/172) (PRD [#170](https://github.com/STotev/RuleLoom/issues/170)).
**From:** [road to 1.0](../proposals/road-to-1.0.md), decisions 1–3, 9 and 13.
**Breaking:** yes (C# API: catalog lookups take an `EventKey`).

## Goal

Several services can publish their events to one engine: `OrderPlaced` from orders and `OrderPlaced` from billing are
different events. A **scope** (a service or module) is part of an event's identity. Without scopes everything works as
before.

## Identity: `EventKey`

`RuleLoom.Schemas.EventKey(string? scope, string eventType)`: a value with both parts compared ignoring case; an empty
scope is no scope. `ToString()` is `OrderPlaced` or `orders/OrderPlaced`, for messages only: rules write the scope in
their own field. It's public because three packages key events by it (the catalog, stores, the document's duplicate
check).

## Where the scope lives

| Where | API | JSON |
|---|---|---|
| Event schema | `EventSchemaDefinition.Scope`, `.Key`, `.WithScope(scope)` | `x-ruleloom-scope` (non-empty when present) |
| Producer | `SchemaCollection.UseScope(scope)`: every schema it builds | — |
| Code-defined events in a catalog | `CatalogBuilder.UseScope(scope)`; stored schemas keep their own | — |
| Rule | `RuleDefinition.Scope` | `"scope"`: absent/null or a non-empty string (else `RuleParseException` at `$.scope`) |
| Event | `RuleEvent.Scope` | `"scope"`, written when set |
| Context request | `ContextRequest.Scope` | — |
| Catalog problem | `CatalogProblem.Scope` (optional) | `"scope"` when set |

`RuleEvent` gets no `Key` property: every property is an envelope field (`$event.…`), and the key is derived.

## Catalog

- One catalog per engine; events keyed by `EventKey`. Operators, actions and context providers are engine-wide.
- `TryGetEvent(EventKey, out schema)` and `TryGetContext(EventKey, name, out context, out error)` replace the
  event-type overloads (a lookup without a scope would hide bugs).
- The same key twice in code fails the build (`Event 'orders/OrderPlaced' is registered more than once`); stored events
  are added where code has none, by key.
- `ToDocument(scope)`: only that scope's events and their problems; context problems, contexts, variables, operators
  and actions stay (shared). `ToDocument()` is everything. `GET {prefix}/catalog?scope=orders` uses it.

## Engine and validator

- A rule runs on an event when `EventKey(rule.Scope, rule.EventType)` equals the event's key, in `ExecuteAsync` and
  when `ExecuteScheduledAsync` finds the rule. An unscoped rule doesn't run on a scoped event, nor the reverse.
- Subjects, prefetching and context loading use the event's key; providers get `ContextRequest.Scope`.
- `RuleValidator` resolves the rule's event by its key: `Event type 'OrderPlaced' isn't in scope 'shipping' of the
  catalog.` (unchanged message without a scope).

## Telemetry

`ruleloom.scope` on spans (with `ruleloom.event_type`) and on the `ruleloom.rules`/`ruleloom.actions` counters and the
duration histograms; `null` without a scope.

## Not in this slice

Tenancy (#173), scope snapshots and ownership in the store (#174), per-scope restrictions of actions, multiple
catalogs.

## Tests

`ScopeTests` (engine package): two scopes in one catalog; duplicates; `ToDocument(scope)`; engine matching (scoped,
unscoped); provider requests carry the scope; scheduled lookup; validator paths and messages per scope;
`CatalogBuilder.UseScope`; rule and event JSON. `ScopeTests` (schemas): `EventKey`; `WithScope`; `SchemaCollection.UseScope`;
document duplicates; problem scope; the in-memory store. Telemetry tag; endpoint `?scope=`.

## Deviations

None.
