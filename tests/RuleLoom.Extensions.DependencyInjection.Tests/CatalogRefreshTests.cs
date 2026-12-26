using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RuleLoom.Abstractions;
using RuleLoom.Abstractions.Rule;
using RuleLoom.Schemas;
using RuleLoom.Schemas.Tests;
using RuleLoom.Tests;
using RuleLoom.Validation;

namespace RuleLoom.Extensions.DependencyInjection.Tests;

// Instances of an app that define OrderPlaced in code, while the payments service publishes its scope to their store.
public class CatalogRefreshTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Publish_ReachesEveryHost_AndAnUnchangedRetryReloadsNothing()
    {
        var shared = new InMemoryCatalogStore();
        var (firstStore, secondStore) = (new InterleavedStore(shared), new InterleavedStore(shared));
        await using var first = await Instance.StartAsync(firstStore);
        await using var second = await Instance.StartAsync(secondStore);

        await PublishAsync(shared, "PaymentTaken");
        await first.CheckAsync();
        await second.CheckAsync();

        Assert.Equal(["OrderPlaced", "PaymentTaken"], first.Events);
        Assert.Equal(["OrderPlaced", "PaymentTaken"], second.Events);

        var (firstCatalog, loads) = (first.Catalog, (firstStore.Loads, secondStore.Loads));
        await PublishAsync(shared, "PaymentTaken");
        await first.CheckAsync();
        await second.CheckAsync();

        Assert.Same(firstCatalog, first.Catalog);
        Assert.Equal(loads, (firstStore.Loads, secondStore.Loads));
    }

    [Fact]
    public async Task HostStart_WithTheSameCode_ReloadsNoRunningHost()
    {
        var shared = new InMemoryCatalogStore();
        var store = new InterleavedStore(shared);
        await using var running = await Instance.StartAsync(store);
        await running.CheckAsync();   // its own startup save
        var loads = store.Loads;

        await using var restarted = await Instance.StartAsync(new InterleavedStore(shared));
        await running.CheckAsync();

        Assert.Equal(loads, store.Loads);
    }

    [Fact]
    public async Task HostsWithDifferentCode_Settle_AndRefreshingNeverSaves()
    {
        var shared = new InMemoryCatalogStore();
        var (oldStore, newStore) = (new InterleavedStore(shared), new InterleavedStore(shared));
        await using var old = await Instance.StartAsync(oldStore);
        await using var @new = await Instance.StartAsync(newStore, r => r.AddCatalog(c => c.AddAction<AuditAction>()), code: c => c.AddEvent<RenamedOrderPlacedSchema>());

        for (var i = 0; i < 5; i++)
        {
            await old.CheckAsync();
            await @new.CheckAsync();
        }

        Assert.Equal((2, 2), (oldStore.Loads, newStore.Loads));   // startup, and the startup saves
        Assert.Equal((1, 1), (oldStore.Saved.Count, newStore.Saved.Count));
        Assert.Null(Assert.Single(old.Catalog.Events).Label);
        Assert.Equal("Order received", Assert.Single(@new.Catalog.Events).Label);
    }

    [Fact]
    public async Task RunningScope_KeepsTheCatalogItStartedWith()
    {
        var store = new InMemoryCatalogStore();
        await using var instance = await Instance.StartAsync(store);
        using var running = instance.Services.CreateScope();
        var before = running.ServiceProvider.GetRequiredService<Catalog>();

        await PublishAsync(store, "PaymentTaken");
        await instance.CheckAsync();

        Assert.NotSame(before, instance.Catalog);
        Assert.Same(before, running.ServiceProvider.GetRequiredService<Catalog>());
        var rule = RuleJsonParser.Parse("""
            { "id": "r", "name": "R", "scope": "payments", "eventType": "PaymentTaken",
              "condition": { "operator": "eq", "operands": [{ "path": "Total" }, { "value": 1 }] } }
            """);
        Assert.False(running.ServiceProvider.GetRequiredService<RuleValidator>().Validate(rule).IsValid);
        using var next = instance.Services.CreateScope();
        Assert.True(next.ServiceProvider.GetRequiredService<RuleValidator>().Validate(rule).IsValid);
    }

    [Fact]
    public async Task PublishDuringTheStartupLoad_IsNotMissed_WhenNothingElseChanges()
    {
        var shared = new InMemoryCatalogStore();
        await using (await Instance.StartAsync(shared)) { }   // the code's entries are stored already
        var published = false;
        var store = new InterleavedStore(shared, async inner =>
        {
            if (!published)
                await PublishAsync(inner, "PaymentTaken");
            published = true;
        });
        await using var instance = await Instance.StartAsync(store);
        Assert.Equal(["OrderPlaced"], instance.Events);

        await instance.CheckAsync();

        Assert.Equal(["OrderPlaced", "PaymentTaken"], instance.Events);
    }

    [Theory]
    [InlineData(false)]   // the version can't be read
    [InlineData(true)]    // the load fails
    public async Task StoreFailure_KeepsTheLastGoodCatalog_AndRecovers(bool onLoad)
    {
        var shared = new InMemoryCatalogStore();
        var failing = false;
        Task Fail() => failing ? throw new TimeoutException("The database is down.") : Task.CompletedTask;
        var store = new InterleavedStore(shared, async _ => await (onLoad ? Fail() : Task.CompletedTask)) { BeforeVersion = _ => onLoad ? Task.CompletedTask : Fail() };
        await using var instance = await Instance.StartAsync(store);
        await instance.CheckAsync();
        var good = instance.Catalog;

        failing = true;
        await PublishAsync(shared, "PaymentTaken");
        await instance.CheckAsync();
        await instance.CheckAsync();

        Assert.Same(good, instance.Catalog);
        Assert.Equal(2, instance.Warnings.Count(m => m.Contains("couldn't be refreshed")));

        failing = false;
        await instance.CheckAsync();

        Assert.Equal(["OrderPlaced", "PaymentTaken"], instance.Events);
    }

    [Fact]
    public async Task HostStop_WhileWaiting_EndsTheLoop()
    {
        var store = new InterleavedStore(new InMemoryCatalogStore());
        await using var instance = await Instance.StartAsync(store);
        var wait = await instance.NextWaitAsync();

        await instance.StopAsync();
        wait.Elapse();

        Assert.True(instance.Loop!.IsCompletedSuccessfully);
        Assert.False(instance.Clock.HasTimer);
        Assert.Equal(1, store.Loads);
    }

    [Theory]
    [InlineData(false)]   // while the version is read
    [InlineData(true)]    // while the entries are loaded
    public async Task HostStop_DuringACheck_CancelsIt_AndLogsNoFailure(bool onLoad)
    {
        var store = new InterleavedStore(new InMemoryCatalogStore());
        await using var instance = await Instance.StartAsync(store);
        var hanging = Hang(store, onLoad);
        (await instance.NextWaitAsync()).Elapse();
        await hanging.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        await instance.StopAsync();

        Assert.True(instance.Loop!.IsCompletedSuccessfully);
        Assert.Empty(instance.Warnings);
        Assert.Null(instance.Status.LastRefreshFailure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HangingStore_TimesOut_WarnsAndRecovers(bool onLoad)
    {
        var shared = new InMemoryCatalogStore();
        var store = new InterleavedStore(shared);
        await using var instance = await Instance.StartAsync(store);
        await PublishAsync(shared, "PaymentTaken");
        var hanging = Hang(store, onLoad);
        (await instance.NextWaitAsync()).Elapse();
        await hanging.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var timeout = await instance.Clock.NextTimerAsync();
        Assert.Equal(TimeSpan.FromSeconds(30), timeout.DueTime);
        timeout.Elapse();
        var next = await instance.NextWaitAsync();

        Assert.Contains("couldn't be refreshed", Assert.Single(instance.Warnings));
        Assert.Equal((Now, "The catalog store wasn't checked within 30 seconds."),
            (instance.Status.LastRefreshFailure!.At, instance.Status.LastRefreshFailure.Message));
        Assert.Equal(["OrderPlaced"], instance.Events);

        (store.BeforeVersion, store.BeforeLoad) = (null, null);
        next.Elapse();
        await instance.NextWaitAsync();

        Assert.Equal(["OrderPlaced", "PaymentTaken"], instance.Events);
        Assert.Null(instance.Status.LastRefreshFailure);
    }

    [Fact]
    public async Task TimedCheck_BehindAHangingOnDemandRefresh_TimesOutToo()
    {
        var store = new InterleavedStore(new InMemoryCatalogStore());
        await using var instance = await Instance.StartAsync(store);
        var hanging = Hang(store, onLoad: false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var onDemand = instance.Services.RefreshRuleLoomAsync(cancellation.Token);
        await hanging.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        (await instance.NextWaitAsync()).Elapse();
        (await instance.Clock.NextTimerAsync()).Elapse();
        await instance.NextWaitAsync();

        Assert.Single(instance.Warnings);
        Assert.False(onDemand.IsCompleted);   // only its own token limits it
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => onDemand);
        store.BeforeVersion = null;
        Assert.True(await instance.Services.RefreshRuleLoomAsync(Ct));   // the wait that timed out released nothing it didn't hold
    }

    [Fact]
    public async Task HostStart_VersionCannotBeRead_Throws()
    {
        var store = new InterleavedStore(new InMemoryCatalogStore()) { BeforeVersion = _ => throw new TimeoutException("The database is down.") };
        await using var provider = AddRuleLoomTests.Build(new ServiceCollection().AddRuleLoom(r => r.UseCatalogStore(store)));

        await Assert.ThrowsAsync<TimeoutException>(() => Assert.Single(provider.GetServices<IHostedService>()).StartAsync(Ct));

        Assert.False(provider.GetRequiredService<CatalogStatus>().IsBuilt);
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData(60, 60)]
    public async Task Interval_IsTenSecondsUnlessConfigured_PlusUpToTenPercent(int? configured, int expected)
    {
        await using var instance = await Instance.StartAsync(new InMemoryCatalogStore(),
            r => { if (configured is { } seconds) r.UseCatalogRefresh(TimeSpan.FromSeconds(seconds)); });

        var intervals = new HashSet<TimeSpan>();
        for (var i = 0; i < 20; i++)
        {
            var wait = await instance.NextWaitAsync();
            intervals.Add(wait.DueTime);
            Assert.InRange(wait.DueTime, TimeSpan.FromSeconds(expected), TimeSpan.FromSeconds(expected * 1.1));
            wait.Elapse();
        }

        Assert.True(intervals.Count > 1, "Every interval was the same, so instances started together would stay together.");
    }

    [Fact]
    public async Task IntervalOff_ChecksOnlyOnDemand()
    {
        var store = new InMemoryCatalogStore();
        await using var instance = await Instance.StartAsync(store, r => r.UseCatalogRefresh(null));
        await instance.Loop!.WaitAsync(Ct);
        await PublishAsync(store, "PaymentTaken");

        Assert.False(instance.Clock.HasTimer);
        Assert.Equal(["OrderPlaced"], instance.Events);
        Assert.True(await instance.Services.RefreshRuleLoomAsync(Ct));
        Assert.Equal(["OrderPlaced", "PaymentTaken"], instance.Events);
        Assert.False(await instance.Services.RefreshRuleLoomAsync(Ct));
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("00:00:00.9")]
    [InlineData("-00:00:10")]
    [InlineData("1.00:00:01")]
    public void Interval_OutOfRange_Throws(string interval)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ServiceCollection().AddRuleLoom(r => r.UseCatalogRefresh(TimeSpan.Parse(interval, System.Globalization.CultureInfo.InvariantCulture))));
    }

    // RecordingStore implements only what ICatalogStore required in 0.9; it's scoped, too.
    [Fact]
    public async Task StoreWithoutVersions_WorksWithoutRefresh()
    {
        await using var instance = await Instance.StartAsync(r => r.UseCatalogStore<CatalogStoreTests.RecordingStore>());
        await instance.Loop!.WaitAsync(Ct);
        var catalog = instance.Catalog;

        Assert.False(await instance.Services.RefreshRuleLoomAsync(Ct));
        Assert.Same(catalog, instance.Catalog);
        Assert.False(instance.Clock.HasTimer);
        Assert.Single(instance.Services.GetRequiredService<CatalogStoreTests.SavedDocuments>().Documents);
        Assert.Contains(instance.Logs.Entries, e => e.Message.Contains("doesn't report versions"));
    }

    [Fact]
    public async Task Refresh_WithoutAStore_DoesNothing()
    {
        await using var instance = await Instance.StartAsync(_ => { });
        await instance.Loop!.WaitAsync(Ct);

        Assert.False(await instance.Services.RefreshRuleLoomAsync(Ct));
        Assert.False(instance.Clock.HasTimer);
    }

    [Fact]
    public async Task Refresh_ScopedStore_IsResolvedInItsOwnScopeEachTime()
    {
        var created = new Created();
        await using var instance = await Instance.StartAsync(r =>
        {
            r.Services.AddSingleton(new InMemoryCatalogStore()).AddSingleton(created);
            r.UseCatalogStore<ScopedStore>();
        });

        await instance.CheckAsync();
        await instance.CheckAsync();

        Assert.Equal((3, 3), (created.Count, created.Disposed));
    }

    [Fact]
    public async Task Refresh_BeforeStartup_Throws()
    {
        await using var provider = AddRuleLoomTests.Build(new ServiceCollection().AddRuleLoom(r => r.UseCatalogStore(new InMemoryCatalogStore())));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.RefreshRuleLoomAsync(Ct));

        Assert.StartsWith("RuleLoom hasn't started", error.Message);
    }

    [Fact]
    public async Task Refresh_DuringAnotherOne_WaitsAndDoesItsOwnCheck()
    {
        var shared = new InMemoryCatalogStore();
        var (loading, release) = (new TaskCompletionSource(), new TaskCompletionSource());
        var loads = 0;
        var store = new InterleavedStore(shared, async _ =>
        {
            if (++loads != 2)
                return;
            loading.SetResult();
            await release.Task;
        });
        await using var instance = await Instance.StartAsync(store, r => r.UseCatalogRefresh(null));
        await PublishAsync(shared, "PaymentTaken");

        var first = instance.Services.RefreshRuleLoomAsync(Ct);
        await loading.Task.WaitAsync(Ct);
        await PublishAsync(shared, "PaymentTaken", "PaymentRefunded");   // the first refresh has loaded already
        var second = instance.Services.RefreshRuleLoomAsync(Ct);

        Assert.Equal(2, store.Loads);
        Assert.False(second.IsCompleted);
        Assert.Equal(["OrderPlaced"], instance.Events);   // readers don't wait
        release.SetResult();
        Assert.True(await first);
        Assert.True(await second);
        Assert.Equal(["OrderPlaced", "PaymentRefunded", "PaymentTaken"], instance.Events.Order());
    }

    [Fact]
    public async Task Refresh_Fails_ThrowsAndKeepsTheCatalog()
    {
        var store = new InterleavedStore(new InMemoryCatalogStore());
        await using var instance = await Instance.StartAsync(store, r => r.UseCatalogRefresh(null));
        var catalog = instance.Catalog;
        store.BeforeVersion = _ => throw new OperationCanceledException("The store timed out.");   // not by the caller

        await Assert.ThrowsAsync<OperationCanceledException>(() => instance.Services.RefreshRuleLoomAsync(Ct));

        Assert.Same(catalog, instance.Catalog);
        Assert.Single(instance.Warnings);
    }

    [Fact]
    public async Task Refresh_Cancelled_IsNotAFailure()
    {
        var store = new InterleavedStore(new InMemoryCatalogStore());
        await using var instance = await Instance.StartAsync(store, r => r.UseCatalogRefresh(null));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        store.BeforeVersion = async token =>
        {
            await cancellation.CancelAsync();
            token.ThrowIfCancellationRequested();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => instance.Services.RefreshRuleLoomAsync(cancellation.Token));

        Assert.Empty(instance.Warnings);
        store.BeforeVersion = null;
        Assert.True(await instance.Services.RefreshRuleLoomAsync(Ct));   // the next one isn't blocked
    }

    [Fact]
    public async Task Refresh_LogsOnlyNewProblems()
    {
        var store = new InMemoryCatalogStore();
        await PublishAsync(store, "PaymentTaken", "PaymentRefunded", "PaymentFailed");
        await PublishAsync(store, "PaymentTaken", "PaymentRefunded");
        await using var instance = await Instance.StartAsync(store, r => r.UseCatalogRefresh(null));
        Assert.Contains("PaymentFailed", Assert.Single(instance.Warnings));

        await PublishAsync(store, "PaymentTaken");
        await instance.Services.RefreshRuleLoomAsync(Ct);

        Assert.Equal(2, instance.Catalog.Problems.Count);
        Assert.Equal(2, instance.Warnings.Count);
        Assert.Contains("PaymentRefunded", instance.Warnings[1]);
    }

    // Makes the store wait until its token is cancelled. The task completes when it's called.
    private static Task Hang(InterleavedStore store, bool onLoad)
    {
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<CancellationToken, Task> hang = async token =>
        {
            called.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
        };
        if (onLoad)
            store.BeforeLoad = hang;
        else
            store.BeforeVersion = hang;
        return called.Task;
    }

    private static async Task PublishAsync(InMemoryCatalogStore store, params string[] eventTypes) =>
        await store.ReplaceScopeAsync(new CatalogScopeSnapshot("payments", "payments-service", Now, eventTypes.Select(type =>
            EventSchemaDefinition.Parse($$"""{ "x-ruleloom-event": "{{type}}", "type": "object", "properties": { "total": { "type": "number" } } }"""))),
            cancellationToken: Ct);

    // A running instance: its provider with the hosted service started, and a clock the test controls.
    private sealed class Instance(ServiceProvider services, ManualClock clock, TestLoggerFactory logs) : IAsyncDisposable
    {
        private ManualClock.ManualTimer? _wait;

        public ServiceProvider Services => services;

        public ManualClock Clock => clock;

        public TestLoggerFactory Logs => logs;

        public List<string> Warnings => [.. logs.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message)];

        public CatalogStatus Status => services.GetRequiredService<CatalogStatus>();

        public Task? Loop => Hosted.ExecuteTask;

        // What a new scope gets.
        public Catalog Catalog
        {
            get
            {
                using var scope = services.CreateScope();
                return scope.ServiceProvider.GetRequiredService<Catalog>();
            }
        }

        public IEnumerable<string> Events => Catalog.Events.Select(e => e.EventType);

        private BackgroundService Hosted => (BackgroundService)Assert.Single(services.GetServices<IHostedService>());

        public static Task<Instance> StartAsync(ICatalogStore store, Action<RuleLoomBuilder>? configure = null, Action<CatalogBuilder>? code = null) =>
            StartAsync(r =>
            {
                r.UseCatalogStore(store);
                configure?.Invoke(r);
            }, code);

        public static async Task<Instance> StartAsync(Action<RuleLoomBuilder> configure, Action<CatalogBuilder>? code = null)
        {
            var (clock, logs) = (new ManualClock(Now), new TestLoggerFactory { MinimumLevel = LogLevel.Information });
            var services = AddRuleLoomTests.Build(new ServiceCollection()
                .AddSingleton<TimeProvider>(clock)
                .AddSingleton<ILoggerFactory>(logs)
                .AddSingleton<CatalogStoreTests.SavedDocuments>()
                .AddRuleLoom(r => configure(r.AddCatalog(code ?? (c => c.AddEvent<OrderPlacedSchema>())))));

            var instance = new Instance(services, clock, logs);
            await instance.Hosted.StartAsync(Ct);
            return instance;
        }

        // Lets the interval pass, and waits until the check is done: the loop then waits again.
        public async Task CheckAsync()
        {
            (_wait ?? await NextWaitAsync()).Elapse();
            _wait = await NextWaitAsync();
        }

        // The loop's next interval; each check also starts a timer for its timeout.
        public async Task<ManualClock.ManualTimer> NextWaitAsync()
        {
            var timer = await clock.NextTimerAsync();
            return timer.DueTime == TimeSpan.FromSeconds(30) ? await NextWaitAsync() : timer;
        }

        public Task StopAsync() => Hosted.StopAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            await services.DisposeAsync();
        }
    }

    public sealed record Order(decimal Total);

    public sealed class OrderPlacedSchema : EventSchema<Order>
    {
        public OrderPlacedSchema() => Event("OrderPlaced");
    }

    public sealed class RenamedOrderPlacedSchema : EventSchema<Order>
    {
        public RenamedOrderPlacedSchema() => Event("OrderPlaced").Label("Order received");
    }

    public sealed class Created
    {
        public int Count { get; set; }
        public int Disposed { get; set; }
    }

    public sealed class ScopedStore : ICatalogStore, IDisposable
    {
        private readonly InMemoryCatalogStore _inner;
        private readonly Created _created;

        public ScopedStore(InMemoryCatalogStore inner, Created created)
        {
            (_inner, _created) = (inner, created);
            created.Count++;
        }

        public ValueTask<CatalogDocument> LoadAsync(CancellationToken cancellationToken = default) => _inner.LoadAsync(cancellationToken);

        public ValueTask SaveAsync(CatalogDocument document, CancellationToken cancellationToken = default) => _inner.SaveAsync(document, cancellationToken);

        public ValueTask<ScopeReplacement> ReplaceScopeAsync(CatalogScopeSnapshot snapshot, bool reassignOwner = false,
            CancellationToken cancellationToken = default) => _inner.ReplaceScopeAsync(snapshot, reassignOwner, cancellationToken);

        public ValueTask<string?> GetVersionAsync(CancellationToken cancellationToken = default) => _inner.GetVersionAsync(cancellationToken);

        public void Dispose() => _created.Disposed++;
    }
}
