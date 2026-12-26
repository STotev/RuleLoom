using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using RuleLoom.Schemas;
using IsolationLevel = System.Data.IsolationLevel;

namespace RuleLoom.EntityFrameworkCore;

/// <summary>
/// Keeps the catalog in the tables that <c>AddRuleLoomCatalog</c> adds to <typeparamref name="TContext"/>'s model.
/// </summary>
internal sealed class EntityFrameworkCatalogStore<TContext>(IServiceScopeFactory scopes, TimeProvider clock) : ICatalogStore
    where TContext : DbContext
{
    public async ValueTask<CatalogDocument> LoadAsync(CancellationToken cancellationToken = default) =>
        CatalogEntry.ToDocument(await RunAsync(context =>
            Rows<CatalogEntry>(context).ToListAsync(cancellationToken)).ConfigureAwait(false));

    public async ValueTask<string?> GetVersionAsync(CancellationToken cancellationToken = default) =>
        (await RunAsync(context => ReadVersionAsync(context, cancellationToken)).ConfigureAwait(false)).ToString(CultureInfo.InvariantCulture);

    public async ValueTask SaveAsync(CatalogDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        var entries = CatalogEntry.From(document);

        await WriteAsync(async (context, token) =>
        {
            var stored = await Rows<CatalogEntry>(context).ToListAsync(token).ConfigureAwait(false);
            var (added, replaced) = Upsert(context, stored, entries);

            return added.Count + replaced.Count == 0 ? null : new CatalogRevision
            {
                Added = [.. added.Select(e => e.ToString())],
                Changed = [.. replaced.Select(e => e.ToString())],
                Before = CatalogEntry.ToDocument(replaced).ToJson()
            };
        }, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<ScopeReplacement> ReplaceScopeAsync(CatalogScopeSnapshot snapshot, bool reassignOwner = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var scopeKey = CatalogEntry.KeyOf(snapshot.Scope);
        ScopeReplacement? replacement = null;

        await WriteAsync(async (context, token) =>
        {
            var stored = await Rows<CatalogEntry>(context)
                .Where(e => e.Kind == CatalogEntry.Event && e.ScopeKey == scopeKey)
                .ToListAsync(token).ConfigureAwait(false);
            var before = CatalogEntry.ToDocument(stored);
            replacement = snapshot.ApplyTo(before.Events, reassignOwner);

            // Not the replacement's lists: they're empty when only the owner changes.
            var (added, replaced) = Upsert(context, stored, CatalogEntry.From(new CatalogDocument { Events = replacement.Events }));

            return added.Count + replaced.Count == 0 ? null : new CatalogRevision
            {
                Scope = snapshot.Scope,
                Source = snapshot.Source,
                Added = Describe(replacement.Added),
                Changed = Describe(replacement.Changed),
                Removed = Describe(replacement.Removed),
                Before = before.ToJson()
            };
        }, cancellationToken).ConfigureAwait(false);

        return replacement!;

        List<string> Describe(IEnumerable<string> eventTypes) =>
            [.. eventTypes.Select(type => CatalogEntry.Describe(CatalogEntry.Event, new EventKey(snapshot.Scope, type)))];
    }

    // The entries that are new, and the stored ones that are replaced. Explicit adds and updates, so the context's tracking
    // options don't matter.
    private static (List<CatalogEntry> Added, List<CatalogEntry> Replaced) Upsert(TContext context, List<CatalogEntry> stored, List<CatalogEntry> entries)
    {
        var byKey = stored.ToDictionary(e => (e.Kind, e.ScopeKey, e.NameKey));
        List<CatalogEntry> added = [], replaced = [];

        foreach (var entry in entries)
        {
            if (!byKey.TryGetValue((entry.Kind, entry.ScopeKey, entry.NameKey), out var before))
            {
                context.Add(entry);
                added.Add(entry);
            }
            else if (!before.HasSameContent(entry))
            {
                context.Update(entry);
                replaced.Add(before);
            }
        }

        return (added, replaced);
    }

    /// <summary>
    /// Runs <paramref name="write"/> in a transaction that holds the version row, and commits what it did with the revision it
    /// returns; <c>null</c> when nothing changed, which rolls back.
    /// </summary>
    private Task WriteAsync(Func<TContext, CancellationToken, Task<CatalogRevision?>> write, CancellationToken cancellationToken) => RunAsync(context =>
    {
        CatalogRevision? revision = null;

        return context.Database.CreateExecutionStrategy().ExecuteAsync(context, AttemptAsync, WasCommittedAsync, cancellationToken);

        async Task<bool> AttemptAsync(TContext _, CancellationToken token)
        {
            // Left over from an attempt that failed.
            context.ChangeTracker.Clear();
            revision = null;

            // Whatever the database's default is: a stricter level fails, or reads old entries, after waiting for the lock.
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token).ConfigureAwait(false);

            // Before reading anything: until the transaction ends, other writers wait here.
            await Rows<CatalogVersion>(context).Where(v => v.Id == CatalogVersion.OnlyId)
                .ExecuteUpdateAsync(set => set.SetProperty(v => v.Version, v => v.Version + 1), token).ConfigureAwait(false);
            var version = await ReadVersionAsync(context, token).ConfigureAwait(false);

            revision = await write(context, token).ConfigureAwait(false);
            if (revision is null)
                return false;

            (revision.Version, revision.WriteId, revision.ChangedAt) = (version, Guid.NewGuid(), clock.GetUtcNow().ToUniversalTime());
            context.Add(revision);
            await context.SaveChangesAsync(token).ConfigureAwait(false);
            await transaction.CommitAsync(token).ConfigureAwait(false);
            return true;
        }

        // Asked before a retry: the connection can fail after the database has committed. Repeating the write would be
        // harmless, but report that nothing changed.
        async Task<ExecutionResult<bool>> WasCommittedAsync(TContext _, CancellationToken token) => new(
            revision is { Version: var version, WriteId: var id } &&
            await Rows<CatalogRevision>(context).AnyAsync(r => r.Version == version && r.WriteId == id, token).ConfigureAwait(false),
            true);
    });

    private static async Task<long> ReadVersionAsync(TContext context, CancellationToken cancellationToken) =>
        await Rows<CatalogVersion>(context).Where(v => v.Id == CatalogVersion.OnlyId).Select(v => (long?)v.Version)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException(
            $"The RuleLoom catalog's version row is missing from table {Table<CatalogVersion>(context)}: the migration that creates the table inserts it. Insert it with Id {CatalogVersion.OnlyId} and a Version at least as high as the highest one in {Table<CatalogRevision>(context)} (0 when that table is empty), then restart the running apps.");

    // The application may filter every entity type, by tenant for example. Its filters aren't meant for the catalog.
    private static IQueryable<TEntity> Rows<TEntity>(TContext context) where TEntity : class =>
        context.Set<TEntity>().IgnoreQueryFilters().AsNoTracking();

    // With a context of its own, from its own scope: the application's instance may have pending changes or a transaction.
    private async Task<T> RunAsync<T>(Func<TContext, Task<T>> operation)
    {
        using var noAmbientTransaction = new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled);
        var scope = scopes.CreateAsyncScope();
        await using var _ = scope.ConfigureAwait(false);
        var context = scope.ServiceProvider.GetRequiredService<TContext>();

        if (context.Model.FindEntityType(typeof(CatalogEntry)) is null)
        {
            throw new InvalidOperationException(
                $"The model of {typeof(TContext).Name} has no RuleLoom catalog: call modelBuilder.AddRuleLoomCatalog() in its OnModelCreating, then add a migration and apply it.");
        }

        try
        {
            return await operation(context).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex.GetBaseException() is DbException { SqlState: "42P01" or "42703" or "3F000" })   // table, column, schema
        {
            throw new InvalidOperationException(
                $"The database of {typeof(TContext).Name} lacks a table or column (see the inner exception). If it belongs to the RuleLoom catalog ({Table<CatalogEntry>(context)}, {Table<CatalogVersion>(context)}, {Table<CatalogRevision>(context)}), add a migration for {typeof(TContext).Name} and apply it: RuleLoom doesn't create its tables. Otherwise an interceptor or SaveChanges override of {typeof(TContext).Name} uses it.",
                ex);
        }
    }

    private static string? Table<TEntity>(TContext context) => context.Model.FindEntityType(typeof(TEntity))?.GetSchemaQualifiedTableName();
}
