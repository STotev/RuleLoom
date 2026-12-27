# Schemas and Contexts

Rules are written in a vocabulary: the events they react to, the data related to those events, the operators that
compare values, and the actions they run. RuleLoom keeps that vocabulary in a **catalog**. The engine runs rules on it,
the validator checks rules against it, and a rule-authoring UI shows it to the people writing rules.

This guide builds a catalog step by step, using the [ASP.NET Core sample](../../samples/RuleLoom.Samples.AspNetCore/)
as the running example: an online shop whose rules react to orders and look up the customer's loyalty profile and order
history. The terms are defined in the [glossary](../../GLOSSARY.md).

## 1. Describe the events

An event schema says what an event looks like. Its fields come from the class the event is serialized from (how
System.Text.Json writes it), so you only add what the class can't say: the event's name, labels and descriptions, and
fields to leave out.

```csharp
public sealed record Order(string Number, OrderStatus Status, decimal Total, int ItemCount, DateTimeOffset PaymentDueAt, Customer Customer);

public sealed class OrderPlacedSchema : EventSchema<Order>
{
    public OrderPlacedSchema()
    {
        Event("OrderPlaced").Label("Order placed");
        Field(o => o.Total).Label("Order total");          // optional
    }
}
```

Two events can share a class (`OrderPlaced` and `OrderUpdated` both carry an `Order`); each gets its own schema.
Schemas live in `RuleLoom.Schemas`, a package with no dependencies, so the project that defines your events doesn't
need the engine.

## 2. Declare the related data: contexts

Rules often need data the event doesn't carry: the customer's loyalty tier, their earlier orders. Instead of sending it
with every event, the event's schema declares it as a **context**, and says how the event refers to it:

```csharp
public OrderPlacedSchema()
{
    Event("OrderPlaced").Label("Order placed");
    Context("customer").ReferencedBy(o => o.Customer.Email).Label("Customer");
    Context("orderHistory").ReferencedBy(o => o.Customer.Email).Label("Earlier orders");
}
```

- **Rules can use only the contexts their event declares.** `@customer.Tier` works in a rule on `OrderPlaced`; on an
  event that doesn't declare `customer`, the validator rejects it and the engine fails the rule.
- **`ReferencedBy`** names the field (or fields: `o => new { o.Zone, o.Date }`) that identifies the related data. The
  engine reads it from each event and hands it to the provider.
- **`LoadedBy("provider")`** lets one provider load several contexts, e.g. `fromAccount` and `toAccount` both loaded by
  `account`. Without it, the provider registered under the context's own name loads it.

An event can also declare its **subject**, the entity it's about, by its identity:

```csharp
Subject(o => o.Number).LoadedBy("order");                 // or a composite identity: o => new { o.Country, o.Postcode }
```

The identity keys scheduled actions (`ScheduledAction.Key`), so the same event delivered again replaces a pending job.
`LoadedBy` names the provider that loads the subject as it is now (a `ContextProvider<Order>` registered as `order`,
given the identity as its reference), so `ExecuteScheduledAsync` checks a scheduled action's rule and condition against
the order as it is when the action is due (`Status eq AwaitingPayment` then means "still unpaid"). The
subject isn't a `@context`: rule authors see one set of fields. The catalog checks that the provider is registered and
the identity's fields exist.

## 3. Load contexts: context providers

A context provider loads a context when a rule or an action needs it. Derive from `ContextProvider<T>` for one entity
or `CollectionContextProvider<TItem>` for a list, and read the event's reference with `GetReference<T>()`:

```csharp
public sealed class CustomerProvider(CustomerDirectory customers) : ContextProvider<CustomerProfile>
{
    protected override ValueTask<CustomerProfile?> LoadAsync(ContextRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(customers.FindProfile(request.GetReference<string>()!));
}

public sealed class OrderHistoryProvider(CustomerDirectory customers) : CollectionContextProvider<PastOrder>
{
    protected override ValueTask<IReadOnlyList<PastOrder>> LoadAsync(ContextRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(customers.FindOrders(request.GetReference<string>()!));
}
```

