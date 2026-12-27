using System.Net;
using System.Text;
using System.Transactions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;
using RuleLoom.Abstractions;
using RuleLoom.Abstractions.Rule;
using RuleLoom.Engine;
using RuleLoom.Schemas;
using RuleLoom.Schemas.Tests;
using RuleLoom.Tests;
using RuleLoom.Validation;
using static RuleLoom.Schemas.Tests.ScopeTestData;

namespace RuleLoom.EntityFrameworkCore.Tests;

// Runs on each supported PostgreSQL version; every test has its own database.
public abstract class EntityFrameworkCatalogStoreTests(PostgreSqlServer server) : CatalogStoreContract, IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);

    private readonly List<IAsyncDisposable> _disposables = [];
    private string _connectionString = "";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _connectionString = server.NewDatabase();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var disposable in Enumerable.Reverse(_disposables))
            await disposable.DisposeAsync();

        await using var connection = new NpgsqlConnection(_connectionString);
        NpgsqlConnection.ClearPool(connection);
        GC.SuppressFinalize(this);
    }

    protected override async ValueTask<ICatalogStore> CreateStoreAsync()
    {
        await CreateTablesAsync<ShopContext>();
        return Store(Host<ShopContext>());
    }

    [Fact]
    public async Task Restart_KeepsTheCatalog_AndChangesNothing()
    {
        await CreateTablesAsync<ShopContext>();
        var first = await StartAsync();
        await Store(first).ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderShipped"), Event("OrderDraftSaved")), cancellationToken: Ct);
        await Store(first).ReplaceScopeAsync(Snapshot("orders-service", Tuesday, Event("OrderShipped")), cancellationToken: Ct);
        var (version, document) = (await Store(first).GetVersionAsync(Ct), (await Store(first).LoadAsync(Ct)).ToJson());
        await first.DisposeAsync();

        var second = await StartAsync();

        Assert.Equal(["OrderPlaced", "OrderShipped"], Events(second));
        Assert.Contains(Catalog(second).Problems, p => p.Name == "OrderDraftSaved");
        Assert.Equal(version, await Store(second).GetVersionAsync(Ct));
        Assert.Equal(document, (await Store(second).LoadAsync(Ct)).ToJson());
        Assert.Equal(3, (await RevisionsAsync()).Count);
    }

    [Fact]
    public async Task Publish_IsPickedUpByAnotherHost_AndAnUnchangedOneIsNot()
    {
        await CreateTablesAsync<ShopContext>();
        var (publisher, runner) = (await StartAsync(), await StartAsync());
        await runner.RefreshRuleLoomAsync(Ct);

        await Store(publisher).ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderShipped")), cancellationToken: Ct);

        Assert.True(await runner.RefreshRuleLoomAsync(Ct));
        Assert.Equal(["OrderPlaced", "OrderShipped"], Events(runner));

        await Store(publisher).ReplaceScopeAsync(Snapshot("orders-service", Tuesday, Event("OrderShipped")), cancellationToken: Ct);

        Assert.False(await runner.RefreshRuleLoomAsync(Ct));
    }

    [Fact]
    public async Task Load_ReturnsSchemasAsTheyWereWritten()
    {
        var store = await CreateStoreAsync();
        var schema = EventSchemaDefinition.Parse("""{ "x-ruleloom-event": "Плащане+", "type": "object", "properties": { "z": { "type": "number", "minimum": 1.0 }, "a": { "type": "string" } } }""");
        var action = new CatalogAction("send-email", "", null, ParametersSchemaDefinition.Parse("""{ "type": "object", "properties": { "to": { "type": "string" } } }"""));

        await store.SaveAsync(new CatalogDocument { Events = [schema], Actions = [action], Operators = [new CatalogOperator("any", null, "<any>", 1, null)] }, Ct);

        var loaded = await store.LoadAsync(Ct);
        Assert.Equal((schema.ToJson(), schema.ContentHash), (Assert.Single(loaded.Events).ToJson(), loaded.Events[0].ContentHash));
        Assert.Equal(new CatalogDocument { Actions = [action] }.ToJson(), new CatalogDocument { Actions = loaded.Actions }.ToJson());
        Assert.Equal([new CatalogOperator("any", null, "<any>", 1, null)], loaded.Operators);
    }

    [Fact]
    public async Task Save_StoredTextFormattedDifferently_ChangesNothing()
    {
        var store = await CreateStoreAsync();
        var document = new CatalogDocument { Events = [Event("OrderPlaced")], Operators = [new CatalogOperator("eq", null, null, 2, 2)] };
        await store.SaveAsync(document, Ct);
        await ExecuteAsync("""UPDATE "RuleLoomCatalogEntries" SET "Definition" = replace("Definition", chr(10), chr(13) || chr(10) || ' ')""");
        var version = await store.GetVersionAsync(Ct);

        await store.SaveAsync(document, Ct);

        Assert.Equal(version, await store.GetVersionAsync(Ct));
    }

    // PostgreSQL can't store it in text.
    [Fact]
    public async Task NameWithANulCharacter_IsRejected_AndNothingIsStored()
    {
        var store = await CreateStoreAsync();
        var version = await store.GetVersionAsync(Ct);

        await Assert.ThrowsAsync<ArgumentException>(() => store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("Ok"), Event("Order\0Placed")), cancellationToken: Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(new CatalogDocument { Events = [Event("Ok").WithScope("ord\0ers")] }, Ct).AsTask());

        Assert.Empty((await store.LoadAsync(Ct)).Events);
        Assert.Equal(version, await store.GetVersionAsync(Ct));
    }

    [Fact]
    public async Task NameTooLong_IsRejected_AndNothingIsStored()
    {
        var store = await CreateStoreAsync();
        var longest = new string('x', 256);
        await store.ReplaceScopeAsync(new CatalogScopeSnapshot(longest, "orders-service", Monday, [Event(longest)]), cancellationToken: Ct);

        await Assert.ThrowsAsync<ArgumentException>(() => store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("Ok"), Event(longest + "x")), cancellationToken: Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(new CatalogDocument { Events = [Event("Ok").WithScope(longest + "x")] }, Ct).AsTask());

        Assert.Equal(longest, Assert.Single((await store.LoadAsync(Ct)).Events).EventType);
        Assert.Equal("1", await store.GetVersionAsync(Ct));
    }

    [Fact]
    public async Task ConcurrentPublishes_ToOneScope_TakeTurns()
    {
        const int Publishers = 16;
        var store = await CreateStoreAsync();

        // Each publishes one other event, so each has to mark the previous one's as removed.
        var replacements = await Task.WhenAll(Enumerable.Range(0, Publishers).Select(i => Task.Run(() =>
            store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event($"Event{i}")), cancellationToken: Ct).AsTask(), Ct)));

        var events = (await store.LoadAsync(Ct)).Events;
        Assert.Equal(Publishers, events.Count);
        Assert.Single(events, e => e.RemovedAt is null);
        Assert.Equal(Publishers - 1, replacements.Sum(r => r.Removed.Count));
        Assert.Equal(Publishers.ToString(), await store.GetVersionAsync(Ct));

        // Every revision starts from what the previous one left.
        var revisions = await RevisionsAsync();
        Assert.Equal(Enumerable.Range(1, Publishers).Select(v => (long)v), revisions.Select(r => r.Version));
        Assert.Equal(Enumerable.Range(0, Publishers), revisions.Select(r => CatalogDocument.Parse(r.Before).Events.Count));
    }

    [Fact]
    public async Task ConcurrentPublishes_ToDifferentScopes_AreAllStored_EachWithItsOwnVersion()
    {
        const int Scopes = 16;
        var store = await CreateStoreAsync();

        await Task.WhenAll(Enumerable.Range(0, Scopes).Select(i => Task.Run(() =>
            store.ReplaceScopeAsync(new CatalogScopeSnapshot($"scope{i}", $"service{i}", Monday, [Event("OrderPlaced")]), cancellationToken: Ct).AsTask(), Ct)));

        Assert.Equal(Scopes, (await store.LoadAsync(Ct)).Events.Count);
        Assert.Equal(Scopes.ToString(), await store.GetVersionAsync(Ct));
        Assert.Equal(Scopes, (await RevisionsAsync()).Count);
    }

    [Fact]
    public async Task HostsStarting_WhileAScopeIsPublished_LoseNothing_AndSaveOnce()
    {
        const int Each = 6;
        await CreateTablesAsync<ShopContext>();
        var publisher = Store(Host<ShopContext>());

        await Task.WhenAll(Enumerable.Range(0, Each).SelectMany(i => new[]
        {
            Task.Run(async () => { await StartAsync(); }, Ct),
            Task.Run(async () => { await publisher.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event($"Event{i}")), cancellationToken: Ct); }, Ct)
        }));

        var events = (await publisher.LoadAsync(Ct)).Events;
        Assert.Single(events, e => e is { Scope: null, EventType: "OrderPlaced" });
        Assert.Single(events, e => e is { Scope: "orders", RemovedAt: null });
        Assert.Equal(Each - 1, events.Count(e => e.RemovedAt is not null));
        Assert.Single(await RevisionsAsync(), r => r.Source is null);   // the first host; the others found its entries
        Assert.Equal((Each + 1).ToString(), await publisher.GetVersionAsync(Ct));
    }

    [Fact]
    public async Task Publish_LeavesTheApplicationsChangesAndTransactionAlone()
    {
        await CreateTablesAsync<ShopContext>();
        await using var request = Host<ShopContext>().CreateAsyncScope();
        var shop = request.ServiceProvider.GetRequiredService<ShopContext>();
        var store = request.ServiceProvider.GetRequiredService<ICatalogStore>();
        shop.Orders.Add(new Order { Id = 1 });

        await store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced")), cancellationToken: Ct);

        Assert.False(await shop.Orders.AnyAsync(Ct));
        Assert.Equal(EntityState.Added, Assert.Single(shop.ChangeTracker.Entries()).State);

        await using var transaction = await shop.Database.BeginTransactionAsync(Ct);
        await store.ReplaceScopeAsync(Snapshot("orders-service", Tuesday, Event("OrderPlaced"), Event("OrderShipped")), cancellationToken: Ct);
        await transaction.RollbackAsync(Ct);

        Assert.Equal(2, (await store.LoadAsync(Ct)).Events.Count);
    }

    [Fact]
    public async Task Publish_InAnAmbientTransactionThatIsRolledBack_IsKept()
    {
        var store = await CreateStoreAsync();

        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
            await store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced")), cancellationToken: Ct);

        Assert.Single((await store.LoadAsync(Ct)).Events);
    }

    [Theory]
    [InlineData("pool")]
    [InlineData("factory")]
    [InlineData("pooled factory")]
    public async Task Context_RegisteredInAnotherWay_IsUsed(string registration)
    {
        await CreateTablesAsync<ShopContext>();
        var host = Host<ShopContext>(services => _ = registration switch
        {
            "pool" => services.AddDbContextPool<ShopContext>(o => o.UseNpgsql(_connectionString)),
            "factory" => services.AddDbContextFactory<ShopContext>(o => o.UseNpgsql(_connectionString)),
            _ => services.AddPooledDbContextFactory<ShopContext>(o => o.UseNpgsql(_connectionString))
        });

        await host.StartRuleLoomAsync(Ct);
        await Store(host).ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderShipped")), cancellationToken: Ct);

        Assert.Equal(2, (await Store(host).LoadAsync(Ct)).Events.Count);
    }

    [Fact]
    public async Task FailureWhileWriting_RollsEverythingBack()
    {
        var store = await CreateStoreAsync();
        await store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced")), cancellationToken: Ct);
        await ExecuteAsync("""ALTER TABLE "RuleLoomCatalogRevisions" ADD CHECK ("Version" < 2)""");

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            store.ReplaceScopeAsync(Snapshot("orders-service", Tuesday, Event("OrderShipped")), cancellationToken: Ct).AsTask());

        var schema = Assert.Single((await store.LoadAsync(Ct)).Events);
        Assert.Equal(("OrderPlaced", null), (schema.EventType, schema.RemovedAt));
        Assert.Equal("1", await store.GetVersionAsync(Ct));
        Assert.Single(await RevisionsAsync());
    }

    [Fact]
    public async Task CancelledWhileWaitingForAnotherWriter_StopsAtOnce_AndStoresNothing()
    {
        var store = await CreateStoreAsync();
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(Ct);
        await using var otherWriter = await connection.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand("""UPDATE "RuleLoomCatalogVersion" SET "Version" = "Version" + 1""", connection, otherWriter))
            await command.ExecuteNonQueryAsync(Ct);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var publish = store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced")), cancellationToken: cancellation.Token).AsTask();
        while (await ScalarAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") == 0)
            await Task.Delay(10, Ct);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publish.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        await otherWriter.RollbackAsync(Ct);
        Assert.Empty((await store.LoadAsync(Ct)).Events);
        Assert.Equal("0", await store.GetVersionAsync(Ct));
    }

    [Fact]
    public async Task CancelledToken_StopsEveryMethod()
    {
        var store = await CreateStoreAsync();
        var cancelled = new CancellationToken(canceled: true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.LoadAsync(cancelled).AsTask());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.GetVersionAsync(cancelled).AsTask());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(new CatalogDocument { Events = [Event("OrderPlaced")] }, cancelled).AsTask());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.ReplaceScopeAsync(Snapshot("orders-service", Monday), cancellationToken: cancelled).AsTask());
    }

    [Theory]
    [InlineData(false, 2)]   // nothing was committed: written again
    [InlineData(true, 1)]    // it was committed: not repeated
    public async Task ConnectionLostDuringTheCommit_WithRetries_WritesOnce_AndReportsWhatChanged(bool committed, int commits)
    {
        await CreateTablesAsync<ShopContext>();
        var lost = new LostCommit(committed);
        var store = Store(Host<ShopContext>(npgsql: o => o.EnableRetryOnFailure(), options: o => o.AddInterceptors(lost)));

        var replacement = await store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced")), cancellationToken: Ct);

        Assert.Equal(["OrderPlaced"], replacement.Added);
        Assert.Equal(commits, lost.Commits);
        Assert.Single((await store.LoadAsync(Ct)).Events);
        Assert.Equal("1", await store.GetVersionAsync(Ct));
        Assert.Single(await RevisionsAsync());
    }

    [Fact]
    public async Task QueryFiltersOnEveryEntityType_DoNotHideTheCatalog()
    {
        await CreateTablesAsync<CustomizedContext>();
        var lost = new LostCommit(committed: true);   // so that the check for the commit runs too
        var store = Store(Host<CustomizedContext>(npgsql: o => o.EnableRetryOnFailure(), options: o => o.AddInterceptors(lost)));

        var first = await store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced")), cancellationToken: Ct);
        var second = await store.ReplaceScopeAsync(Snapshot("orders-service", Tuesday, Event("OrderShipped")), cancellationToken: Ct);

        Assert.Equal(["OrderPlaced"], first.Added);
        Assert.Equal(["OrderPlaced"], second.Removed);
        Assert.Equal(2, (await store.LoadAsync(Ct)).Events.Count);
        Assert.Equal("2", await store.GetVersionAsync(Ct));
    }

    [Fact]
    public async Task LazyLoadingProxies_WorkWithTheCatalogInTheModel()
    {
        await CreateTablesAsync<ShopContext>();
        var store = Store(Host<ShopContext>(options: o => o.UseLazyLoadingProxies()));

        await store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced")), cancellationToken: Ct);
        await store.ReplaceScopeAsync(Snapshot("orders-service", Tuesday, Event("OrderPlaced", "GrandTotal")), cancellationToken: Ct);

        var stored = Assert.Single((await store.LoadAsync(Ct)).Events);
        Assert.Equal(["GrandTotal"], stored.Fields.Select(f => f.Name));
        Assert.Equal("2", await store.GetVersionAsync(Ct));
        Assert.Equal(2, (await RevisionsAsync()).Count);
    }

    [Fact]
    public async Task Revisions_TellWhatEachChangeDid()
    {
        var store = await CreateStoreAsync();
        var published = Snapshot("orders-service", Monday, Event("OrderPlaced"), Event("OrderDraftSaved"));

        await store.SaveAsync(new CatalogDocument { Events = [Event("PaymentTaken").WithScope("payments")], Actions = [new CatalogAction("send-email", null, null)] }, Ct);
        await store.SaveAsync(new CatalogDocument { Actions = [new CatalogAction("send-email", "Send email", null)] }, Ct);
        await store.ReplaceScopeAsync(published, cancellationToken: Ct);
        await store.ReplaceScopeAsync(published, cancellationToken: Ct);   // a retry
        await store.ReplaceScopeAsync(Snapshot("orders-service", Tuesday, Event("OrderPlaced", "GrandTotal"), Event("OrderShipped")), cancellationToken: Ct);
        await store.ReassignScopeAsync("orders", "sales-service", Ct);

        var revisions = await RevisionsAsync();
        Assert.Equal([1, 2, 3, 4, 5], revisions.Select(r => r.Version));
        Assert.All(revisions, r => Assert.Equal(Now, r.ChangedAt));
        Assert.Equal([(null, null), (null, null), ("orders", "orders-service"), ("orders", "orders-service"), ("orders", "sales-service")],
            revisions.Select(r => (r.Scope, r.Source)));
        Assert.Equal(["event payments/PaymentTaken", "action send-email"], revisions[0].Added);
        Assert.Equal(["action send-email"], revisions[1].Changed);
        Assert.Null(Assert.Single(CatalogDocument.Parse(revisions[1].Before).Actions).Label);
        Assert.Equal(["event orders/OrderPlaced", "event orders/OrderDraftSaved"], revisions[2].Added);
        Assert.Empty(CatalogDocument.Parse(revisions[2].Before).Events);
        Assert.Equal(["event orders/OrderShipped"], revisions[3].Added);
        Assert.Equal(["event orders/OrderPlaced"], revisions[3].Changed);
        Assert.Equal(["event orders/OrderDraftSaved"], revisions[3].Removed);
        Assert.Equal(["OrderDraftSaved", "OrderPlaced"], CatalogDocument.Parse(revisions[3].Before).Events.Select(e => e.EventType));
        Assert.Empty(revisions[4].Added.Concat(revisions[4].Changed).Concat(revisions[4].Removed));
        Assert.All(CatalogDocument.Parse(revisions[4].Before).Events, e => Assert.Equal("orders-service", e.Source));
    }

    [Fact]
    public async Task CustomNamesAndConventions_WithOnlyTheDocumentedPermissions_Work()
    {
        await CreateTablesAsync<CustomizedContext>();
        var user = new NpgsqlConnectionStringBuilder(_connectionString) { Password = "app" };
        user.Username = $"app_{user.Database}";
        await ExecuteAsync($"""
            CREATE ROLE {user.Username} LOGIN PASSWORD 'app';
            GRANT USAGE ON SCHEMA rules TO {user.Username};
            GRANT SELECT, INSERT, UPDATE ON rules.catalog_entries TO {user.Username};
            GRANT SELECT, UPDATE ON rules.catalog_version TO {user.Username};
            GRANT SELECT, INSERT ON rules.catalog_revisions TO {user.Username};
            """);
        var host = Host<CustomizedContext>(connectionString: user.ConnectionString, npgsql: o => o.EnableRetryOnFailure());

        await host.StartRuleLoomAsync(Ct);
        await Store(host).ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderDraftSaved")), cancellationToken: Ct);
        await Store(host).ReplaceScopeAsync(Snapshot("orders-service", Tuesday, Event("OrderShipped")), cancellationToken: Ct);
        await host.RefreshRuleLoomAsync(Ct);

        Assert.Equal(["OrderPlaced", "OrderShipped"], Events(host));
        Assert.Equal(3L, await ScalarAsync<long>("SELECT count(*) FROM rules.catalog_revisions"));
        await using var connection = new NpgsqlConnection(user.ConnectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    [Fact]
    public async Task MissingTables_StopTheApp_WithWhatToDo()
    {
        await using (var context = Context<PlainContext>())
            await context.Database.EnsureCreatedAsync(Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Host<ShopContext>().StartRuleLoomAsync(Ct));

        Assert.Contains("RuleLoomCatalogEntries, RuleLoomCatalogVersion, RuleLoomCatalogRevisions", error.Message);
        Assert.Contains("add a migration for ShopContext and apply it", error.Message);
        Assert.IsType<PostgresException>(error.GetBaseException());
    }

    [Fact]
    public async Task MissingModelOrVersionRow_StopsTheApp_WithWhatToDo()
    {
        await CreateTablesAsync<ShopContext>();
        await ExecuteAsync("""DELETE FROM "RuleLoomCatalogVersion" """);

        var noModel = await Assert.ThrowsAsync<InvalidOperationException>(() => Host<PlainContext>().StartRuleLoomAsync(Ct));
        var noVersion = await Assert.ThrowsAsync<InvalidOperationException>(() => Host<ShopContext>().StartRuleLoomAsync(Ct));

        Assert.Contains("modelBuilder.AddRuleLoomCatalog()", noModel.Message);
        Assert.Contains("version row is missing from table RuleLoomCatalogVersion", noVersion.Message);
    }

    [Fact]
    public async Task MissingVersionRow_InsertedAsTheErrorSays_LetsTheNextWriteThrough()
    {
        var store = await CreateStoreAsync();
        await store.ReplaceScopeAsync(Snapshot("orders-service", Monday, Event("OrderPlaced")), cancellationToken: Ct);
        await store.ReplaceScopeAsync(Snapshot("orders-service", Tuesday, Event("OrderShipped")), cancellationToken: Ct);
        await ExecuteAsync("""DELETE FROM "RuleLoomCatalogVersion" """);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => store.GetVersionAsync(Ct).AsTask());
        await ExecuteAsync("""INSERT INTO "RuleLoomCatalogVersion" SELECT 1, coalesce(max("Version"), 0) FROM "RuleLoomCatalogRevisions" """);
        await store.ReplaceScopeAsync(Snapshot("orders-service", Wednesday, Event("OrderPlaced")), cancellationToken: Ct);

        Assert.Contains("Id 1 and a Version at least as high as the highest one in RuleLoomCatalogRevisions", error.Message);
        Assert.Equal("3", await store.GetVersionAsync(Ct));
        Assert.Equal(3, (await RevisionsAsync()).Count);
    }

    // Everything of service to service together: publish over HTTP, restart the receiver, refresh a running host, and run a
    // rule there on the state the producer captured.
    [Fact]
    public async Task PublishedOverHttp_SurvivesARestart_ReachesARunningHost_AndItsRulesRunOnCapturedState()
    {
        await CreateTablesAsync<ShopContext>();
        var runner = await StartAsync();

        await using (var receiver = await StartReceiverAsync())
        {
            await using var producer = new ServiceCollection().AddRuleLoomPublishing(p => p
                .ForScope("orders")
                .AddEvent<PaidSchema>()
                .UseHttp(http =>
                {
                    http.Endpoint = new Uri("http://localhost");
                    http.Client.ConfigurePrimaryHttpMessageHandler(() => receiver.GetTestServer().CreateHandler());
                }))
                .BuildServiceProvider();

            Assert.Equal(["OrderPaid"], (await producer.PublishRuleLoomSchemasAsync(Ct)).Added);
        }

        await using var restarted = await StartReceiverAsync();
        Assert.Contains("\"x-ruleloom-event\": \"OrderPaid\"", await restarted.GetTestClient().GetStringAsync("/rules/catalog?scope=orders", Ct));

        Assert.Equal(["OrderPlaced"], Events(runner));
        Assert.True(await runner.RefreshRuleLoomAsync(Ct));
        Assert.Equal(["OrderPaid", "OrderPlaced"], Events(runner));

        var order = new Payable { Status = "AwaitingPayment", Total = 640 };
        var before = EventState.Capture(order);
        order.Status = "Paid";
        var message = new RuleEvent("OrderPaid", EventState.Capture(order), before) { Scope = "orders" }.ToJson();
        order.Status = "Shipped";

        var rule = RuleJsonParser.Parse("""
            { "id": "big-order-paid", "name": "Big order paid", "scope": "orders", "eventType": "OrderPaid",
              "condition": { "operator": "and", "operands": [
                { "operator": "changed", "operands": [{ "path": "status" }] },
                { "operator": "eq", "operands": [{ "path": "status" }, { "value": "Paid" }] },
                { "operator": "eq", "operands": [{ "path": "$previous.status" }, { "value": "AwaitingPayment" }] },
                { "operator": "gte", "operands": [{ "path": "total" }, { "value": 500 }] }] } }
            """);
        using var scope = runner.CreateScope();

        Assert.True(scope.ServiceProvider.GetRequiredService<RuleValidator>().Validate(rule).IsValid);
        var result = await scope.ServiceProvider.GetRequiredService<RuleEngine>().ExecuteAsync(RuleEvent.Parse(message), [rule], Ct);
        Assert.Equal(RuleExecutionStatus.Matched, Assert.Single(result.Rules).Status);
    }

    [Theory]
    [InlineData(257, "")]
    [InlineData(1, "\0")]
    public async Task PublishedOverHttp_WithANameThatCannotBeStored_IsABadRequest_AndNothingIsStored(int length, string end)
    {
        await CreateTablesAsync<ShopContext>();
        await using var receiver = await StartReceiverAsync();
        var version = await Store(Host<ShopContext>()).GetVersionAsync(Ct);

        using var response = await receiver.GetTestClient().PutAsync("/ruleloom/v1/scopes/orders", new StringContent(
            new CatalogDocument { Events = [Event("Ok"), Event(new string('x', length) + end)] }.ToJson(), Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(version, await Store(Host<ShopContext>()).GetVersionAsync(Ct));
    }

    // An app that receives publishes and serves the catalog.
    private async Task<WebApplication> StartReceiverAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services
            .AddDbContext<ShopContext>(o => o.UseNpgsql(_connectionString))
            .AddRuleLoom(rules => rules.UseEntityFrameworkCatalogStore<ShopContext>().UseCatalogRefresh(null))
            .AddRuleLoomReceiver();

        var app = builder.Build();
        app.MapRuleLoom("/rules");
        app.MapRuleLoomReceiver().AllowAnonymous();
        await app.StartAsync(Ct);
        return app;
    }

    private TContext Context<TContext>() where TContext : DbContext =>
        (TContext)Activator.CreateInstance(typeof(TContext), new DbContextOptionsBuilder<TContext>().UseNpgsql(_connectionString).Options)!;

    private async Task CreateTablesAsync<TContext>() where TContext : DbContext
    {
        await using var context = Context<TContext>();
        await context.Database.EnsureCreatedAsync(Ct);
    }

    // An app that defines OrderPlaced in code.
    private ServiceProvider Host<TContext>(Action<IServiceCollection>? register = null, string? connectionString = null,
        Action<NpgsqlDbContextOptionsBuilder>? npgsql = null, Action<DbContextOptionsBuilder>? options = null) where TContext : DbContext
    {
        var services = new ServiceCollection().AddSingleton<TimeProvider>(new FixedTimeProvider(Now));
        if (register is not null)
            register(services);
        else
        {
            services.AddDbContext<TContext>(o =>
            {
                o.UseNpgsql(connectionString ?? _connectionString, npgsql);
                options?.Invoke(o);
            });
        }

        var host = services
            .AddRuleLoom(rules => rules
                .UseEntityFrameworkCatalogStore<TContext>()
                .AddCatalog(catalog => catalog.AddEvent<PlacedSchema>()))
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        lock (_disposables)
            _disposables.Add(host);
        return host;
    }

    private async Task<ServiceProvider> StartAsync()
    {
        var host = Host<ShopContext>();
        await host.StartRuleLoomAsync(Ct);
        return host;
    }

    private ICatalogStore Store(ServiceProvider host)
    {
        var scope = host.CreateAsyncScope();
        lock (_disposables)
            _disposables.Add(scope);
        return scope.ServiceProvider.GetRequiredService<ICatalogStore>();
    }

    private static Catalog Catalog(ServiceProvider host)
    {
        using var scope = host.CreateScope();
        return scope.ServiceProvider.GetRequiredService<Catalog>();
    }

    private static IEnumerable<string> Events(ServiceProvider host) => Catalog(host).Events.Select(e => e.EventType).Order();

    private async Task ExecuteAsync(string sql)
    {
        await using var source = NpgsqlDataSource.Create(_connectionString);
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var source = NpgsqlDataSource.Create(_connectionString);
        await using var command = source.CreateCommand(sql);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    // Read with SQL, as documented.
    private async Task<List<Revision>> RevisionsAsync()
    {
        await using var context = Context<ShopContext>();
        return await context.Database.SqlQuery<Revision>($"""SELECT * FROM "RuleLoomCatalogRevisions" ORDER BY "Version" """).ToListAsync(Ct);
    }

    private sealed record Revision(long Version, DateTimeOffset ChangedAt, string? Scope, string? Source, List<string> Added, List<string> Changed, List<string> Removed, string Before);

    public sealed class Payable
    {
        public string Status { get; set; } = "";
        public decimal Total { get; set; }
    }

    public sealed class PaidSchema : EventSchema<Payable>
    {
        public PaidSchema() => Event("OrderPaid");
    }

    public sealed record Placed(decimal Total);

    public sealed class PlacedSchema : EventSchema<Placed>
    {
        public PlacedSchema() => Event("OrderPlaced");
    }
}
