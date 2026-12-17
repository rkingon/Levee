using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Staff's read of the audit, from Levee's admin operation's handler alone: every write's record, as the runtime role reads it
/// at the platform reaching every holder, bounded by one scope's records (or a parent's level, or the platform's own) and a
/// window of time, a page at a time. Who, what and how it came in, and the names of the events it tracked (what a drain reads
/// as the write's history); never its input or result, which stay with the drain's receiver. Reads are never audited.
/// </summary>
internal sealed partial class AuditAdmin<TContext>(TContext db, CurrentOperation current) : IAuditAdmin
    where TContext : DbContext
{
    public async Task<IReadOnlyList<AdminAuditRow>> QueryAsync(AuditBucket bucket, string? key, DateTimeOffset from, DateTimeOffset to, string? operationName,
        string? subject, DateTimeOffset? beforeAt, Guid? beforeId, int take, CancellationToken ct)
    {
        var context = StaffAdmin.Running(current, "the audit", "levee.audit.query", write: false);
        if (!context.Scope.EveryHolder)
        {
            throw new InvalidOperationException(StaffAdmin.NotAdmin.Format(context.Descriptor.Name, "the audit",
                "it doesn't reach every holder's records (Holders = Holders.Any)", "levee.audit.query"));
        }
        var schema = db.LeveeSchemaName();
        var where = bucket switch
        {
            AuditBucket.Scope => "a.scope = @key",
            AuditBucket.Parent => "coalesce(a.scope, '') = '' and a.parent = @key",
            _ => "coalesce(a.scope, '') = '' and a.parent is null",
        };
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction() as NpgsqlTransaction;
        await using var command = new NpgsqlCommand($"""
            select a.id, a.at, a.scope, a.parent, a.holder, a.subject, a.subject_kind, a.operation, a.entry, a.client, a.credential, a.trace_id, a.app_version,
              (select coalesce(jsonb_agg(e ->> 'event' order by n), '[]') from jsonb_array_elements(case when jsonb_typeof(a.events) = 'array' then a.events else '[]' end)
                with ordinality t(e, n))::text
            from {schema}.{LeveeSchema.AuditTable} a
            where {where} and a.at >= @from and a.at < @to
              and (@operation::text is null or a.operation = @operation) and (@subject::text is null or a.subject = @subject)
              and (@before_at::timestamptz is null or (a.at, a.id) < (@before_at, @before_id))
            order by a.at desc, a.id desc
            limit @take
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("key", NpgsqlDbType.Text) { Value = (object?)key ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter<DateTimeOffset>("from", from.ToUniversalTime()));
        command.Parameters.Add(new NpgsqlParameter<DateTimeOffset>("to", to.ToUniversalTime()));
        command.Parameters.Add(new NpgsqlParameter("operation", NpgsqlDbType.Text) { Value = (object?)operationName ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("subject", NpgsqlDbType.Text) { Value = (object?)subject ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("before_at", NpgsqlDbType.TimestampTz) { Value = beforeAt is { } at ? at.ToUniversalTime() : DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("before_id", NpgsqlDbType.Uuid) { Value = (object?)beforeId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter<int>("take", Math.Clamp(take, 1, StaffAdmin.MostPage)));
        var rows = new List<AdminAuditRow>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
            string? Shaped(int i, Regex shape) => Text(i) is { } text && shape.IsMatch(text) ? text : null;
            var events = JsonSerializer.Deserialize<string?[]>(reader.GetString(13)) ?? [];
            rows.Add(new AdminAuditRow(reader.GetGuid(0), reader.GetFieldValue<DateTimeOffset>(1), Text(2) is { Length: > 0 } s ? s : null, Text(3), Text(4),
                Text(5) ?? "", Shaped(6, Word()), Shaped(7, Name()) ?? "", Shaped(8, Word()), Shaped(9, Client()), Shaped(10, Word()), Shaped(11, Trace()), Shaped(12, Version()),
                [.. events.Where(e => e is not null && Name().IsMatch(e)).Select(e => e!)]));
        }
        return rows;
    }

    [GeneratedRegex(@"^[A-Za-z0-9_.:\- ]{1,200}$", RegexOptions.CultureInvariant)]
    private static partial Regex Name();

    // A client's id as an MCP client names itself too: its metadata document's https URL.
    [GeneratedRegex(@"^[!-~]{1,200}$", RegexOptions.CultureInvariant)]
    private static partial Regex Client();

    [GeneratedRegex(@"^[a-z_]{1,40}$", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    [GeneratedRegex(@"^[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex Trace();

    [GeneratedRegex(@"^[0-9A-Za-z.+\-_]{1,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex Version();
}
