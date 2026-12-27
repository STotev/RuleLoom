namespace RuleLoom.EntityFrameworkCore;

/// <summary>
/// Where the catalog's tables are. Changing a name later is a migration that renames the table.
/// </summary>
public sealed class CatalogTableOptions
{
    /// <summary>The database schema of the three tables; <c>null</c> for the model's default one.</summary>
    public string? Schema { get; set; }

    /// <summary>The table with the catalog's events, contexts, operators and actions.</summary>
    public string EntriesTable { get; set; } = "RuleLoomCatalogEntries";

    /// <summary>The table with one row: the catalog's version.</summary>
    public string VersionTable { get; set; } = "RuleLoomCatalogVersion";

    /// <summary>The table with a row for every change to the catalog.</summary>
    public string RevisionsTable { get; set; } = "RuleLoomCatalogRevisions";
}
