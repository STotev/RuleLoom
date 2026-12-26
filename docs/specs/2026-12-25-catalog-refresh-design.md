# Refreshing the catalog when its store changes

**Issue** [#198](https://github.com/STotev/RuleLoom/issues/198) in [#190](https://github.com/STotev/RuleLoom/issues/190).
Follows [saving only what code defines](2026-12-25-catalog-write-back-design.md). Decision:
[ADR 0006](../adr/0006-catalog-is-refreshed-from-its-store.md).
**Breaking:** no.

## Problem

The store is read once, at startup. A producer's publish reaches a running instance only when it restarts.

## Behavior

A publish changes only the store. Each instance asks the store for its version every 10 seconds. When the version isn't
the one its catalog was built from, it loads the store, builds a new catalog and swaps it in. A DI scope keeps the
catalog it resolved, so work in progress finishes on the catalog it started with.

### The store's version

`ICatalogStore` gains a default method:

```csharp
ValueTask<string?> GetVersionAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult<string?>(null);
```

| | Contract |
|---|---|
| What it is | An opaque, non-null string, compared ordinally and only for equality. An empty store has one too |
| Must change | With every write that changes anything `LoadAsync` returns, whoever makes it (a script too): content, but also only a source, a publish time or a removal. `ScopeReplacement`'s `Added`, `Changed` and `Removed` don't tell: re-assigning a scope leaves them empty |
| Must not change | When a write stores what is already stored (compare `ToJson()`), or is rejected. Every host saves its entries when it starts, usually unchanged |
| Never repeats | A value isn't used again, even when the content returns to what it was, so a hash of the content isn't enough: a host that read version A, then loaded B, would take A's return for "unchanged" and stay on B. Concurrent writers never produce the same value for different contents: a counter is incremented atomically in the writing transaction, not read and written back. Restoring a backup can make a counter repeat, so running instances are restarted, or the store uses a unique value per change |
| Atomicity | It changes in the same transaction as the data. A load that starts after a version was read returns that version's content or newer, so both come from the same place, not one from a lagging replica |
| Stored text | Schemas are kept as written: `ContentHash` and `ToJson()` depend on property order, which `jsonb` doesn't keep |
| Cancellation | Every method honours its token |
| Not supported | `null`, always. The catalog is then read only at startup, as in 0.9. A store that wraps another has to forward the method |

`InMemoryCatalogStore` implements it with a counter, changed under the lock that guards its data.

### A refresh

1. Take the holder's gate, resolve the store in a new DI scope, read the version.
2. No store, no version, or the version of the current catalog: nothing to do.
3. Load, build from code plus what was loaded, log, swap the catalog together with the version read in step 1.

- **The version is read before the load**, at startup too. A change in between is loaded now and causes one extra reload
  at the next check. Reading it afterwards would miss a change made between the load and the read. For the same reason a
  host whose own startup save changed the store reloads once.
- **Nothing is saved.** Otherwise instances with different code would overwrite each other's entries, and so trigger each
  other, forever. `CatalogBuilder.Build(CatalogDocument stored)` builds without saving.
- **Logging:** one Information entry per swap. Catalog problems are logged only when the previous catalog didn't have
  them, compared by value.

### Overlap, failures and shutdown

- **Overlap:** startup and refreshes, timed or on demand, run one at a time behind a semaphore. A call that waited still
  does its own check, so a publish that finished before `RefreshRuleLoomAsync` was called is always seen. Readers never
  wait: they read the current catalog.
- **Failure:** any exception from the store or the build keeps the current catalog and its version, is logged as a
  warning and kept for the readiness check until a check succeeds. The timed loop then waits for its next check. A store's
  own timeout (an `OperationCanceledException` nobody asked for) counts as a failure. `RefreshRuleLoomAsync` also throws
  it, since its caller asked.
- **Timeout:** a timed check, including its wait for another refresh, is cancelled after 30 seconds on the `TimeProvider`'s
  clock and counts as a failure (a `TimeoutException`). Otherwise a hanging store would stop refreshes with nothing logged
  and readiness unaware. It isn't configurable. Startup and `RefreshRuleLoomAsync` have only the caller's token. A store
  that ignores its token still blocks, which `ICatalogStore` documents.
- **Cancellation:** an exception after the caller's token is cancelled isn't a failure: nothing is logged or kept.
- **Shutdown:** stopping the host cancels the wait or the check under way and waits for it. A store that ignores its
  token delays that up to the host's shutdown timeout.
- **Startup** is unchanged: a failure, now including a failed version read, stops the app from starting.

### The interval

10 seconds by default, plus up to 10% at random, drawn before every check so that instances started together spread out.
The clock is the registered `TimeProvider`. Timed checks need a host. The loop runs in the hosted service that builds the
catalog, after it's built, so `ServicesStartConcurrently` can't start checks early. It ends at once when the interval is
off or the store has no version.

### Readiness

`AddHealthChecks().AddRuleLoom()` adds a check named `ruleloom`, tagged `ready`. It reads what's in memory, never the
store.

| State | Status | Data |
|---|---|---|
| Not built | Unhealthy | |
| Built | Healthy | |
| Built, with problems | Healthy | `problems`: the `CatalogProblem`s |
| Built, last refresh failed | Healthy | `refreshFailure`: the message, `refreshFailedAt`: when |

## Public API

| Package | Member |
|---|---|
| Schemas | `ICatalogStore.GetVersionAsync(CancellationToken)` (default), `InMemoryCatalogStore.GetVersionAsync(CancellationToken)` |
| RuleLoom | `CatalogBuilder.Build(CatalogDocument stored)` |
| Extensions.DependencyInjection | `RuleLoomBuilder.UseCatalogRefresh(TimeSpan? interval)`: from a second to a day, `null` for off; the last call wins |
| Extensions.DependencyInjection | `IServiceProvider.RefreshRuleLoomAsync(CancellationToken)`: `Task<bool>`, whether a new catalog replaced the current one. Throws `InvalidOperationException` before startup |
| Extensions.DependencyInjection | `CatalogStatus` (singleton): `bool IsBuilt`, `CatalogRefreshFailure? LastRefreshFailure` |
| Extensions.DependencyInjection | `CatalogRefreshFailure`: `DateTimeOffset At`, `string Message` |
| AspNetCore | `IHealthChecksBuilder.AddRuleLoom()` |

The limits on the interval keep a mistake (`TimeSpan.Zero`, `TimeSpan.MaxValue`) from becoming a busy loop or a timer
that can't be created.

The readiness check uses only public API, so the two packages can be upgraded separately: `CatalogStatus`, and the
problems from the scope's `Catalog`. Neither status type has a public constructor.

## Compatibility

0.9 stores compile and run unchanged, without refresh; one Information entry at startup says so. Apps with an
`InMemoryCatalogStore` get the timed check. An app that relied on a fixed catalog turns it off with
`UseCatalogRefresh(null)`.

## Verification

- Store: which saves, replacements and transfers change the version and which don't, including a rejected snapshot, an
  action with parameters saved again, and content that returns to what it was; a document that can't be stored; the default method.
- Hosts, with a controlled clock: a publish reaches two hosts; an unchanged retry and a restart reload nothing; hosts with
  different code settle and refreshing never saves; a scope in progress keeps its catalog; a write between the version and
  the load, at startup and on refresh, isn't missed.
- Loop: the interval and its offset, off, a store without versions, failure and recovery, a store that hangs, prompt stop
  during the wait, the version check and the load.
- Startup: a version that can't be read stops the app.
- On demand: before startup, without a store, overlapping calls, failure, cancellation. Only new problems are logged.
- Readiness: every row of the table, without any store call.

## Not in this slice

Push notifications between instances, publishing endpoints, per-tenant catalogs, a version in the catalog document.

## Deviations

None.
