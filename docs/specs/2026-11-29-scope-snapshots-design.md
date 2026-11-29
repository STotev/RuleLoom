# Catalog document format version and scope snapshots in the catalog store

**Issue:** [#174](https://github.com/STotev/RuleLoom/issues/174) (PRD [#170](https://github.com/STotev/RuleLoom/issues/170)).
**From:** [road to 1.0](../proposals/road-to-1.0.md), decisions 6, 7 and 12.
**Breaking:** yes (`ICatalogStore` gains a member; the document gains `formatVersion`).

## Goal

The seams schema publishing (0.10) needs, in place before 1.0: a versioned document, published schemas that say who
published them and when, and a store operation that replaces one scope's events as a snapshot, so events a producer
stops raising are noticed and two producers can't overwrite each other.

## Document format version

`CatalogDocument.FormatVersion` (`1`), written first as `"formatVersion"`. A document without it was written before
versions and reads as 1; a higher version is a `JsonException` ("this RuleLoom reads up to 1").

## Publishing metadata on event schemas

| Property | Keyword | Set by |
|---|---|---|
| `Source` | `x-ruleloom-source` | `Published(source, at)` |
| `PublishedAt` | `x-ruleloom-published-at` (round-trip ISO 8601, UTC) | `Published(source, at)` (clears `RemovedAt`) |
| `RemovedAt` | `x-ruleloom-removed-at` | `Removed(at)` |
| `ContentHash` | — (computed) | SHA-256 of the schema without the three keywords above |

The hash is computed rather than stored: it can't go stale, and the same schema published again has the same hash.

## Scope snapshots

`CatalogScopeSnapshot(scope, source, publishedAt, events)`: all of one scope's events. Events without a scope are put
in it; an event of another scope or an event type twice is an `ArgumentException`. Events are stamped with the source
and time.

`snapshot.ApplyTo(stored, reassignOwner = false) → ScopeReplacement(Events, Added, Changed, Removed)` is the pure
function every store applies (so a PostgreSQL store needs no logic of its own):

- **Ownership:** if any stored event of the scope has another `Source` (or none: defined in code), it throws
  `ScopeOwnershipException(Scope, Owner, Publisher)` unless `reassignOwner`. Published scopes and code-defined scopes
  don't mix (ADR 0001 addendum).
- **New, or previously removed:** the snapshot's version; listed in `Added`.
- **Changed** (different `ContentHash`): the snapshot's version; listed in `Changed`.
- **Unchanged:** the stored version, keeping its publish time.
- **Missing from the snapshot:** marked removed at the snapshot's time (once; already removed stays as it was); listed
  in `Removed`. Never deleted.
- Other scopes are ignored.

`ICatalogStore.ReplaceScopeAsync(snapshot, reassignOwner = false)` applies it atomically and returns the replacement;
a rejected snapshot changes nothing. `SaveAsync` keeps "upsert per entry, never delete" and never marks anything
removed. `InMemoryCatalogStore` implements both.

## Removed events in the catalog

A stored event with `RemovedAt` isn't added to the catalog (code-defined events still win). It becomes a catalog
problem, `Event 'orders/OrderDraftSaved' was removed by 'orders-service' on 2026-11-30.`, and `RuleValidator` reports
that message on rules for it instead of "isn't in the catalog".

## Not in this slice

Publishing itself (producer side, receiver, transport), comparing fields between versions, listing affected rules per
tenant: 0.10.

## Tests

`ScopeSnapshotTests` (schemas): metadata round trip; hash ignores publishing; invalid times; snapshot validation;
`ApplyTo` for first publish, unchanged, changed, removed, removed-once, re-added, ownership (another source, code,
re-assigned), other scopes; the in-memory store (removed kept, other scopes untouched, a rejected snapshot changes
nothing); the format version. Engine: a removed stored event is a problem and the validator's reason.

## Deviations

None.
