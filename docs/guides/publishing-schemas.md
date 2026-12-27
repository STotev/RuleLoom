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
app.MapRuleLoomReceiver().RequireAuthorization("schema-publishers");
```

The endpoint's path is part of the protocol, so there's nothing to agree on with the producers except this application's address.

**Who may publish is up to you.** RuleLoom adds no authorization of its own. **Unless you secure the endpoint, anyone who can
reach it can replace or remove the event schemas**, and rules on removed events stop. `schema-publishers` is a policy that your
application defines, next to its authentication. The method returns the endpoint, so all of ASP.NET Core's conventions work.

A caller that may publish can publish **any** scope, so one that is configured with another service's scope would replace
that service's events. If your services need to be protected from each other, let the policy check the scope too, ignoring case:

```csharp
builder.Services.AddAuthorization(o => o.AddPolicy("schema-publishers", policy => policy.RequireAuthenticatedUser().RequireAssertion(context =>
    context.Resource is HttpContext http && CanPublish(context.User, (string?)http.GetRouteValue("scope")))));
```

The endpoint only needs a catalog store, which it gets from the request's DI scope. A receiver that doesn't run rules can
register one without `AddRuleLoom`: `services.AddScoped<ICatalogStore, MyStore>()`. The
[EF Core store](schemas-and-contexts.md#12-the-catalog-in-postgresql-with-ef-core) needs `AddRuleLoom`.

Documents can have up to 1 MB, scopes and event names up to 256 characters, and field paths as rules write them
(`customer.address.city`, `lines[].sku`) up to 500. The same goes for the replacement of a deprecated field. Over all fields,
the path and the event's name can add up to 1,000,000 characters. That's 25,000 fields with 40 characters each, more than a
document from `AddRuleLoomPublishing` normally has in 1 MB. Only the document's size can be changed:

```csharp
app.MapRuleLoomReceiver().WithMetadata(new RequestSizeLimitAttribute(5_000_000));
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
    .ForScope("orders")
    .AddEvent<OrderPlacedSchema>()
    .AddEvent<OrderPaidSchema>()
    .UseHttp(http =>
    {
        http.Endpoint = new Uri("https://rules.example.com");
        http.Client.AddHttpMessageHandler<TokenHandler>();
    }));
```

The producer doesn't need `AddRuleLoom`.

- **Add every event of the scope.** A published event that is missing from the list is marked removed. That's why there is no
  assembly scanning: a class that a scan skips would remove a live event.
- **Use the options your events are serialized with.** Schemas name fields as `JsonSerializerDefaults.Web` does
  (`grossTotal`), which is also the default of `EventState.Capture` and `RuleEvent.ToJson`. If you serialize events with other
  options, pass the same ones to `UseJsonOptions(options)`, or rules won't find the fields.
- **`Endpoint` is the receiver's address**, without the protocol's path. If a reverse proxy serves the receiver under a path,
  include that: `https://example.com/rules-app`. Use `https`. Redirects aren't followed, because custom headers would be sent to
  the new address too.
- **`Client` is an `IHttpClientBuilder`.** For a fixed header use
  `http.Client.ConfigureHttpClient(c => c.DefaultRequestHeaders.Add("X-Api-Key", key))`.

**When it publishes.** In the background, each time the application has started. Publishing the same schemas again changes
nothing. A missing scope, publisher or event and an invalid schema stop the application from starting. After that, nothing about
publishing affects it.

**When it fails** over HTTP:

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

### Publish another way

`UseHttp` is one way to publish. For another one, write an `ISchemaPublisher`. This one writes a file, for example in a build
pipeline:

