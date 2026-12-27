using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace RuleLoom.EntityFrameworkCore.Tests;

/// <summary>Loses the connection once, right before or right after the database commits.</summary>
public sealed class LostCommit(bool committed) : DbTransactionInterceptor
{
    public int Commits { get; private set; }

    public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
        InterceptionResult result, CancellationToken cancellationToken = default)
    {
        Commits++;
        return !committed && Commits == 1 ? throw Lost() : ValueTask.FromResult(result);
    }

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
        committed && Commits == 1 ? throw Lost() : Task.CompletedTask;

    private static NpgsqlException Lost() => new("The connection was lost.", new IOException());
}
