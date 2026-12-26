# Recording and reporting incompatible schema changes

**Issue** [#199](https://github.com/STotev/RuleLoom/issues/199) in [#190](https://github.com/STotev/RuleLoom/issues/190).
Follows [scope snapshots](2026-11-29-scope-snapshots-design.md) and
[complete ownership transfers](2026-12-25-catalog-write-back-design.md).
**Breaking:** no.

## Problem

A publish that removes or retypes a field is only listed as `Changed`. Nobody sees which field broke, and after the next
publish the old shape is gone. RuleLoom should detect the change, record it and warn for as long as it lasts. It never
blocks the publish or rewrites rules.

## What counts as incompatible

A change is compatible when rules written for the old type **keep their meaning with the new type**. It isn't enough that
they still run. Field types are compared as rules see them in published JSON state, not as CLR types.

| From | To | Reported | Why |
|---|---|---|---|
| any type | the same type | no | |
| `Integer` | `Number` | no | The same whole numbers stay valid and numbers compare by value |
| `Number` | `Integer` | **yes** | Rules keep running but can compare against the wrong amounts, e.g. when decimal amounts become integer cents |
| `Enum` | `String` | no | A text enum's values are the same JSON text, compared the same way, with no unit or scale that could change; different values are an enum-value change, out of scope. See the limit below |
| `String` | `Enum` | no | The same |
| `Any` | any other type | no | `Any` promised nothing, so no rule loses a promise. The validator now checks rules against the real type |
| any other type | `Any` | **yes** | The value may now be anything. Without this, `String` → `Any` → `Integer` would hide a change |
| `Date` | `DateTime` | **yes** | A date compares by day, a date-time as a moment ([ADR 0004](../adr/0004-time-zone-and-calendar-dates.md)): `changed` and comparisons with a date-time give other results |
| `DateTime` | `Date` | **yes** | The time is lost, so `gt` on the same day changes from true to false |
| `String` | `Date`, `DateTime` | **yes** | Dates never equal or order against ordinary text |
| `Date`, `DateTime` | `String` | **yes** | The value may be text that isn't a date |
| anything else | | **yes** | The values never match, or paths into the field stop resolving |

The relation is transitive, so a change can't be hidden in steps: if A → B and B → C are compatible, so is A → C. It isn't
symmetric, so undoing a compatible change can itself be incompatible (see [sequences](#sequences)).

**Limit:** a numeric enum (`{ "type": "integer", "enum": [1, 2, 3] }`) also reads as `Enum`, so changing it to text or back
isn't reported although the values no longer match. C# schemas never produce one, since a .NET enum written as a number is
an `Integer`; only hand-written JSON schemas can.

- **Removed fields** are reported, at any depth. Objects are compared field by field and arrays by their items.
- **`IsNullable` and `IsRequired`** are not reported. The type stays, and rules already have defined results for `null` and
  for a missing field (never equal to a value, never ordered), because state can lack any field.
- **Names** match as rule paths do (`FieldDefinition.Find`), so a change of case isn't reported, but a name that becomes
  ambiguous is a removal.
- **Labels, descriptions, enum values, added fields** are not reported. Neither are contexts and the subject: the validator
  and the existing catalog problems cover them.
- **Names no rule path can contain** (empty, or with `.`, `[` or `]`) are skipped.
- **An object that loses its declared fields** (it became a dictionary or a repeated type) reports those fields as removed:
  the schema no longer promises them.

## What is recorded

`EventSchemaDefinition.IncompatibleChanges` lists the current changes, each an `IncompatibleChange`: `EventType`, `Path`,
`From`, `To` (`null` when removed), `Source` and `ChangedAt`. Paths are written `customer.tier`, `lines[].sku`, `tags[]`.
They're stored in the event's document, outside `ContentHash`:

```json
"x-ruleloom-incompatible-changes": [
  { "path": "total", "from": "number", "to": "string", "source": "orders-service", "changedAt": "2026-12-01T09:00:00.0000000+00:00" },
  { "path": "customer.tier", "from": "string", "source": "orders-service", "changedAt": "2026-12-01T09:00:00.0000000+00:00" }
]
```

There is **one entry per path**, updated by each publish that stores a new version:

- `From` is the type just before the change that created the entry, and doesn't move while the entry exists.
- `To` is the current type. When the type changes again, `To`, `Source` and `ChangedAt` follow, so `String` → `Integer` →
  `Boolean` is one entry from `String` to `Boolean`, dated at the second change.
- The entry is **dropped when the field's type is compatible with `From`** again. Rules written meanwhile for the type in
  between aren't tracked.
- `Source` is who made the change. It stays when the scope changes owner.

**Fields inside a removed or retyped object or array** get entries of their own, because the object may come back with
another shape and its old one is no longer stored. They're listed publicly only while the field above them is the object or
array they belong to; otherwise its own change explains them. If a changed field returns to its original type, entries for what it held in between are
dropped with it.

`Published(source, at)` removes the keyword, like the removal time, so a producer can't set it. Entries that can't be read
are ignored, since informational data must not stop a catalog from loading; this also lets later versions add members.
[#200](https://github.com/STotev/RuleLoom/issues/200) can add the replacement to the entry when it's recorded from the old
field. An init property and a JSON member are both additive.

### Sequences

Each publish is compared with the version before it, and an existing entry with its `From`, always from old to new:

| Types published | Entry afterwards | Why |
|---|---|---|
| `Number` → `Integer` → `Number` | none | Reversed |
| `Integer` → `Number` → `Integer` | `Number` to `Integer` | Rules may have been written for decimal amounts in between. It clears when the field is `Number` again |
| `Number` → `Any` → `Integer` | `Number` to `Integer`, dated at the second change | `Integer` isn't compatible with `From`. The same goes for `String` or a removal in the middle |
| `Integer` → `Any` → `Number` | none | `Number` is compatible with `From`, as if it had changed directly |
| `Integer` → `String` → `Number` → `Integer` | `Number` to `Integer` | `Number` cleared the first entry; the last step is a new change |
| `Integer` → `Number` → `String` → `Integer` | `Number` to `Integer` | `From` is the wider type that rules could last rely on |

## `ApplyTo`

| Stored event | Recorded changes |
|---|---|
| None | None |
| Unchanged | The stored version is kept, with its changes |
| Changed | Compared with the stored version; still-current changes are carried over |
| Missing from the snapshot | Marked removed; its changes stay in the document |
| Removed, published again | Compared with the version that was removed, so a different shape is reported |
| Taken over by another source | As above; changes made now carry the new source |
| `ReassignScopeAsync` | Kept as they are |

`ScopeReplacement.IncompatibleChanges` (an init property, empty by default) lists what **this** publish changed, so an
unchanged retry returns none. The current ones are on each event. Removed events stay in `Removed`.

## Catalog problems

Every current change of a stored event becomes a `CatalogProblem` of kind `Event`, for example:

> Field 'customer.tier' of event 'orders/OrderPlaced' was removed by 'orders-service' on 2026-12-01. Change the rules that use it, or publish it as String again.

They're informational: nothing in the engine, contexts or validator depends on them. `RuleValidator` still judges each rule
against the current schema, so it reports rules whose paths or types no longer fit. It can't see that a rule means something
else now: after `Number` → `Integer`, `Date` ↔ `DateTime` or any type → `Any`, a `gte` rule passes without a warning and
needs a manual check. The validator doesn't warn about recorded changes, because the warning would stay on rules that were
already corrected. A removed event keeps its single existing problem, without its fields' changes, and an event
that code defines gets none because code wins. `Catalog.ToDocument` includes them under `problems`.

## Compatibility

Additive API. The document stays at format version 1, documents without the keyword load as before, and hashes don't change.
`CatalogProblem`s used to mean something was broken for certain; hosts that treat any problem as fatal now also see
informational ones. They can tell them apart by `Events[].IncompatibleChanges`: each is exactly one problem.

A 0.9 host ignores the keyword but includes it in its hash. If it applies a snapshot itself to a schema with recorded
changes, it reports the event as changed and loses them. Upgrade every host that publishes into the store.

## Verification

- Every `FieldType` pair against the table, that the relation is transitive, and the sequences above.
- `ApplyTo`: removed, retyped, nested and array-item changes; nullable, required, label, case and added fields not reported;
  unchanged retry, unrelated publish, reversal, a type changed twice, an object that returns with another shape, an event
  that returns with another shape, transfers, a producer sending the keyword.
- Documents: a literal 0.9 document loads with the same hash; the keyword round-trips; unreadable entries are ignored.
- Catalog: the problems and their messages, by scope and in the document; rules that don't use the field validate and run;
  code-defined and removed events add none.

## Not in this slice

Listing affected stored rules, acknowledging problems, enum-value changes, revision history (#193), deprecation (#200).

## Deviations

`Number` to `Integer` was first treated as compatible because rules on it keep running. The maintainer decided on
2026-12-26 that it's reported, since those rules may compare against the wrong amounts.

Two choices go beyond the exemption first listed in the issue (`Integer` to `Number`). The maintainer confirmed both on
2026-12-26:

- `Enum` ↔ `String` isn't reported, because a text enum and plain text are the same JSON values and rules compare them the
  same way.
- `Any` → any type isn't reported, because `Any` made no promise that a rule could rely on. The validator now checks those
  rules, which it couldn't before.
