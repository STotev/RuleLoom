# Deprecating events and fields

**Issue** [#200](https://github.com/STotev/RuleLoom/issues/200) in [#190](https://github.com/STotev/RuleLoom/issues/190).
Builds on [incompatible schema changes](2026-12-25-incompatible-changes-design.md).
**Breaking:** no.

## Problem

A producer that plans to remove a field can only say so in its description. Rule authors find out when the field is gone
and their rules fail. The producer should be able to announce it, with the reason and the replacement, so that authors are
warned while the old field still works.

## Declaring it

```csharp
Event("OrderPlaced").Deprecated("Use OrderConfirmed");
Field(o => o.OldPrice).Deprecated("Excludes tax");
Field(o => o.NewPrice, deprecates: o => o.OldPrice);
```

- The reason is optional. `Deprecated()` without one keeps a reason given earlier.
- `Field(property, deprecates:)` configures and returns the new field, deprecates the old one and names the new one as its
  replacement. With `.Deprecated(reason)` on the old field it has both, in either order.
- The old and the new field can be at any depth and may have different types (amounts and cents).
- An event has no `deprecates:`. Its replacement goes in the reason.
- As with labels, `.Ignore()` wins: an ignored field isn't in the schema, so its deprecation isn't either.

**Invalid replacements.** `Build` throws an `InvalidOperationException` when the replacement:

- isn't serialized, is inside an ignored field, or has no place in the schema. The existing checks for configured fields
  cover these, and their messages don't name the deprecated field. The messages for the cases below name both fields;
- is ignored itself;
- has a JSON name in its path that no rule path can contain (with `.`, `[` or `]`, as in #199);
- is the deprecated field itself, or is inside it, since it goes away with it;
- leads back to the deprecated field through other replacements (`A` → `B` → `A`). Chains that end (`A` → `B` → `C`) are fine.

A deprecated field that is ignored isn't in the schema, so its replacement isn't checked: a retired chain can ignore both
`A` and `B`. Configuring a field inside an ignored one still throws, as in 0.9, and that includes deprecating it.

Naming a second replacement for a field throws at once, like naming the event twice. Otherwise the result would depend on
the order of the calls.

**Contexts and action parameters** share `FieldBuilder`, so `.Deprecated(reason)` works there too, and has the same effect:
a warning where a rule uses the field or parameter. `deprecates:` exists only on `EventSchema<T>`, because only published
event schemas record what replaced a removed field. A reason can name the replacement elsewhere.

## In the document

| Keyword | On | Value |
|---|---|---|
| `deprecated` | event, field | `true`, JSON Schema's own keyword; left out when not deprecated |
| `x-ruleloom-deprecation-reason` | event, field | The reason, if given |
| `x-ruleloom-replaced-by` | field | The replacement's path as rules write it, from the root of the schema: `customer.tier`. Serialized names, not C# names |

```json
"oldPrice": {
  "type": "number",
  "deprecated": true,
  "x-ruleloom-deprecation-reason": "Excludes tax",
  "x-ruleloom-replaced-by": "newPrice"
}
```

They're read into `FieldDefinition.IsDeprecated`, `DeprecationReason` and `ReplacedBy` (all part of its equality), and
`EventSchemaDefinition.IsDeprecated` and `DeprecationReason`. A removed event keeps its document, so `IsDeprecated` still
tells whether its removal was announced.

Reading is tolerant, since other tools write `deprecated` too. Anything but `true` means not deprecated, and then the other
two keywords are ignored. A reason or replacement that isn't text, or is blank, is ignored. A replacement isn't checked
against the fields when read. A field that refers to a repeated type (`$ref`) is deprecated only by its own keyword, not by
that of the type it points at.

Deprecation is schema content, so it's in `ContentHash` and publishing it reports the event as `Changed`. Without it nothing
is written and hashes stay as they are.

## Validator warnings

A rule that uses something deprecated stays valid and gets a warning at the place it's used:

| Used | Location | Message |
|---|---|---|
| Event | `$.eventType` | `Event 'orders/OrderPlaced' is deprecated. Use OrderConfirmed` |
| Field | the path | `Field 'oldPrice' of OrderPlaced is deprecated; use 'newPrice' instead. Excludes tax` |
| Context field | the path | `Field 'tier' of '@customer' is deprecated; use '@customer.level' instead.` |
| Action parameter | the parameter | `'to' is deprecated. Use recipients` |

- Every path the validator resolves is covered: conditions, action conditions, `$path` parameters and schedule reference
  paths, in the current and the previous state.
- The replacement is named as the rule would write it, with the root of the path it replaces: `$previous.oldPrice` becomes
  `$previous.newPrice`, and `@customer.tier` becomes `@customer.level`. Without the root, following the advice would read
  the event's current state. A context's replacement can only come from a hand-written schema.
- **One warning per path.** The path `customer.tier` uses `customer` too. If both are deprecated, the warning is about the
  innermost one, which has the most specific advice. A path below an untyped or repeated type still gets the warning of a
  deprecated field above it.
- When a scheduled action runs on a loaded subject, its paths are resolved on the subject's schema too. A field deprecated in
  both gets only the event's warning. One deprecated only in the subject's schema gets that.
- A path that doesn't resolve only gets its error.

## After the field is removed

`IncompatibleChange.ReplacedBy` (`replacedBy` in the document) keeps the replacement, taken from the schema when the change
is recorded. Deprecating a field isn't an incompatible change itself. The catalog problem then names the replacement:

> Field 'total' of event 'orders/OrderPlaced' was removed by 'orders-service' on 2026-12-03. Use 'grossTotal' instead in the
> rules that use it, or publish it as Number again.

- It's the last replacement declared for that path. Later publishes keep it as long as the entry exists. A field that was
  retyped first and deprecated afterwards gets its replacement when that is published.
- A retyped field that had a replacement names it too.
- If the replacement is itself removed later, the old entry still names it, and its own entry names the next one.
- #199 lists a removed object as one change, because it explains the fields inside it. It doesn't explain a field whose
  replacement is elsewhere, so **those are listed as well**: if `customer.tier` was replaced by `customerTier` and `customer`
  is removed, both `customer` and `customer.tier` are reported. If the replacement was `customer.level`, it's gone too, so
  only `customer` is reported.
- The reason isn't recorded, only the replacement.

## Compatibility

Only additions: `EventBuilder.Deprecated`, `FieldBuilder.Deprecated`, the `Field` overload and init or get-only properties.
`FieldBuilder` stays non-generic. The document stays at format version 1. A 0.9 host ignores the keywords. Documents from
0.9 load with the same hash. A hand-written schema that already had `deprecated: true` now causes warnings.

## Verification

- Round trip of events and nested fields with reason and replacement; serialized names under a naming policy and
  `[JsonPropertyName]`; either order of calls; unchanged hash without deprecation, literal 0.9 document included.
- Foreign and malformed `deprecated` values.
- Every invalid replacement and its message.
- Warnings for conditions, action conditions, `$path` parameters, reference paths, contexts, loaded subjects and action
  parameters; exactly one per path; none for other rules.
- Deprecate, migrate, remove: the problem names the replacement, also after later publishes, for nested fields and for
  retyped ones.

## Not in this slice

Rewriting rules, removal dates, blocking the use of deprecated fields, recording the reason after removal.

## Deviations

None.