Return `null` when there's nothing to load (a guest has no profile): paths into a missing context resolve to `null`.
For data that has no .NET type, such as JSON from another service, implement `IContextProvider` instead. How loading
works (once per event, in parallel, failures kept to the rules that use the context) is described under
[Contexts](json-rules.md#contexts).

## 4. Describe the context data

A typed provider's fields come from the type it loads. A `ContextSchema<T>` of that type adds labels and descriptions,
and can leave fields out:

```csharp
public sealed class CustomerProfileSchema : ContextSchema<CustomerProfile>
{
    public CustomerProfileSchema()
    {
        Label("Customer");
        Description("The customer's loyalty profile.");
        Field(c => c.Tier).Label("Loyalty tier").Description("bronze, silver or gold");
        Field(c => c.MemberSince).Label("Member since");
    }
}
```

The schema describes the data, not the provider: every provider that loads a `CustomerProfile` shares it. Put it next
to the provider or the type, and the catalog finds it.

## 5. Describe the actions

Schemas describe data; **descriptors** describe code. An `ActionDescriptor<TAction>` gives an action a label and a
description for rule authors. Ship it next to the action:

```csharp
public sealed class LoyaltyCheckDescriptor : ActionDescriptor<LoyaltyCheckAction>
{
    public LoyaltyCheckDescriptor()
    {
        Label("Loyalty check");
        Description("Reports the customer's earlier orders: how many and their total.");
    }
}
```

An action with typed parameters (`IAction<TParameters>`) is described by its parameters type too, with or without a
descriptor: the catalog document lists each parameter, its type and whether it's required. The sample's `send-email`
derives from `ActionDescriptor<TAction, TParameters>` to label them:

```csharp
public sealed record SendEmailParameters(string To, string Subject);

public sealed class SendEmailDescriptor : ActionDescriptor<SendEmailAction, SendEmailParameters>
{
    public SendEmailDescriptor()
    {
        Label("Send email");
        Description("Emails a recipient, usually an address from the event or a context.");
        Parameter(p => p.To).Label("Recipient").Description("The email address; pick a path such as Customer.Email.");
        Parameter(p => p.Subject).Label("Subject");
    }
}
```

Operators describe themselves (`Label` and `Description` on `IConditionOperator`); the built-in ones already do.

## 6. Build the catalog

With dependency injection, configure the catalog in `AddRuleLoom`. It's built when the host starts:

```csharp
builder.Services
    .AddRuleLoom(rules => rules.AddCatalog(catalog => catalog
        .AddFromAssemblyOf<OrderPlacedSchema>()                    // event schemas, actions, and their descriptions
        .AddContextProvider<CustomerProvider>("customer")
        .AddContextProvider<OrderHistoryProvider>("orderHistory")
        .AddAction<ConsoleLogAction>()))                           // built in, for development
    .AddSingleton<CustomerDirectory>();
```

- `AddFromAssemblyOf<T>()` adds the public event schemas and actions in `T`'s assembly. Add them one at a time with
  `AddEvent<TSchema>()` and `AddAction<TAction>(name?)`. Context providers are always added by name.
- Descriptions are found in the assembly of what they describe; pass one explicitly with
  `AddAction<TAction, TDescriptor>()` or `AddContextProvider<TProvider, TSchema>(name)`.
- **A broken catalog stops the app from starting**: an event declaring a context with no provider, a `ReferencedBy`
  that isn't a field, two actions with the same name. The error lists every problem.
- Actions and providers are created per DI scope, with their dependencies.
- **Event scopes:** when several services share one engine, each service's events belong to a scope (the service or
  module, e.g. `orders`), so two `OrderPlaced` events stay apart. A producer sets it once,
  `new SchemaCollection().UseScope("orders")`, and so can a catalog for its code-defined events,
  `catalog.UseScope("orders")`. Schemas carry it as `x-ruleloom-scope`; the catalog finds events by
  `EventKey(scope, eventType)`; `GET {prefix}/catalog?scope=orders` (or `catalog.ToDocument("orders")`) shows one
  scope's events to its rule authors.

Without DI, build it yourself and hand it to the engine and the validator:

