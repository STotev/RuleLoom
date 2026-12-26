# The catalog store is a source, code always wins, and it is read only at startup

A catalog store is treated as an ordinary store, whatever the deployment shape. That means it can add event and context schemas that no code defines, not just mirror the code. When code and store disagree about an entry, code wins and its version is written back: a stored schema that contradicts the code is developer error, and the code defines what the application actually raises. Operators and actions only ever come from code, because without code they can't run. The store is read once, when the catalog is built. The catalog stays immutable, so a stored change takes effect on restart.

## Considered Options

- **The store as a mirror only.** It was simpler, but it would have tied the store's role to a monolith. The service-to-service setup needs the store as a source.
- **The store wins over code.** Rejected: a UI edit could then change the shape of an event that the code raises differently.
- **A rebuilding "current catalog" holder.** Deferred, not rejected. Service-to-service will need it, and it can wrap a startup-built catalog later without changing this design.

## Consequences

- Building with a store is asynchronous (`BuildAsync`). A plain `Build()` never touches I/O.
- Saving upserts entries by kind and name and never deletes them. Concurrent writers (scaled-out instances, publishing producers) therefore only conflict on the same entry, and the last write wins. Each process still runs on its own in-memory catalog.
- Broken links in code-defined entries fail the build, because they are this application's mistake. Broken links in store-contributed entries become catalog problems instead, which degrade only the rules that touch them, so an outside publish can never stop the application from starting.
- In DI, a catalog is resolved per scope from an internal holder that is set once at startup. Reloading later only swaps the holder's catalog.

## Addendum (2026-11-29): published scopes

Producers will publish their events into the store ([#174](https://github.com/STotev/RuleLoom/issues/174), publishing in
0.10). A publish is a **snapshot of one scope** (`ICatalogStore.ReplaceScopeAsync`): events missing from it are marked
removed rather than deleted, so rules on them are reported as broken instead of silently never firing. A scope has one
owner, the source that published it; another source is rejected unless ownership is re-assigned explicitly.

Schemas defined in code and published scopes don't mix: a scope whose stored events came from code (no source) can't be
published into without re-assigning it. "Code wins" still holds where the catalog is built: a code-defined event with the
same scope and type as a published one replaces it there. `SaveAsync` keeps upserting and never deletes or marks
anything removed.

## Addendum (2026-12-25): only code-defined entries are written back

Building with a store saves only what code defines ([#197](https://github.com/STotev/RuleLoom/issues/197)). Up to 0.9 it
saved the merged catalog, so a publish between a host's load and its save was overwritten with what the host had loaded.
"The last write wins" now applies only between hosts that define the same entry in code. A host also still overwrites a
published event that it defines in code; a producer publishing over a code-defined entry is rejected with
`ScopeOwnershipException`.

Re-assigning a scope changes the owner of all its events, including removed ones, so a transfer never leaves two.
`ReassignScopeAsync` does it without publishing.

## Addendum (2026-12-25): refreshed while running

The store is no longer read only at startup: [ADR 0006](0006-catalog-is-refreshed-from-its-store.md) supersedes that part
([#198](https://github.com/STotev/RuleLoom/issues/198)).
