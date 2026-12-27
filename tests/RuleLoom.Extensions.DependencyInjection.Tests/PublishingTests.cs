using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RuleLoom.Schemas;
using RuleLoom.Tests;

namespace RuleLoom.Extensions.DependencyInjection.Tests;

// The producer alone, with a receiver that answers what the test says and a clock the test controls. Together with the real
// endpoint it's tested in RuleLoom.AspNetCore.Tests.
public class PublishingTests
{
    private const string Token = "s3cret-token";

    private static readonly DateTimeOffset Now = new(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task HostStart_SendsTheScopesDocument()
    {
        await using var producer = new Producer(_ => Published());

        await producer.StartAsync();
        await producer.Loop;

        var request = Assert.Single(producer.Requests);
        Assert.Equal((HttpMethod.Put, "https://rules.example.com/ruleloom/v1/scopes/orders", $"Bearer {Token}"), (request.Method, request.Address, request.Authorization));
        Assert.Equal(new SchemaCollection().UseScope("orders").Add<OrderPlacedSchema>().ToJson(), request.Body);
        Assert.Equal("Published the schemas of scope 'orders'. Added: OrderPlaced. Changed: none",
            Assert.Single(producer.Logs.Entries).Message);
    }

    [Theory]
    [InlineData("https://rules.example.com/", "https://rules.example.com")]
    [InlineData("http://10.0.0.5:8080", "http://10.0.0.5:8080")]
    [InlineData("https://example.com/rules-app", "https://example.com/rules-app")]      // behind a reverse proxy
    [InlineData("https://example.com/rules-app/", "https://example.com/rules-app")]
    public async Task Endpoint_GetsTheProtocolsPath(string endpoint, string prefix)
    {
        await using var producer = new Producer(_ => Published(), endpoint: endpoint);

        await producer.Services.PublishRuleLoomSchemasAsync(Ct);

        Assert.Equal($"{prefix}/ruleloom/v1/scopes/orders", Assert.Single(producer.Requests).Address);
    }

    [Fact]
    public async Task TemporaryFailures_AreRetried_WithDelaysThatGrowToFiveMinutes()
    {
        const int Failures = 12;
        await using var producer = new Producer(attempt => attempt switch
        {
            > Failures => Published(),
            _ when attempt % 3 == 0 => throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused"),
            _ => Answer(HttpStatusCode.ServiceUnavailable)
        });
        await producer.StartAsync();

        foreach (var expected in (int[])[2, 4, 8, 16, 32, 64, 128, 256, 300, 300, 300, 300])
        {
            var delay = await producer.NextDelayAsync();
            Assert.InRange(delay.DueTime.TotalSeconds, expected * 0.8, expected);
            delay.Elapse();
        }

        await producer.Loop;
        Assert.Equal(Failures + 1, producer.Requests.Count);
        Assert.Single(producer.Requests.Select(r => r.Body).Distinct());
        Assert.Equal(Failures, producer.Logs.Entries.Count(e => e.Level == LogLevel.Warning));
        Assert.Contains(producer.Logs.Entries, e => e.Message.Contains("Connection refused"));
        Assert.Contains(producer.Logs.Entries, e => e.Message.Contains("answered 503"));
        Assert.DoesNotContain(producer.Logs.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task Delays_AreSpreadOut()
    {
        var delays = new HashSet<TimeSpan>();
        for (var i = 0; i < 10; i++)
        {
            await using var producer = new Producer(_ => Answer(HttpStatusCode.ServiceUnavailable));
            await producer.StartAsync();
            delays.Add((await producer.NextDelayAsync()).DueTime);
        }

        Assert.True(delays.Count > 1, "Instances that start together would retry together.");
    }

    [Theory]
    [InlineData("120", 120, 120)]
    [InlineData("Sat, 26 Dec 2026 09:02:00 GMT", 120, 120)]
    [InlineData("3600", 3600, 3600)]
    [InlineData("3601", 3600, 3600)]                               // at most an hour
    [InlineData("2147483647", 3600, 3600)]
    [InlineData("Fri, 31 Dec 9999 23:59:59 GMT", 3600, 3600)]
    [InlineData("0", 1.6, 2)]                                      // never less than the own delay
    [InlineData("Sat, 26 Dec 2026 08:00:00 GMT", 1.6, 2)]
    [InlineData("soon", 1.6, 2)]
    public async Task RetryAfter_CanOnlyMakeTheDelayLonger(string retryAfter, double from, double to)
    {
        await using var producer = new Producer(attempt =>
        {
            if (attempt > 1)
                return Published();
            var response = Answer(HttpStatusCode.TooManyRequests);
            response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
            return response;
        });
        await producer.StartAsync();

        var delay = await producer.NextDelayAsync();

        Assert.InRange(delay.DueTime.TotalSeconds, from, to);
        Assert.Single(producer.Requests);
        delay.Elapse();
        await producer.Loop;
        Assert.Equal(2, producer.Requests.Count);
    }

    [Theory]
    [InlineData(408)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(504)]
    public async Task TemporaryAnswer_IsRetried(int status)
    {
        await using var producer = new Producer(attempt => attempt == 1 ? Answer((HttpStatusCode)status) : Published());
        await producer.StartAsync();

        (await producer.NextDelayAsync()).Elapse();
        await producer.Loop;

        Assert.Equal(2, producer.Requests.Count);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(409)]
    [InlineData(413)]
    [InlineData(417)]                                    // a proxy that doesn't know "Expect: 100-continue"
    [InlineData(422)]
    [InlineData(301)]                                    // the credentials don't go to the other address
    [InlineData(303)]
    [InlineData(307)]
    [InlineData(202)]                                    // accepted by something that isn't the endpoint
    [InlineData(204)]
    [InlineData(200, "<html>Sign in</html>")]
    [InlineData(200, "{}")]
    [InlineData(200, "null")]
    [InlineData(200, """{ "added": [null], "changed": [], "removed": [], "removedWithoutDeprecation": [], "incompatibleChanges": [] }""")]
    public async Task PermanentAnswer_LogsOneError_AndStops(int status, string body = "a body that isn't logged")
    {
        await using var producer = new Producer(_ =>
        {
            var response = Answer((HttpStatusCode)status, body);
            response.Headers.Location = new Uri("https://elsewhere.example.com/");
            return response;
        });

        await producer.StartAsync();
        await producer.Loop;

        Assert.Single(producer.Requests);
        var (level, message) = Assert.Single(producer.Logs.Entries);
        Assert.Equal(LogLevel.Error, level);
        Assert.Contains($"the receiver answered {status}, ", message);
        Assert.DoesNotContain(body, message);
        Assert.DoesNotContain("elsewhere.example.com", message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]    // noticed while reading it
    public async Task AnswerLargerThanTheLimit_LogsOneError_AndStops(bool hasLength)
    {
        await using var producer = new Producer(_ =>
        {
            var body = new byte[60 * 1024 * 1024 + 1];
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = hasLength ? new ByteArrayContent(body) : new StreamContent(new StreamOfUnknownLength(body))
            };
        });

        await producer.StartAsync();
        await producer.Loop;

        Assert.Single(producer.Requests);
        var (level, message) = Assert.Single(producer.Logs.Entries);
        Assert.Equal(LogLevel.Error, level);
        Assert.Contains("the receiver answered 200, but with more than 60 MB", message);
    }

    [Fact]
    public async Task NoAnswer_TimesOutAfterThirtySeconds_AndIsRetried()
    {
        await using var producer = new Producer(async (attempt, token) =>
        {
            if (attempt == 1)
                await Task.Delay(Timeout.Infinite, token);
            return Published();
        });
        await producer.StartAsync();

        var timeout = await producer.Clock.NextTimerAsync();
        Assert.Equal(TimeSpan.FromSeconds(30), timeout.DueTime);
        await producer.WaitForRequestAsync();
        timeout.Elapse();
        (await producer.NextDelayAsync()).Elapse();
        await producer.Loop;

        Assert.Equal(2, producer.Requests.Count);
        Assert.Contains("there was no answer in time", producer.Logs.Entries.First().Message);
    }

    [Fact]
    public async Task AnswerThatStopsHalfway_TimesOutToo()
    {
        await using var producer = new Producer(attempt => attempt == 1
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new HangingStream()) }
            : Published());
        await producer.StartAsync();
        var timeout = await producer.Clock.NextTimerAsync();
        await producer.WaitForRequestAsync();

        timeout.Elapse();
        (await producer.NextDelayAsync()).Elapse();
        await producer.Loop;

        Assert.Equal(2, producer.Requests.Count);
    }

    [Fact]
    public async Task HostStop_WhileWaiting_EndsWithoutAnotherAttempt()
    {
        await using var producer = new Producer(_ => Answer(HttpStatusCode.ServiceUnavailable));
        await producer.StartAsync();
        var delay = await producer.NextDelayAsync();

        await producer.StopAsync();
        delay.Elapse();

        Assert.True(producer.Loop.IsCompletedSuccessfully);
        Assert.Single(producer.Requests);
        Assert.Single(producer.Logs.Entries);   // the attempt's warning
    }

    [Fact]
    public async Task HostStop_DuringAnAttempt_CancelsIt_AndLogsNoFailure()
    {
        await using var producer = new Producer(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return Published();
        });
        await producer.StartAsync();
        await producer.WaitForRequestAsync();

        await producer.StopAsync();

        Assert.True(producer.Loop.IsCompletedSuccessfully);
        Assert.Empty(producer.Logs.Entries);
    }