```csharp
var catalog = new CatalogBuilder()
    .AddEvent<OrderPlacedSchema>()
    .AddContextProvider<CustomerProvider>("customer")
    .AddContextProvider<OrderHistoryProvider>("orderHistory")
    .AddAction<LoyaltyCheckAction>()
    .Build();

var engine = new RuleEngine(catalog,
    new DirectActionFactory().Add(new LoyaltyCheckAction(logger)),
    new DirectContextProviderFactory().Add(new CustomerProvider(customers)).Add(new OrderHistoryProvider(customers)));
var validator = new RuleValidator(catalog);
```

## 7. Use contexts in rules and actions

Rules read a context with `@name.Path`. The engine loads only the contexts the event's rules use:

```json
{
  "id": "vip-order",
  "name": "VIP order",
  "eventType": "OrderPlaced",
  "condition": {
    "operator": "and",
    "operands": [
      { "operator": "gte", "operands": [{ "path": "Total" }, { "value": 500 }] },
      { "operator": "eq", "operands": [{ "path": "@customer.Tier" }, { "value": "gold" }] }
    ]
  },
  "actions": [{ "action": "send-email", "parameters": { "to": { "$path": "@customer.Email" }, "subject": "A gift is on its way" } }]
}
```

Action parameters can be paths too: `{ "$path": "@customer.Email" }` is read from the customer's profile when the
action runs. The engine loads the contexts parameter paths use along with the others, and a scheduled action loads
them when it runs (the sample's `RunScheduledActionJob` runs it with `ExecuteScheduledAsync`, which does this).

Rules can't use paths into a list, so collections are for actions. An action loads any context its event declares:

```csharp
public sealed class LoyaltyCheckAction(ILogger<LoyaltyCheckAction> logger) : IAction
{
    public async Task<ActionResult> ExecuteAsync(ActionDefinition action, EvaluationContext context, CancellationToken cancellationToken = default)
    {
        var orders = await context.GetContextAsync<IReadOnlyList<PastOrder>>("orderHistory", cancellationToken) ?? [];
        var message = $"{orders.Count} earlier orders worth {orders.Sum(o => o.Total):0.00}.";

        logger.LogInformation("Loyalty check: {Message}", message);

        return ActionResult.Success(message);
    }
}
```

## 8. Validate rules against the catalog

Validate rules when they're saved (or, as the sample does, when they're loaded) so authors find mistakes before an
event does:

```csharp
var result = validator.Validate(rule);
foreach (var error in result.Errors)
    Console.WriteLine($"{error.Path}: {error.Message}");
```

The validator checks the rule against the catalog:

- the event type is in the catalog, and the operators and actions exist, with the right number of operands;
- a typed action's parameters match its parameters type: no unknown parameters, every required one, values of the right
  type. In the sample, the "Review request" rule is reported with
  `$.actions[0].parameters.subjet: Action 'send-email' has no parameter 'subjet'.` and the missing `subject`;
- paths are fields of the event or of the contexts it declares. In the sample, a typo in a context path is reported
  with its location: `$.condition.operands[0].path: 'Teir' is not a field of '@customer'.`;
- comparisons that can never match (a number against text) are `Warnings`, which don't make a rule invalid. So is using
  an event, field or parameter that's [deprecated](evolving-event-schemas.md#deprecate-a-field-or-an-event).

## 9. Show the catalog to rule authors

`catalog.ToJson()` writes the whole vocabulary as one document, ready for an authoring UI. With the
`RuleLoom.AspNetCore` package, `MapRuleLoom` serves it at `GET {prefix}/catalog`, next to `POST {prefix}/validate`,
which validates a rule (or an array of rules) and returns its errors and warnings with their paths. The sample maps
both:

```csharp
app.MapRuleLoom("/rules");   // a real app adds .RequireAuthorization()
```

