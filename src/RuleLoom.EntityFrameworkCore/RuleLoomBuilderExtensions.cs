using Microsoft.EntityFrameworkCore;
using RuleLoom.EntityFrameworkCore;
using RuleLoom.Extensions.DependencyInjection;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Keeps the RuleLoom catalog in a database with EF Core.
/// </summary>
public static class RuleLoomBuilderExtensions
{
    /// <summary>
    /// Keeps the catalog in the database of <typeparamref name="TContext"/>, whose model includes the catalog's tables
    /// (<c>modelBuilder.AddRuleLoomCatalog()</c>). Register the context as usual, with <c>AddDbContext</c> or as a pool or
    /// factory. PostgreSQL 15 and later is supported.
    /// </summary>
    /// <remarks>
    /// The store uses its own instance of the context, created in its own DI scope for each call. It never saves the
    /// application's pending changes or takes part in its transaction. Startup fails when the tables are missing.
    /// </remarks>
    public static RuleLoomBuilder UseEntityFrameworkCatalogStore<TContext>(this RuleLoomBuilder builder) where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.UseCatalogStore<EntityFrameworkCatalogStore<TContext>>();
    }
}
