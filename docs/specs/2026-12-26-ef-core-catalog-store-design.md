# Keeping the catalog in the application's database with EF Core

**Issue** [#193](https://github.com/STotev/RuleLoom/issues/193) in [#190](https://github.com/STotev/RuleLoom/issues/190).
Implements the version contract of [refreshing the catalog](2026-12-25-catalog-refresh-design.md).
**Breaking:** no. A new package.

## Problem

RuleLoom has only an in-memory catalog store, so every service that needs a durable one writes it, including its locking
and version. Many teams generate SQL from EF Core migrations, run it in a pipeline and give the application only read and
write access, so a store that creates its own tables doesn't fit.

## Behavior

```csharp
modelBuilder.AddRuleLoomCatalog(o => o.Schema = "rules");      // in OnModelCreating
rules.UseEntityFrameworkCatalogStore<AppDbContext>();          // in AddRuleLoom
```

`AddRuleLoomCatalog` adds three tables to the application's model, so they're created by its migrations. RuleLoom never
creates or migrates them. PostgreSQL 15 and later is the only supported database. The package has no provider and no
provider-specific SQL; the one PostgreSQL detail is which `DbException.SqlState` values mean a missing table or column.

### Tables

Default names; `Schema` defaults to the model's default schema.

**`RuleLoomCatalogEntries`**: one row per event, context, operator and action.

| Column | Type | |
|---|---|---|
| `Kind` | `varchar(16)`, key | `event`, `context`, `operator`, `action` |
| `ScopeKey` | `varchar(256)`, key | The event's scope in upper case; empty without one |
| `NameKey` | `varchar(256)`, key | The name in upper case |
| `Scope`, `Name` | `varchar(256)`, `Scope` nullable | As written last, for people reading the table |
| `Definition` | `text` | The entry's JSON as in the catalog document. The only column that is read back |

**`RuleLoomCatalogVersion`**: one row, `Id` 1 and `Version` (`bigint`), starting at 0. The model seeds it, so the
migration inserts it.

**`RuleLoomCatalogRevisions`**: one row per real change, written in its transaction.

| Column | Type | |
|---|---|---|
| `Version` | `bigint`, key | The version the change produced |
| `WriteId` | `uuid` | Identifies the write, to find out whether a commit with an unknown outcome succeeded |
| `ChangedAt` | `timestamptz` | From the registered `TimeProvider` |
| `Scope`, `Source` | `varchar(256)`, `text`, nullable | The published or transferred scope and its new owner; both null when a host saved its code's entries |
| `Added`, `Changed`, `Removed` | `text[]` | What changed, e.g. `event orders/OrderPlaced` or `action send-email`. All empty for a transfer |
| `Before` | `text` | A catalog document: the scope's events before the change, removed ones included, or the entries that a host's save replaced |

Revisions are for SQL queries. Nothing in RuleLoom reads them except the check after a failed commit, and nothing deletes
them.

- **Keys** are upper-cased with `ToUpperInvariant`, not by the database, whose `lower()` depends on its locale. That
  matches `EventKey`'s comparison except for a few characters nobody uses in names (`ſ`, and Unicode 16+ scripts).
- **Lengths:** scopes and names have up to 256 characters, so the key fits PostgreSQL's index limit. Longer ones are an
  `ArgumentException` and nothing is stored. Everything else is unlimited.
- **The consumer's conventions:** table names are always those configured. Column names aren't set, so a naming
  convention (snake_case) applies to them; the store only uses LINQ. Lengths are set explicitly, also "unlimited", so
  `Properties<string>().HaveMaxLength(100)` doesn't limit the schemas. A column type or value converter set for all strings
  does apply to them: overriding the type would take a provider-specific one, so the guide warns instead. Queries ignore
  the model's query filters (by tenant or soft delete, for example), which would hide the store's rows. The store doesn't
  depend on the context's tracking behavior.
- **Proxies and compiled models:** the entity types are internal, like other implementation types, but not sealed and
  visible to `DynamicProxyGenAssembly2`, so `UseLazyLoadingProxies` works. `UseChangeTrackingProxies` doesn't: the
  store would have to create its rows through EF Core's proxy factory. Neither do compiled models, whose generated code names the types. The
  way out of both is a separate small context for the catalog.

### Writes

1. Begin a transaction, explicitly `READ COMMITTED`: under a stricter default, a writer that waited for the lock would fail
   or read what was there before it.
2. `UPDATE` the version row to `Version + 1`. This locks it, so writers take turns, also across scopes.
3. Read the entries, apply the change, compare.
4. Nothing changed: roll back. Otherwise store the changed entries and the revision, and commit.

Entries are compared by their JSON. If the texts differ, the stored one is read and written again first, since line endings
differ between operating systems and a script may have formatted it differently. `ReplaceScopeAsync` calls `ApplyTo` on the given
snapshot and stores all of its events. `LoadAsync` is one query, so it sees one state; entries are sorted by scope and
name.

An unchanged startup save takes the lock too. It's held for one query, which is cheaper than a second code path.

### The context

Every call creates its own DI scope, resolves `TContext` in it and disposes it. So the store never sees the application's
instance, its pending changes or its transaction, and works however the context is registered: `AddDbContext`, pooled or
as a factory. An ambient `TransactionScope` is suppressed. A context whose constructor needs the current request's
services gets those of an empty scope. The application's interceptors and `SaveChanges` override run for the store's instance too.

### Failures

| | |
|---|---|
| Missing table or column | `InvalidOperationException` naming the catalog's tables: add a migration and apply it. It also says that the application's own interceptors or `SaveChanges` override can be the cause. Stops startup |
| `AddRuleLoomCatalog` not called | `InvalidOperationException` saying so |
| No version row | `InvalidOperationException` saying how to insert it: at least the highest version in the revisions, or the next revision's key would already exist. Running apps are restarted, since they may have seen a higher one |
| Any exception before the commit | Rolled back: no entry, version or revision |
| Cancellation | Passed to every call, including while waiting for the lock. Before the commit nothing is stored. During the commit, everything or nothing is |
| Commit fails, outcome unknown | With `EnableRetryOnFailure`: the store looks for the revision's `WriteId`. If found, the write succeeded and its result is returned, otherwise it's repeated. Without: the exception reaches the caller. Repeating is safe, since an unchanged write changes nothing. If the lost commit is still in progress when the store looks, it isn't found yet; the repeated write then waits for its lock and finds nothing to change. The data is right, but the returned summary can be empty |
| Retry | The whole transaction runs in the execution strategy and each attempt starts with a cleared change tracker |

## Public API

| Namespace | Member |
|---|---|
| `Microsoft.EntityFrameworkCore` | `ModelBuilder.AddRuleLoomCatalog(Action<CatalogTableOptions>? configure = null)` |
| `Microsoft.Extensions.DependencyInjection` | `RuleLoomBuilder.UseEntityFrameworkCatalogStore<TContext>()` |
| `RuleLoom.EntityFrameworkCore` | `CatalogTableOptions`: `Schema`, `EntriesTable`, `VersionTable`, `RevisionsTable` |

## Compatibility

Core packages are unchanged. The package depends on `Microsoft.EntityFrameworkCore.Relational` 10 and
`RuleLoom.Extensions.DependencyInjection`. It wasn't in 0.9.0, so package validation has no baseline for it until 0.10.0 is
released. A change to these tables in a later version is a migration the consumer generates, so it goes in the upgrading guide.

## Verification

Against PostgreSQL 15 and 19 with Testcontainers. Without Docker the tests are skipped locally and fail in CI (`CI=true`).

- The store contract: the same tests as the in-memory store.
- Restart, a second host refreshing, unchanged restarts, permissions, missing tables, model and version row.
- Concurrent publishes to one scope and to several, and a publish racing host starts.
- Pending changes, the application's transaction, an ambient one, and each way to register the context.
- A failure while writing, cancellation while waiting, a transient failure before and after the commit.
- Revisions, with SQL. The create script with default and custom names and with the consumer's conventions.
- Query filters on every entity type; a deleted version row, inserted again as the error says.
- Outside the repository: `UseLazyLoadingProxies` against PostgreSQL, and a migration generated with `dotnet ef`, with default and custom names, applied as SQL and
  used by a role with only read and write access.

## Not in this slice

Other databases, rule storage, an API or cleanup for revisions, a sample.

## Deviations

None.
