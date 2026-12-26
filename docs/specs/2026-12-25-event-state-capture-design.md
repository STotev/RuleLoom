# Capturing event state

**Issue:** [#192](https://github.com/STotev/RuleLoom/issues/192) (PRD [#190](https://github.com/STotev/RuleLoom/issues/190)).
**Breaking:** no (new API).

## Problem

A producer that changes a mutable object has nothing to send as the previous state: the reference it kept now reads
the new values, so `changed` is false for every field. Copying the object by hand is easy to get wrong for nested
values.

## Decision

```csharp
namespace RuleLoom.Abstractions;

public static class EventState
{
    public static JsonElement Capture(object state, JsonSerializerOptions? options = null);
    public static JsonElement New();
}
```

```csharp
var before = EventState.Capture(order);
order.Pay();
var paid = new RuleEvent("OrderPaid", EventState.Capture(order), before) { Scope = "orders" };
```

| Topic | Behaviour |
|---|---|
| Result | A `JsonElement` that owns its data: later changes to the object, a captured `JsonNode` or a disposed `JsonDocument` don't affect it |
| Format | The same as `RuleEvent.ToJson()`: the runtime type, with `JsonSerializerDefaults.Web`. Both use one options instance, so they can't drift apart |
| Custom options | For producers whose schemas are built with custom options. `ToJson()` writes captured state as it is, so the names survive |
| Failures | `null` is an `ArgumentNullException`. Serializer exceptions reach the caller at the capture; RuleLoom doesn't wrap them |
| New objects | Without a previous state `changed` is false. A producer that means "new" passes `EventState.New()`, an empty state (`{}`) (see [changed without a previous state](2026-11-29-changed-without-previous-design.md)) |

Captured state is JSON state, with the existing [JSON path rules](2026-10-09-json-state-paths-design.md). With the
default options an enum is therefore a number, as it already is after `ToJson()`.

## Boundaries

No mapping overload (callers write `EventState.Capture(OrderDto.From(order))`), no tracker that captures both states or
builds the event, no EF Core integration, diff or history. `RuleEvent` and `changed` don't change. No new dependency.

The guide recommends capturing the DTO the schema describes rather than a persistence entity, whose navigation
properties can form cycles, load data or expose fields that rules shouldn't see.

## Verification

`EventStateTests`: mutation after capture (nested object, list, dictionary), JSON input, agreement with `ToJson()`,
custom options agreeing with a schema built with them, failures, a scheduled recheck against a
subject loaded in the captured and in another shape, and an engine run of a `changed` rule with
a captured, an absent and an empty previous state, before and after a `RuleEvent` round trip. Package validation
confirms compatibility with 0.9.

## Deviations

`EventState.New()` was added in PR review at the maintainer's request, in place of `EventState.Capture(new { })`.
