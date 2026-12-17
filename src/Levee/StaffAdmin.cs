using System.Data.Common;

namespace Levee;

/// <summary>
/// Staff's administration of what runs (jobs, deliveries, the audit, drains): reached only from one of Levee's admin
/// operations' handlers, at the platform, through functions that refuse a transaction this hasn't marked. The mark lasts the
/// call alone, so the rest of the handler's transaction reaches none of them.
/// </summary>
internal static class StaffAdmin
{
    private const string Area = "Admin";

    /// <summary>What the admin functions read; LEVEE004 refuses an app's SQL that sets it.</summary>
    public const string Setting = "levee.admin";

    public const string Mark = "levee";

    /// <summary>A page's size when the caller names none, and the most one answers.</summary>
    public const int Page = 50;

    public const int MostPage = 100;

    public static readonly RunTimeCheck OutsideHandler = new(Area,
        "Staff's administration of {0} was asked for outside an operation's handler (an access policy, an admission, a task left running), where no unit of "
        + "work holds it to the platform. Fix: send Levee's admin operation for it ({1}); it's answered from its own handler.");

    public static readonly RunTimeCheck NotAdmin = new(Area,
        "{0} asked for staff's administration of {1}, and only Levee's own admin operations reach it: {2}. Fix: send Levee's admin operation ({3}) "
        + "from staff's connection; an app's operation reads its own scope's rows through its own ports.");

    /// <summary>
    /// The running handler's context, where it may administer: the very admin operation of Levee's that answers with this call,
    /// at the platform's scope, a write only from one that declares it.
    /// </summary>
    public static OperationContext Running(CurrentOperation current, string what, string operation, bool write)
    {
        if (AmbientOperation.Current is not OperationContext running || !ReferenceEquals(running, current.Context))
        {
            throw new InvalidOperationException(OutsideHandler.Format(what, operation));
        }
        var refusal = !running.Scope.Platform ? "it doesn't run at the platform's scope (Platform = true)"
            : write && !running.DeclaresWrite ? "it declares no write, and this changes what runs"
            : running.Descriptor.Cached is not null ? "it's [Cached], and what runs changes with no write of an app's"
            : !running.Descriptor.StaffOnly || running.Descriptor.Name != operation ? $"it isn't {operation}, the one that does"
            : null;
        return refusal is null ? running : throw new InvalidOperationException(NotAdmin.Format(running.Descriptor.Name, what, refusal, operation));
    }

    /// <summary>
    /// Runs <paramref name="call"/> with the transaction marked as staff's administration, then puts back what was there. A call
    /// that throws fails its operation, whose transaction rolls back with the mark.
    /// </summary>
    public static async Task<T> MarkedAsync<T>(DbConnection connection, DbTransaction? transaction, Func<Task<T>> call, CancellationToken ct)
    {
        var previous = await SetAsync(connection, transaction, Mark, ct);
        var answer = await call();
        await SetAsync(connection, transaction, previous ?? "", ct);
        return answer;
    }

    /// <summary>
    /// <paramref name="sql"/>'s first column, each row's as text, read with the transaction marked: what each port asks of its
    /// admin functions.
    /// </summary>
    public static Task<List<string?>> ReadAsync(DbConnection connection, DbTransaction? transaction, string sql, Action<DbCommand> parameters,
        CancellationToken ct) =>
        MarkedAsync(connection, transaction, async () =>
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            parameters(command);
            var rows = new List<string?>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                rows.Add(reader.IsDBNull(0) ? null : reader.GetValue(0).ToString());
            }
            return rows;
        }, ct);

    /// <summary>Where a page ends, for the next to start below: the last row's time and id, as the caller hands it back.</summary>
    public static string Cursor(DateTimeOffset at, string id) => $"{at.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture)}.{id}";

    /// <summary>What a cursor no page answered is told.</summary>
    public static Error NotACursor =>
        Error.Validation(LeveeErrors.InvalidInput, "Before isn't a cursor a page answered: pass the Next of the page before, or none for the first page.");

    /// <summary>A page's cursor read back; null for none, an error for one this didn't write.</summary>
    public static Result<(DateTimeOffset At, string Id)?> Below(string? cursor)
    {
        if (cursor is null)
        {
            return ((DateTimeOffset At, string Id)?)null;
        }
        var dot = cursor.IndexOf('.', StringComparison.Ordinal);
        return dot > 0 && long.TryParse(cursor[..dot], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ticks)
            && ticks <= DateTimeOffset.MaxValue.UtcTicks && dot < cursor.Length - 1
            ? ((DateTimeOffset At, string Id)?)(new DateTimeOffset(ticks, TimeSpan.Zero), cursor[(dot + 1)..])
            : NotACursor;
    }

    /// <summary>A page's size as asked, or the error saying how big one may be.</summary>
    public static Result<int> Taken(int take) => take is >= 1 and <= MostPage
        ? take
        : Error.Validation(LeveeErrors.InvalidInput, $"Take is how many rows a page holds, 1 to {MostPage}.");

    /// <summary>An admin function the installation doesn't have: its module or grants are from before 0.18.0.</summary>
    public static bool Uninstalled(DbException e) => e.SqlState == "42883";

    private static async Task<string?> SetAsync(DbConnection connection, DbTransaction? transaction, string value, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // The subquery is read before the setting is written: offset 0 keeps it from being folded into the outer select.
        command.CommandText = $"select p.previous, set_config('{Setting}', @value, true) from (select current_setting('{Setting}', true) as previous offset 0) p";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "value";
        parameter.Value = value;
        command.Parameters.Add(parameter);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) && !reader.IsDBNull(0) ? reader.GetString(0) : null;
    }
}

/// <summary>Whose records an audit query reads: one scope's, a parent's level's, or the platform's own (no one's scope, no parent).</summary>
internal enum AuditBucket
{
    Platform,
    Scope,
    Parent,
}

/// <summary>Staff's read of the audit, the store's to answer (Levee.EntityFrameworkCore).</summary>
internal interface IAuditAdmin
{
    Task<IReadOnlyList<AdminAuditRow>> QueryAsync(AuditBucket bucket, string? key, DateTimeOffset from, DateTimeOffset to, string? operationName, string? subject,
        DateTimeOffset? beforeAt, Guid? beforeId, int take, CancellationToken ct);
}

internal sealed record AdminAuditRow(Guid Id, DateTimeOffset At, string? Scope, string? Parent, string? Holder, string Subject, string? SubjectKind, string Operation,
    string? Entry, string? Client, string? CredentialKind, string? TraceId, string? AppVersion, IReadOnlyList<string> Events);
