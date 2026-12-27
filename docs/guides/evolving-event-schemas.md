# Evolving event schemas

A field can outlive the producer version that introduced it. Saved rules, queued events and scheduled actions
may still use the old shape. **Add the replacement, migrate readers, then retire the original.** For a simple
addition, keep existing fields and their meanings unchanged. Wait until producers supply the new field before
making a rule depend on it.

## Rename an order total

Suppose the `orders` service raises `OrderPlaced`. Rule authors use `total` for the amount charged, including
tax. You want to call it `grossTotal` to distinguish it from a new subtotal.

1. **Add both names to the transition schema.** Keep `total` and add `grossTotal` with the same type, currency
   and meaning. Emit both from the same calculation, and [deprecate](#deprecate-a-field-or-an-event) `total` so rule
   authors are warned:

   ```csharp
   Field(o => o.GrossTotal, deprecates: o => o.Total);
   Field(o => o.Total).Deprecated("Renamed. It will be removed in March.");   // optional: the reason
   ```

2. **Roll out the producer and rebuild the catalog**, or [publish](publishing-schemas.md) the new schemas. Check actual event JSON from every producer version.
   During the transition, the current state of a qualifying order might be `{"total":125,"grossTotal":125}`.
   Older messages containing only `total` still need the old rule. Drain them or adapt them before switching.
3. **Check pending [scheduled actions](dispatching-scheduled-actions.md) before switching rules.**
   The engine rechecks the current rule when an action is due. Without a subject loader, a stored order
   with only `total` will miss the new threshold and the action will be skipped, even if new events carry
   both names. Let those jobs finish or adapt stored events before switching. With a loader, verify the
   loaded subject supplies `grossTotal` too. Previous values still come from the stored event.
   Test representative pending actions against the proposed rules in a test environment.
4. **Migrate rules in the affected scope.** Keep each rule's ID and change the path. For example, a rule
   matching orders of at least 100 used to read `total`. Here is its replacement without actions so you
   can test the condition safely.

```json
{
  "id": "large-order",
  "name": "Large order",
  "scope": "orders",
  "eventType": "OrderPlaced",
  "condition": {
    "operator": "gte",
    "operands": [{ "path": "grossTotal" }, { "value": 100 }]
  },
  "actions": []
}
```

5. **Verify before switching rules.** Parse both versions with `RuleJsonParser.Parse`. Run
   `new RuleValidator(catalog).Validate(rule)` against the transition catalog or use `POST {prefix}/validate`.
   Inspect warnings as well as errors: a rule that still uses `total` is valid but gets a warning naming `grossTotal`.
   Run each version separately with `RuleEngine.ExecuteAsync` on
   `OrderPlaced` events scoped to `orders`. With both fields equal, both rules should return `NotMatched`
   for 99 and `Matched` for 100 and 125. The migrated rule misses a 125 order with only `total` even though
   it passes validation against the transition catalog. Validation checks paths against schemas, not payloads.
6. **Remove the old field last.** Test the final catalog without `total`. The original rule should now give a
   validation error on its path. Every migrated rule should still validate and give the expected results
   with only `grossTotal`. Retire `total` from the producer and catalog once all readers have switched.

Check every tenant's rules for that scope and event type. Include action conditions, `$path` parameters,
schedule reference paths and previous-state comparisons. For `changed`, migrate the previous values too,
including any `changes` overlay. Check schema references such as context keys and subject identities.
Account for replayed events before retiring a field.

## Deprecate a field or an event

```csharp
public OrderPlacedSchema()
{
    Event("OrderPlaced").Deprecated("Use OrderConfirmed");
    Field(o => o.OldPrice).Deprecated("Excludes tax");
    Field(o => o.NewPrice, deprecates: o => o.OldPrice);
}
```

Deprecating changes nothing for running rules. A rule that uses the event or field stays valid, and the validator adds a
warning where it's used:

> Field 'oldPrice' of OrderPlaced is deprecated; use 'newPrice' instead. Excludes tax

- Both the reason and the replacement are optional, and can be given in any order. Fields can be nested
  (`o => o.Customer.Tier`).
- `Build` fails when rules couldn't use the replacement (it isn't serialized, it's ignored, or its JSON name contains `.`,
  `[` or `]`), and when it's the deprecated field itself, is inside it, or is in turn replaced by it.
- Fields of a `ContextSchema<T>` and action parameters can be `.Deprecated(...)` too. Only event schemas have `deprecates:`.
- In the schema's JSON it's the standard `deprecated` keyword, with `x-ruleloom-deprecation-reason` and
  `x-ruleloom-replaced-by`. Authoring UIs can read `IsDeprecated`, `DeprecationReason` and `ReplacedBy` on the field.

## Change a type or unit

Never change a field's type in place. If amounts will be integer cents, add `grossTotalCents` alongside
`grossTotal` and deprecate `grossTotal`. Define the rounding policy and repeat the rollout above. A threshold
of 100 whole currency units becomes 10000 cents. Test 9999 and 10000 cents. A rule still comparing to 100 can
validate while selecting the wrong orders. That's why changing a field from `Number` to `Integer` is reported as an
[incompatible change](schemas-and-contexts.md#10-keeping-the-catalog-in-a-store).

## Check the whole scope before replacing schemas

When using [scope snapshots](schemas-and-contexts.md), include **every active event** in the scope.
For example, sending only `OrderPlaced` when `OrderPaid` is also active marks `OrderPaid` removed.
Keep the same owning source. A source change requires an explicit ownership transfer.

Preview `snapshot.ApplyTo(stored.Events)` against a recent catalog document and review `Added`, `Changed`,
`Removed` and `IncompatibleChanges`. Check the actual result of `store.ReplaceScopeAsync` too, since the store
may have changed. An event in `Changed` has different schema content. `IncompatibleChanges` lists the fields
that this publish removed or retyped.

RuleLoom doesn't block such a publish. It records the change on the event and reports it as a catalog problem
until the field is back with a compatible type:

> Field 'total' of event 'orders/OrderPlaced' was removed by 'orders-service' on 2026-12-01. Use 'grossTotal' instead
> in the rules that use it, or publish it as Number again.

It names `grossTotal` because `total` was published as deprecated, with that replacement, before it was removed. Without
that it only says to change the rules.

So a removal you planned stays listed after every rule is migrated, and is logged as a warning each time a host starts,
until it's reversed. The problem is informational: it fails no rule by itself. The validator reports the rules whose paths or
types no longer fit. Check rules on other changed fields by hand, because they pass validation: after `Number` to `Integer`
a rule can compare against the wrong amounts. See
[what counts as incompatible](schemas-and-contexts.md#10-keeping-the-catalog-in-a-store).

Keep published scopes separate from events registered in the consumer's code. A removed event stays
in the store with a removal time. When the catalog is rebuilt (at startup, or by a
[refresh](schemas-and-contexts.md#11-several-instances-and-hosts)), it reports the removal as a problem
unless code registers the same scope and event type. In that case the code schema stays active and
`CatalogBuilder.BuildAsync` saves it back over the removal. See [catalog precedence](../adr/0001-catalog-store-is-a-source-code-wins.md).
Revalidate your [saved rules](json-rules.md) against the rebuilt catalog.
