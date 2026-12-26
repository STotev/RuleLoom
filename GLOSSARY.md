# RuleLoom

RuleLoom runs business rules, authored as JSON, against events that an application raises.

## Language

**Rule**:
A named condition on one event type, with the actions to take when the condition holds.

**Catalog**:
The fixed vocabulary that one application's rules are written in: its event types (with the contexts they declare), context providers, operators and actions. Rules are written against a catalog, but they aren't part of it. A catalog never changes; a refresh replaces it.
_Avoid_: Loom, registry, catalogue

**Catalog store**:
Where a catalog is kept between runs. It can also add event and context schemas that no code defines, but it can never redefine what the code defines.
_Avoid_: Schema store

**Refresh**:
Replacing a running application's catalog with one built from its code and what the catalog store holds now. Work in progress keeps the catalog it started with.
_Avoid_: Reload (only the read from the store), sync

**Store version**:
An opaque value that a catalog store changes whenever what it holds changes, so that running applications know when to refresh.
_Avoid_: Format version (of the catalog document), revision

**Catalog revision**:
The record of one change to a stored catalog: what was added, changed and removed, by whom, and what was there before. Only the EF Core catalog store keeps them.
_Avoid_: Store version (the value a revision led to), history

**Catalog problem**:
Something wrong with a store-contributed entry of a catalog, such as a context with no provider, a removed event or an incompatible change. It affects at most the rules that use that entry.
_Avoid_: Catalog error, warning

**Publish**:
To replace everything a catalog store holds for one scope with the event schemas its producer has now. Events that are missing are marked removed.
_Avoid_: Register, upload, send (that's for events)

**Producer**:
The service that raises a scope's events and publishes their schemas.
_Avoid_: Publisher (of events), client

**Receiver**:
The application that accepts what producers publish and keeps it in its catalog store.
_Avoid_: Server, central service

**Source**:
The name under which a producer publishes. The source that first publishes a scope owns it; only a host's code can hand it over.
_Avoid_: Owner (say "the source that owns the scope"), client id (where the name may come from)

**Incompatible change**:
A field that a producer removed or gave a type with which existing rules may stop working or change meaning. It's recorded on the event schema until the field is back with a compatible type, and reported as a catalog problem that only informs.
_Avoid_: Breaking change (that's about RuleLoom's own API)

**Deprecated**:
Said of an event or field that still works but that its producer plans to remove, optionally with a reason and the field that replaces it. Rules that use it stay valid and get a warning.
_Avoid_: Obsolete, removed (that's when it's gone)

**Event type**:
The name of something that happened in the application (`order-placed`), which a rule reacts to. Within a scope, event types are unique.

**Tenant**:
A customer organisation whose rules, pending actions and history must never mix with another's. An event carries it (`RuleEvent.Tenant`); a rule belongs to a tenant through where it's stored, never through its own content. Optional and opaque: RuleLoom doesn't know what a tenant is.
_Avoid_: Customer, account, scope (which service an event belongs to; a separate concept)

**Scope**:
The service or module an event belongs to (`orders`, `billing`). Together with the event type it identifies an event, so several services can share one engine even when their event types collide. Optional: without scopes, the event type alone identifies an event.
_Avoid_: Namespace, application (when a service or module is meant), tenant (whose rules; a separate concept)

**Event schema**:
The description of an event type's fields and the contexts it declares.

**Subject**:
The entity an event is about (an order), identified by a field of the event's data. An event type can say how to load its subject as it is now, so that a scheduled action is checked and run against current data.
_Avoid_: Entity, aggregate, self-context

**Captured state**:
A copy of a subject's state as JSON, taken at one moment (`EventState.Capture`). Later changes to the object don't affect it, so an event can carry the state from before and after a change.
_Avoid_: Snapshot (a scope snapshot replaces a service's part of the catalog), tracked state

**Overdue**:
A scheduled action whose due time passed by more than the grace period the app allows, because the scheduler ran it late. An app can choose to skip overdue actions.
_Avoid_: Past event, missed, misfired

**Context**:
Related data that an event type declares under a name (`@toAccount`), which rules read alongside the event.

**Context provider**:
The code, registered under its own name (`account`), that loads a kind of related data. One provider can back several contexts (`@fromAccount`, `@toAccount`).
_Avoid_: Context loader

**Operator**:
A named test that conditions are built from (`eq`, `changed`, `and`).

**Action**:
A named piece of application code that a rule runs when it matches.
_Avoid_: Executor

**Time zone**:
The zone, named by its IANA id (`Europe/Sofia`), in which a date-time that states no offset is read. UTC unless configured.
_Avoid_: Local time, server time

**Date-time**:
A moment in time. One that states an offset is that moment wherever it's read; one that doesn't is wall-clock time in the time zone.
_Avoid_: Timestamp, instant (in docs for rule authors)

**Date**:
A calendar day without a time of day (`2026-05-01`). It's never a moment in time, not even midnight.
_Avoid_: Midnight date

**Path**:
Where a rule reads a value: a variable or a context, and a property on it (`Total`, `$previous.Status`, `$event.Subject`, `@customer.Tier`).
_Avoid_: Property path, selector

**Variable**:
A value RuleLoom provides to rules, written with `$`: `$current` and `$previous` (the subject now and before the event; a path without a `$` reads `$current`) and `$event` (the envelope). The set is fixed; applications add data through contexts.
_Avoid_: Scope (that's a service or module), root

**Parameter**:
What a rule gives an action: a value (`"subject": "Welcome"`) or a path read when the action runs (`"to": { "$path": "@customer.Email" }`). Parameters are authored in rules and described by the action.
_Avoid_: Argument, option

**Setting**:
Configuration that the application gives an action (an API key, a base URL). Settings never appear in rules or in a catalog.
_Avoid_: Parameter, option
