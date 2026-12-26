using Microsoft.EntityFrameworkCore;

namespace RuleLoom.EntityFrameworkCore.Tests;

// The script comes from the same model comparison and SQL generation as a migration.
public class CreateScriptTests
{
    [Fact]
    public void AddRuleLoomCatalog_DefaultNames_CreatesTheTablesNextToTheApplications_AndSeedsTheVersion()
    {
        var script = Script(new ShopContext(Options<ShopContext>()));

        Assert.Contains("""CREATE TABLE "Orders" (""", script);
        Assert.Contains("""CREATE TABLE "RuleLoomCatalogEntries" (""", script);
        Assert.Contains("""CREATE TABLE "RuleLoomCatalogVersion" (""", script);
        Assert.Contains("""CREATE TABLE "RuleLoomCatalogRevisions" (""", script);
        Assert.Contains("""INSERT INTO "RuleLoomCatalogVersion" ("Id", "Version")""", script);
        Assert.Contains("(1, 0)", script);
    }

    [Fact]
    public void AddRuleLoomCatalog_CustomNamesAndConventions_AreUsed_ButNeverLimitTheJson()
    {
        var script = Script(new CustomizedContext(Options<CustomizedContext>()));

        Assert.Contains("CREATE SCHEMA rules", script);
        Assert.Contains("CREATE TABLE rules.catalog_entries (", script);
        Assert.Contains("CREATE TABLE rules.catalog_version (", script);
        Assert.Contains("CREATE TABLE rules.catalog_revisions (", script);
        Assert.Contains("INSERT INTO rules.catalog_version (id, version)", script);
        Assert.Contains("name_key character varying(256) NOT NULL", script);
        Assert.Contains("definition text NOT NULL", script);
        Assert.Contains("before text NOT NULL", script);
        Assert.Contains("source text,", script);
        Assert.Contains("added text[] NOT NULL", script);
        Assert.DoesNotContain("RuleLoom", script);
    }

    [Fact]
    public void AddRuleLoomCatalog_WithoutASchema_UsesTheModelsDefault()
    {
        var modelBuilder = new ModelBuilder();
        modelBuilder.AddRuleLoomCatalog();
        modelBuilder.HasDefaultSchema("shop");

        Assert.All(modelBuilder.Model.GetEntityTypes(), e => Assert.Equal("shop", e.GetSchema()));
    }

    [Fact]
    public void AddRuleLoomCatalog_EmptyTableName_Throws() =>
        Assert.Throws<ArgumentException>(() => new ModelBuilder().AddRuleLoomCatalog(o => o.EntriesTable = " "));

    private static DbContextOptions<TContext> Options<TContext>() where TContext : DbContext =>
        new DbContextOptionsBuilder<TContext>().UseNpgsql("Host=unused").Options;

    private static string Script(DbContext context)
    {
        using (context)
            return context.Database.GenerateCreateScript();
    }
}
