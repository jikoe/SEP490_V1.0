using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace AgriSustain.IntegrationTests.UseCaseApi;

// Per-host failure injection. It only runs against the fixture's guarded GUID test catalog.
internal sealed class ReportSqlFaults : SaveChangesInterceptor, IDbCommandInterceptor
{
    public bool FailAfterSave;
    public string? FailReadContaining;
    public int Writes;

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData,
        int result, CancellationToken cancellationToken = default)
    {
        if (FailAfterSave) {
            FailAfterSave = false;
            throw new IOException("Report test: failure after SQL writes, before transaction commit");
        }
        return ValueTask.FromResult(result);
    }

    public ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (command.CommandText.Contains("INSERT ", StringComparison.OrdinalIgnoreCase)
            || command.CommandText.Contains("UPDATE ", StringComparison.OrdinalIgnoreCase)
            || command.CommandText.Contains("DELETE ", StringComparison.OrdinalIgnoreCase)) Writes++;
        if (FailReadContaining is { } token && command.CommandText.Contains(token, StringComparison.OrdinalIgnoreCase)) {
            FailReadContaining = null;
            throw new IOException("Report test: one transient SQL read failure");
        }
        return ValueTask.FromResult(result);
    }

    public ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Writes++;
        return ValueTask.FromResult(result);
    }
}
