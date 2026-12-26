# Publishing schemas between services

When one service raises events and another runs the rules, the second one needs the first one's event schemas. The
**producer** publishes its [scope](../../GLOSSARY.md) over HTTP, and the **receiver** keeps it in its
[catalog store](schemas-and-contexts.md#10-keeping-the-catalog-in-a-store). Running hosts pick it up without a restart.

This is about schemas only. How the events themselves travel is up to you.

## 1. Receive schemas

```bash
dotnet add package RuleLoom.AspNetCore
```

```csharp
app.MapRuleLoomPublishing("/rules", async (http, scope) =>
        await CanPublish(http.User, scope) ? http.User.FindFirst("client_id")?.Value : null)
   .RequireAuthorization("schema-publishers");
```

This maps `PUT /rules/scopes/{scope}`. The function decides who may publish what:

- It returns the **source**, a stable name for the authenticated caller, or `null` to refuse. The first source that publishes a
  scope owns it, and from then on only that source can publish it.
- **Take the source from the caller's credentials**, never from a header, query or body that the caller can choose freely.
- **Check the scope.** A caller that may publish `payments` must not be able to claim `orders`. Compare scopes and sources
  ignoring case, as RuleLoom does.

The endpoint only needs a catalog store, which it gets from the request's DI scope. A receiver that doesn't run rules can
register one without `AddRuleLoom`: `services.AddScoped<ICatalogStore, MyStore>()`. The
[EF Core store](schemas-and-contexts.md#12-the-catalog-in-postgresql-with-ef-core) needs `AddRuleLoom`.

Documents can have up to 1 MB, event names up to 256 characters, and field paths as rules write them
(`customer.address.city`, `lines[].sku`) up to 500. The same goes for the replacement of a deprecated field. Over all fields,
the path and the event's name can add up to 1,000,000 characters. That's 25,000 fields with 40 characters each, more than a
document from `AddRuleLoomPublishing` normally has in 1 MB. Only the document's size can be changed:

```csharp
app.MapRuleLoomPublishing("/rules", GetSource).WithMetadata(new RequestSizeLimitAttribute(5_000_000));
```

A higher limit also raises the memory that a publish can need, on the receiver and on every host that loads the catalog. It
doesn't raise the limit of 1,000,000 characters. If you reach that one, split the scope: let each service, or each part of a large
one that you deploy on its own, publish its events in a scope of its own.

## 2. Publish schemas

```bash
dotnet add package RuleLoom.Extensions.DependencyInjection
```

```csharp
builder.Services.AddTransient<TokenHandler>();
builder.Services.AddRuleLoomPublishing(p => p
    .UseScope("orders")
    .AddEvent<OrderPlacedSchema>()
    .AddEvent<OrderPaidSchema>()
    .ToHttp(new Uri("https://rules.example.com/rules"), http => http.AddHttpMessageHandler<TokenHandler>()));
```

The producer doesn't need `AddRuleLoom`.

- **Add every event of the scope.** A published event that is missing from the list is marked removed. That's why there is no
  assembly scanning: a class that a scan skips would remove a live event.
- **Use the options your events are serialized with.** Schemas name fields as `JsonSerializerDefaults.Web` does
  (`grossTotal`), which is also the default of `EventState.Capture` and `RuleEvent.ToJson`. If you serialize events with other
  options, pass the same ones to `UseJsonOptions(options)`, or rules won't find the fields.
- `http` is an `IHttpClientBuilder`. For a fixed header use
  `http.ConfigureHttpClient(c => c.DefaultRequestHeaders.Add("X-Api-Key", key))`. Use an `https` address. Redirects aren't
  followed, because custom headers would be sent to the new address too.

**When it publishes.** In the background, each time the application has started. Publishing the same schemas again changes
nothing. A missing scope, address or event and an invalid schema stop the application from starting. After that, nothing about
publishing affects it.

**When it fails:**

| Failure | What happens |
|---|---|
| No connection, no answer within 30 seconds, `408`, `429`, `5xx`, an exception from your own handler | A warning, and another attempt after 2, 4, 8 seconds and so on, up to every 5 minutes. A longer `Retry-After` is respected, up to an hour |
| `400`, `401`, `403`, `409` or another `4xx`, a redirect, a `200` that doesn't come from the endpoint or has more than 60 MB | One error. There's no other attempt until the application starts again |

Logs are in the category `RuleLoom.Publishing`. They name the status but not the reason in the answer; the receiver's log has it.
They never contain headers, tokens or bodies.

- **`InvalidOperationException` while sending** usually means that a handler wasn't registered: `AddHttpMessageHandler<TokenHandler>()`
  also needs `AddTransient<TokenHandler>()`.
- **`417`**: the producer sends `Expect: 100-continue`, so that a refused document isn't sent at all. A proxy that answers `417`
  to that stops publishing until the application starts again. Configure the proxy to pass the header on, or publish past it.

## 3. Check what a publish removed

The producer logs a warning with every event that the publish removed, and says which of them weren't
[deprecated](evolving-event-schemas.md#deprecate-a-field-or-an-event) first, so nobody writing rules was warned:

> Publishing scope 'orders' removed events, so rules on them no longer run: OrderDraftSaved, OrderArchived. Removed without
> having been deprecated: OrderArchived

The receiver logs the same, with the source. Look there if the producer lost the answer, for example to a timeout: its next
attempt changes nothing, so it has no removals to report.

Another warning lists fields that were removed or retyped in ways existing rules may not work with: the first 50, and how many
more there are. On the receiving side both
are [catalog problems](schemas-and-contexts.md#10-keeping-the-catalog-in-a-store).

## 4. Roll out changes

1. Deploy the receiver first, then the producers.
2. Publish a new event or field before raising events with it. Hosts pick a publish up within about 10 seconds
   ([refresh](schemas-and-contexts.md#11-several-instances-and-hosts)).
3. Follow [evolving event schemas](evolving-event-schemas.md) to rename or remove anything.

**Rolling deployments.** Every instance publishes its own version of the schemas when it starts, and the last one wins. While old
and new instances run together, an old one can publish its older schemas after a new one has published:

- **It restarts.**
- **It's waiting for its next attempt**, because the receiver was down or busy. That can take up to 5 minutes, or an hour with
  `Retry-After`.

A new event is then marked removed, and rules on it stop, until a new instance starts. If all of them have already started,
nothing corrects it. So if old instances logged removals or failed attempts during the rollout, **restart one new instance once
the old ones have stopped**, or make the one-off call below. The same happens after a rollback, where it's what you want.

If that matters to you, publish once from the deployment pipeline instead:

```csharp
builder.Services.AddRuleLoomPublishing(p => p
    .UseScope("orders")
    .AddEvent<OrderPlacedSchema>()
    .ToHttp(new Uri("https://rules.example.com/rules"), http => http.AddHttpMessageHandler<TokenHandler>())
    .PublishOnlyOnDemand());                    // instances don't publish when they start

await using var app = builder.Build();          // disposing it writes the last log entries

if (args.Contains("--publish-schemas"))         // a step of the pipeline: dotnet Orders.dll --publish-schemas
{
    await app.Services.PublishRuleLoomSchemasAsync();
    return;
}
```

`PublishRuleLoomSchemasAsync` makes one attempt, returns what changed, and throws an `HttpRequestException` when it fails, so
the step fails too. Run the step before the new version starts when it adds events or fields, and after the old version has
stopped when it removes them.

| | In the background (default) | From the pipeline |
|---|---|---|
| Setup | None | A step with access to the receiver |
| Receiver is down | Retried until it's back | The step fails; repeat it |
| Old instance restarts or tries again during a deployment | Publishes older schemas | Publishes nothing |

## 5. Hand a scope over

A publish never takes over another source's scope and can't empty one. Both are only possible in a host's code, for example in an
operational script. After `sales-service` takes over from `orders-service`:

```csharp
await store.ReassignScopeAsync("orders", "sales-service");
```

A new owner that tried before this got a `409` and has stopped trying. Restart it, or make the one-off call.

`409` also means that a host defines, or used to define, events of the scope in its own code. Remove them from the code, and
then hand the scope over in the same way: the store still has them, without a source.

## The HTTP contract

`PUT {prefix}/scopes/{scope}` with a catalog document that has only events, as `SchemaCollection.ToJson()` writes it. A source,
publish time or removal in the body is ignored.

| Status | Meaning |
|---|---|
| `200` | Stored. The answer lists what changed; every list is empty when nothing did |
| `400` | Not a catalog document, no events, an event of another scope, other sections with content, a name, field path or replacement that is too long, too many fields, or a name the store can't keep |
| `401`, `403` | Not authenticated; refused by your function |
| `409` | The scope belongs to another source, or has events defined in a host's code |
| `413` | The document is too large |

```json
{
  "added": ["OrderShipped"],
  "changed": ["OrderPlaced"],
  "removed": ["OrderDraftSaved", "OrderArchived"],
  "removedWithoutDeprecation": ["OrderArchived"],
  "incompatibleChanges": [
    { "eventType": "OrderPlaced", "path": "total", "from": "number", "replacedBy": "grossTotal", "source": "orders-service", "changedAt": "2026-12-26T09:00:00+00:00" }
  ]
}
```

Errors are problem details and store nothing.