```json
{
  "events": [
    {
      "x-ruleloom-event": "OrderPlaced",
      "title": "Order placed",
      "type": "object",
      "properties": { "total": { "type": "number" }, "...": {} },
      "x-ruleloom-contexts": {
        "customer": { "title": "Customer", "x-ruleloom-provider": "customer", "x-ruleloom-referenced-by": "customer.email" },
        "orderHistory": { "title": "Earlier orders", "x-ruleloom-provider": "orderHistory", "x-ruleloom-referenced-by": "customer.email" }
      }
    }
  ],
  "contexts": [
    {
      "x-ruleloom-context": "customer",
      "title": "Customer",
      "type": "object",
      "properties": { "tier": { "type": "string", "title": "Loyalty tier" }, "...": {} }
    }
  ],
  "variables": [
    { "name": "current", "label": "Current state", "description": "...", "previousState": true },
    { "name": "previous", "label": "Previous state", "description": "...", "previousState": true },
    { "name": "event", "label": "Event envelope", "description": "...", "previousState": false, "schema": { "type": "object", "properties": { "...": {} } } }
  ],
  "operators": [{ "name": "eq", "label": "equals", "description": "...", "minOperands": 2, "maxOperands": 2 }],
  "actions": [
    { "name": "loyalty-check", "label": "Loyalty check", "description": "..." },
    {
      "name": "send-email",
      "label": "Send email",
      "description": "...",
      "parameters": {
        "type": "object",
        "properties": { "to": { "type": "string", "title": "Recipient" }, "subject": { "type": "string", "title": "Subject" } },
        "required": ["to", "subject"]
      }
    }
  ],
  "problems": []
}
```

