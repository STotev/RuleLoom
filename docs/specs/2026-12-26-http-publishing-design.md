# Publishing a scope's schemas over HTTP

**Issue** [#194](https://github.com/STotev/RuleLoom/issues/194) in [#190](https://github.com/STotev/RuleLoom/issues/190).
Builds on [scope snapshots](2026-11-29-scope-snapshots-design.md), [refresh](2026-12-25-catalog-refresh-design.md),
[incompatible changes](2026-12-25-incompatible-changes-design.md), [deprecation](2026-12-26-deprecation-design.md) and the
[EF Core store](2026-12-26-ef-core-catalog-store-design.md).
**Breaking:** no.

## Problem

A service that only raises events has no supported way to send its schemas to the service that runs the rules. Every
consumer would write its own endpoint, client, retries and ownership checks.

## Receiver

`RuleLoom.AspNetCore`, separate from `MapRuleLoom`:

```csharp
app.MapRuleLoomReceiver().RequireAuthorization("schema-publishers");
```

It maps `PUT /ruleloom/v1/scopes/{scope}`. **The path is part of the protocol**, as `/v1/traces` is in OpenTelemetry's: neither
side can change it, and the producer only gets the receiver's address. `v1` is the protocol's version. The document has its own.

`MapRuleLoomReceiver` returns the endpoint's convention builder. It needs an `ICatalogStore` in the service collection, resolved
from the request's scope, and nothing else of RuleLoom. Mapping throws when none is registered.

**Authorization is the application's.** RuleLoom adds none, like `MapRuleLoom`: whether and how to secure the endpoint is the
application's decision, with ASP.NET Core's own conventions, and the guide says that it's open otherwise. A policy can check the
scope through the route value `scope`; ASP.NET Core passes the `HttpContext` to it as the resource.

**The source is the scope's own name.** The store needs a source to tell a scope's owner. Teams agree on who has which scope, so
the receiver doesn't ask who the caller is. The protection for events defined in code, or stored by a host under another source,
stays: `409`. What's given up: a producer that is configured with another service's scope replaces its events, unless the policy
checks the scope. The receiver's log and the producer's answer name what was removed. Sources per caller can be added later as an
option; scopes that are already published would then have to be reassigned once.

Steps, in this order. Nothing is stored unless all of them succeed:

1. **Authorize**, if the application requires it, before the body is read.
2. **Check the scope**: at most 256 characters, none of them control characters. It's repeated for every event and problem.
3. **Read the body**, a catalog document (`SchemaCollection.ToJson()`), up to the size limit.
4. **Check it.** It has at least one event, no content in other sections (`timeZone`, `contexts`, `variables`, `operators`,
   `actions`, `problems`), and no event of another scope. Scopes are compared like `EventKey` does, ignoring case. An event
   without a scope is put in the URL's scope, as `CatalogScopeSnapshot` does.
5. **Apply it**: `ReplaceScopeAsync` with a new `CatalogScopeSnapshot`, stamped with the receiver's `TimeProvider`.
   `reassignOwner` is never set, so a transfer is only possible in host code. The snapshot's constructor already drops the
   source, time, removal and recorded changes that the body claims.

The scope is stored as the URL spells it. That's the spelling that was authorized.

### Answers

| Status | When |
|---|---|
| `200` | Stored, or unchanged. The body is a `SchemaPublishResult` |
| `400` | Not a catalog document, no events, an event of another scope, other sections, a scope or names over [their limits](#receiver), or refused by the store (a name that is too long or contains a NUL character) |
| `401`, `403` | From the app's authorization, if it has any |
| `409` | The scope belongs to another source, or has events defined in a host's code |
| `413` | Larger than the limit |

```json
{
  "added": ["OrderShipped"],
  "changed": ["OrderPlaced"],
  "removed": ["OrderDraftSaved", "OrderArchived"],
  "removedWithoutDeprecation": ["OrderArchived"],
  "incompatibleChanges": [
    { "eventType": "OrderPlaced", "path": "total", "from": "number", "replacedBy": "grossTotal", "source": "orders", "changedAt": "2026-12-26T09:00:00+00:00" }
  ]
}
```

- `removedWithoutDeprecation` is how the producer learns which removals weren't announced: the removed events whose last
  published version wasn't deprecated. The receiver reads it from `ScopeReplacement.Events`; the producer no longer has them.
- An unchanged retry returns five empty lists.
- The body always has these names, whatever JSON options the receiving app uses. Producer and receiver share one type.

Errors are problem details. They describe the request and never stored data: a `409` says that the scope has another owner,
not who. The receiver logs the owner. Anything unexpected, such as a database failure, isn't caught, so it becomes the app's
usual `500` and stores nothing.

An `ArgumentException` from the store is a `400`, because that's how the EF Core store refuses names over 256 characters and
names with a NUL character, which PostgreSQL can't store. A `500` would make producers retry forever. The answer doesn't
include its message; the receiver's log does.

**Size limit.** 1 MB, hundreds of events. The endpoint counts the bytes itself, so it also holds for requests without a
`Content-Length` and on every server. A `413` that the server itself raises gets the same answer and log entry. An app
changes it with ASP.NET Core's own metadata, for example `.WithMetadata(new RequestSizeLimitAttribute(5_000_000))` on the
returned builder. No RuleLoom option.

**Name limits.** An event's name and a field's path are repeated for every field that a publish removes or retypes: in the store,
the answer and the catalog of every host. Without limits, 64 KB with one long name became 86 MB in the store. So the endpoint
answers `400` to:

- an event name over 256 characters, as in the EF Core store,
- a field path over 500 characters, written as rules write it, with nested names and `[]`,
- a replacement (`x-ruleloom-replaced-by`) over 500 characters or with control characters,
- a document whose fields add up to more than 1,000,000 characters, each counted with its path and its event's name.

The last one is far from normal schemas. In documents as RuleLoom writes them, 1 MB of realistic events had 80,000 to 680,000
characters. Compact JSON written by other tools can reach it, with long names and no labels or descriptions.

These aren't options, and raising the size limit doesn't change them. They apply only to this endpoint: schemas from a host's own
code are trusted.

Everything else that a producer sends is bounded, or isn't repeated:

| Text | Repeated for | Bounded by |
|---|---|---|
| Event name | every changed field in the answer; every problem of the event in the hosts' catalogs; removed events in the logs | 256 characters, and the total above. For contexts, the 1 MB: 105,000 contexts with a missing provider took 0.3 GB in a host |
| Field path | its change, in the store, the answer and the catalog problems | 500 characters, and the total above |
| Replacement | every change of a field that the new one matches | 500 characters. Not by the total, see [the answer's size](#the-answers-size) |
| Scope, which is also the source | every event, change and problem | 256 characters |
| Deprecation reason, label, description, enum values | nothing: they stay with their field or event | the 1 MB |

The producer's log names at most 50 changes, without replacements. Reasons for a refusal are cut after 500 characters.

**Known limit: recorded changes add up.** A field that is removed stays recorded until it's back with a compatible type, as
[designed](2026-12-25-incompatible-changes-design.md). A producer that renames everything with each publish adds one entry per
field each time. A publish of the default size that renamed 105,000 fields added 16 MB to the store. Five such publishes and a
sixth that brought fields back with another type left 37 MB and needed 2 GB of memory on the receiver.

A new field also matches all recorded ones that differ from it only in case, and each of them gets its replacement. After one
publish with 37,000 such fields, a second one with the longest replacements left 25 MB in the store, or 116 MB with emoji, which
JSON escapes. After five, it left 126 MB and needed 2.7 GB. Anyone who may publish can do this, so an endpoint
that others can reach should be secured.

**References.** Fields that have a `$ref` to the same target share what was read from it, such as a long list of enum values. A
reference isn't expanded: the field gets its target's type but not its fields. So definitions that refer to each other can't
grow, and the number of fields needs no limit of its own.

**Large scopes.** 1 MB can hold 35,000 minimal events, or one event with 90,000 fields. Comparing every pair would hold the
store's lock for a long time and slow down every host that loads the result. So the snapshot, its comparison with the stored
events and the answer look events up by `EventKey`, and `SchemaChanges` looks up fields by name and recorded changes by the
paths above them. The results are the same.

**Two callers at once.** The store applies one after the other, and the last one wins.

## Producer

`RuleLoom.Extensions.DependencyInjection`, with or without `AddRuleLoom`:

```csharp
services.AddRuleLoomPublishing(p => p
    .ForScope("orders")
    .AddEvent<OrderPlacedSchema>()
    .UseHttp(http => http.Endpoint = new Uri("https://rules.example.com")));
```

| Member | |
|---|---|
| `ForScope(string)` | Required. A scope that can't be part of a URL path (`.`, `..` or with `/`) is refused |
| `AddEvent<TSchema>()` | One event. At least one is required |
| `UseJsonOptions(JsonSerializerOptions)` | The options the events are serialized with, as on `CatalogBuilder`. `JsonSerializerDefaults.Web` unless set, the same default as `EventState.Capture` and `RuleEvent.ToJson` |
| `UsePublisher<TPublisher>()`, `UsePublisher(Func<IServiceProvider, ISchemaPublisher>)` | Required, once. How to publish |
| `UseHttp(Action<SchemaHttpOptions>)` | An extension method that calls `UsePublisher` with the HTTP publisher. `Endpoint` is the receiver's address, to which the protocol's path is added, also after a path of its own. `Client` is the `IHttpClientBuilder` for headers and handlers |
| `PublishOnlyOnDemand()` | Turns background publishing off |

Like `AddRuleLoom`, every `AddRuleLoomPublishing` call configures the same publication, so modules can each add their events.
Another scope or a second publisher throws: events under the wrong scope would remove others. One application publishes one
scope.

**Publishers.** `ISchemaPublisher` makes one attempt to send a `SchemaPublication`, the scope and its document. It returns a
`SchemaPublishResult`, or `null` when the destination can't tell what changed, and throws a `SchemaPublishException` that says
whether another attempt can succeed and how long to wait. Everything else is shared: building and checking the document, when to
publish, retries and logging. Any other exception is a temporary failure that is logged by its type only. HTTP uses nothing that
another package couldn't: files, gRPC or a message bus can be added the same way, each as an extension method. The interface is
in `RuleLoom.Schemas`, next to `ICatalogStore`. A publisher limits its own attempts' time, because only it knows what is normal.

**Startup.** The document is built once, when the host starts. A missing scope, publisher or event and an invalid schema throw
there and stop the host, also with `PublishOnlyOnDemand()`. Publishing itself begins once the application has started, in a
background service. So an instance that fails to start doesn't publish. No failure after that reaches the host.

**`services.PublishRuleLoomSchemasAsync()`** makes one attempt, without retries, and returns the `SchemaPublishResult`. It
works without a running host, for a deployment pipeline. Any failure is a `SchemaPublishException`. When
the receiver answered, its inner exception is an `HttpRequestException` with the `StatusCode`. An exception from the app's own
handlers or publisher is named in the message but not attached, for the reason below: pipelines print unhandled exceptions.

### One attempt over HTTP

- A `PUT` of the same bytes each time, through a named `IHttpClientFactory` client, with `Expect: 100-continue`. So a refused
  caller doesn't send the document, and a `413` arrives as such. Without it, Kestrel closes the connection while a large
  document is still being sent, which looks like a network error and would be retried forever. `HttpClient` waits one second
  for the receiver's answer before it sends the document anyway. A proxy that answers `417` is a permanent failure; the guide
  says so.
- **30 seconds**, answer included, measured with the app's `TimeProvider`. A shorter `HttpClient.Timeout` set by the app
  applies too.
- **Redirects aren't followed.** `HttpClient` would send custom headers, such as an API key, to the new address and turn some
  `PUT`s into `GET`s. Cookies aren't kept either.
- At most 60 MB of an answer is read, and only of a `200` (see [the answer's size](#the-answers-size)). A larger one is a
  permanent failure: it would be as large the next time.
- **Incompatible changes that can't be read are skipped**, so an older producer accepts the answer of a newer receiver that knows
  more field types. They're informational, and `SchemaChanges` treats stored ones the same way. The five lists are required.

| Outcome | Treated as |
|---|---|
| `200` with a `SchemaPublishResult` | Published |
| `408`, `429`, any `5xx`, no connection, no answer in time, any exception from the app's handlers (a token service that is down) | Temporary: retried |
| Any other `4xx` | Permanent |
| `3xx` | Permanent: the address is wrong. The log asks for the final one |
| Another `2xx`, or a `200` with anything else in it | Permanent: a proxy or another application answered, so nothing proves that the schemas were stored |

A permanent failure logs one error and stops until the next start.

### The answer's size

The producer's limit must not turn a stored publish into a failure. It's above the largest answer that a document of the default
size can cause while each new field takes the place of at most one stored and one recorded field:

- The shortest field takes 7 bytes (`"a":{},`), so 1 MB holds at most 150,000.
- A publish can then change the fields of two versions at once: those that it removes, and those that it brings back with
  another type. That's 300,000 entries. Without names, an entry has about 120 bytes, or 150 with a long source: 45 MB.
- The paths and event names of each version have at most 1,000,000 characters, and JSON needs at most 6 bytes for one, for example
  for a control character: 12 MB.

Together that's 57 MB, so the limit is 60 MB. Fields are the worst use of the document's bytes: event names and replacements add
less for each. The largest such answer in a test was 31 MB.

**Fields that differ only in case can pass it.** Many old fields, also ones recorded over several publishes, can match one new
field. Each gets an entry with the same replacement, of up to 500 characters:

- After one publish, that's at most 55,000 entries, because a field with a type takes about 19 bytes. With 650 bytes each it's
  36 MB, but with a replacement of characters that JSON escapes, such as emoji, 3 KB each and 170 MB. A test got 112 MB.
- After several, there's no limit on the entries. Five publishes gave 117 MB without emoji.

The limit stays at 60 MB anyway. No value covers every case, and a larger one would let any wrong answer use up the producer's
memory. It takes tens of thousands of fields that differ only in case, which only a producer that does it on purpose has. **The
publish is stored then**, and the producer logs one error that says so.

### Delays

After the *n*th failure in a row: 2 seconds × 2^(n−1), at most 5 minutes, minus up to 20% at random so that instances spread out.
`Retry-After`, in seconds or as a date, on any temporary answer can only make that longer, up to **one hour**. A larger value
counts as an hour: a mistake there must not stop publishing for days. There's no limit on the number of attempts. Shutdown
ends a wait or an attempt at once, without logging a failure.

### Several instances

Every instance publishes when it starts. The same schemas change nothing, so the second answer is empty. Different ones
replace each other and the last one wins. During a rolling deployment an old instance can publish its older schemas after a new
one: when it restarts, or when it was waiting for its next attempt, up to 5 minutes or an hour with `Retry-After`. That can
remove a new event until a new instance starts, and nothing corrects it if all of them already have. The guide says so, with the
remedy: restart one new instance or make the one-off call after the rollout. It recommends the call from the pipeline with
`PublishOnlyOnDemand()` where that matters.

### Logging

Category `RuleLoom.Publishing`, on both sides.

| Level | Producer | Receiver |
|---|---|---|
| Information | Published, with the added and changed events | Published, with counts |
| Warning | The removed events, and which weren't deprecated; the incompatible changes; a temporary failure and the next attempt | The removed events, and which weren't deprecated; a refused document or a conflict, with the reason |
| Error | A permanent failure | |
| Debug | | The exception with which the store refused a publish, for its stack trace |

Never logged: headers, tokens, bodies.

- `HttpClient`'s own loggers are removed from the client, because they can write headers. An app can add them again.
- A failure over HTTP names the address. The address can't contain a user, password, query or fragment; `UseHttp` refuses one, without repeating it.
- Error bodies aren't read. The log explains the status in RuleLoom's own words and points to the receiver's log.
- The warning about incompatible changes names the first 50 and says how many more there are. The receiver has all of them as
  catalog problems. Removed events are always all named.
- An exception is logged by its type. Its message is added only if it's a network error of .NET itself, but not a proxy's, which
  quotes the proxy's address with its password. Others can contain a token: a header with a line break fails with a `FormatException` that quotes it.
- The receiver names removed events too, because the producer never learns of them when the answer is lost: the retry changes
  nothing.
- The receiver's reason for a `400` can name an event or a field. It never contains the body, and it's cut after 500 characters
  in the log and in the answer, because a name can be as long as the document. Refused callers aren't logged,
  since an anonymous caller chooses the scope in the URL.

## Public API

| Package | Members |
|---|---|
| `RuleLoom.Schemas` | `ISchemaPublisher`, `SchemaPublication`, `SchemaPublishException`; `SchemaPublishResult`: `Added`, `Changed`, `Removed`, `RemovedWithoutDeprecation`, `IncompatibleChanges`, `ToJson()`, `Parse(string)` |
| `RuleLoom.Extensions.DependencyInjection` | `AddRuleLoomPublishing`, `PublishRuleLoomSchemasAsync`, `SchemaPublishingBuilder`, `UseHttp`, `SchemaHttpOptions` |
| `RuleLoom.AspNetCore` | `MapRuleLoomReceiver` |

The result is a portable document, so it's in `RuleLoom.Schemas` with the others, which adds no dependency.

**New dependency:** `Microsoft.Extensions.Http` 10.0.5 (MIT) in `RuleLoom.Extensions.DependencyInjection`.

## Compatibility

Only additions. The catalog document stays at format version 1. A receiver that reads only an older format answers `400`.
Applications that don't call the new methods behave as before.

## Verification

- Producer and receiver together over `TestServer`: publish, unchanged retry, additive change, removal, reintroduction,
  another scope untouched, and a running host after a refresh.
- Rejections, each comparing the store's version and content before and after: anonymous, refused, authorized for another scope,
  malformed, empty, other sections, another scope's event, too large with and without `Content-Length`, owned by another
  source, defined in code. A body with a forged source, time and removal.
- Retries with a manual clock and a stub handler: delays and their limit, `Retry-After`, each class of answer, the timeout,
  shutdown during a wait and during an attempt, the one-off call.
- Logs that contain no secret, checked with secrets in headers, address, proxy, bodies and exceptions.
- A publisher that isn't HTTP: retries, failures, cancellation and the one-off call.
- The PRD's combined test against PostgreSQL 15 and 19: publish over HTTP, restart the receiver, refresh a running host, and
  run a rule on state captured with `EventState.Capture`.

## Not in this slice

Built-in API keys, sources per caller, a message-bus publisher, a queue, assembly scanning, several scopes per application, refreshing the
receiver's own catalog right after a publish (its next check does), a sample.

## Deviations

- **Changed in the maintainer's review (2026-12-27).** The path is fixed; before, the receiver chose a prefix and the producer had
  to repeat it. How to publish is a strategy, `ISchemaPublisher`, and HTTP one of them. The issue first derived the source from the authenticated caller, with a
  function of the application; that was more than most applications need, so the source is the scope's name. RuleLoom
  doesn't require authorization itself; that would be an assumption about the application.
- The issue's roadmap and vision updates aren't part of this change. They follow in a separate documentation PR.
