# A running catalog is refreshed from its store, by polling a version

Supersedes "read only at startup" in [ADR 0001](0001-catalog-store-is-a-source-code-wins.md); the rest of it stands: the store is a source, code wins, and a catalog is immutable.

A publish changes only the store. Every instance asks the store for its version every 10 seconds or so. When it changed, the instance builds a new catalog from its code and the store and swaps it for the current one. Work in progress keeps the catalog it started with. A failed or timed-out refresh keeps the last good catalog. A refresh never writes to the store.

The version is the store's: an opaque value that changes atomically with the data, only when the data really changes, and never repeats. A store that doesn't report one is read only at startup, as before.

## Considered Options

- **Restart to pick up a publish.** Rejected: with service-to-service publishing, a producer's deployment would need every consumer's.
- **Push notifications between instances** (a message bus, `LISTEN/NOTIFY`). Deferred: they need infrastructure RuleLoom doesn't assume, and a missed message still needs polling to recover. They can later trigger the same refresh.
- **Updating the instance that received the publish directly.** Rejected: the other instances still need another way, and the two could disagree.
- **Reloading on every interval without a version.** Rejected: it loads and builds the whole catalog for nothing almost every time.
- **A hash of the content as the version.** Rejected: when content changes and changes back around a load, the hash repeats and the instance stays on what it loaded.
- **Refreshing with the startup build, which saves.** Rejected: instances with different code would overwrite each other's entries and trigger each other forever.

## Consequences

- Instances may run on different catalogs for about one interval.
- The version is read before the load, so a change in between costs one extra reload and is never missed. An instance whose own startup save changed the store reloads once.
- Stores have to compare before they write. Every instance saves its code's entries when it starts, and a version that changed each time would reload every instance during a rolling restart.
- Code still changes only with a deployment, and code still wins: a refresh can't change an event this instance defines.
