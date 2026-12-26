# RuleLoom Documentation

| Folder / file | What it holds | Audience |
|---|---|---|
| [`roadmap.md`](roadmap.md) | What's done, what's next, and the backlog — start here | Everyone |
| [`guides/`](guides/) | How to use RuleLoom: [quick start](guides/quick-start.md), [JSON rule format](guides/json-rules.md), [schemas and contexts](guides/schemas-and-contexts.md), [evolving event schemas](guides/evolving-event-schemas.md), [publishing schemas](guides/publishing-schemas.md), [observability](guides/observability.md), [dispatching scheduled actions](guides/dispatching-scheduled-actions.md), [upgrading](guides/upgrading.md) | Library users |
| [`specs/`](specs/) | One design spec per implemented phase, each with a **Deviations** section | Contributors |
| [`adr/`](adr/) | Architecture decision records: short notes on hard-to-reverse decisions and why they were made | Contributors |
| [`../GLOSSARY.md`](../GLOSSARY.md) | The project's domain language: one meaning per term | Everyone |
| [`proposals/`](proposals/) | Designs and their decisions, built in slices (each links to its specs): [the road to 1.0](proposals/road-to-1.0.md), [variables, contexts and functions as registered objects](proposals/variables-and-functions.md) | Contributors |

Specs are named `YYYY-MM-DD-<topic>-design.md`. When a spec's design changes during implementation,
the change is recorded in its Deviations section before the PR merges.

For contributors see [planning](development/planning.md) and
[phase execution and independent review](development/phase-implementation.md).
