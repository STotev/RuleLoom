# `changed` without a previous state

**Issue:** [#165](https://github.com/STotev/RuleLoom/issues/165) (PRD [#170](https://github.com/STotev/RuleLoom/issues/170)).
**Breaking:** yes (behaviour).

## Problem

Without a previous state, `changed` read every previous value as `null`, so it was true for every non-null field. A
producer that never sends previous state fired every `changed` rule on every event, with no error anywhere: `changed`
claimed a comparison that never happened.

## Decision

| Producer sends | Meaning | `changed Status` |
|---|---|---|
| `changes: {}` | the changed fields: none | false (unchanged: the overlay falls back to the current state) |
| `previous: {}` | it had nothing before (a creation) | true for non-null fields (unchanged: an explicit statement) |
| neither (`Previous == null`) | unknown | **false** (was: true for non-null fields) |

- `changed` returns false when the evaluation's `Previous` is `null`, after its operand checks (contexts, `$event` and
  whole states are still errors).
- `$previous.X` keeps resolving to `null` without a previous state; only `changed` changes, so
  `eq $previous.X null` still works for rules that want it.
- The same applies in `ExecuteScheduledAsync`, where the previous state is the stored event's.
- No option for the old behaviour.

## Tests

`ChangedOperatorTests`: no previous state on .NET and JSON state (false, also for `$previous.X`); `previous: {}` (true
for a set field, false for a missing one); `changes: {}` (false). `ExecuteScheduledTests`: a stored event without a
previous state skips a `changed` rule.

## Deviations

None.
