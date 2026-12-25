# Evolving event schemas

**Issue** [#191](https://github.com/STotev/RuleLoom/issues/191) in [#190](https://github.com/STotev/RuleLoom/issues/190).
Implements decision 8 in [the road to 1.0](../proposals/road-to-1.0.md).

## Decisions

Use a scoped order event to show how to introduce a replacement field, keep existing rules working,
verify the migrated condition and retire the original field. Cover type changes, old payloads and
the consequences of omitting events from a [scope snapshot](2026-11-29-scope-snapshots-design.md).
Keep the guide usable with 0.9. Deprecation and migration are application procedures.
No new API or publishing transport is involved.

## Verification

Check the example against the rule JSON format, the validator and runtime behavior. Check links
from the guides index and the guide itself.

## Deviations

None.