Events and contexts are JSON Schema 2020-12 documents. A context's schema is listed under the name of the provider that
loads it, and every context declaration names that provider in `x-ruleloom-provider` (the one set with `LoadedBy`, or
else the context's own name), so a UI finds a context's schema without a default rule. Documents written without it
are read as naming the context's own name.

## 10. Keeping the catalog in a store

A catalog store keeps the catalog document outside the app: in your PostgreSQL database
[with EF Core](#12-the-catalog-in-postgresql-with-ef-core), or anywhere else with `UseCatalogStore<MyStore>()` (implement
`ICatalogStore`). At startup the catalog is built from your code plus the event and context schemas the
store holds (code wins), and what your code defines is saved to the store. Entries only the store holds aren't saved
back, so starting an app doesn't undo what a producer publishes, unless the app defines the same event in code. Saves
add or update entries and never delete. While the app runs, it picks up what others change in the store
([below](#11-several-instances-and-hosts)).

You need one when something other than the running app reads the catalog, such as an authoring UI deployed on its own,
or when schemas come from outside your code. An app that serves its own UI, like the sample, doesn't. Stored entries
that don't fit (a context without a provider) don't stop the app; they're listed as `problems` and fail only the rules
that use them. Fields that a producer removed or retyped are listed there too (see
[incompatible changes](#10-keeping-the-catalog-in-a-store)).

**Publishing a scope.** A service that only raises events publishes all of its scope's events at once. Over HTTP, use the
ready-made producer and endpoint in [publishing schemas](publishing-schemas.md), which use the scope's name as the source. With
code of your own, choose the source:

```csharp
var events = new SchemaCollection().UseScope("orders").AddFromAssemblyOf<OrderPlacedSchema>().Build().Events;
var replacement = await store.ReplaceScopeAsync(new CatalogScopeSnapshot("orders", "orders-service", DateTimeOffset.UtcNow, events));
// replacement.Added / Changed / Removed: what this publish changed
```

The snapshot replaces the scope's events: new and changed ones are stored (each schema records its `Source`,
`PublishedAt` and a `ContentHash`), unchanged ones are kept, and events no longer in it are **marked removed**, not
deleted. A removed event isn't in the catalog any more; it's a catalog problem, and the validator gives that as the reason
for rules on it. A scope belongs to the source that published it: another source gets a `ScopeOwnershipException` unless
it passes `reassignOwner: true`, and so does publishing into a scope whose events were defined in code. Stores implement
this with `snapshot.ApplyTo(storedEvents, reassignOwner)`, called on the snapshot they're given, so they only have to
store all of `replacement.Events` atomically, even when nothing was added, changed or removed.

**Incompatible changes.** A publish that removes a field or changes its type is stored like any other, but the change is
recorded on the event (`EventSchemaDefinition.IncompatibleChanges`) with the old and new type, the source and the date.
Nested fields (`customer.tier`) and the items of lists (`lines[].sku`) count too. `replacement.IncompatibleChanges` lists
the ones this publish made. When the catalog is built, each becomes one of its `problems`, but only to inform: rules that
don't use the field keep working. For the rules that do:

- The validator reports those whose paths or types no longer fit: the field was removed, or a number became text.
- **Check the others by hand:** any rule on a changed field that the validator says nothing about. After `Number` to
  `Integer`, for example, `total gte 100` passes validation without a warning but may select the wrong events. The same goes
  for `Date` to `DateTime` or a type that becomes `Any`.

What is reported, and for how long:

- A change stays until it's reversed, that is until the field is published with a type compatible with the original one.
  Publishing something else doesn't clear it.
- `Integer` to `Number` isn't reported, but `Number` to `Integer` is: rules keep running, but if decimal amounts became
  integer cents they compare against the wrong amounts. Changes between text, `Date` and `DateTime` are reported too,
  because they compare differently.
- Changes between `Enum` and `String` aren't reported, and neither are added fields, labels, descriptions, enum values, or
  whether a field is required or nullable.
- If a field was [deprecated](evolving-event-schemas.md#deprecate-a-field-or-an-event) with a replacement, the change keeps
  it (`ReplacedBy`) and the problem names it.
- If a whole object or list is removed, only that is listed, not every field inside it, except fields whose
  replacement is somewhere else.
- What a producer sends as `x-ruleloom-incompatible-changes` is ignored.

**Handing a scope over.** When another service takes over a scope that your own code stores with `ReplaceScopeAsync`, for
example after a rename, reassign it once, from an operational script or a migration. Scopes published over HTTP don't need this
([why](publishing-schemas.md#5-when-a-scope-is-already-taken)):

```csharp
await store.ReassignScopeAsync("orders", "sales-service");
```

Only the owner changes: the schemas, publish times and removed events stay as they are. A scope the store has no events
for is an `InvalidOperationException`, so a mistyped name doesn't pass for a transfer. From then on `sales-service`
publishes the scope and `orders-service` gets the `ScopeOwnershipException`. Passing `reassignOwner: true` to
`ReplaceScopeAsync` instead hands the scope over and publishes the new owner's events in one step. For a scope defined in
code, remove its events from the code first: an app that still defines them saves them without a source when it starts.

The catalog document carries `formatVersion` (currently 1), so stores can migrate documents if the format ever changes.

## 11. Several instances and hosts

A publish changes only the store. Every running instance asks the store for its version every 10 seconds (plus up to 10%
at random). When it changed, the instance builds a new catalog from its code and the store, and uses it from the next DI
scope on; a request or message already being handled finishes on the catalog it started with. So for about one interval,
instances may work with different catalogs: publish a new event before raising it, and expect a rule on it to validate on
one instance slightly earlier than on another.

```csharp
builder.Services.AddRuleLoom(rules => rules
    .UseCatalogStore<MyStore>()
    .UseCatalogRefresh(TimeSpan.FromMinutes(1)));   // from a second to a day; null turns it off
```

`await serviceProvider.RefreshRuleLoomAsync()` checks right away and returns whether the catalog was replaced. Use it in
apps without a host, where nothing checks regularly, or with the interval off.

- **Refreshing never saves.** Only starting an app saves what its code defines, so instances with different code (during
  a rolling deployment, for example) don't keep changing the store for each other.
- **Failures keep the last good catalog.** The failure is logged as a warning and the next check tries again.
  `RefreshRuleLoomAsync` also throws it. A regular check that takes longer than 30 seconds is cancelled and counts as
  failed; `RefreshRuleLoomAsync` is limited only by the token you pass.
- **The store has to report a version.** `InMemoryCatalogStore` and the EF Core store do. A custom store implements
  `ICatalogStore.GetVersionAsync` ([below](#versions-in-a-custom-store)). A store without it is read only at startup.

### Versions in a custom store

The version is any string that tells one state of the store from another. The usual implementation is a counter in the
same database as the entries:

- **Compare before writing.** Every app saves its entries when it starts, usually unchanged. If that changed the version,
  a rolling restart would make every instance load the catalog again. Compare events and contexts by `ToJson()`, operators
  with `==`, and actions by their name, label, description and `Parameters?.ToJson()` (`==` compares the parameters by
  reference).
  `ScopeReplacement`'s `Added`, `Changed` and `Removed` aren't enough: they're all empty when a scope only gets another
  owner.
- **Change it with every write that changes stored data, whoever makes it.** That includes a script or a migration that
  edits the entries directly.
- **Change it in the transaction that writes the entries**, atomically: `UPDATE ... SET version = version + 1`. Two
  writers that read the counter and write it back can both store the same number for different contents. Update it before
  reading the entries, so that it also makes writers take turns, and roll back when nothing changed.
- **Never reuse a value**, so don't use a hash of the content: when a schema changes and changes back while an instance is
  loading, the hash is the same again and the instance keeps the schema it loaded in between.
- **After restoring a backup** a counter can reach a number that running instances have already seen. Restart them, or
  store a new unique value (a GUID) with each change instead of counting.
- **Read the version and the entries from the same place**, not one of them from a replica that may lag behind.
- **Keep the schemas' text as it's written.** `ContentHash` and `ToJson()` depend on the order of properties, which
  PostgreSQL's `jsonb` doesn't keep, so unchanged schemas would look changed. Use a text or `json` column.
- **Pass the cancellation token on** to every database call. A store that ignores it can't be timed out: refreshes stop
  until its call returns.

### Separate hosts

One application can do everything, or these roles can be deployed separately, on the same store:

| Host | Needs |
|---|---|
| Rule runner: receives events and runs the rules | `AddRuleLoom` with the store and every action, operator and context provider |
| Publish API: receives producers' schemas ([`MapRuleLoomReceiver`](publishing-schemas.md)) | The store. No catalog, so a store of your own works without `AddRuleLoom`; the [EF Core store](#12-the-catalog-in-postgresql-with-ef-core) needs it |
| Authoring API: serves the catalog and validates rules (`MapRuleLoom`) | `AddRuleLoom` with the store and **the same actions, operators and context providers as the runner** |

Actions and operators only ever come from code: the store keeps their descriptions, but a catalog doesn't read them back.
An authoring host that doesn't register an action rejects rules that use it, though the runner could run them. Put the
registrations in one method in a shared project and call it from both hosts:

```csharp
public static CatalogBuilder AddOrderRules(this CatalogBuilder catalog) => catalog
    .AddAction<SendEmailAction>()
    .AddOperator<ContainsOperator>()
    .AddContextProvider<CustomerProvider>("customer");
```

### Readiness

`RuleLoom.AspNetCore` has a health check for the catalog, named `ruleloom` and tagged `ready`:

```csharp
builder.Services.AddHealthChecks().AddRuleLoom();

app.MapHealthChecks("/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
```

It's unhealthy until the catalog is built, then healthy. Catalog problems and a failed refresh don't take an instance out
of service, because its other rules still run; they're in the check's data (`problems`, `refreshFailure`,
`refreshFailedAt`). The failure is the exception's message, which can name hosts, databases or users, so don't write the
data to a public endpoint. The check never queries the store. In an app without ASP.NET Core, the singleton
`CatalogStatus` tells the same: `IsBuilt` and `LastRefreshFailure`.

## 12. The catalog in PostgreSQL with EF Core

`RuleLoom.EntityFrameworkCore` keeps the catalog in your application's database, in tables that your own migrations
create. It needs EF Core 10 and PostgreSQL 15 or later.

```bash
dotnet add package RuleLoom.EntityFrameworkCore
dotnet add package Npgsql.EntityFrameworkCore.PostgreSQL
```

Add the tables to your context's model, and tell RuleLoom to use them:

```csharp
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddRuleLoomCatalog();
}

builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString));
builder.Services.AddRuleLoom(rules => rules
    .UseEntityFrameworkCatalogStore<AppDbContext>()
    .AddCatalog(catalog => catalog.AddFromAssemblyOf<OrderPlacedSchema>()));
```

Then create a migration, and apply it before the app starts, for example as SQL from your pipeline:

```bash
dotnet ef migrations add AddRuleLoomCatalog
dotnet ef migrations script --idempotent --output migrations.sql
```

RuleLoom never creates or changes tables. When they're missing, the app doesn't start and the error says to add the
migration.

**Names.** Set the database schema or any table's name; columns follow your model's naming convention. Changing a name later
is another migration, which renames the table:

```csharp
modelBuilder.AddRuleLoomCatalog(o =>
{
    o.Schema = "rules";                         // the model's default schema unless set
    o.EntriesTable = "catalog_entries";         // RuleLoomCatalogEntries
    o.VersionTable = "catalog_version";         // RuleLoomCatalogVersion
    o.RevisionsTable = "catalog_revisions";     // RuleLoomCatalogRevisions
});
```

**Permissions.** The application's database user needs no more than:

| Table | Permissions |
|---|---|
| Entries | `SELECT`, `INSERT`, `UPDATE` |
| Version | `SELECT`, `UPDATE` |
| Revisions | `SELECT`, `INSERT` |

With a schema of its own, also `GRANT USAGE ON SCHEMA rules`.

**Your context.** The store creates its own instance of `AppDbContext` for each call, in its own DI scope. It never saves your
pending changes or joins your transaction, so a publish stays even when your transaction rolls back. Your interceptors and
`SaveChanges` override run for that instance too, without a request's services. `EnableRetryOnFailure` works, and your
model's query filters don't apply to the catalog. Scopes and names can have up to 256 characters,
and no NUL character.

A context with the catalog can't use a compiled model (`dotnet ef dbcontext optimize`) or `UseChangeTrackingProxies()`;
`UseLazyLoadingProxies()` works. A column type or value converter that you set for all strings
(`configurationBuilder.Properties<string>()`) also applies to the catalog's columns and must not shorten or change their text;
`HaveMaxLength` doesn't affect the JSON. If any of this is in the way, give the catalog a separate small `DbContext` on the
same database, with its own migrations (`dotnet ef migrations add AddRuleLoomCatalog --context CatalogDbContext`).

**A host that only receives publishes** calls `AddRuleLoom` too, since that registers the store. It needs no `AddCatalog`, and
`UseCatalogRefresh(null)` turns off the regular checks it has no use for.

**What changed, and when.** Every change adds a row to the revisions table; an unchanged publish or restart adds none:

| Column | |
|---|---|
| `Version` | The store's version after the change |
| `ChangedAt` | When |
| `Scope`, `Source` | The scope and who published it or took it over; `NULL` when an app saved what its code defines |
| `Added`, `Changed`, `Removed` | Arrays of entries, e.g. `event orders/OrderPlaced`. All empty when only the owner changed |
| `Before` | The scope's events before the change, or the entries an app's save replaced, as a catalog document |
| `WriteId` | Used by the store |

```sql
SELECT "Version", "ChangedAt", "Source", "Added", "Changed", "Removed"
FROM "RuleLoomCatalogRevisions"
WHERE upper("Scope") = 'ORDERS'
ORDER BY "Version" DESC;

-- when an event was removed, and its schema until then
SELECT "ChangedAt", event
FROM "RuleLoomCatalogRevisions", jsonb_array_elements("Before"::jsonb -> 'events') AS event
WHERE 'event orders/OrderPlaced' = ANY("Removed") AND event ->> 'x-ruleloom-event' = 'OrderPlaced';
```

RuleLoom doesn't delete revisions. You can, for example those older than a year, but keep the latest one.

**Changing entries yourself.** A script that edits the entries table has to increase the version in the same transaction, and
first, as the store does. Otherwise running apps don't notice:
`UPDATE "RuleLoomCatalogVersion" SET "Version" = "Version" + 1;`. After restoring a backup, restart the apps: the version can reach
a number they've already seen.

The version must never be lower than the highest one in the revisions table, or every later change fails. If its row is lost,
insert it again and restart the apps:

```sql
INSERT INTO "RuleLoomCatalogVersion" ("Id", "Version")
SELECT 1, coalesce(max("Version"), 0) FROM "RuleLoomCatalogRevisions";
```

**After upgrading RuleLoom.** When a version changes the tables, the [upgrading guide](upgrading.md) says so. Add a migration
after updating the package and apply it before you deploy. EF Core also reports the difference as pending model changes.
