using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RuleLoom.EntityFrameworkCore;

namespace Microsoft.EntityFrameworkCore;

/// <summary>
/// Adds RuleLoom's tables to an application's model.
/// </summary>
public static class RuleLoomModelBuilderExtensions
{
    private const int Unlimited = -1;

    /// <summary>
    /// Adds the tables that keep the RuleLoom catalog: its entries, its version and its revisions. Call it in
    /// <c>OnModelCreating</c>, then add a migration: RuleLoom never creates or changes the tables itself.
    /// <c>UseEntityFrameworkCatalogStore</c> makes RuleLoom use them.
    /// </summary>
    /// <param name="modelBuilder">The application's model.</param>
    /// <param name="configure">Sets the database schema and the table names.</param>
    public static ModelBuilder AddRuleLoomCatalog(this ModelBuilder modelBuilder, Action<CatalogTableOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        var options = new CatalogTableOptions();
        configure?.Invoke(options);

        // Lengths are explicit, so that a maximum length for all of the application's strings doesn't limit the JSON. Column
        // names aren't: its naming convention applies to them.
        modelBuilder.Entity<CatalogEntry>(entry =>
        {
            ToTable(entry, options.EntriesTable, options.Schema);
            entry.HasKey(e => new { e.Kind, e.ScopeKey, e.NameKey });
            entry.Property(e => e.Kind).HasMaxLength(16);
            entry.Property(e => e.ScopeKey).HasMaxLength(CatalogEntry.MaxNameLength);
            entry.Property(e => e.NameKey).HasMaxLength(CatalogEntry.MaxNameLength);
            entry.Property(e => e.Scope).HasMaxLength(CatalogEntry.MaxNameLength);
            entry.Property(e => e.Name).HasMaxLength(CatalogEntry.MaxNameLength);
            entry.Property(e => e.Definition).HasMaxLength(Unlimited);
        });

        modelBuilder.Entity<CatalogVersion>(version =>
        {
            ToTable(version, options.VersionTable, options.Schema);
            version.HasKey(v => v.Id);
            version.Property(v => v.Id).ValueGeneratedNever();
            version.HasData(new CatalogVersion { Id = CatalogVersion.OnlyId });
        });

        modelBuilder.Entity<CatalogRevision>(revision =>
        {
            ToTable(revision, options.RevisionsTable, options.Schema);
            revision.HasKey(r => r.Version);
            revision.Property(r => r.Version).ValueGeneratedNever();
            revision.Property(r => r.Scope).HasMaxLength(CatalogEntry.MaxNameLength);
            revision.Property(r => r.Source).HasMaxLength(Unlimited);
            revision.Property(r => r.Before).HasMaxLength(Unlimited);
        });

        return modelBuilder;
    }

    private static void ToTable<T>(EntityTypeBuilder<T> entity, string name, string? schema) where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        entity.ToTable(name, schema);
    }
}
