using DotNet.Testcontainers.Builders;
using Npgsql;
using Testcontainers.PostgreSql;

namespace RuleLoom.EntityFrameworkCore.Tests;

/// <summary>
/// A PostgreSQL server in a container, shared by one version's tests. Without Docker the tests are skipped, except in CI,
/// where they fail.
/// </summary>
public abstract class PostgreSqlServer(string image) : IAsyncLifetime
{
    private PostgreSqlContainer? _container;
    private string? _unavailable;

    public async ValueTask InitializeAsync()
    {
        try
        {
            _container = new PostgreSqlBuilder(image).Build();
            await _container.StartAsync();
        }
        catch (DockerUnavailableException ex) when (Environment.GetEnvironmentVariable("CI") is not "true")
        {
            _unavailable = $"Docker isn't available, so nothing was tested against {image}: {ex.Message}";
        }
    }

    /// <summary>The connection string of a database that doesn't exist yet.</summary>
    public string NewDatabase()
    {
        Assert.SkipWhen(_unavailable is not null, _unavailable ?? "");

        return new NpgsqlConnectionStringBuilder(_container!.GetConnectionString()) { Database = $"test_{Guid.NewGuid():N}" }.ConnectionString;
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }
}

// The oldest and the newest supported version.
public sealed class PostgreSql15() : PostgreSqlServer("postgres:15");

public sealed class PostgreSql19() : PostgreSqlServer("postgres:19");

public sealed class PostgreSql15CatalogStoreTests(PostgreSql15 server) : EntityFrameworkCatalogStoreTests(server), IClassFixture<PostgreSql15>;

public sealed class PostgreSql19CatalogStoreTests(PostgreSql19 server) : EntityFrameworkCatalogStoreTests(server), IClassFixture<PostgreSql19>;
