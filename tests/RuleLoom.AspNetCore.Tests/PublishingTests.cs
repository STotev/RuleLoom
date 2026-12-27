using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RuleLoom.Abstractions;
using RuleLoom.Extensions.DependencyInjection;
using RuleLoom.Extensions.DependencyInjection.Tests;
using RuleLoom.Schemas;
using RuleLoom.Tests;

namespace RuleLoom.AspNetCore.Tests;

// The producer's client and the receiver's endpoint together, over ASP.NET Core's pipeline with authentication and
// authorization. The caller authenticates with "Authorization: Client <id>".
public class PublishingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Publish_Retry_Add_Remove_AndReintroduce()
    {
        var store = new InMemoryCatalogStore();
        await SeedPaymentsAsync(store);
        var payments = await PaymentsAsync(store);
        await using var receiver = await Receiver.StartAsync(store);

        var first = await receiver.PublishAsync(p => p.AddEvent<OrderPlaced>().AddEvent<OrderDraftSaved>().AddEvent<OrderArchived>());
        var version = await store.GetVersionAsync(Ct);
        var retry = await receiver.PublishAsync(p => p.AddEvent<OrderPlaced>().AddEvent<OrderDraftSaved>().AddEvent<OrderArchived>());

        Assert.Equal(["OrderPlaced", "OrderDraftSaved", "OrderArchived"], first.Added);
        AssertNothingChanged(retry);
        Assert.Equal(version, await store.GetVersionAsync(Ct));

        var added = await receiver.PublishAsync(p => p.AddEvent<OrderPlacedWithCurrency>().AddEvent<OrderDraftSaved>().AddEvent<OrderArchived>().AddEvent<OrderShipped>());

        Assert.Equal(["OrderShipped"], added.Added);
        Assert.Equal(["OrderPlaced"], added.Changed);
        Assert.Empty(added.Removed.Concat(added.IncompatibleChanges.Select(c => c.Path)));

        var removed = await receiver.PublishAsync(p => p.AddEvent<OrderPlacedWithoutTotal>().AddEvent<OrderShipped>());

        Assert.Equal(["OrderArchived", "OrderDraftSaved"], removed.Removed.Order());
        Assert.Equal(["OrderArchived"], removed.RemovedWithoutDeprecation);
        var change = Assert.Single(removed.IncompatibleChanges);
        Assert.Equal(("OrderPlaced", "total", FieldType.Number, null, "orders", Now),
            (change.EventType, change.Path, change.From, change.To, change.Source, change.ChangedAt));

        var back = await receiver.PublishAsync(p => p.AddEvent<OrderPlaced>().AddEvent<OrderShipped>().AddEvent<OrderArchived>());

        Assert.Equal(["OrderArchived"], back.Added);
        Assert.Equal(["OrderPlaced"], back.Changed);
        var events = (await store.LoadAsync(Ct)).Events;
        Assert.Equal(["OrderArchived", "OrderPlaced", "OrderShipped"], events.Where(e => e is { Scope: "orders", RemovedAt: null }).Select(e => e.EventType).Order());
        Assert.All(events.Where(e => e.Scope == "orders"), e => Assert.Equal(("orders", Now), (e.Source, e.PublishedAt)));
        Assert.Equal(payments, await PaymentsAsync(store));
    }

    [Fact]
    public async Task RunningHost_ShowsThePublishedSchemasAndProblems_AfterARefresh()
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store);
        await using var runner = new ServiceCollection().AddRuleLoom(r => r.UseCatalogStore(store)).BuildServiceProvider();
        await runner.StartRuleLoomAsync(Ct);

        await receiver.PublishAsync(p => p.AddEvent<OrderPlaced>().AddEvent<OrderArchived>());
        await runner.RefreshRuleLoomAsync(Ct);
        Assert.Equal(["OrderArchived", "OrderPlaced"], Catalog(runner).Events.Select(e => e.EventType).Order());
        Assert.Empty(Catalog(runner).Problems);

        await receiver.PublishAsync(p => p.AddEvent<OrderPlacedWithoutTotal>());
        await runner.RefreshRuleLoomAsync(Ct);

        Assert.Equal(["OrderPlaced"], Catalog(runner).Events.Select(e => e.EventType));
        Assert.Equal(["OrderArchived", "OrderPlaced"], Catalog(runner).Problems.Select(p => p.Name).Order());
        Assert.Contains(Catalog(runner).Problems, p => p.Message.Contains("Field 'total'"));

        static Catalog Catalog(IServiceProvider services)
        {
            using var scope = services.CreateScope();
            return scope.ServiceProvider.GetRequiredService<Catalog>();
        }
    }

    [Fact]
    public async Task ProducerHost_PublishesInTheBackground_AfterEachStart()
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store);

        for (var start = 0; start < 2; start++)
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddRuleLoomPublishing(p => receiver.Connect(p.ForScope("orders").AddEvent<OrderPlaced>()));
            using var producer = builder.Build();

            await producer.StartAsync(Ct);
            await producer.Services.GetServices<IHostedService>().OfType<BackgroundService>().Single().ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            await producer.StopAsync(Ct);
        }

        Assert.Equal("orders", Assert.Single((await store.LoadAsync(Ct)).Events).Source);
        Assert.Equal("1", await store.GetVersionAsync(Ct));
        Assert.Equal(2, receiver.Requests);
    }

    [Fact]
    public async Task ForgedSourceTimeAndRemoval_InTheBody_HaveNoEffect()
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store);
        const string forged = """
            { "source": "sales-service", "events": [{ "x-ruleloom-event": "OrderPlaced", "type": "object", "x-ruleloom-source": "sales-service",
              "x-ruleloom-published-at": "2020-01-01T00:00:00.0000000+00:00", "x-ruleloom-removed-at": "2020-01-02T00:00:00.0000000+00:00",
              "x-ruleloom-incompatible-changes": [{ "path": "total", "from": "number", "source": "sales-service", "changedAt": "2020-01-01T00:00:00.0000000+00:00" }] }] }
            """;

        using var response = await receiver.PutAsync("orders?source=sales-service", forged, "orders-service",
            message => message.Headers.Add("X-Source", "sales-service"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = Assert.Single((await store.LoadAsync(Ct)).Events);
        Assert.Equal(("orders", "orders", Now, null), (stored.Scope, stored.Source, stored.PublishedAt, stored.RemovedAt));
        Assert.Empty(stored.IncompatibleChanges);
    }

    [Theory]
    [InlineData(null, "orders", 401)]
    [InlineData("payments-service", "orders", 403)]        // may publish another scope
    [InlineData("payments-service", "ORDERS", 403)]
    [InlineData("unknown", "orders", 403)]
    public async Task UnauthorizedCaller_IsRefused_AndNothingIsStored(string? client, string scope, int status)
    {
        var store = new InMemoryCatalogStore();
        await SeedPaymentsAsync(store);
        await using var receiver = await Receiver.StartAsync(store);
        var before = await StateAsync(store);

        using var response = await receiver.PutAsync(scope, Document("OrderPlaced"), client);

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(before, await StateAsync(store));
    }

    [Fact]
    public async Task RefusedCaller_BodyIsNotRead()
    {
        await using var receiver = await Receiver.StartAsync(new InMemoryCatalogStore());

        using var response = await receiver.PutAsync("orders", "{ not json", "payments-service");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("{ not json", "")]
    [InlineData("[]", "A catalog document must be a JSON object.")]
    [InlineData("null", "A catalog document must be a JSON object.")]
    [InlineData("""{ "formatVersion": 2, "events": [] }""", "format version 2")]
    [InlineData("{}", "no events")]
    [InlineData("""{ "events": [] }""", "no events")]
    [InlineData("""{ "events": [{ "type": "object" }] }""", "x-ruleloom-event")]
    [InlineData("""{ "events": [{ "x-ruleloom-event": "A" }, { "x-ruleloom-event": "B", "x-ruleloom-scope": "payments" }] }""", "'payments/B' belongs to another scope")]
    [InlineData("""{ "events": [{ "x-ruleloom-event": "A" }, { "x-ruleloom-event": "a", "x-ruleloom-scope": "ORDERS" }] }""", "")]
    [InlineData("""{ "events": [{ "x-ruleloom-event": "A", "extra": { "b": 1, "b": 2 } }, { "x-ruleloom-event": "A" }] }""", "")]
    [InlineData("""{ "timeZone": "UTC", "events": [{ "x-ruleloom-event": "A" }] }""", "Only events")]
    [InlineData("""{ "events": [{ "x-ruleloom-event": "A" }], "contexts": [{ "x-ruleloom-context": "customer", "type": "object" }] }""", "Only events")]
    [InlineData("""{ "events": [{ "x-ruleloom-event": "A" }], "variables": [{ "name": "current" }] }""", "Only events")]
    [InlineData("""{ "events": [{ "x-ruleloom-event": "A" }], "operators": [{ "name": "eq" }] }""", "Only events")]
    [InlineData("""{ "events": [{ "x-ruleloom-event": "A" }], "actions": [{ "name": "notify" }] }""", "Only events")]
    [InlineData("""{ "events": [{ "x-ruleloom-event": "A" }], "problems": [{ "kind": "event", "name": "A" }] }""", "Only events")]
    public async Task InvalidDocument_IsABadRequest_AndNothingIsStored(string body, string detail)
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store);
        await receiver.PublishAsync(p => p.AddEvent<OrderPlaced>());
        var before = await StateAsync(store);

        using var response = await receiver.PutAsync("orders", body, "orders-service");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains(detail, (string?)(await JsonAsync(response))["detail"]);
        Assert.Equal(before, await StateAsync(store));
        Assert.Contains(receiver.Logs.Entries, e => e.Level == LogLevel.Warning && e.Message.StartsWith("Scope 'orders' couldn't be published"));
    }

    // 1 KB that would be 2^40 fields if references were expanded, at any step until a host uses it.
    [Fact]
    public async Task ReferencesInAChain_AreNotExpanded_InTheStoreOrAHost()
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store, services: s => s.AddRuleLoom(r => r.UseCatalogStore(store)), app: app => app.MapRuleLoom("/rules"));
        string Chain(string field) => $$"""
            { "events": [{ "x-ruleloom-event": "OrderPlaced", "properties": { "{{field}}": { "$ref": "#/$defs/d0" } }, "$defs": {
              {{string.Join(",", Enumerable.Range(0, 40).Select(i => $$""" "d{{i}}": { "type": "object", "properties": { "a": { "$ref": "#/$defs/d{{i + 1}}" }, "b": { "$ref": "#/$defs/d{{i + 1}}" } } } """))}},
              "d40": { "type": "string" } } }] }
            """;

        using var first = await receiver.PutAsync("orders", Chain("order"), "orders-service");
        using var second = await receiver.PutAsync("orders", Chain("renamed"), "orders-service");
        await receiver.Services.RefreshRuleLoomAsync(Ct);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, second.StatusCode));
        Assert.Equal("order", Assert.Single(SchemaPublishResult.Parse(await second.Content.ReadAsStringAsync(Ct)).IncompatibleChanges).Path);
        Assert.InRange((await receiver.Client.GetStringAsync("/rules/catalog?scope=orders", Ct)).Length, 1000, 50_000);
    }

    [Fact]
    public async Task InvalidUtf8_IsABadRequest()
    {
        await using var receiver = await Receiver.StartAsync(new InMemoryCatalogStore());

        using var response = await receiver.SendAsync("orders", new ByteArrayContent([.. "{\"events\":[{\"x-ruleloom-event\":\""u8, 0xFF, .. "\"}]}"u8]), "orders-service");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task BlankScope_IsABadRequest()
    {
        await using var receiver = await Receiver.StartAsync(new InMemoryCatalogStore());

        using var response = await receiver.PutAsync("%20", Document("OrderPlaced"), "any-scope");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData(true, 200, 200)]
    [InlineData(true, 201, 413)]
    [InlineData(false, 200, 200)]    // without Content-Length
    [InlineData(false, 201, 413)]
    public async Task Body_LargerThanTheLimit_IsRefused(bool hasLength, int size, int status)
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store, endpoint => endpoint.WithMetadata(new RequestSizeLimitAttribute(200)));
        var body = Encoding.UTF8.GetBytes(Document("OrderPlaced").PadRight(size));

        using var response = await receiver.SendAsync("orders", hasLength ? new ByteArrayContent(body) : new ContentWithoutLength(body), "orders-service");

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(status == 200 ? "1" : "0", await store.GetVersionAsync(Ct));
    }

    [Fact]
    public async Task DefaultLimit_IsOneMegabyte()
    {
        await using var receiver = await Receiver.StartAsync(new InMemoryCatalogStore());

        using var largest = await receiver.PutAsync("orders", Document("OrderPlaced").PadRight(1024 * 1024), "orders-service");
        using var larger = await receiver.PutAsync("orders", Document("OrderPlaced").PadRight(1024 * 1024 + 1), "orders-service");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.RequestEntityTooLarge), (largest.StatusCode, larger.StatusCode));
    }

    // Over a socket, because the server stops reading: without "Expect: 100-continue" the producer would still be sending,
    // see a broken connection instead of the answer, and try again for ever. By default the client waits one second for the
    // server's answer before it sends the document anyway, which a slow machine can exceed.
    [Fact]
    public async Task ProducersDocument_LargerThanTheLimit_GetsTheAnswer()
    {
        await using var app = await StartKestrelAsync(new TestLoggerFactory());
        await using var producer = new ServiceCollection()
            .AddRuleLoomPublishing(p => p.ForScope("orders").AddEvent<HugeEvent>().UseHttp(http =>
            {
                http.Endpoint = new Uri(app.Urls.Single());
                http.Client.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { Expect100ContinueTimeout = TimeSpan.FromSeconds(30) });
            }))
            .BuildServiceProvider();

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => producer.PublishRuleLoomSchemasAsync(Ct));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, error.StatusCode);
    }

    // Without a Content-Length, Kestrel is the one that notices.
    [Fact]
    public async Task Body_LargerThanTheServersLimit_IsRefused_AndLogged()
    {
        var logs = new TestLoggerFactory { MinimumLevel = LogLevel.Warning };
        await using var app = await StartKestrelAsync(logs, endpoint => endpoint.WithMetadata(new RequestSizeLimitAttribute(200)));
        using var client = new HttpClient();

        using var response = await client.PutAsync($"{app.Urls.Single()}/ruleloom/v1/scopes/orders",
            new ContentWithoutLength(Encoding.UTF8.GetBytes(Document("OrderPlaced").PadRight(201))), Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("The document is too large.", (string?)(await JsonAsync(response))["title"]);
        Assert.Equal("Scope 'orders' couldn't be published: The document is too large.", Assert.Single(logs.Entries).Message);
    }

    [Fact]
    public async Task ReasonThatQuotesAHugeName_IsShortened()
    {
        var name = new string('x', 100_000);
        await using var receiver = await Receiver.StartAsync(new FailingStore(new ArgumentException($"'{name}' is too long.")));

        using var twice = await receiver.PutAsync("orders", $$"""{ "events": [{ "x-ruleloom-event": "{{name}}" }, { "x-ruleloom-event": "{{name}}" }] }""", "orders-service");
        using var refused = await receiver.PutAsync("orders", Document("OrderPlaced"), "orders-service");

        var detail = (string?)(await JsonAsync(twice))["detail"];
        Assert.StartsWith("Event 'xxx", detail);
        Assert.InRange(detail!.Length, 100, 1000);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(2, receiver.Logs.Entries.Count(e => e.Message.Contains("'xxx")));
        Assert.All(receiver.Logs.Entries, e => Assert.InRange(e.Message.Length, 1, 1000));
    }

    // They're repeated for every field that a later publish removes.
    [Theory]
    [InlineData(500, """{ "NAME": true }""")]
    [InlineData(496, """{ "NAME": { "type": "object", "properties": { "abc": true } } }""")]
    [InlineData(498, """{ "NAME": { "type": "array", "items": { "type": "string" } } }""")]
    [InlineData(492, """{ "NAME": { "type": "array", "items": { "type": "array", "items": { "type": "object", "properties": { "abc": true } } } } }""")]
    [InlineData(491, """{ "ab": { "type": "object", "properties": { "short": true, "NAME": { "type": "array", "items": { "type": "object", "properties": { "abc": true } } } } } }""")]
    public async Task FieldPath_LongerThan500Characters_IsABadRequest_AndNothingIsStored(int longest, string properties)
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store);
        string Body(int length) => $$"""{ "events": [{ "x-ruleloom-event": "OrderPlaced" }, { "x-ruleloom-event": "OrderPaid", "properties": {{properties.Replace("NAME", new string('x', length))}} }] }""";

        using var refused = await receiver.PutAsync("orders", Body(longest + 1), "orders-service");
        var version = await store.GetVersionAsync(Ct);
        using var accepted = await receiver.PutAsync("orders", Body(longest), "orders-service");

        Assert.Equal((HttpStatusCode.BadRequest, "0", HttpStatusCode.OK), (refused.StatusCode, version, accepted.StatusCode));
        var detail = (string?)(await JsonAsync(refused))["detail"];
        Assert.StartsWith("Event 'OrderPaid' has a field path longer than 500 characters: '", detail);
        Assert.InRange(detail!.Length, 150, 200);
    }

    // The 1024 fields differ only in case, so the one that replaces them is found for each, and its replacement would be recorded
    // 1024 times.
    [Fact]
    public async Task LongReplacement_OfAFieldThatReplacesMany_IsABadRequest_AndNothingIsStored()
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store);
        var names = Enumerable.Range(0, 1024).Select(i => string.Concat(Enumerable.Range(0, 10).Select(bit => (i >> bit) % 2 == 0 ? 'a' : 'A')));
        string Body(string fields) => $$"""{ "events": [{ "x-ruleloom-event": "OrderPlaced", "properties": { {{fields}} } }] }""";
        string Replaced(int length) => Body($$""" "aAaAaAaAa_": true, "AAAAAAAAAA": { "type": "integer", "deprecated": true, "x-ruleloom-replaced-by": "{{new string('r', length)}}" } """);
        using var first = await receiver.PutAsync("orders", Body(string.Join(",", names.Select(name => $$""" "{{name}}": { "type": "string" } """))), "orders-service");
        var before = await StateAsync(store);

        using var refused = await receiver.PutAsync("orders", Replaced(30_000), "orders-service");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.BadRequest), (first.StatusCode, refused.StatusCode));
        Assert.Equal(before, await StateAsync(store));

        using var accepted = await receiver.PutAsync("orders", Replaced(500), "orders-service");
        Assert.Equal(1024, SchemaPublishResult.Parse(await accepted.Content.ReadAsStringAsync(Ct)).IncompatibleChanges.Count);
    }

    [Theory]
    [InlineData("""{ "total": FIELD }""", "total")]
    [InlineData("""{ "customer": { "type": "object", "properties": { "tier": FIELD } } }""", "customer.tier")]
    [InlineData("""{ "tags": { "type": "array", "items": FIELD } }""", "tags[]")]
    [InlineData("""{ "lines": { "type": "array", "items": { "type": "object", "properties": { "sku": FIELD } } } }""", "lines[].sku")]
    public async Task Replacement_TooLongOrWithControlCharacters_IsABadRequest_ThatNamesTheField(string properties, string path)
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store);
        Task<HttpResponseMessage> PutAsync(string replacement) => receiver.PutAsync("orders", $$"""
            { "events": [{ "x-ruleloom-event": "OrderPlaced", "properties": {{properties.Replace("FIELD", $$"""{ "type": "string", "deprecated": true, "x-ruleloom-replaced-by": "{{replacement}}" }""")}} }] }
            """, "orders-service");

        foreach (var replacement in new[] { new string('r', 501), "gross\\u0001Total", "gross\u007fTotal" })
        {
            using var refused = await PutAsync(replacement);

            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Equal($"The replacement of field '{path}' of event 'OrderPlaced' is longer than 500 characters or contains control characters.",
                (string?)(await JsonAsync(refused))["detail"]);
        }

        Assert.Equal("0", await store.GetVersionAsync(Ct));
        using var accepted = await PutAsync(new string('r', 500));
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    // Two events with 1000 fields each. The event's name and the field's path have 250 characters each.
    [Theory]
    [InlineData("true", HttpStatusCode.OK)]                                                 // exactly 1,000,000
    [InlineData("""{ "type": "array", "items": true }""", HttpStatusCode.BadRequest)]
    [InlineData("""{ "type": "object", "properties": { "a": true } }""", HttpStatusCode.BadRequest)]
    public async Task FieldPathsWithEventNames_CanAddUpToAMillionCharacters(string lastField, HttpStatusCode status)
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store);
        string Event(string name, string last) => $$"""
            { "x-ruleloom-event": "{{name.PadRight(250, 'x')}}", "properties": { {{string.Join(",", Enumerable.Range(0, 999).Select(i => $"\"{i:D250}\":true"))}}, "{{999:D250}}": {{last}} } }
            """;

        using var response = await receiver.PutAsync("orders", $$"""{ "events": [{{Event("OrderPlaced", "true")}}, {{Event("OrderPaid", lastField)}}] }""", "orders-service");

        Assert.Equal((status, status == HttpStatusCode.OK ? "1" : "0"), (response.StatusCode, await store.GetVersionAsync(Ct)));
        if (status == HttpStatusCode.BadRequest)
            Assert.Contains("more than 1,000,000 characters", (string?)(await JsonAsync(response))["detail"]);
    }

    [Fact]
    public async Task EventName_LongerThan256Characters_IsABadRequest_AndNothingIsStored()
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store);

        using var refused = await receiver.PutAsync("orders", Document(new string('x', 257)), "orders-service");
        var version = await store.GetVersionAsync(Ct);
        using var accepted = await receiver.PutAsync("orders", Document(new string('x', 256)), "orders-service");

        Assert.Equal((HttpStatusCode.BadRequest, "0", HttpStatusCode.OK), (refused.StatusCode, version, accepted.StatusCode));
        Assert.Contains("is longer than 256 characters", (string?)(await JsonAsync(refused))["detail"]);
    }

    // The answer with them can be lost, and the retry changes nothing.
    [Fact]
    public async Task RemovedEvents_AreNamedInTheReceiversLog()
    {
        await using var receiver = await Receiver.StartAsync(new InMemoryCatalogStore());
        await receiver.PublishAsync(p => p.AddEvent<OrderPlaced>().AddEvent<OrderDraftSaved>().AddEvent<OrderArchived>());

        await receiver.PublishAsync(p => p.AddEvent<OrderPlaced>());
        await receiver.PublishAsync(p => p.AddEvent<OrderPlaced>());

        Assert.Equal("Publishing scope 'orders' removed events, so rules on them no longer run: OrderDraftSaved, OrderArchived. Removed without having been deprecated: OrderArchived",
            Assert.Single(receiver.Logs.Entries, e => e.Message.Contains("removed events")).Message);
    }

    [Fact]
    public async Task ApplicationStarts_AndIsReady_WhileTheReceiverIsDown()
    {
        // Bound but not listening, so nothing else gets the port and connections are refused.
        using var down = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        down.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var clock = new ManualClock(Now);
        var logs = new TestLoggerFactory { MinimumLevel = LogLevel.Warning };
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services
            .AddSingleton<TimeProvider>(clock)
            .AddSingleton<ILoggerFactory>(logs)
            .AddRuleLoomPublishing(p => p.ForScope("orders").AddEvent<OrderPlaced>().UseHttp(http => http.Endpoint = new Uri($"http://{down.LocalEndPoint}")))
            .AddHealthChecks();
        await using var app = builder.Build();
        app.MapHealthChecks("/health/ready");

        await app.StartAsync(Ct);

        while ((await clock.NextTimerAsync()).DueTime == TimeSpan.FromSeconds(30))
        {
            // The attempt's timeout. The next timer is the wait after it failed.
        }

        Assert.Contains("couldn't be published", Assert.Single(logs.Entries).Message);
        Assert.Equal("Healthy", await app.GetTestClient().GetStringAsync("/health/ready", Ct));
        Assert.False(app.Lifetime.ApplicationStopping.IsCancellationRequested);
        await app.StopAsync(Ct);
    }

    // Stored by a host's own code with ReplaceScopeAsync, not over HTTP.
    [Fact]
    public async Task ScopeOfAnotherSource_IsAConflict_UntilItIsHandedOver()
    {
        var store = new InMemoryCatalogStore();
        await SeedPaymentsAsync(store);
        await using var receiver = await Receiver.StartAsync(store);
        var before = await StateAsync(store);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => receiver.PublishAsync(p => p.AddEvent<OrderShipped>(), "payments-service", "payments"));
        using var response = await receiver.PutAsync("PAYMENTS?reassignOwner=true", Document("OrderShipped"), "payments-service");

        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict), (error.StatusCode, response.StatusCode));
        Assert.DoesNotContain("payments-service", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(before, await StateAsync(store));
        Assert.Contains(receiver.Logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("is published by 'payments-service'"));

        await store.ReassignScopeAsync("payments", "payments", Ct);

        Assert.Equal(["OrderShipped"], (await receiver.PublishAsync(p => p.AddEvent<OrderShipped>(), "payments-service", "payments")).Added);
    }

    [Fact]
    public async Task ScopeDefinedInTheHostsCode_CanBeHandedOver_OnceTheCodeIsGone()
    {
        var store = new InMemoryCatalogStore();
        await store.SaveAsync(new CatalogDocument { Events = [EventSchemaDefinition.Parse(Schema("OrderPlaced", "orders"))] }, Ct);
        await using var receiver = await Receiver.StartAsync(store);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => receiver.PublishAsync(p => p.AddEvent<OrderPlaced>()));
        Assert.Equal(HttpStatusCode.Conflict, error.StatusCode);

        await store.ReassignScopeAsync("orders", "orders", Ct);

        Assert.Equal(["OrderPlaced"], (await receiver.PublishAsync(p => p.AddEvent<OrderPlaced>())).Changed);
    }

    [Fact]
    public async Task ScopeDefinedInTheHostsCode_IsAConflict()
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store,
            services: s => s.AddRuleLoom(r => r.UseCatalogStore(store).AddCatalog(c => c.UseScope("orders").AddEvent<OrderPlaced>())));
        var before = await StateAsync(store);

        using var response = await receiver.PutAsync("orders", Document("OrderShipped"), "orders-service");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("It has events that are defined in a host's code.", (string?)(await JsonAsync(response))["detail"]);
        Assert.Equal(before, await StateAsync(store));
    }

    [Theory]
    [InlineData("orders", "Orders")]
    [InlineData("ORDERS", "orders")]
    public async Task ScopeSpelledDifferently_InTheUrlAndTheDocument_IsTheSame(string url, string document)
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store);

        using var response = await receiver.PutAsync(url, Document("OrderPlaced", document), "orders-service");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(url, Assert.Single((await store.LoadAsync(Ct)).Events).Scope);
    }

    [Fact]
    public async Task ScopeWithOtherCharacters_ReachesTheReceiverUnchanged()
    {
        const string scope = @"поръчки & co\1 50%";
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store);

        await receiver.PublishAsync(p => p.AddEvent<OrderPlaced>(), "any-scope", scope);

        Assert.Equal(scope, Assert.Single((await store.LoadAsync(Ct)).Events).Scope);
    }

    [Fact]
    public async Task StoreRefusesAName_IsABadRequest_WithoutItsMessage()
    {
        await using var receiver = await Receiver.StartAsync(new FailingStore(new ArgumentException("Column Secret is too short.")));
        receiver.Logs.MinimumLevel = LogLevel.Debug;

        using var response = await receiver.PutAsync("orders", Document("OrderPlaced"), "orders-service");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("Secret", await response.Content.ReadAsStringAsync(Ct));
        Assert.Contains(receiver.Logs.Entries, e => e.Message == "The catalog store refused what was published in scope 'orders': Column Secret is too short.");
        Assert.Contains(receiver.Logs.Exceptions, e => e is { Level: LogLevel.Debug, Exception: ArgumentException { StackTrace: not null } });
        Assert.All(receiver.Logs.Exceptions, e => Assert.Equal(LogLevel.Debug, e.Level));
    }

    [Fact]
    public async Task StoreFails_IsNotHidden()
    {
        await using var receiver = await Receiver.StartAsync(new FailingStore(new TimeoutException("The database is down.")));

        await Assert.ThrowsAsync<TimeoutException>(() => receiver.PutAsync("orders", Document("OrderPlaced"), "orders-service"));
    }

    [Fact]
    public async Task ReceiversJsonOptions_DoNotChangeTheAnswer()
    {
        await using var receiver = await Receiver.StartAsync(new InMemoryCatalogStore(), services: s => s.ConfigureHttpJsonOptions(o =>
            o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseUpper));

        var result = await receiver.PublishAsync(p => p.AddEvent<OrderPlaced>());

        Assert.Equal(["OrderPlaced"], result.Added);
    }

    [Fact]
    public async Task ProducersJsonOptions_NameTheFields()
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store);

        await receiver.PublishAsync(p => p.UseJsonOptions(new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseUpper }).AddEvent<OrderPlaced>());

        Assert.Equal("TOTAL", Assert.Single(Assert.Single((await store.LoadAsync(Ct)).Events).Fields).Name);
    }

    [Fact]
    public async Task PublishedSchemas_AreInTheCatalogThatMapRuleLoomServes()
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store, services: s => s.AddRuleLoom(r => r.UseCatalogStore(store)), app: app => app.MapRuleLoom("/rules"));

        await receiver.PublishAsync(p => p.AddEvent<OrderPlaced>());
        await receiver.Services.RefreshRuleLoomAsync(Ct);
        var catalog = JsonNode.Parse(await receiver.Client.GetStringAsync("/rules/catalog?scope=orders", Ct))!;

        Assert.Equal("OrderPlaced", (string?)Assert.Single(catalog["events"]!.AsArray())!["x-ruleloom-event"]);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("anyone", HttpStatusCode.OK)]
    public async Task WithoutAPolicy_OnlyAuthenticatedCallersCanPublish(string? client, HttpStatusCode status)
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store, receive: _ => { });

        using var response = await receiver.PutAsync("orders", Document("OrderPlaced"), client);

        Assert.Equal((status, status == HttpStatusCode.OK ? "1" : "0"), (response.StatusCode, await store.GetVersionAsync(Ct)));
    }

    [Theory]
    [InlineData("orders-service", HttpStatusCode.OK)]
    [InlineData("any-scope", HttpStatusCode.Forbidden)]      // meets only one of them
    public async Task SeveralPolicies_AreAllRequired(string client, HttpStatusCode status)
    {
        await using var receiver = await Receiver.StartAsync(new InMemoryCatalogStore(),
            receive: r => r.RequireAuthorization("schema-publishers").RequireAuthorization("orders-only"),
            services: s => s.AddAuthorization(o => o.AddPolicy("orders-only", p => p.RequireClaim("client_id", "orders-service"))));

        using var response = await receiver.PutAsync("orders", Document("OrderPlaced"), client);

        Assert.Equal(status, response.StatusCode);
    }

    [Fact]
    public async Task PolicyThatIgnoresTheCaller_StillNeedsAnAuthenticatedOne()
    {
        await using var receiver = await Receiver.StartAsync(new InMemoryCatalogStore(), receive: r => r.RequireAuthorization("anyone"),
            services: s => s.AddAuthorization(o => o.AddPolicy("anyone", p => p.RequireAssertion(_ => true))));

        using var anonymous = await receiver.PutAsync("orders", Document("OrderPlaced"), client: null);
        using var authenticated = await receiver.PutAsync("orders", Document("OrderPlaced"), "orders-service");

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.OK), (anonymous.StatusCode, authenticated.StatusCode));
    }

    // Whoever may publish the scope can take it over, however the URL spells it.
    [Fact]
    public async Task AnotherAuthorizedCaller_CanPublishTheSameScope()
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store);
        await receiver.PublishAsync(p => p.AddEvent<OrderPlaced>());

        var result = await receiver.PublishAsync(p => p.AddEvent<OrderPlaced>().AddEvent<OrderShipped>(), "any-scope", "ORDERS");

        Assert.Equal(["OrderShipped"], result.Added);
        Assert.Empty(result.Removed);
        Assert.Equal(2, (await store.LoadAsync(Ct)).Events.Count);
    }

    // An application that forgot AddAuthentication: it fails instead of letting everyone publish.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutAuthentication_NobodyCanPublish(bool withPolicy)
    {
        var store = new InMemoryCatalogStore();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<ICatalogStore>(store)
            .AddAuthorization(o => o.AddPolicy("anyone", p => p.RequireAssertion(_ => true)))
            .AddRuleLoomReceiver(withPolicy ? r => r.RequireAuthorization("anyone") : null);
        await using var app = builder.Build();
        app.MapRuleLoomReceiver();
        await app.StartAsync(Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            app.GetTestClient().PutAsync("/ruleloom/v1/scopes/orders", new StringContent(Document("OrderPlaced")), Ct));

        Assert.Equal("0", await store.GetVersionAsync(Ct));
    }

    [Theory]
    [InlineData(256, "", HttpStatusCode.OK)]
    [InlineData(257, "", HttpStatusCode.BadRequest)]
    [InlineData(1, "%0A", HttpStatusCode.BadRequest)]
    public async Task Scope_TooLongOrWithControlCharacters_IsABadRequest(int length, string end, HttpStatusCode status)
    {
        var store = new InMemoryCatalogStore();
        await using var receiver = await Receiver.StartAsync(store);

        using var response = await receiver.PutAsync(new string('x', length) + end, Document("OrderPlaced"), "any-scope");

        Assert.Equal((status, status == HttpStatusCode.OK ? "1" : "0"), (response.StatusCode, await store.GetVersionAsync(Ct)));
    }

    [Fact]
    public async Task MapRuleLoomReceiver_WithoutAddRuleLoomReceiverOrAStore_Throws()
    {
        await using var app = WebApplication.CreateBuilder().Build();
        Assert.Contains("AddRuleLoomReceiver", Assert.Throws<InvalidOperationException>(() => app.MapRuleLoomReceiver()).Message);

        var builder = WebApplication.CreateBuilder();
        builder.Services.AddRuleLoomReceiver();
        await using var withoutStore = builder.Build();
        Assert.Contains("catalog store", Assert.Throws<InvalidOperationException>(() => withoutStore.MapRuleLoomReceiver()).Message);
    }

    private static async Task<WebApplication> StartKestrelAsync(TestLoggerFactory logs, Action<IEndpointConventionBuilder>? endpoint = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<ICatalogStore>(new InMemoryCatalogStore()).AddSingleton<ILoggerFactory>(logs).AddRuleLoomReceiver();
        var app = builder.Build();
        var publishing = app.MapRuleLoomReceiver().AllowAnonymous();
        endpoint?.Invoke(publishing);
        await app.StartAsync(Ct);
        return app;
    }

    private static string Document(string eventType, string? scope = null) => $$"""{ "events": [{{Schema(eventType, scope)}}] }""";

    private static string Schema(string eventType, string? scope)
    {
        var schema = new JsonObject { ["x-ruleloom-event"] = eventType, ["type"] = "object" };
        if (scope is not null)
            schema["x-ruleloom-scope"] = scope;
        return schema.ToJsonString();
    }

    private static async Task SeedPaymentsAsync(ICatalogStore store) =>
        await store.ReplaceScopeAsync(new CatalogScopeSnapshot("payments", "payments-service", Now.AddDays(-1),
            [EventSchemaDefinition.Parse("""{ "x-ruleloom-event": "OrderPlaced", "type": "object" }""")]), cancellationToken: Ct);

    private static async Task<string> PaymentsAsync(ICatalogStore store) =>
        Assert.Single((await store.LoadAsync(Ct)).Events, e => e.Scope == "payments").ToJson();

    private static async Task<(string?, string)> StateAsync(ICatalogStore store) => (await store.GetVersionAsync(Ct), (await store.LoadAsync(Ct)).ToJson());

    private static async Task<JsonNode> JsonAsync(HttpResponseMessage response) => JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;

    private static void AssertNothingChanged(SchemaPublishResult result) =>
        Assert.Equal(0, result.Added.Count + result.Changed.Count + result.Removed.Count + result.RemovedWithoutDeprecation.Count + result.IncompatibleChanges.Count);

    private sealed class Receiver(WebApplication app, TestLoggerFactory logs) : IAsyncDisposable
    {
        // Who may publish what, as an application would check it in its policy.
        private static bool MayPublish(ClaimsPrincipal user, string? scope) => user.FindFirst("client_id")?.Value switch
        {
            "orders-service" => string.Equals(scope, "orders", StringComparison.OrdinalIgnoreCase),
            "payments-service" => string.Equals(scope, "payments", StringComparison.OrdinalIgnoreCase),
            "any-scope" => true,
            _ => false
        };

        private int _requests;

        public TestLoggerFactory Logs => logs;

        public IServiceProvider Services => app.Services;

        public HttpClient Client => app.GetTestClient();

        public int Requests => _requests;

        public static async Task<Receiver> StartAsync(ICatalogStore store, Action<IEndpointConventionBuilder>? endpoint = null,
            Action<SchemaReceiverBuilder>? receive = null, Action<IServiceCollection>? services = null, Action<WebApplication>? app = null)
        {
            var logs = new TestLoggerFactory { MinimumLevel = LogLevel.Information };
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services
                .AddSingleton(store)
                .AddSingleton<TimeProvider>(new FixedTimeProvider(Now))
                .AddSingleton<ILoggerFactory>(logs)
                .AddRuleLoomReceiver(receive ?? (r => r.RequireAuthorization("schema-publishers")))
                .AddAuthorization(o => o.AddPolicy("schema-publishers", p => p.RequireAssertion(context =>
                    context.Resource is HttpContext http && MayPublish(context.User, (string?)http.GetRouteValue("scope")))))
                .AddAuthentication("Client").AddScheme<AuthenticationSchemeOptions, ClientAuthentication>("Client", null);
            services?.Invoke(builder.Services);

            var application = builder.Build();
            var receiver = new Receiver(application, logs);
            application.Use(next => http =>
            {
                Interlocked.Increment(ref receiver._requests);
                return next(http);
            });
            app?.Invoke(application);

            var mapped = application.MapRuleLoomReceiver();
            endpoint?.Invoke(mapped);

            await application.StartAsync(Ct);
            return receiver;
        }

        // Points a producer at this receiver.
        public void Connect(SchemaPublishingBuilder producer, string client = "orders-service") =>
            producer.UseHttp(http =>
            {
                http.Endpoint = new Uri("http://localhost");
                http.Client
                    .ConfigurePrimaryHttpMessageHandler(() => app.GetTestServer().CreateHandler())
                    .ConfigureHttpClient(c => c.DefaultRequestHeaders.Add("Authorization", $"Client {client}"));
            });

        public async Task<SchemaPublishResult> PublishAsync(Action<SchemaPublishingBuilder> events, string client = "orders-service", string scope = "orders")
        {
            await using var producer = new ServiceCollection().AddRuleLoomPublishing(p =>
            {
                Connect(p.ForScope(scope), client);
                events(p);
            }).BuildServiceProvider();
            return await producer.PublishRuleLoomSchemasAsync(Ct);
        }

        public Task<HttpResponseMessage> PutAsync(string scope, string body, string? client, Action<HttpRequestMessage>? configure = null) =>
            SendAsync(scope, new StringContent(body, Encoding.UTF8, "application/json"), client, configure);

        public async Task<HttpResponseMessage> SendAsync(string scope, HttpContent content, string? client, Action<HttpRequestMessage>? configure = null)
        {
            using var message = new HttpRequestMessage(HttpMethod.Put, $"/ruleloom/v1/scopes/{scope}") { Content = content };
            if (client is not null)
                message.Headers.Add("Authorization", $"Client {client}");
            configure?.Invoke(message);
            return await Client.SendAsync(message, Ct);
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }

    private sealed class ClientAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(
            Request.Headers.Authorization.ToString().Split(' ', 2) is ["Client", var client]
                ? AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("client_id", client)], "Client")), "Client"))
                : AuthenticateResult.NoResult());
    }

    private sealed class ContentWithoutLength(byte[] body) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(body, 0, body.Length, Ct);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class FailingStore(Exception exception) : ICatalogStore
    {
        public ValueTask<CatalogDocument> LoadAsync(CancellationToken cancellationToken = default) => throw exception;

        public ValueTask SaveAsync(CatalogDocument document, CancellationToken cancellationToken = default) => throw exception;

        public ValueTask<ScopeReplacement> ReplaceScopeAsync(CatalogScopeSnapshot snapshot, bool reassignOwner = false,
            CancellationToken cancellationToken = default) => throw exception;
    }

    public sealed record Order(decimal Total);

    public sealed record OrderWithCurrency(decimal Total, string Currency);

    public sealed record OrderWithoutTotal(string Currency);

    public sealed class OrderPlaced : EventSchema<Order>
    {
        public OrderPlaced() => Event("OrderPlaced");
    }

    public sealed class OrderPlacedWithCurrency : EventSchema<OrderWithCurrency>
    {
        public OrderPlacedWithCurrency() => Event("OrderPlaced");
    }

    public sealed class OrderPlacedWithoutTotal : EventSchema<OrderWithoutTotal>
    {
        public OrderPlacedWithoutTotal() => Event("OrderPlaced");
    }

    public sealed class OrderDraftSaved : EventSchema<Order>
    {
        public OrderDraftSaved() => Event("OrderDraftSaved").Deprecated("Drafts aren't saved any more.");
    }

    public sealed class OrderArchived : EventSchema<Order>
    {
        public OrderArchived() => Event("OrderArchived");
    }

    public sealed class HugeEvent : EventSchema<Order>
    {
        public HugeEvent() => Event("HugeEvent").Description(new string('x', 20_000_000));
    }

    public sealed class OrderShipped : EventSchema<Order>
    {
        public OrderShipped() => Event("OrderShipped");
    }
}
