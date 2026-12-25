# Proposal: the road to 1.0

**Status:** decided in a design review (grilling) on 2026-11-28/29. The **0.9.0** part is built
([PRD #170](https://github.com/STotev/RuleLoom/issues/170)): [scope](../specs/2026-11-29-scope-design.md) (decisions 1–3, 9,
13), [tenant](../specs/2026-11-29-tenant-design.md) (1, 4, 13), [scope
snapshots and the document's format version](../specs/2026-11-29-scope-snapshots-design.md) (6, 7, 12), [public-API
review](../specs/2026-11-30-public-api-review-design.md) (11) and [API
guardrails](../specs/2026-12-22-public-api-guardrails-design.md) (14). Next: [0.10.0 PRD #190](https://github.com/STotev/RuleLoom/issues/190).
**Companion:** [variables, contexts and functions as registered objects](variables-and-functions.md) (the path-model
part of 0.9.0).

## Goal

1.0 is a promise: after it, minor releases don't break consumers. Breaking changes can't be avoided forever, but the
ones that later features would force can be made now, while they're cheap. This proposal lists them, decides each, and
sets what 1.0 promises and when it ships.

The rule applied throughout: **settle contract shapes before 1.0; build features whenever.** A feature that is additive
by design (new types, new optional fields, a layer above the engine) can ship in any 1.x minor.

## Decisions

### Scope and tenancy (B1, B2)

| # | Decision |
|---|---|
| 1 | **Scope** and **tenant** are separate concepts. Scope is a service or module: which application or bounded context raised an event, and whose vocabulary applies. Tenant is a customer organisation: whose rules and data |
| 2 | Scope is an **optional field** on rules (`"scope": "orders"`), on `RuleEvent` (`Scope`) and on event schemas (set once per producer, e.g. `CatalogBuilder.UseScope(...)` / on `SchemaCollection`). An event's identity is `(scope, eventType)`, matched exactly and ignoring case. Without a scope everything works as today. Event types that collide across services are told apart by scope. `RuleEvent.Source` (who produced it) stays separate |
| 3 | **One catalog per engine**, with events keyed by `(scope, eventType)`. Operators, actions and context providers are engine-wide; `ContextRequest` carries the event's scope. The catalog document and endpoints can filter by scope. Multiple catalogs (separate systems) are parked; nothing in 1.0 may assume one catalog per process |
| 4 | `RuleEvent.Tenant`: **first-class, optional, opaque** (`"tenant"` in the JSON). Rule JSON carries **no tenant**: a rule belongs to a tenant because of where it's stored, assigned from the authenticated caller, so rule content can't claim another tenant. The tenant reaches rules (`$event.Tenant`), contexts (`ContextRequest.Event.Tenant`), actions, results and telemetry (spans and Debug logs only). `ScheduledAction.Key` includes it when set (`{tenant}:{ruleId}:{actionIndex}:{subject}`), so tenants' scheduled actions can't replace each other |
| 5 | The catalog is **tenant-agnostic**: every tenant has the same vocabulary; tenancy partitions rules, history and tracking. Per-tenant vocabulary is out of scope (possible later through a mapping or named catalogs) |

### Schema evolution (B3)

| # | Decision |
|---|---|
| 6 | When a producer publishes a changed schema, **the latest wins, and changes are detected and reported**: removed fields, changed types and removed events become catalog problems the dashboard and UIs can show; with rule storage, the affected rules per tenant. Each schema in the catalog document carries **`source`**, **`publishedAt`** and a **content hash** from 1.0 |
| 7 | **A publish is a snapshot of one scope.** Events missing from it are marked removed (not deleted) and reported. A scope has **one publishing source**; another source publishing into it is rejected unless the owner is re-assigned explicitly. `ICatalogStore` gets a scope-replace operation before 1.0 (its "upsert, never delete" contract changes). ADR 0001 gets an addendum: schemas defined in code and published scopes don't mix |
| 8 | A guide, **"Evolving event schemas"**, sets the compatibility contract (as protobuf does): adding a field is safe; renaming = add the new field and deprecate the old one; removing = deprecate first, remove after rules are migrated; never change a field's type in place. Later and additive: `Field(...).Deprecated()` (validator warnings) and `Field(...).RenamedFrom("Total")`, which would allow **auto-reconciliation** of stored rules (whether RuleLoom may rewrite tenants' rules is left open) |

### Where rules come from (B4)

| # | Decision |
|---|---|
| 9 | The engine stays a **stateless evaluator**: `ExecuteAsync(event, rules)`. Rule storage, tenant isolation (load only the event's tenant's rules), indexing by `(tenant, scope, eventType)`, caching and execution history live in a **layer above it**, added later without breaking anything. The engine gains scope matching in 0.9.0: rules of another scope are skipped like rules of another event type. New optional rule fields for storage (enabled, version, tags) are additive |

### Results (B5)

| # | Decision |
|---|---|
| 10 | Nothing is pre-added for first-match groups or chaining. The 1.0 promise states that **status enums may gain members** and **result records may gain properties**; those features add theirs when they're designed |

### Packages (C1)

| # | Decision |
|---|---|
| 11 | **Keep the three core packages** (`RuleLoom.Schemas`, `RuleLoom.Abstractions`, `RuleLoom`); no merge and no separate producer package. Producers reference Schemas and Abstractions (for `RuleEvent`). The layering problem is Abstractions' public surface, fixed by the public-API review (C2): implementation types (`PathResolver`, `JsonPathWalker`, parser internals) become `internal`. Later work fits without new core packages: the schema publisher beside the schemas, the snapshotter in Abstractions, an EF Core snapshotter as an optional package |

### Formats and telemetry (D)

| # | Decision |
|---|---|
| 12 | Rule JSON, `RuleEvent` JSON and `ScheduledAction` JSON carry **no format version**; they change only additively and readers ignore unknown fields. If a version 2 is ever needed, "missing means 1" can be introduced then. The **catalog document gets a format version** now (RuleLoom's stores persist it, and decisions 6–7 change it) |
| 13 | Telemetry **span and metric names, units and tag keys are stable** at 1.0 and change only additively. 0.9.0 adds `scope` (spans and metrics) and `tenant` (spans only: high cardinality) |

### What 1.0 promises and when it ships (E)

| # | Decision |
|---|---|
| 14 | **The promise:** no breaking changes in minor releases to the public C# API, except `[Experimental]` parts (functions); interfaces grow only through default members; enums may gain members and result records properties (decision 10); formats change additively (decision 12); telemetry names are stable (decision 13). **.NET 10 and later**: new .NET versions are added in minor releases; a .NET version is **dropped only in a major release**. Enforced by public API tracking (`PublicAPI.Shipped.txt`) and package validation in CI from the end of 0.9.0 |
| 15 | **1.0 ships when the seams are proven in real use:** after 0.9.0 (everything breaking) and 0.10.0 (schema publishing, a PostgreSQL catalog store, the snapshotter), running in a real service that receives events from other services. Whatever that teaches is fixed (possibly a small breaking 0.11), then 1.0. Functions, rule storage, first-match groups and chaining follow as 1.x minors |

## Release plan

| Release | Contents |
|---|---|
| **0.9.0** (breaking) | The path model from the [variables proposal](variables-and-functions.md) (internal `$` variables, `PathKind`/`Name`, `[`/`]` reserved, `variables` section); [#165](https://github.com/STotev/RuleLoom/issues/165) (`changed` without previous state); scope (decision 2) and scope matching (9); `RuleEvent.Tenant` and the tenant in scheduled-action keys (4); catalog document format version and per-schema `source`/`publishedAt`/hash (6, 12); `ICatalogStore` scope replace (7); telemetry tags (13); the public-API review (C2–C5: smaller surface, sealing, mutability, consistent async contracts, `UseStore` → `UseCatalogStore`); public API tracking and package validation switched on |
| **0.10.0** | Schema publishing (producer side and receiver; a publish is a scope snapshot; change detection); a PostgreSQL catalog store; the snapshotter (explicit API first); the "Evolving event schemas" guide |
| **(0.11.0)** | Fixes from real use, only if needed |
| **1.0.0** | The promise (decision 14) |
| **1.x** | Functions (`[Experimental]`); rule storage, history and tracking (the layer above the engine), with tenancy; first-match / exclusive groups; rule chaining; the fluent rule builder (when needed); list operations; operations dashboard |

Out unless asked for: a text-expression operator (`expr`); if ever added, it ships with a clear warning that
validation can't check what's inside it.

## Left for the specs

- Exact API names: `UseScope`, the scope on `SchemaCollection`, the `ICatalogStore` scope-replace method, the catalog
  document's version field.
- How a scope's owner is re-assigned.
- The publish transport (HTTP endpoint, message) and its format, in 0.10.0.
- The public-API review's findings (C2–C5), as a checklist issue in 0.9.0.