```csharp
public sealed class FilePublisher(IHostEnvironment environment) : ISchemaPublisher
{
    public async Task<SchemaPublishResult?> PublishAsync(SchemaPublication publication, CancellationToken cancellationToken)
    {
        var path = Path.Combine(environment.ContentRootPath, $"{publication.Scope}.schemas.json");
        await File.WriteAllTextAsync(path, publication.Document, cancellationToken);
        return null;                                      // a file can't tell what changed
    }
}

builder.Services.AddRuleLoomPublishing(p => p
    .ForScope("orders")
    .AddEvent<OrderPlacedSchema>()
    .UsePublisher<FilePublisher>()
    .PublishOnlyOnDemand());                              // the pipeline calls PublishRuleLoomSchemasAsync()
```

A publisher makes one attempt and nothing else. RuleLoom builds and checks the document, publishes after startup, tries again
and logs. For that it needs to know what went wrong:

- **Throw a `SchemaPublishException`** with the reason, and whether another attempt can succeed. The reason is logged, so keep
  credentials out of it.
- **Any other exception** counts as temporary. Only its type is logged, because its message can contain credentials.
- **Return a `SchemaPublishResult`** if the other side knows what changed. RuleLoom logs the removed events from it.

It's a singleton, so for scoped services such as a `DbContext` inject `IServiceScopeFactory`. An application has one publisher.

## 3. Check what a publish removed

The producer logs a warning with every event that the publish removed, and says which of them weren't
[deprecated](evolving-event-schemas.md#deprecate-a-field-or-an-event) first, so nobody writing rules was warned:

> Publishing scope 'orders' removed events, so rules on them no longer run: OrderDraftSaved, OrderArchived. Removed without
> having been deprecated: OrderArchived

The receiver logs the same. Look there if the producer lost the answer, for example to a timeout: its next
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
    .ForScope("orders")
    .AddEvent<OrderPlacedSchema>()
    .UseHttp(http => http.Endpoint = new Uri("https://rules.example.com"))
    .PublishOnlyOnDemand());                    // instances don't publish when they start

await using var app = builder.Build();          // disposing it writes the last log entries

if (args.Contains("--publish-schemas"))         // a step of the pipeline: dotnet Orders.dll --publish-schemas
{
    await app.Services.PublishRuleLoomSchemasAsync();
    return;
}
```

`PublishRuleLoomSchemasAsync` makes one attempt, returns what changed, and throws a `SchemaPublishException` when it fails, so
the step fails too. Run the step before the new version starts when it adds events or fields, and after the old version has
stopped when it removes them.

| | In the background (default) | From the pipeline |
|---|---|---|
| Setup | None | A step with access to the receiver |
| Receiver is down | Retried until it's back | The step fails; repeat it |
| Old instance restarts or tries again during a deployment | Publishes older schemas | Publishes nothing |

## 5. When a scope is already taken

Every scope in the store has a [source](../../GLOSSARY.md) that owns it. For a scope published over HTTP, that's the scope's own
name, whichever service publishes it. So another service can take the scope over without a change in the store. If your policy checks the scope, update it.

`409` means that the scope's events came from somewhere else:

- **A host defines, or used to define, them in its own code.** Remove them from the code first. The store still has them.
- **A host stored them** with `ReplaceScopeAsync` and a source of its own.

Then hand the scope over in a host's code, for example in an operational script, and start the producer again:

```csharp
await store.ReassignScopeAsync("orders", "orders");      // the scope, and its new source: the same name
```

A publish can't empty a scope either. That's also possible only in a host's code.

## The HTTP contract

`PUT /ruleloom/v1/scopes/{scope}` with a catalog document that has only events, as `SchemaCollection.ToJson()` writes it. A source,
publish time or removal in the body is ignored.

| Status | Meaning |
|---|---|
| `200` | Stored. The answer lists what changed; every list is empty when nothing did |
| `400` | Not a catalog document, no events, an event of another scope, other sections with content, a scope, name, field path or replacement that is too long, too many fields, or a name the store can't keep |
| `401`, `403` | Refused by your application's authorization |
| `409` | The scope has events that a host's code defines, or stored under another source |
| `413` | The document is too large |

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

Errors are problem details and store nothing.
