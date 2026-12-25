# Saving only what code defines, and complete ownership transfers

**Issue** [#197](https://github.com/STotev/RuleLoom/issues/197) in [#190](https://github.com/STotev/RuleLoom/issues/190).
Follows [scope snapshots](2026-11-29-scope-snapshots-design.md) and
[ADR 0001](../adr/0001-catalog-store-is-a-source-code-wins.md).
**Breaking:** no.

## Problem

Both were reproduced on 0.9.0:

- `CatalogBuilder.BuildAsync` loads the store, builds, then saves the whole catalog, including what only the store
  contributed. A producer's publish between the load and the save is overwritten: a changed schema reverts and a
  removed event is live again.
- A snapshot applied with `reassignOwner: true` leaves the events it doesn't contain with their old `Source`. The scope
  then has two owners, so every later publish, from either source, is a `ScopeOwnershipException`.

## Behavior

**Build.** `BuildAsync` saves the document of the catalog built from code alone: its events, the context schemas code
describes, operators and actions (with the time zone and variables, as before). The catalog it returns still merges the
store. A context schema that the store gave a provider without one isn't saved either. Code still wins: an entry code
defines replaces the stored one of the same key, removed or not.

**Transfer.** With `reassignOwner: true`, every event of the scope gets the new source:

| Stored event | After the transfer |
|---|---|
| In the snapshot, same content | The stored version and publish time, with the new source |
| In the snapshot, changed or previously removed | The snapshot's version |
| Missing from the snapshot | Marked removed at the snapshot's time, with the new source |
| Missing and already removed | Keeps its removal and publish times, with the new source |

An unchanged event that was never published (it came from code) takes the snapshot's publish time.

**Transfer without publishing.** `store.ReassignScopeAsync(scope, newSource, cancellationToken)` is an extension method
on `ICatalogStore`. It changes only the `Source` of the scope's events, removed ones included, and returns the
`ScopeReplacement`: nothing added, changed or removed, and no events when the store has none for the scope. It also
repairs a scope that a 0.9 transfer left with two owners.

It calls `ReplaceScopeAsync` with a snapshot of the scope's live events that is marked internally as changing only the
owner. `ApplyTo` then keeps whatever is stored at that moment, so a publish between the helper's load and the replace
isn't reverted. Stores that apply `snapshot.ApplyTo`, as the contract asks, need no changes. The snapshot carries the
live events so that a store working from `snapshot.Events` instead doesn't mark the whole scope removed; such a store
does have that race.

## Compatibility

`ICatalogStore` and the stored format don't change. One public type is added, `CatalogStoreExtensions`. Stores receive a
smaller document in `SaveAsync`; since saves never delete, stored entries stay.

## Verification

- Builder: a changed schema, a removal and a changed context schema published between the load and the save survive;
  code-defined entries are saved over stored ones; store-only entries aren't in the saved document.
- Snapshot: transfers with events removed before and during it, after which the new owner publishes and the old one is
  rejected; publish and removal times.
- `ReassignScopeAsync`: schemas, times and other scopes unchanged; a publish between its load and replace survives;
  a scope with two owners is repaired; an unknown scope.

## Not in this slice

Refreshing a running catalog, publishing endpoints, versions on `SaveAsync`.

## Deviations

None.