    [Fact]
    public async Task ApplicationThatDoesNotFinishStarting_PublishesNothing()
    {
        using var lifetime = new Lifetime();
        await using var producer = new Producer(_ => Published(), services: s => s.AddSingleton<IHostApplicationLifetime>(lifetime));
        await producer.StartAsync();
        await lifetime.Awaited.WaitAsync(TimeSpan.FromSeconds(30), Ct);   // a loop stopped before it runs is cancelled instead

        await producer.StopAsync();

        Assert.True(producer.Loop.IsCompletedSuccessfully);
        Assert.Empty(producer.Requests);
    }

    [Fact]
    public async Task ApplicationStarted_Publishes()
    {
        using var lifetime = new Lifetime();
        await using var producer = new Producer(_ => Published(), services: s => s.AddSingleton<IHostApplicationLifetime>(lifetime));
        await producer.StartAsync();

        lifetime.Start();
        await producer.Loop;

        Assert.Single(producer.Requests);
    }

    [Fact]
    public async Task RemovedEventsAndIncompatibleChanges_AreWarnings()
    {
        await using var producer = new Producer(_ => Answer(HttpStatusCode.OK, """
            { "added": [], "changed": ["OrderPlaced"], "removed": ["OrderDraftSaved", "OrderArchived"], "removedWithoutDeprecation": ["OrderArchived"],
              "incompatibleChanges": [
                { "eventType": "OrderPlaced", "path": "total", "from": "number", "to": "string", "source": "orders-service", "changedAt": "2026-12-26T09:00:00+00:00" },
                { "eventType": "OrderPlaced", "path": "customer.tier", "from": "string", "source": "orders-service", "changedAt": "2026-12-26T09:00:00+00:00" }] }
            """));

        await producer.StartAsync();
        await producer.Loop;

        Assert.Equal(
        [
            "Publishing scope 'orders' removed events, so rules on them no longer run: OrderDraftSaved, OrderArchived. Removed without having been deprecated: OrderArchived",
            "Publishing scope 'orders' changed fields in ways that existing rules may not work with: OrderPlaced total (Number to String), OrderPlaced customer.tier (String to removed)"
        ], producer.Logs.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message));
    }

    [Theory]
    [InlineData(50, "OrderPlaced f49 (Number to removed)")]
    [InlineData(51, "OrderPlaced f49 (Number to removed) and 1 more, which the receiver lists as catalog problems")]
    public async Task ManyIncompatibleChanges_OnlyFiftyAreLogged_AndRemovedEventsAll(int count, string end)
    {
        var events = Enumerable.Range(0, 60).Select(i => $"Event{i}").ToList();
        await using var producer = new Producer(_ => Answer(HttpStatusCode.OK, new SchemaPublishResult
        {
            Added = [], Changed = ["OrderPlaced"], Removed = events, RemovedWithoutDeprecation = events,
            IncompatibleChanges = [.. Enumerable.Range(0, count).Select(i => new IncompatibleChange
            {
                EventType = "OrderPlaced", Path = $"f{i}", From = FieldType.Number, Source = "orders-service", ChangedAt = Now
            })]
        }.ToJson()));

        await producer.StartAsync();
        await producer.Loop;

        var warnings = producer.Logs.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).ToList();
        Assert.EndsWith(string.Join(", ", events), warnings[0]);
        Assert.EndsWith(end, warnings[1]);
        Assert.Equal(50, warnings[1].Split("OrderPlaced f").Length - 1);
    }

    [Fact]
    public async Task ExceptionThatQuotesAToken_IsRetried_AndNeverLogged()
    {
        // What HttpClient throws for a header with a line break: its message contains the value.
        var quoting = Assert.Throws<FormatException>(() => new HttpClient().DefaultRequestHeaders.Add("Authorization", $"Bearer {Token}\n"));
        Assert.Contains(Token, quoting.Message);
        await using var producer = new Producer(attempt => attempt switch
        {
            1 => throw quoting,
            2 => throw new HttpRequestException($"The token service refused {Token}."),
            _ => Answer(HttpStatusCode.BadRequest, Token)
        });
        await producer.StartAsync();

        (await producer.NextDelayAsync()).Elapse();
        (await producer.NextDelayAsync()).Elapse();
        await producer.Loop;

        Assert.Equal(3, producer.Logs.Entries.Count);
        Assert.Contains("System.FormatException was thrown", producer.Logs.Entries.First().Message);
        AssertNoSecret(producer);
    }

    [Fact]
    public async Task Logs_AtEveryLevel_ContainNoCredentials()
    {
        await using var producer = new Producer(attempt => attempt == 1 ? Answer(HttpStatusCode.ServiceUnavailable, Token) : Published(), minimumLevel: LogLevel.Trace);
        await producer.StartAsync();

        (await producer.NextDelayAsync()).Elapse();
        await producer.Loop;

        Assert.Equal(2, producer.Logs.Entries.Count);   // none from HttpClient, which logs headers
        AssertNoSecret(producer);
    }

    [Fact]
    public async Task OnDemand_HostPublishesNothing_AndTheCallPublishesOnce()
    {
        await using var producer = new Producer(_ => Published(), p => p.PublishOnlyOnDemand());

        await producer.StartAsync();
        Assert.Empty(producer.Requests);
        var result = await producer.Services.PublishRuleLoomSchemasAsync(Ct);

        Assert.Equal(["OrderPlaced"], result?.Added);
        Assert.Single(producer.Requests);
        Assert.Equal(LogLevel.Information, Assert.Single(producer.Logs.Entries).Level);
    }

    [Theory]
    [InlineData(503)]
    [InlineData(409)]
    [InlineData(200)]
    public async Task OnDemand_Failure_Throws_WithoutARetry(int status)
    {
        await using var producer = new Producer(_ => Answer((HttpStatusCode)status, Token));

        var error = await Assert.ThrowsAsync<SchemaPublishException>(() => producer.Services.PublishRuleLoomSchemasAsync(Ct));

        Assert.Equal((status, status == 503), ((int?)(error.InnerException as HttpRequestException)?.StatusCode, error.IsTemporary));
        Assert.StartsWith($"The schemas of scope 'orders' couldn't be published: the receiver answered {status}, ", error.Message);
        Assert.EndsWith("(https://rules.example.com/ruleloom/v1/scopes/orders).", error.Message);
        Assert.DoesNotContain(Token, error.ToString());
        Assert.Single(producer.Requests);
        Assert.Equal(TimeSpan.FromSeconds(30), (await producer.Clock.NextTimerAsync()).DueTime);
        Assert.False(producer.Clock.HasTimer);   // only the attempt's timeout
    }

    [Fact]
    public async Task OnDemand_NoAnswer_TimesOut()
    {
        await using var producer = new Producer(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return Published();
        });
        var publish = producer.Services.PublishRuleLoomSchemasAsync(Ct);
        await producer.WaitForRequestAsync();

        (await producer.Clock.NextTimerAsync()).Elapse();

        var error = await Assert.ThrowsAsync<SchemaPublishException>(() => publish);
        Assert.True(error.IsTemporary);
        Assert.Null(error.InnerException);
        Assert.Contains("no answer in time", error.Message);
    }

    [Fact]
    public async Task OnDemand_NetworkError_KeepsIt_AndAnyOtherExceptionIsOnlyNamed()
    {
        var refused = new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused");
        await using var producer = new Producer(attempt => throw (attempt == 1 ? refused : new FormatException($"Bearer {Token}")));

        var network = await Assert.ThrowsAsync<SchemaPublishException>(() => producer.Services.PublishRuleLoomSchemasAsync(Ct));
        var other = await Assert.ThrowsAsync<SchemaPublishException>(() => producer.Services.PublishRuleLoomSchemasAsync(Ct));

        Assert.Same(refused, network.InnerException);
        Assert.Contains("System.FormatException", other.Message);
        Assert.DoesNotContain(Token, other.ToString());
    }

    // .NET's message has the proxy's address, with the password.
    [Fact]
    public async Task ProxyThatRefuses_IsRetried_WithoutItsPassword()
    {
        using var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        var refusal = RefuseAsync();
        await using var producer = new ServiceCollection().AddRuleLoomPublishing(p => p.ForScope("orders").AddEvent<OrderPlacedSchema>().UseHttp(http =>
        {
            http.Endpoint = new Uri("https://rules.example.com");
            http.Client.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { Proxy = new AddressWithPassword(new Uri($"http://user:{Token}@{proxy.LocalEndpoint}")) });
        })).BuildServiceProvider();

        var error = await Assert.ThrowsAsync<SchemaPublishException>(() => producer.PublishRuleLoomSchemasAsync(Ct));
        await refusal;

        Assert.True(error.IsTemporary);
        Assert.Contains("the proxy refused to connect to the receiver", error.Message);
        Assert.DoesNotContain(Token, error.ToString());

        async Task RefuseAsync()
        {
            using var client = await proxy.AcceptTcpClientAsync(Ct);
            using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
            while (await reader.ReadLineAsync(Ct) is { Length: > 0 })
            {
                // CONNECT and its headers
            }
            await client.GetStream().WriteAsync("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), Ct);
        }
    }

    // As HTTPS_PROXY gives it. WebProxy keeps it too.
    private sealed class AddressWithPassword(Uri address) : IWebProxy
    {
        public ICredentials? Credentials { get; set; }

        public Uri GetProxy(Uri destination) => address;

        public bool IsBypassed(Uri host) => false;
    }

    [Fact]
    public async Task OnDemand_Cancelled_IsNotAFailure()
    {
        await using var producer = new Producer(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return Published();
        });
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var publish = producer.Services.PublishRuleLoomSchemasAsync(cancellation.Token);
        await producer.WaitForRequestAsync();

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publish);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]     // also when it doesn't publish
    public async Task InvalidConfiguration_FailsStartupAndTheCall(bool onDemand)
    {
        await FailsAsync("No scope to publish", p => p.AddEvent<OrderPlacedSchema>().UseHttp(http => http.Endpoint = new Uri("https://rules.example.com")));
        await FailsAsync("Nowhere to publish the scope 'orders' to", p => p.ForScope("orders").AddEvent<OrderPlacedSchema>());
        await FailsAsync("No events to publish in the scope 'orders'", p => p.ForScope("orders").UseHttp(http => http.Endpoint = new Uri("https://rules.example.com")));
        await FailsAsync("NamelessSchema doesn't name its event", p => p.ForScope("orders").AddEvent<NamelessSchema>().UseHttp(http => http.Endpoint = new Uri("https://rules.example.com")));
        await FailsAsync("appears more than once", p => p.ForScope("orders").AddEvent<OrderPlacedSchema>().AddEvent<OrderPlacedSchema>().UseHttp(http => http.Endpoint = new Uri("https://rules.example.com")));

        async Task FailsAsync(string message, Action<SchemaPublishingBuilder> configure)
        {
            await using var services = AddRuleLoomTests.Build(new ServiceCollection().AddRuleLoomPublishing(p =>
            {
                configure(p);
                if (onDemand)
                    p.PublishOnlyOnDemand();
            }));

            var startup = await Assert.ThrowsAsync<InvalidOperationException>(() => Assert.Single(services.GetServices<IHostedService>()).StartAsync(Ct));
            var call = await Assert.ThrowsAsync<InvalidOperationException>(() => services.PublishRuleLoomSchemasAsync(Ct));

            Assert.Contains(message, startup.Message);
            Assert.Contains(message, call.Message);
        }
    }

    [Fact]
    public async Task SeveralCalls_ConfigureOnePublication()
    {
        await using var producer = new Producer(_ => Published(), services: s => s
            .AddRuleLoomPublishing(p => p.ForScope("ORDERS").AddEvent<OrderShippedSchema>())
            .AddRuleLoom());

        await producer.Services.PublishRuleLoomSchemasAsync(Ct);

        Assert.Equal(["OrderPlaced", "OrderShipped"], CatalogDocument.Parse(Assert.Single(producer.Requests).Body).Events.Select(e => e.EventType));
    }

    [Fact]
    public void AnotherScopeOrEndpoint_Throws()
    {
        new ServiceCollection().AddRuleLoomPublishing(p =>
        {
            p.ForScope("orders").UseHttp(http => http.Endpoint = new Uri("https://rules.example.com"));

            Assert.Throws<InvalidOperationException>(() => p.ForScope("payments"));
            Assert.Throws<InvalidOperationException>(() => p.UseHttp(http => http.Endpoint = new Uri("https://other.example.com")));
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("rules")]
    [InlineData("/rules")]
    [InlineData("ftp://rules.example.com")]
    [InlineData("https://orders:s3cret-token@rules.example.com/rules")]
    [InlineData("https://rules.example.com/rules?key=s3cret-token")]
    [InlineData("https://rules.example.com/rules#s3cret-token")]
    public void InvalidEndpoint_Throws_WithoutRepeatingIt(string? address)
    {
        new ServiceCollection().AddRuleLoomPublishing(p =>
        {
            var error = Assert.Throws<ArgumentException>(() => p.UseHttp(http =>
                http.Endpoint = address is null ? null : new Uri(address, UriKind.RelativeOrAbsolute)));
            Assert.DoesNotContain(Token, error.Message);
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("orders/eu")]
    public void ScopeThatCannotBeInAUrl_Throws(string scope) =>
        new ServiceCollection().AddRuleLoomPublishing(p => Assert.Throws<ArgumentException>(() => p.ForScope(scope)));

    [Fact]
    public async Task Publish_WithoutRegistration_Throws()
    {
        await using var services = new ServiceCollection().BuildServiceProvider();

        await Assert.ThrowsAsync<InvalidOperationException>(() => services.PublishRuleLoomSchemasAsync(Ct));
    }

    [Fact]
    public async Task DefaultHandler_DoesNotFollowRedirects_OrKeepCookies()
    {
        await using var services = new ServiceCollection()
            .AddRuleLoomPublishing(p => p.UseHttp(http => http.Endpoint = new Uri("https://rules.example.com"))).BuildServiceProvider();

        var handler = services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler("RuleLoom.Publishing");
        while (handler is DelegatingHandler { InnerHandler: { } inner })
            handler = inner;

        var sockets = Assert.IsType<SocketsHttpHandler>(handler);
        Assert.False(sockets.AllowAutoRedirect || sockets.UseCookies);
    }

    // Everything but HTTP, with a publisher of the application's own.
    [Fact]
    public async Task OwnPublisher_GetsTheDocument_WithRetries_AndLogs()
    {
        await using var app = new OwnPublisherApp(attempt => attempt switch
        {
            1 => throw new SchemaPublishException("the disk is full", isTemporary: true) { RetryAfter = TimeSpan.FromMinutes(1) },
            2 => throw new IOException(Token),
            _ => null                                      // published, but it can't tell what changed
        });
        await app.StartAsync();

        var asked = await app.Clock.NextTimerAsync();
        asked.Elapse();
        (await app.Clock.NextTimerAsync()).Elapse();
        await app.Loop;

        Assert.Equal(TimeSpan.FromMinutes(1), asked.DueTime);
        Assert.Equal(3, app.Publisher.Published.Count);
        Assert.All(app.Publisher.Published, p => Assert.Equal(("orders", new SchemaCollection().UseScope("orders").Add<OrderPlacedSchema>().ToJson()), (p.Scope, p.Document)));
        Assert.Collection(app.Logs.Entries.Select(e => e.Message),
            m => Assert.StartsWith("The schemas of scope 'orders' couldn't be published: the disk is full. Trying again in 00:01:00", m),
            m => Assert.StartsWith("The schemas of scope 'orders' couldn't be published: System.IO.IOException was thrown by MemoryPublisher. Trying again", m),
            m => Assert.Equal("Published the schemas of scope 'orders'. What that changed isn't known", m));
    }

    // Many publishers wrap every exception, also the cancellation.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OwnPublisher_CancelledDuringAnAttempt_IsNotAFailure(bool wraps)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using var app = new OwnPublisherApp(_ =>
        {
            cancellation.Cancel();
            throw wraps ? new SchemaPublishException("cancelled", isTemporary: true) : new FormatException(Token);
        });

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => app.Services.PublishRuleLoomSchemasAsync(cancellation.Token));

        Assert.DoesNotContain(Token, error.ToString());
        Assert.Empty(app.Logs.Entries);
    }

    [Fact]
    public async Task OwnPublisher_PermanentFailure_LogsOneError_AndStops()
    {
        await using var app = new OwnPublisherApp(_ => throw new SchemaPublishException("the file is read-only", isTemporary: false));

        await app.StartAsync();
        await app.Loop;

        Assert.Single(app.Publisher.Published);
        var (level, message) = Assert.Single(app.Logs.Entries);
        Assert.Equal(LogLevel.Error, level);
        Assert.Contains("the file is read-only", message);
    }

    [Fact]
    public async Task OwnPublisher_OnDemand_ReturnsItsResult()
    {
        var result = new SchemaPublishResult { Added = ["OrderPlaced"], Changed = [], Removed = [], RemovedWithoutDeprecation = [], IncompatibleChanges = [] };
        await using var app = new OwnPublisherApp(attempt => attempt == 1 ? result : throw new IOException(Token));

        Assert.Same(result, await app.Services.PublishRuleLoomSchemasAsync(Ct));
        var error = await Assert.ThrowsAsync<SchemaPublishException>(() => app.Services.PublishRuleLoomSchemasAsync(Ct));
        Assert.DoesNotContain(Token, error.ToString());
    }

    [Fact]
    public async Task UsePublisher_ByType_GetsItsServices()
    {
        var publisher = new MemoryPublisher(_ => null);
        await using var services = new ServiceCollection()
            .AddSingleton(publisher)
            .AddRuleLoomPublishing(p => p.ForScope("orders").AddEvent<OrderPlacedSchema>().UsePublisher<ForwardingPublisher>())
            .BuildServiceProvider();

        Assert.Null(await services.PublishRuleLoomSchemasAsync(Ct));
        Assert.Single(publisher.Published);
    }

    [Fact]
    public void SecondPublisher_Throws() =>
        new ServiceCollection().AddRuleLoomPublishing(p =>
        {
            p.UsePublisher<ForwardingPublisher>();

            Assert.Throws<InvalidOperationException>(() => p.UsePublisher(_ => new MemoryPublisher(_ => null)));
            Assert.Throws<InvalidOperationException>(() => p.UseHttp(http => http.Endpoint = new Uri("https://rules.example.com")));
        });

    private static void AssertNoSecret(Producer producer)
    {
        Assert.DoesNotContain(producer.Logs.Entries, e => e.Message.Contains(Token));
        Assert.DoesNotContain(producer.Logs.Values, v => v.Values.Any(value => value?.ToString()?.Contains(Token) == true));
    }

    private static HttpResponseMessage Published() => Answer(HttpStatusCode.OK,
        new SchemaPublishResult { Added = ["OrderPlaced"], Changed = [], Removed = [], RemovedWithoutDeprecation = [], IncompatibleChanges = [] }.ToJson());

    private static HttpResponseMessage Answer(HttpStatusCode status, string body = "") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class MemoryPublisher(Func<int, SchemaPublishResult?> publish) : ISchemaPublisher
    {
        public List<SchemaPublication> Published { get; } = [];

        public Task<SchemaPublishResult?> PublishAsync(SchemaPublication publication, CancellationToken cancellationToken)
        {
            Published.Add(publication);
            return Task.FromResult(publish(Published.Count));
        }
    }

    private sealed class ForwardingPublisher(MemoryPublisher publisher) : ISchemaPublisher
    {
        public Task<SchemaPublishResult?> PublishAsync(SchemaPublication publication, CancellationToken cancellationToken) =>
            publisher.PublishAsync(publication, cancellationToken);
    }

    private sealed class OwnPublisherApp : IAsyncDisposable
    {
        public OwnPublisherApp(Func<int, SchemaPublishResult?> publish)
        {
            Publisher = new MemoryPublisher(publish);
            Services = AddRuleLoomTests.Build(new ServiceCollection()
                .AddSingleton<TimeProvider>(Clock)
                .AddSingleton<ILoggerFactory>(Logs)
                .AddRuleLoomPublishing(p => p.ForScope("orders").AddEvent<OrderPlacedSchema>().UsePublisher(_ => Publisher)));
        }

        public MemoryPublisher Publisher { get; }

        public ServiceProvider Services { get; }

        public ManualClock Clock { get; } = new(Now);

        public TestLoggerFactory Logs { get; } = new() { MinimumLevel = LogLevel.Information };

        public Task Loop => Hosted.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        private BackgroundService Hosted => (BackgroundService)Assert.Single(Services.GetServices<IHostedService>());

        public Task StartAsync() => Hosted.StartAsync(Ct);

        public ValueTask DisposeAsync() => Services.DisposeAsync();
    }

    // An application that publishes the scope "orders" to a receiver that answers with "answer", given the attempt's number.
    private sealed class Producer : IAsyncDisposable
    {
        private readonly Receiver _receiver;

        public Producer(Func<int, HttpResponseMessage> answer, Action<SchemaPublishingBuilder>? configure = null, Action<IServiceCollection>? services = null,
            LogLevel minimumLevel = LogLevel.Information, string endpoint = "https://rules.example.com")
            : this((attempt, _) => Task.FromResult(answer(attempt)), configure, services, minimumLevel, endpoint)
        {
        }

        public Producer(Func<int, CancellationToken, Task<HttpResponseMessage>> answer, Action<SchemaPublishingBuilder>? configure = null,
            Action<IServiceCollection>? services = null, LogLevel minimumLevel = LogLevel.Information, string endpoint = "https://rules.example.com")
        {
            _receiver = new Receiver(answer);
            Logs = new TestLoggerFactory { MinimumLevel = minimumLevel };
            var collection = new ServiceCollection()
                .AddSingleton<TimeProvider>(Clock)
                .AddSingleton<ILoggerFactory>(Logs)
                .AddRuleLoomPublishing(p =>
                {
                    p.ForScope("orders").AddEvent<OrderPlacedSchema>().UseHttp(http =>
                    {
                        http.Endpoint = new Uri(endpoint);
                        http.Client
                            .ConfigurePrimaryHttpMessageHandler(() => _receiver)
                            .ConfigureHttpClient(c => c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token));
                    });
                    configure?.Invoke(p);
                });
            services?.Invoke(collection);
            Services = AddRuleLoomTests.Build(collection);
        }

        public ServiceProvider Services { get; }

        public ManualClock Clock { get; } = new(Now);

        public TestLoggerFactory Logs { get; }

        public List<Sent> Requests => _receiver.Requests;

        public Task Loop => Hosted.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        private BackgroundService Hosted => (BackgroundService)Assert.Single(Services.GetServices<IHostedService>());

        public Task StartAsync() => Hosted.StartAsync(Ct);

        public Task StopAsync() => Hosted.StopAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // The wait before the next attempt; every attempt also starts a timer for its timeout.
        public async Task<ManualClock.ManualTimer> NextDelayAsync()
        {
            var timer = await Clock.NextTimerAsync();
            return timer.DueTime == TimeSpan.FromSeconds(30) ? await NextDelayAsync() : timer;
        }

        public Task WaitForRequestAsync() => _receiver.Received.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        public ValueTask DisposeAsync() => Services.DisposeAsync();
    }

    private sealed record Sent(HttpMethod Method, string Address, string Authorization, string Body);

    private sealed class Receiver(Func<int, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public List<Sent> Requests { get; } = [];

        public TaskCompletionSource Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new Sent(request.Method, request.RequestUri!.AbsoluteUri, request.Headers.Authorization!.ToString(),
                await request.Content!.ReadAsStringAsync(cancellationToken)));
            Received.TrySetResult();
            return await answer(Requests.Count, cancellationToken);
        }
    }

    private sealed class Lifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _started = new();

        private readonly TaskCompletionSource _awaited = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Awaited => _awaited.Task;

        public CancellationToken ApplicationStarted
        {
            get
            {
                _awaited.TrySetResult();
                return _started.Token;
            }
        }

        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void Start() => _started.Cancel();
        public void StopApplication() { }
        public void Dispose() => _started.Dispose();
    }

    private sealed class HangingStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);
    }

    private sealed class StreamOfUnknownLength(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;
    }

    public sealed record Order(decimal Total);

    public sealed class OrderPlacedSchema : EventSchema<Order>
    {
        public OrderPlacedSchema() => Event("OrderPlaced");
    }

    public sealed class OrderShippedSchema : EventSchema<Order>
    {
        public OrderShippedSchema() => Event("OrderShipped");
    }

    public sealed class NamelessSchema : EventSchema<Order>;
}
