using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using RuleLoom.Schemas;
using RuleLoom.Schemas.Tests;

namespace RuleLoom.AspNetCore.Tests;

public class HealthCheckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Readiness_IsUnhealthyUntilTheCatalogIsBuilt()
    {
        await using var app = Build(new InMemoryCatalogStore());

        var before = await CheckAsync(app);
        await app.StartAsync(Ct);
        var after = await CheckAsync(app);
        var response = await app.GetTestClient().GetAsync("/ready", Ct);

        Assert.Equal((HealthStatus.Unhealthy, "The catalog isn't built yet."), (before.Status, before.Description));
        Assert.Equal(HealthStatus.Healthy, after.Status);
        Assert.Empty(after.Data);
        Assert.Contains("ready", after.Tags);
        Assert.Equal((HttpStatusCode.OK, "Healthy"), (response.StatusCode, await response.Content.ReadAsStringAsync(Ct)));
    }

    [Fact]
    public async Task Readiness_WithProblems_IsHealthyAndListsThem()
    {
        var store = new InMemoryCatalogStore();
        await store.SaveAsync(new CatalogDocument { Contexts = [ContextSchemaDefinition.Parse("""{ "x-ruleloom-context": "customer", "type": "object" }""")] }, Ct);
        await using var app = Build(store);
        await app.StartAsync(Ct);

        var entry = await CheckAsync(app);

        Assert.Equal(HealthStatus.Healthy, entry.Status);
        var problem = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<CatalogProblem>>(entry.Data["problems"]));
        Assert.Equal((CatalogEntryKind.Context, "customer"), (problem.Kind, problem.Name));
    }

    [Fact]
    public async Task Readiness_AfterAFailedRefresh_IsHealthyWithTheFailure_UntilOneSucceeds()
    {
        var store = new InterleavedStore(new InMemoryCatalogStore());
        await using var app = Build(store);
        await app.StartAsync(Ct);
        store.BeforeVersion = _ => throw new TimeoutException("The database is down.");
        await Assert.ThrowsAsync<TimeoutException>(() => app.Services.RefreshRuleLoomAsync(Ct));

        var calls = store.Calls;
        var failed = await CheckAsync(app);
        Assert.Equal(calls, store.Calls);
        store.BeforeVersion = null;
        await app.Services.RefreshRuleLoomAsync(Ct);
        var recovered = await CheckAsync(app);

        Assert.Equal(HealthStatus.Healthy, failed.Status);
        Assert.Equal("The database is down.", failed.Data["refreshFailure"]);
        Assert.IsType<DateTimeOffset>(failed.Data["refreshFailedAt"]);
        Assert.Equal(HealthStatus.Healthy, recovered.Status);
        Assert.Empty(recovered.Data);
    }

    private static async Task<HealthReportEntry> CheckAsync(WebApplication app) =>
        (await app.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(Ct)).Entries["ruleloom"];

    private static WebApplication Build(ICatalogStore store)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddRuleLoom(rules => rules.UseCatalogStore(store).UseCatalogRefresh(null));
        builder.Services.AddHealthChecks().AddRuleLoom();

        var app = builder.Build();
        app.MapHealthChecks("/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
        return app;
    }
}
