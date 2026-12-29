# RuleLoom Roadmap

**Last reviewed**: 2026-12-30

The single overview of what has been built, what is next, and what is planned but not yet scheduled.
Details live in GitHub issues and in [`specs/`](specs/); this page links to them rather than repeating them.

**Vision**: a library-first rule engine where developers define *what's possible* (operators, actions,
events, schemas) and end users define *business logic* (JSON rules) — without code changes. How it's meant to be
deployed and who owns what (core library, optional packages, consumer) is in [`vision.md`](vision.md).

## How work is planned

**PRD → phase issues → spec → implementation** (see [`AGENTS.md`](../AGENTS.md#planning-flow)).
New work is referred to by **issue number**. The old "Phase N.M" numbers below are kept only to
connect to historical docs — they were reused inconsistently between documents.

## Releases

| Version | Status | Contents |
|---|---|---|
| 0.1.0 | Tagged `v0.1.0` (release-please bootstrap; no GitHub release or NuGet package) | Core engine, operators, JSON parser, Phase 1.1 stability fixes |
| 0.2.0 | [Released](https://github.com/STotev/RuleLoom/releases/tag/v0.2.0) 2026-10-02 | Action results, scheduling model, action factory, schedule calculation |
| 0.2.1 | [Released](https://github.com/STotev/RuleLoom/releases/tag/v0.2.1) 2026-10-03 | Nested path fix (#14), shared path cache (#15) |
| 0.3.0 | [Released](https://github.com/STotev/RuleLoom/releases/tag/v0.3.0) 2026-10-06 | PRD #22 API hardening (one breaking release; migration guide follows in #6) |
| 0.4.0 | [Released](https://github.com/STotev/RuleLoom/releases/tag/v0.4.0) 2026-10-06 | Action names by registration, `IAction`, dependency injection, upgrading guide |
| 0.5.0 | [Released](https://github.com/STotev/RuleLoom/releases/tag/v0.5.0) 2026-10-15; the first release on [NuGet](https://www.nuget.org/packages/RuleLoom) | JSON state, ISO date comparison, required rule ids, `ConsoleLogAction`, ASP.NET Core sample |
| 0.6.0 | [Released](https://github.com/STotev/RuleLoom/releases/tag/v0.6.0) 2026-10-25 | Event schemas (`RuleLoom.Schemas`), contexts, validation against schemas, the catalog, previous state from changed fields |
| 0.7.0 | [Released](https://github.com/STotev/RuleLoom/releases/tag/v0.7.0) 2026-10-26 | Typed actions (`IAction<TParameters>`), `$path` parameters, parameter validation, rule-by-rule parsing (`ParseEach`), `RuleLoom.AspNetCore` (`MapRuleLoom`) |
| 0.8.0 | [Released](https://github.com/STotev/RuleLoom/releases/tag/v0.8.0) 2026-11-17 | Time zones and calendar dates, the `RuleEvent` envelope, scheduled actions re-checked when due (`ExecuteScheduledAsync`), OpenTelemetry and logging |
| 0.8.1 | [Released](https://github.com/STotev/RuleLoom/releases/tag/v0.8.1) 2026-11-28 | Duplicate JSON keys rejected (#163), throwing getters fail the rule (#164) |
| 0.9.0 | [Released](https://github.com/STotev/RuleLoom/releases/tag/v0.9.0) 2026-12-25 | Everything breaking before 1.0 (PRD #170): scopes, tenants, scope snapshots in the catalog store, the path model, the public-API review and its guardrails |
| 0.10.0 | [Released](https://github.com/STotev/RuleLoom/releases/tag/v0.10.0) 2026-12-27 | Service to service (PRD #190): publishing event schemas over HTTP, catalog refresh, incompatible changes, deprecation, `EventState.Capture`, `RuleLoom.EntityFrameworkCore` (the catalog in PostgreSQL) |

---

## ✅ Done

### Core foundation
Abstractions (`ConditionNode`, `IConditionOperator`, `IAction`), `RuleEngine`, `ConditionEvaluator`,
`PathResolver` with compiled-expression caching, operators `eq` `changed` `and` `or` `not`, JSON parser,
`LogAction`.

### Stability fixes (old Phase 1.1)
Priority ordering (higher first), operand-count validation, null-safe path resolution, continue-on-error
per rule, integration test project.

### Action scheduling & DI — PRD [#1](https://github.com/STotev/RuleLoom/issues/1) ✅

| Issue | Slice | PR | Spec |
|---|---|---|---|
| [#2](https://github.com/STotev/RuleLoom/issues/2) | Scheduling model & `ActionResult` | [#7](https://github.com/STotev/RuleLoom/pull/7) | [scheduling-model-abstractions](specs/2026-03-28-scheduling-model-abstractions-design.md) |
| [#3](https://github.com/STotev/RuleLoom/issues/3) | Action factory & per-rule results | [#9](https://github.com/STotev/RuleLoom/pull/9) | [action-factory-pattern](specs/2026-03-28-action-factory-pattern-design.md) |
| [#4](https://github.com/STotev/RuleLoom/issues/4) | Schedule calculation engine | [#10](https://github.com/STotev/RuleLoom/pull/10) | [schedule-calculation-engine](specs/2026-03-29-schedule-calculation-engine-design.md) |
| [#55](https://github.com/STotev/RuleLoom/issues/55) | Action names by registration, `"action"` in rule JSON | [#56](https://github.com/STotev/RuleLoom/pull/56) | [action-names](specs/2026-10-06-action-names-design.md) |
| [#5](https://github.com/STotev/RuleLoom/issues/5) | Dependency injection (`AddRuleLoom`) | [#54](https://github.com/STotev/RuleLoom/pull/54) | [dependency-injection](specs/2026-10-06-dependency-injection-design.md) |
| [#58](https://github.com/STotev/RuleLoom/issues/58) | Rename `IActionExecutor` → `IAction` | [#59](https://github.com/STotev/RuleLoom/pull/59) | — |
| [#6](https://github.com/STotev/RuleLoom/issues/6) | Integration tests, samples, [upgrading guide](guides/upgrading.md), quick start rewrite | [#60](https://github.com/STotev/RuleLoom/pull/60) | [integration-samples-upgrading](specs/2026-10-07-integration-samples-upgrading-design.md) |

Actually *dispatching* scheduled actions was out of scope for this PRD; see the vision's "Running scheduled actions
later".

### Code review bug batch (2026-10-02)
| Issue | Change | Fixed by |
|---|---|---|
| [#14](https://github.com/STotev/RuleLoom/issues/14) | Unscoped nested paths (`Address.City`) threw | [#24](https://github.com/STotev/RuleLoom/pull/24) |
| [#15](https://github.com/STotev/RuleLoom/issues/15) | Path accessor cache recreated per event (~290× faster now) | [#26](https://github.com/STotev/RuleLoom/pull/26) |
| [#20](https://github.com/STotev/RuleLoom/issues/20) | Unit tests for operators, evaluator, path resolution (`RuleLoom` coverage 57% → 90%) | [#29](https://github.com/STotev/RuleLoom/pull/29) |
| [#21](https://github.com/STotev/RuleLoom/issues/21) | Test packages aligned; xunit v3 on Microsoft.Testing.Platform; coverage in both projects | [#28](https://github.com/STotev/RuleLoom/pull/28) |
| [#16](https://github.com/STotev/RuleLoom/issues/16) · [#17](https://github.com/STotev/RuleLoom/issues/17) · [#18](https://github.com/STotev/RuleLoom/issues/18) · [#19](https://github.com/STotev/RuleLoom/issues/19) | `changed` with scoped paths · clearer errors · cancellation checks · ISO-only string dates | folded into #38 · #34 · #32 · #33 |

### API hardening — PRD [#22](https://github.com/STotev/RuleLoom/issues/22) ✅ (ships in 0.3.0)
Shared value comparison, `OperatorContext`, ordering operators, complete results, case-insensitive names, typed action
parameters, `$current`/`$previous`, parse-time and registry-based validation. Every slice has a spec in
[`specs/`](specs/).

| Issue | Slice | PR |
|---|---|---|
| [#30](https://github.com/STotev/RuleLoom/issues/30) | Shared value comparer (`ValueComparer`/`ValueConverter`), used by `eq` | [#41](https://github.com/STotev/RuleLoom/pull/41) |
| [#31](https://github.com/STotev/RuleLoom/issues/31) | Parse-time structural validation (`RuleParseException`) | [#43](https://github.com/STotev/RuleLoom/pull/43) |
| [#32](https://github.com/STotev/RuleLoom/issues/32) | Complete engine results (`RuleEngineResult`, rule status, action identity) — HITL | [#44](https://github.com/STotev/RuleLoom/pull/44) |
| [#33](https://github.com/STotev/RuleLoom/issues/33) | ISO 8601 string dates for schedule `ReferencePath` | [#48](https://github.com/STotev/RuleLoom/pull/48) |
| [#34](https://github.com/STotev/RuleLoom/issues/34) | `OperatorContext` operator API — HITL | [#45](https://github.com/STotev/RuleLoom/pull/45) |
| [#35](https://github.com/STotev/RuleLoom/issues/35) | Action parameters as CLR values, `GetParameter<T>` | [#49](https://github.com/STotev/RuleLoom/pull/49) |
| [#36](https://github.com/STotev/RuleLoom/issues/36) | `gt`, `gte`, `lt`, `lte` | [#46](https://github.com/STotev/RuleLoom/pull/46) |
| [#37](https://github.com/STotev/RuleLoom/issues/37) | Case-insensitive names | [#47](https://github.com/STotev/RuleLoom/pull/47) |
| [#38](https://github.com/STotev/RuleLoom/issues/38) | `$current` / `$previous` scope prefixes (no migration guard: package unpublished) | [#50](https://github.com/STotev/RuleLoom/pull/50) |
| [#39](https://github.com/STotev/RuleLoom/issues/39) | `RuleValidator` against registered operators and actions | [#51](https://github.com/STotev/RuleLoom/pull/51) |

### JSON state & ASP.NET Core spike — PRD [#66](https://github.com/STotev/RuleLoom/issues/66) ✅ (ships in 0.5.0)
Rules run on JSON state (`JsonElement`, `JsonNode`), ISO 8601 strings compare as dates, `changed` uses the shared
comparer, rule ids are required, and the console action is `ConsoleLogAction`. An ASP.NET Core sample receiving JSON events
from other services tried the library as intended; its [findings](specs/2026-10-14-aspnetcore-sample-design.md#findings) decided the event
envelope and shaped 0.6–0.8.

| Issue | Slice | Type | PR | Spec |
|---|---|---|---|---|
| [#68](https://github.com/STotev/RuleLoom/issues/68) | Resolve paths on JSON state (`JsonElement`, `JsonNode`) | AFK | [#72](https://github.com/STotev/RuleLoom/pull/72) | [json-state-paths](specs/2026-10-09-json-state-paths-design.md) |
| [#69](https://github.com/STotev/RuleLoom/issues/69) | ISO date strings compared as instants; `changed` via `ValueComparer` | AFK | [#75](https://github.com/STotev/RuleLoom/pull/75) | [json-value-comparison](specs/2026-10-09-json-value-comparison-design.md) |
| [#70](https://github.com/STotev/RuleLoom/issues/70) | ASP.NET Core sample (spike) | HITL | [#76](https://github.com/STotev/RuleLoom/pull/76) | [aspnetcore-sample](specs/2026-10-14-aspnetcore-sample-design.md) |
| [#71](https://github.com/STotev/RuleLoom/issues/71) | Spike findings and event envelope decision | HITL | [#82](https://github.com/STotev/RuleLoom/pull/82) | [aspnetcore-sample § Findings](specs/2026-10-14-aspnetcore-sample-design.md#findings) |
| [#77](https://github.com/STotev/RuleLoom/issues/77) | Require a rule id (spike follow-up) | AFK | [#79](https://github.com/STotev/RuleLoom/pull/79) | [required-rule-id](specs/2026-10-14-required-rule-id-design.md) |
| [#78](https://github.com/STotev/RuleLoom/issues/78) | Rename `LogAction` to `ConsoleLogAction` (spike follow-up) | AFK | [#80](https://github.com/STotev/RuleLoom/pull/80) | [console-log-action](specs/2026-10-15-console-log-action-design.md) |

### Schemas, contexts & the catalog — PRD [#87](https://github.com/STotev/RuleLoom/issues/87) ✅ (ships in 0.6.0)
Event schemas (`EventSchema<T>`, inferred from DTOs, JSON Schema 2020-12) in the dependency-free `RuleLoom.Schemas`;
**contexts** (`@customer.Tier`) declared by event schemas and loaded by context providers, once per event; previous state
rebuilt from changed fields; rule paths parsed once (`RulePath`) and validated against the event's and contexts'
schemas; and the **catalog**, the one vocabulary the engine, the validator and an authoring UI run on (`CatalogBuilder`,
`CatalogDocument`, `ICatalogStore`; decisions in [`GLOSSARY.md`](../GLOSSARY.md) and [`adr/`](adr/)). Scoped to one
application first; the ASP.NET Core sample and the [schemas and contexts guide](guides/schemas-and-contexts.md) show it
together.

| Issue | Slice | Type | Blocked by | PR | Spec |
|---|---|---|---|---|---|
| [#90](https://github.com/STotev/RuleLoom/issues/90) | Rebuild the previous state from changed fields | AFK | — | [#97](https://github.com/STotev/RuleLoom/pull/97) | [previous-from-changes](specs/2026-10-18-previous-from-changes-design.md) |
| [#91](https://github.com/STotev/RuleLoom/issues/91) | Contexts: related data loaded by context providers (`@` paths) | AFK | — | [#99](https://github.com/STotev/RuleLoom/pull/99) | [contexts](specs/2026-10-18-contexts-design.md) |
| [#92](https://github.com/STotev/RuleLoom/issues/92) | Schema builder and JSON Schema export (`RuleLoom.Schemas`) | HITL | — | [#100](https://github.com/STotev/RuleLoom/pull/100) | [schema-builder](specs/2026-10-18-schema-builder-design.md) |
| [#93](https://github.com/STotev/RuleLoom/issues/93) | Schema store and registration in `AddRuleLoom`; context references passed to providers | AFK | #92 | [#103](https://github.com/STotev/RuleLoom/pull/103) | [schema-store](specs/2026-10-19-schema-store-design.md) |
| [#101](https://github.com/STotev/RuleLoom/issues/101) | Context schemas described with their providers | AFK | #93 | [#105](https://github.com/STotev/RuleLoom/pull/105) | [context-schemas](specs/2026-10-19-context-schemas-design.md) |
| [#94](https://github.com/STotev/RuleLoom/issues/94) | Schema-aware rule validation with severities | AFK | #91, #92, #101 | [#106](https://github.com/STotev/RuleLoom/pull/106) | [schema-validation](specs/2026-10-21-schema-validation-design.md) |
| [#107](https://github.com/STotev/RuleLoom/issues/107) | Parse rule paths once and restructure RuleValidator | AFK | #94 | [#108](https://github.com/STotev/RuleLoom/pull/108) | [path-model](specs/2026-10-22-path-model-design.md) |
| [#109](https://github.com/STotev/RuleLoom/issues/109) | The catalog: one immutable registry of event schemas, context providers, operators and actions that the engine, validator and UI run on; catalog store | HITL | #107 | [#110](https://github.com/STotev/RuleLoom/pull/110) | [catalog](specs/2026-10-25-catalog-design.md) |
| [#95](https://github.com/STotev/RuleLoom/issues/95) | Sample and guide for schemas and contexts, built on the catalog | HITL | #91, #93, #94, #101, #107, #109 | [#111](https://github.com/STotev/RuleLoom/pull/111) | [schemas-contexts-sample](specs/2026-10-25-schemas-contexts-sample-design.md) |

### Tooling
CI on PRs (build + test, TRX and Cobertura artifacts), release-please + MinVer versioning with squash-merged PR
titles, central package management, issue/PR templates, Claude Code setup (`AGENTS.md`, `.claude/settings.json`).
From 0.5.0: NuGet packages published by the release workflow with trusted publishing, packed on every PR; protected
`main` (PRs and the CI check required).

---

## 🎯 Milestones

Agreed 2026-10-07 after settling the deployment and ownership questions in [`vision.md`](vision.md). Each milestone
becomes a PRD (or a few issues) when it starts. **0.5** shipped (PRD #66), **0.6** is done (PRD #87), see *Done*, **0.7** is done (PRD #113, below), **0.8** is done (PRD #134, below), **0.9** is done (PRD #170, below), and **0.10** is done (PRD #190, below); next is **0.11** (PRD #208, below), then **1.0**;
the 0.5 spike's [findings](specs/2026-10-14-aspnetcore-sample-design.md#findings) shaped 0.7–0.8 below.

| Milestone | Contents | Notes |
|---|---|---|
| **0.7: Typed actions & authoring endpoints** ([PRD #113](https://github.com/STotev/RuleLoom/issues/113)) | **Typed actions** (`IAction<TParameters>`, parameters described by their type and `ActionDescriptor<TAction, TParameters>`, in the catalog document as JSON Schema); **paths in parameters** (`{ "$path": "@customer.Email" }`, [ADR 0003](adr/0003-paths-in-parameters-are-marked.md)); parameters validated against their schema; `RuleLoom.AspNetCore` with `MapRuleLoom` (catalog, validate); rule arrays parsed rule by rule (#81); every context declaration naming its provider | One application first; no rule CRUD. Detail below |
| **0.8: Time, scheduled actions & observability** ([PRD #134](https://github.com/STotev/RuleLoom/issues/134)) | **Time semantics** (catalog time zone, calendar dates, `TemporalRules`; [ADR 0004](adr/0004-time-zone-and-calendar-dates.md)); **event envelope** `RuleEvent` with `$event.` paths; **subjects** loaded fresh for scheduled actions; `ExecuteScheduledAsync` re-checking rules when due ([ADR 0005](adr/0005-scheduled-actions-are-rechecked-when-due.md)); keys and JSON for persistent job stores; due times in the past and overdue actions (`RuleEngineOptions`); **OpenTelemetry** and `ILogger`; "dispatching scheduled actions" guide | Designed 2026-10-28/29: [time semantics](specs/2026-10-28-time-semantics-design.md), [envelope and scheduled actions](specs/2026-10-29-rule-event-and-scheduled-actions-design.md), [observability](specs/2026-10-29-observability-design.md). Detail below |
| **0.9: Everything breaking** | The path model ([variables proposal](proposals/variables-and-functions.md)); [#165](https://github.com/STotev/RuleLoom/issues/165); **scope** on rules, events and schemas, and scope matching; `RuleEvent.Tenant` and the tenant in scheduled-action keys; catalog document format version and per-schema `source`/`publishedAt`/hash; `ICatalogStore` scope replace; telemetry tags; a public-API review (smaller surface, sealing, consistent contracts); public API tracking and package validation in CI | Decided 2026-11-28/29 in the [road to 1.0](proposals/road-to-1.0.md); PRD [#170](https://github.com/STotev/RuleLoom/issues/170), detail below |
| **0.10: Service to service** ([PRD #190](https://github.com/STotev/RuleLoom/issues/190)) | **Schema publishing over HTTP** (`AddRuleLoomPublishing`, `MapRuleLoomReceiver`; other ways through `ISchemaPublisher`); **catalog refresh** without a restart ([ADR 0006](adr/0006-catalog-is-refreshed-from-its-store.md)); **incompatible changes** recorded and reported; **deprecation** of events and fields; the catalog in PostgreSQL with **EF Core** (`RuleLoom.EntityFrameworkCore`); `EventState.Capture`; "Evolving event schemas" guide | Ends monolith-first: several services share one engine. Detail below |
| **0.11: Catalog for authoring UIs** ([PRD #208](https://github.com/STotev/RuleLoom/issues/208)) | What a front-end library needs to build rule forms from the catalog alone: the **validate response in one format** whatever the host's JSON options; a stable **code** on every validation and parse problem; **operand descriptions** on operators (what each operand accepts and the field types it is meant for), which the validator warns from | For [`ruleloom-ui`](vision.md#decided), a separate repository. Additive; designed 2026-12-30. Detail below |
| **1.0: Stable** | The promise in the [road to 1.0](proposals/road-to-1.0.md) (decision 14), after 0.9–0.11 run in a real service (and a small 0.12 if that use requires fixes). Release readiness: benchmarks ([#27](https://github.com/STotev/RuleLoom/issues/27)), XML docs, guides, a **documentation site** (see below) | Packages are already published from 0.5.0 |
| **1.x** | Functions (`[Experimental]`); rule storage, history and tracking with tenancy (a layer above the engine); **first-match / exclusive groups**; **rule chaining**; operations dashboard; EF Core snapshotter; scheduler integration packages; list operations; the **fluent rule builder** (pushed back 2026-11-28, when needed) | All additive by design; order to be decided |

### 0.7 — PRD [#113](https://github.com/STotev/RuleLoom/issues/113) ✅

| Issue | Slice | Type | Blocked by | PR | Spec |
|---|---|---|---|---|---|
| [#81](https://github.com/STotev/RuleLoom/issues/81) | Parse rule arrays rule by rule | AFK | — | [#125](https://github.com/STotev/RuleLoom/pull/125) | [parse-rule-by-rule](specs/2026-10-26-parse-rule-by-rule-design.md) |
| [#114](https://github.com/STotev/RuleLoom/issues/114) | Context declarations always name their provider | AFK | — | [#126](https://github.com/STotev/RuleLoom/pull/126) | [context-provider-always-written](specs/2026-10-26-context-provider-always-written-design.md) |
| [#115](https://github.com/STotev/RuleLoom/issues/115) | Typed actions and their parameters in the catalog | AFK | — | [#121](https://github.com/STotev/RuleLoom/pull/121) | [typed-actions](specs/2026-10-26-typed-actions-design.md) |
| [#116](https://github.com/STotev/RuleLoom/issues/116) | Paths in action parameters (`$path`) | AFK | #115 | [#123](https://github.com/STotev/RuleLoom/pull/123) | [path-parameters](specs/2026-10-26-path-parameters-design.md) |
| [#117](https://github.com/STotev/RuleLoom/issues/117) | Validate action parameters against their schema | AFK | #115, #116 | [#124](https://github.com/STotev/RuleLoom/pull/124) | [parameter-validation](specs/2026-10-26-parameter-validation-design.md) |
| [#118](https://github.com/STotev/RuleLoom/issues/118) | `RuleLoom.AspNetCore`: `MapRuleLoom` endpoints | AFK | #81 | [#127](https://github.com/STotev/RuleLoom/pull/127) | [map-ruleloom](specs/2026-10-26-map-ruleloom-design.md) |
| [#119](https://github.com/STotev/RuleLoom/issues/119) | Sample and guide for typed actions and `MapRuleLoom` | HITL | #81, #114–#118 | [#128](https://github.com/STotev/RuleLoom/pull/128) | [sample-typed-actions](specs/2026-10-26-sample-typed-actions-design.md) |


### 0.8 — PRD [#134](https://github.com/STotev/RuleLoom/issues/134) ✅

| Issue | Slice | Type | Blocked by | PR | Spec |
|---|---|---|---|---|---|
| [#135](https://github.com/STotev/RuleLoom/issues/135) | `TemporalRules` and the catalog's time zone | AFK | — | [#145](https://github.com/STotev/RuleLoom/pull/145) | [time-semantics](specs/2026-10-28-time-semantics-design.md) |
| [#136](https://github.com/STotev/RuleLoom/issues/136) | Dates as calendar days | AFK | #135 | [#153](https://github.com/STotev/RuleLoom/pull/153) | [time-semantics](specs/2026-10-28-time-semantics-design.md) |
| [#137](https://github.com/STotev/RuleLoom/issues/137) | Schedules in calendar days and from dates | AFK | #135 | [#154](https://github.com/STotev/RuleLoom/pull/154) | [time-semantics](specs/2026-10-28-time-semantics-design.md) |
| [#138](https://github.com/STotev/RuleLoom/issues/138) | The `RuleEvent` envelope and `$event` paths | AFK | — | [#146](https://github.com/STotev/RuleLoom/pull/146) | [rule-event-and-scheduled-actions](specs/2026-10-29-rule-event-and-scheduled-actions-design.md) |
| [#139](https://github.com/STotev/RuleLoom/issues/139) | Event subjects and scheduled-action keys | AFK | #138 | [#149](https://github.com/STotev/RuleLoom/pull/149) | [rule-event-and-scheduled-actions](specs/2026-10-29-rule-event-and-scheduled-actions-design.md) |
| [#140](https://github.com/STotev/RuleLoom/issues/140) | `ExecuteScheduledAsync` | AFK | #139 | [#150](https://github.com/STotev/RuleLoom/pull/150) | [rule-event-and-scheduled-actions](specs/2026-10-29-rule-event-and-scheduled-actions-design.md) |
| [#141](https://github.com/STotev/RuleLoom/issues/141) | Due times in the past and overdue actions | AFK | #140 | [#151](https://github.com/STotev/RuleLoom/pull/151) | [rule-event-and-scheduled-actions](specs/2026-10-29-rule-event-and-scheduled-actions-design.md) |
| [#142](https://github.com/STotev/RuleLoom/issues/142) | OpenTelemetry traces and metrics, and logging | AFK | #140 | [#152](https://github.com/STotev/RuleLoom/pull/152) | [observability](specs/2026-10-29-observability-design.md) |
| [#143](https://github.com/STotev/RuleLoom/issues/143) | Sample and guides: dispatching scheduled actions | HITL | #135–#142 | [#156](https://github.com/STotev/RuleLoom/pull/156) | [sample-scheduling](specs/2026-11-17-sample-scheduling-design.md) |

Also [#157](https://github.com/STotev/RuleLoom/pull/157): telemetry fixes found while building the sample (findings 2
and 7). Follow-ups: [#155](https://github.com/STotev/RuleLoom/issues/155) (shared test helpers),
[#158](https://github.com/STotev/RuleLoom/issues/158) (demo samples: console [#160](https://github.com/STotev/RuleLoom/pull/160), web shop [#161](https://github.com/STotev/RuleLoom/pull/161); [spec](specs/2026-11-17-demo-samples-design.md)).

### Fixes from an external evaluation of 0.8.0 (2026-11)
| Issue | Title | Release |
|---|---|---|
| [#163](https://github.com/STotev/RuleLoom/issues/163) | Duplicate JSON keys crash parsing or are silently resolved | 0.8.1 ([#166](https://github.com/STotev/RuleLoom/pull/166)) ✅ |
| [#164](https://github.com/STotev/RuleLoom/issues/164) | A throwing property getter is read as `null` instead of failing the rule | 0.8.1 ([#168](https://github.com/STotev/RuleLoom/pull/168)) ✅ |
| [#165](https://github.com/STotev/RuleLoom/issues/165) | `changed` is true for every field when there is no previous state | 0.9 ([#181](https://github.com/STotev/RuleLoom/pull/181), breaking) ✅ |

### 0.9 — PRD [#170](https://github.com/STotev/RuleLoom/issues/170) ✅

Everything breaking before 1.0, from the [road to 1.0](proposals/road-to-1.0.md) and the
[variables proposal](proposals/variables-and-functions.md).

| Issue | Slice | Type | Blocked by | PR | Spec |
|---|---|---|---|---|---|
| [#171](https://github.com/STotev/RuleLoom/issues/171) | Path roots as registered variables (`PathKind`, internal built-ins, reserved brackets) | AFK | — | [#179](https://github.com/STotev/RuleLoom/pull/179) | [path-variables](specs/2026-11-29-path-variables-design.md) |
| [#165](https://github.com/STotev/RuleLoom/issues/165) | `changed` without a previous state | AFK | #171 | [#181](https://github.com/STotev/RuleLoom/pull/181) | [changed-without-previous](specs/2026-11-29-changed-without-previous-design.md) |
| [#172](https://github.com/STotev/RuleLoom/issues/172) | Scope: one engine for several services' events | AFK | #171 | [#182](https://github.com/STotev/RuleLoom/pull/182) | [scope](specs/2026-11-29-scope-design.md) |
| [#173](https://github.com/STotev/RuleLoom/issues/173) | Tenant on `RuleEvent` and in scheduled-action keys | AFK | #172 | [#183](https://github.com/STotev/RuleLoom/pull/183) | [tenant](specs/2026-11-29-tenant-design.md) |
| [#174](https://github.com/STotev/RuleLoom/issues/174) | Catalog document format version and scope snapshots in the catalog store | AFK | #172 | [#184](https://github.com/STotev/RuleLoom/pull/184) | [scope-snapshots](specs/2026-11-29-scope-snapshots-design.md) |
| [#175](https://github.com/STotev/RuleLoom/issues/175) | Public-API review before 1.0 | HITL | #171, #165, #172–#174 | [#185](https://github.com/STotev/RuleLoom/pull/185) | [public-api-review](specs/2026-11-30-public-api-review-design.md) |
| [#176](https://github.com/STotev/RuleLoom/issues/176) | Public API tracking and package validation in CI | AFK | #175 | [#187](https://github.com/STotev/RuleLoom/pull/187) | [public-api-guardrails](specs/2026-12-22-public-api-guardrails-design.md) |
| [#177](https://github.com/STotev/RuleLoom/issues/177) | 0.9 docs, upgrading guide and samples | HITL | #171–#176, #165 | [#188](https://github.com/STotev/RuleLoom/pull/188) | [docs-and-samples](specs/2026-12-22-0.9-docs-and-samples-design.md) |

### 0.10 — PRD [#190](https://github.com/STotev/RuleLoom/issues/190) ✅

Several services share one engine: each publishes its own event schemas, and running hosts pick them up.

| Issue | Slice | Type | Blocked by | PR | Spec |
|---|---|---|---|---|---|
| [#191](https://github.com/STotev/RuleLoom/issues/191) | Evolving event schemas guide | AFK | — | [#196](https://github.com/STotev/RuleLoom/pull/196) | [evolving-event-schemas](specs/2026-12-25-evolving-event-schemas-design.md) |
| [#192](https://github.com/STotev/RuleLoom/issues/192) | Capture event state as JSON (`EventState`) | AFK | — | [#201](https://github.com/STotev/RuleLoom/pull/201) | [event-state-capture](specs/2026-12-25-event-state-capture-design.md) |
| [#197](https://github.com/STotev/RuleLoom/issues/197) | Hosts save only what their code defines; complete ownership transfers | AFK | — | [#202](https://github.com/STotev/RuleLoom/pull/202) | [catalog-write-back](specs/2026-12-25-catalog-write-back-design.md) |
| [#198](https://github.com/STotev/RuleLoom/issues/198) | Refresh the catalog when its store changes; health check | AFK | #197 | [#204](https://github.com/STotev/RuleLoom/pull/204) | [catalog-refresh](specs/2026-12-25-catalog-refresh-design.md) |
| [#199](https://github.com/STotev/RuleLoom/issues/199) | Record and report incompatible schema changes | AFK | #197 | [#205](https://github.com/STotev/RuleLoom/pull/205) | [incompatible-changes](specs/2026-12-25-incompatible-changes-design.md) |
| [#193](https://github.com/STotev/RuleLoom/issues/193) | `RuleLoom.EntityFrameworkCore`: the catalog in PostgreSQL | AFK | #198 | [#206](https://github.com/STotev/RuleLoom/pull/206) | [ef-core-catalog-store](specs/2026-12-26-ef-core-catalog-store-design.md) |
| [#200](https://github.com/STotev/RuleLoom/issues/200) | Deprecate events and fields | AFK | #199 | [#207](https://github.com/STotev/RuleLoom/pull/207) | [deprecation](specs/2026-12-26-deprecation-design.md) |
| [#194](https://github.com/STotev/RuleLoom/issues/194) | Publish a scope's event schemas over HTTP | AFK | #198, #199 | [#209](https://github.com/STotev/RuleLoom/pull/209) | [http-publishing](specs/2026-12-26-http-publishing-design.md) |

Left for later: publishing several scopes from one application ([#211](https://github.com/STotev/RuleLoom/issues/211)), a source
per caller, faster catalog building for events with thousands of contexts ([#212](https://github.com/STotev/RuleLoom/issues/212)), and
replacements that aren't fields ([#213](https://github.com/STotev/RuleLoom/issues/213)).

### 0.11 — PRD [#208](https://github.com/STotev/RuleLoom/issues/208)

An authoring UI builds rule forms from the catalog alone. Today it has to hard-code which operands an operator takes and
what each validation error means. The front-end library `ruleloom-ui` (a separate repository) reads the catalog document
and the validate endpoint; these are the changes in RuleLoom that support it.

| Issue | Slice | Type | Blocked by | PR | Spec |
|---|---|---|---|---|---|
| [#216](https://github.com/STotev/RuleLoom/issues/216) | Roadmap and vision name `ruleloom-ui` and the catalog work for it | AFK | — | — | — |
| [#217](https://github.com/STotev/RuleLoom/issues/217) | The validate response has one format, whatever the host's JSON options | AFK | — | — | — |
| [#218](https://github.com/STotev/RuleLoom/issues/218) | Validation and parse problems carry a stable code (`operands.too_few`) | AFK once the spec's list of codes is accepted | #217 | — | — |
| [#219](https://github.com/STotev/RuleLoom/issues/219) | The catalog describes each operator's operands (`accepts`, `types`); the validator warns from the same declaration | AFK once the spec's declarations are accepted | #218 | — | — |

Left for later: shared fixture files for a second implementation (the formats are guarded by RuleLoom's own tests; revisit
when someone else writes one), a machine-readable description of rule JSON and the catalog document (consider at 1.0; it
would also cover schedule modes and units), and an authoring sample.

---

## 📋 Backlog — not yet scheduled

Grouped by theme. Each item needs a decision (keep / drop / reorder) and, if kept, a PRD or issue.
**Source** points to where the idea was originally written down.

### Core API & correctness
| Item | Notes | Source |
|---|---|---|
| Pluggable value comparer (`IValueComparer`) | Deferred from #22; built-in rules are fixed for now | PRD #22 Out of Scope |
| `StopOnFirstMatch` option | Stop after the first matching rule | old roadmap §1.1.1 |
| Separate `EvaluationContext` data from path resolution (`IPathResolver`) | Testability | analysis §6 |
| Path whitelisting for untrusted rules | Security, when end users author rules; comes with schema-based validation in **0.6** | analysis §13 |
| Rule indexing by event type | Performance | analysis §9 |
| Package layering review (before 1.0) | `RuleLoom.Abstractions` holds implementation (JSON parser, `PathResolver`, `EvaluationContext`, value comparison, `RulePath`) and references `RuleLoom.Schemas`; an abstractions package is usually the one others reference. Decide what is contract and what moves to `RuleLoom` | #107 discussion |

### Scheduling follow-ups (deferred from PRD #1)
| Item | Notes | Source |
|---|---|---|
| Scheduler backends (`IScheduler`; Hangfire, Quartz, background service) | RuleLoom currently only computes `ScheduledFor`; integration packages are post-1.0 | PRD #1 Out of Scope |
| Timezone support | Decided in the time-semantics review below: the catalog's time zone (**0.8**) | PRD #1 Out of Scope |
| Past due times and overdue actions; validation of zero/negative `Amount` | Past due times run immediately; skipping overdue actions (`SkipOverdueActions`, `OverdueGracePeriod`) decided in the [0.8 scheduling spec](specs/2026-10-29-rule-event-and-scheduled-actions-design.md#due-times-in-the-past); `Amount` validation still open; **0.8** | PRD #1 plan |
| Cron / recurring schedules, business-day calculations | | PRD #1 Out of Scope; old roadmap Phase 4.4 |

### Time semantics review (needs a proper breakdown)
**Decided 2026-10-28** in a design review: [spec](specs/2026-10-28-time-semantics-design.md),
[ADR 0004](adr/0004-time-zone-and-calendar-dates.md). Date-times without an offset are read in the catalog's time zone
(IANA id, default UTC); dates are calendar days; `Days` in schedules are calendar days; one public `TemporalRules`
holds the policy (on `TimeZoneInfo`). Breaking for dates, without a compatibility switch. Becomes three issues of
0.8's PRD. Times of day (`TimeOnly`) wait for path functions.

### Path variables and functions (for consideration)
Raised on 2026-10-06 while reviewing #38 / PR #50. Worth a design pass before more `$` names are added.
**Proposal (2026-11-28):** [variables, contexts and functions as registered objects](proposals/variables-and-functions.md):
lex, bind, evaluate; functions as nodes. Reviewed 2026-11-28: closed `$` variables and the breaking changes in
**0.9.0** (with #165), functions (`[Experimental]`) in a **1.x** minor ([road to 1.0](proposals/road-to-1.0.md)). The notes below are the original ideas.

**Today** `$current` and `$previous` are the only variables, written as plain path prefixes, and the knowledge
of what is valid lives in three places: `EvaluationContext.Resolve`, `ChangedOperator` (which strips the scope) and the
parser's `RuleJsonValidator` (which rejects unknown `$` names). Every new variable would mean touching all three.

**Ideas to explore**:
- **One place for variables**: a single resolver/registry that the engine, `changed`, the parser and `RuleValidator`
  (#39) all consult, instead of hard-coded checks. A sign of success: `changed` no longer has to strip a
  `$current.`/`$previous.` prefix from its operand to get the bare property (#50); operators should get the property
  and pick a state through the API instead.
- **A public API to define and register variables**, e.g. `$event` (event metadata), `$rule`, `$tenant`, or
  application-specific ones, registered alongside operators and actions (and through DI, #5).
- **Functions**, e.g. `#now()`, `#today()`, `#now(Europe/London)`, with the `#` sigil reserved for them in 0.6
  (`@` is taken by contexts, PRD #87). They'd have to use the injected `TimeProvider`, so they stay deterministic in
  tests, and they tie directly into the **time semantics review** above. Times of day (`TimeOnly`, "after 18:00") were
  deferred to this item by that review: `#now()`/`#today()` should return values in the catalog's time zone
  (`TemporalRules`).

**Questions**:
- Syntax: settled in 0.6 — `$` for RuleLoom's variables, `@` for contexts, `#` for functions.
- Strings vs structure: parse function calls out of `path` strings (a small expression language), or add a structured
  JSON node such as `{ "function": "now", "args": ["Europe/London"] }` (a new `ConditionNode` type) that the parser
  and UIs handle without string parsing?
- Registration and discovery: how do custom variables and functions declare their arguments and return types, so
  `RuleValidator` and rule-authoring UIs (Schema System) can check and offer them?
- Safety: what custom functions may do when end users write rules, and whether results are cached per event.
- Overlap with **expression support** (e.g. `Price * 1.2 > 100`), which the March analysis also suggested
  (analysis §7); functions could be its first step or a separate feature.

### Schema & validation
**0.6** ([PRD #87](https://github.com/STotev/RuleLoom/issues/87)) delivers schemas, contexts, path validation and the
catalog (#109); typed actions and parameter validation follow in 0.7 ([PRD #113](https://github.com/STotev/RuleLoom/issues/113)). Design decisions are in [`vision.md`](vision.md#decided). Earlier
sketch: old roadmap §1.2.

The schema is intended as the single source for:
- **UI form generation**: fields, types and labels for rule-authoring UIs (read from the catalog: `catalog.ToJson()`); operand
  descriptions and problem codes follow in 0.11 ([PRD #208](https://github.com/STotev/RuleLoom/issues/208)).
- **Path validation / whitelisting**: reject unknown paths when a rule is saved (0.6). `RuleValidator` in #22 can't do this
  because it doesn't know an event's CLR type.
- **Path cache**: pre-warm or bound the shared accessor cache (#15) to schema paths, possibly as a DI registration
  option. Today the cache grows with every distinct (type, path), which is fine while rules are developer-authored.
- **Typed JSON values**: produce real dates and numbers at parse time; #22's ISO-string coercion becomes a fallback.
- **Declared-type limits**: describe payloads whose properties are declared as `object` or an interface. Path
  resolution follows their runtime values since #68, but a schema still can't know their fields from the declared type.

### Event system & configuration (old Phase 1.3)
`RuleEvent` became the **event envelope**, decided in the 0.5 spike. `IRuleRepository` is dropped: rule storage is the
consumer's, and the library defines no rule source ([`vision.md`](vision.md#decided)). Still open: an in-process
`IRuleEventPublisher`, and a fluent `RuleEngineBuilder` (overlaps with #5's `RuleLoomBuilder`; reconcile before
starting). Detail: old roadmap §1.3.

### Performance & benchmarks — [#27](https://github.com/STotev/RuleLoom/issues/27)
BenchmarkDotNet suite (path resolution, condition evaluation, JSON parsing, engine end-to-end, allocations),
published results in `docs/benchmarks.md`, a README Performance section, and a manual CI workflow. After #22, before 1.0.

### Packaging & documentation (old Phase 1.4)
XML docs on all public APIs (packages ship XML docs; missing ones outside Abstractions are suppressed until then),
concept/operator guides,
scenario samples. Detail: old roadmap §1.4, PRD #1 plan Phase 3.

**Documentation site** (raised 2026-10-19): publish the Markdown in `docs/` as a website (GitHub Pages, built by a
workflow on release), with API reference from the XML docs and more extensive examples (recipes for common setups:
inside a single service, a service shared by others, contexts, schemas, scheduling). To explore which tool fits:

| Tool | Notes |
|---|---|
| **DocFX** | .NET-native: Markdown guides plus API reference generated from the assemblies' XML docs, in one site; used by .NET libraries such as Polly |
| **MkDocs + Material** | Very popular for prose docs, simple to run, good search; no .NET API reference of its own |
| **Docusaurus / VitePress / Starlight** | Modern static-site generators (React, Vue, Astro), with versioned docs (Docusaurus) and good search; API reference needs a separate generator |

Decide before 1.0 (an early, minimal site could come sooner), and move or keep the current guides accordingly.

### Developer experience (old Phase 2)
Fluent rule builder API (scheduled for **0.6**; post-1.0 typed rule consumers build on it); more operators — comparison (`between` `in`; `gt` `gte` `lt` `lte` are in #22), string
(`contains` `startsWith` `endsWith` `matches`), collection (`any` `all` `count`), date. DI moved to #5.
Detail: old roadmap Phase 2.

With those operators, consider **typed operands**: a base class for "value op argument" operators that declares
operand types, e.g. `ValueOperator<string, string>`, so that conversion (`ValueConverter` with the catalog's `TemporalRules`; `false` on null or a failed conversion), `ValidateOperands`
(field types that can't convert) and the operand description in `CatalogOperator` are derived from the signature. The
description's shape is decided in 0.11 ([#219](https://github.com/STotev/RuleLoom/issues/219): what each operand accepts and
the field types it is meant for, so UIs filter operators by field type); the base class reuses it. `IConditionOperator` stays the low-level contract (`and` `or` `not` `changed`, and the comparisons,
whose cross-type `ValueComparer` semantics don't fit one signature). Only worth it with several users; decide in that
batch's spec.

A **test-helpers package** for consumers (builders for `OperatorContext`, rules and fake actions) — raised when
reviewing #34; reconsider once plugin authors exist. Source: [OperatorContext spec](specs/2026-10-05-operator-context-design.md) Q3.

### Rule management (old Phase 3)
Rule CRUD and multi-tenancy are the consumer's ([`vision.md`](vision.md#decided)). Still open for the library:
rule versioning and lifecycle (draft/active/archived) as data in the rule model, a rule simulator and an evaluation
trace. Detail: old roadmap Phase 3.

### Infrastructure & scale (old Phase 4)
Persistence and distributed events (MassTransit/RabbitMQ) are the consumer's. OpenTelemetry traces and metrics and
`ILogger` logging are in **0.8** ([spec](specs/2026-10-29-observability-design.md)), the catalog REST API was in
**0.7**, and the operations dashboard (with an observer hook for execution history) is post-1.0. Detail: old roadmap Phase 4.

---

## 🚫 Out of scope

Visual rule builder UI (separate project), ML/AI rule suggestions, workflow/BPM engine capabilities,
action chaining (use multiple rules).
