using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace RuleLoom.EntityFrameworkCore.Tests;

// Not sealed: lazy-loading proxies derive from it.
public class Order
{
    public int Id { get; set; }
}

/// <summary>An application's context, with the catalog next to its own tables.</summary>
public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddRuleLoomCatalog();
}

/// <summary>Sets every name, and has conventions that would break the store if it relied on EF Core's defaults.</summary>
public sealed class CustomizedContext(DbContextOptions<CustomizedContext> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Properties<string>().HaveMaxLength(20);

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddRuleLoomCatalog(o =>
        {
            o.Schema = "rules";
            o.EntriesTable = "catalog_entries";
            o.VersionTable = "catalog_version";
            o.RevisionsTable = "catalog_revisions";
        });

        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(e => e.GetProperties()))
            property.SetColumnName(string.Concat(property.Name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + c : $"{c}")).ToLowerInvariant());

        // As a filter by tenant or soft delete would hide them.
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
            entity.SetQueryFilter(Expression.Lambda(Expression.Constant(false), Expression.Parameter(entity.ClrType)));
    }
}

/// <summary>Doesn't add the catalog to its model.</summary>
public sealed class PlainContext(DbContextOptions<PlainContext> options) : DbContext(options);
