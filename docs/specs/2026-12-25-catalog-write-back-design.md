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
`ScopeReplacement`, with nothing added, changed or removed. It also repairs a scope that a 0.9 transfer left with two
owners. When the store has no events for the scope it throws `InvalidOperationException`: a mistyped scope in a one-off
script must not look like a successful transfer. It checks the replacement rather than what it loaded, so a scope first
published in between counts.

It calls `ReplaceScopeAsync` with a snapshot of the scope's live events that is marked internally as changing only the
owner. `ApplyTo` then keeps whatever is stored at that moment, so a publish between the helper's load and the replace
isn't reverted. This depends on the store calling `ApplyTo` on the instance it was given and storing every event of the
replacement, which `ICatalogStore.ReplaceScopeAsync` now documents; stores that do need no changes. A store that copies
the snapshot (to send it to another process, for example) loses the marker. For it the snapshot carries the live events,
in the stored spelling of the scope, so nothing is marked removed or changed, but it does have that race.

## Compatibility

`ICatalogStore` and the stored format don't change. One public type is added, `CatalogStoreExtensions`. Stores receive a
smaller document in `SaveAsync`; since saves never delete, stored entries stay. A store that replaces one whole document
instead, against the contract, loses store-only entries. Hosts still on 0.9 keep writing them back until upgraded.

A transfer with `reassignOwner: true` keeps the stored `PublishedAt` of unchanged events, as `ApplyTo` documents; 0.9
took the snapshot's time.

## Verification

- Builder: a changed schema, a removal and a changed context schema published between the load and the save survive;
  code-defined entries are saved over stored ones; store-only entries aren't in the saved document; the time zone is in
  both the returned catalog and the saved document.
- Snapshot: transfers with events removed before and during it, after which the new owner publishes and the old one is
  rejected; publish and removal times; a transfer there and back; two owners repaired; a removed event published again.
- `ReassignScopeAsync`: schemas, times and other scopes unchanged; a publish between its load and replace survives;
  a scope with two owners is repaired; a scope defined in code can be published afterwards; a store that copies the
  snapshot marks nothing removed; an unknown scope throws.

## Not in this slice

Refreshing a running catalog, publishing endpoints, versions on `SaveAsync`.

## Deviations

None.
