namespace Levee.EntityFrameworkCore;

/// <summary>
/// Refuses a command run outside a transaction the unit of work began: on the app's context, that's outside every operation (a
/// seeder, a context a Host resolved, SaveChanges in EF's own transaction), so not authorized, not scoped, not read-only when it
/// should be, not audited, and committed on its own.
/// </summary>
internal sealed class OutsideOperationGuard : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
{
    public static readonly OutsideOperationGuard Instance = new();

    private static void Check(System.Data.Common.DbCommand command)
    {
        if (!LeveeTransactions.Contains(command.Transaction) && !LeveeOwner.IsActive && !IsProbe(command))
        {
            throw new InvalidOperationException(PostgresChecks.OutsideAnOperation.Format(command.CommandText.Split('\n')[0]));
        }
    }

    /// <summary>EF's connection probe (CanConnect, a health check): it reads nothing and can change nothing.</summary>
    private static bool IsProbe(System.Data.Common.DbCommand command) =>
        command.Transaction is null && command.CommandText.Trim().Equals("SELECT 1", StringComparison.OrdinalIgnoreCase) && command.Parameters.Count == 0;

    /// <summary>The store's refusal of a write past the one aggregate a versioned operation is held to: a bug every repeat meets.</summary>
    public override void CommandFailed(System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandErrorEventData eventData)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        Repeats(eventData.Exception);
    }

    public override Task CommandFailedAsync(System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        Repeats(eventData.Exception);
        return Task.CompletedTask;
    }

    private static void Repeats(Exception exception)
    {
        if (exception is Npgsql.PostgresException { SqlState: LeveeSchema.AggregateBeyondState })
        {
            exception.Data[RepeatedBugException.Marker] = true;
        }
    }

    public override Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> ReaderExecuting(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result)
    {
        Check(command);
        return result;
    }

    public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return ValueTask.FromResult(result);
    }

    public override Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> NonQueryExecuting(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result)
    {
        Check(command);
        return result;
    }

    public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return ValueTask.FromResult(result);
    }

    public override Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<object> ScalarExecuting(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<object> result)
    {
        Check(command);
        return result;
    }

    public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<object>> ScalarExecutingAsync(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return ValueTask.FromResult(result);
    }
}
