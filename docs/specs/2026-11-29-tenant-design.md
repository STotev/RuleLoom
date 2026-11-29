# Tenant on `RuleEvent` and in scheduled-action keys

**Issue:** [#173](https://github.com/STotev/RuleLoom/issues/173) (PRD [#170](https://github.com/STotev/RuleLoom/issues/170)).
**From:** [road to 1.0](../proposals/road-to-1.0.md), decisions 1, 4 and 13.
**Breaking:** yes (scheduled-action key format when a tenant is set).

## Goal

A tenant (a customer organisation) whose rules and pending actions never mix with another's. RuleLoom doesn't know
what a tenant is; it carries an opaque value and keeps tenants apart where RuleLoom itself creates identities.

## Decisions

- `RuleEvent.Tenant` (`string?`), JSON `"tenant"` (written when set). Rules read it as `$event.Tenant`, like every
  envelope property (no extra code: `$event` reads `RuleEvent`'s properties).
- `ContextRequest.Tenant`: the event's tenant, for context and subject loads, so providers load that tenant's data.
- **Rule JSON has no tenant field.** A rule belongs to a tenant because of where it's stored; rule content can't
  claim another tenant's events. Choosing which rules to pass for an event stays the caller's (later, a storage layer).
- `ScheduledAction.CreateKey(ruleId, actionIndex, subject, tenant = null)`: `{tenant}:{ruleId}:{actionIndex}:{subject}`
  when a tenant is set (escaped like the other parts), unchanged otherwise; still `null` without a subject. The engine
  passes the event's tenant, so two tenants' actions for the same rule id and subject get different keys.
- Telemetry: `ruleloom.tenant` on spans only. Metrics don't get it (one series per tenant would explode cardinality);
  logs don't get it either (the subject and event id are already at Debug only).

## Tests

Key format with and without a tenant, escaping, no subject; the engine keys two tenants' actions apart; JSON round trip;
`$event.Tenant`; providers get `ContextRequest.Tenant`; the span tag and no metric tag.

## Deviations

None.
