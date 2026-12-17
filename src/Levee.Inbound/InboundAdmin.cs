using System.Text.Json;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Levee.Inbound;

/// <summary>
/// Staff's reach into every vendor's deliveries, from Levee's admin operations' handlers alone, in the operation's own
/// transaction: what a person may see of each, never its payload, its vendor's key or what a hook said of it; and a replay
/// within its source's window, under the binding it was accepted with.
/// </summary>
internal sealed class InboundAdmin(DbContext db, CurrentOperation current, IEnumerable<InboundSource> sources, IEnumerable<IInboundQueue> queues)
{
    private const string Area = "vendors' deliveries";

    private string Schema => db.LeveeSchemaName();

    private string Windows() => JsonSerializer.Serialize(sources.ToDictionary(s => s.Name, s => s.Options.ReplayFor.TotalSeconds, StringComparer.Ordinal));

    public async Task<IReadOnlyList<AdminInboundRow>> ListAsync(string? source, string? scope, InboundState? state, DateTimeOffset? beforeAt, Guid? beforeId,
        int take, string operation, CancellationToken ct)
    {
        var rows = await CallAsync(operation, write: false,
            $"select r::text from {Schema}.levee_inbound_admin_list(@source, @scope, @state, @before_at, @before_id, @take, @windows::jsonb) r", c =>
            {
                c.Parameters.Add(new NpgsqlParameter("source", NpgsqlDbType.Text) { Value = (object?)source ?? DBNull.Value });
                c.Parameters.Add(new NpgsqlParameter("scope", NpgsqlDbType.Text) { Value = (object?)scope ?? DBNull.Value });
                c.Parameters.Add(new NpgsqlParameter("state", NpgsqlDbType.Text) { Value = state is { } s ? s.ToString().ToLowerInvariant() : DBNull.Value });
                c.Parameters.Add(new NpgsqlParameter("before_at", NpgsqlDbType.TimestampTz) { Value = beforeAt is { } at ? at.ToUniversalTime() : DBNull.Value });
                c.Parameters.Add(new NpgsqlParameter("before_id", NpgsqlDbType.Uuid) { Value = (object?)beforeId ?? DBNull.Value });
                c.Parameters.Add(new NpgsqlParameter<int>("take", Math.Clamp(take, 1, StaffAdmin.MostPage)));
                c.Parameters.Add(new NpgsqlParameter<string>("windows", Windows()));
            }, ct);
        return [.. rows.Select(r => Row(r, name => sources.FirstOrDefault(s => s.Name == name)?.Options.ReplayFor))];
    }

    public async Task<AdminInboundReplay> ReplayAsync(Guid delivery, string source, string operation, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var queue = queues.FirstOrDefault()?.Table ?? throw new InvalidOperationException(InboxChecks.Unsealed.Format("any"));
        var routes = JsonSerializer.Serialize(sources.ToDictionary(s => s.Name, s => s.Options.Queue, StringComparer.Ordinal));
        var rows = await CallAsync(operation, write: true,
            $"select {Schema}.levee_inbound_admin_replay(@receipt, @source, @windows::jsonb, @jobs::regclass, @queues::jsonb)", c =>
            {
                c.Parameters.Add(new NpgsqlParameter<Guid>("receipt", delivery));
                c.Parameters.Add(new NpgsqlParameter<string>("source", source));
                c.Parameters.Add(new NpgsqlParameter<string>("windows", Windows()));
                c.Parameters.Add(new NpgsqlParameter<string>("jobs", queue));
                c.Parameters.Add(new NpgsqlParameter<string>("queues", routes));
            }, ct);
        return rows is [var answer] ? answer switch
        {
            "replayed" => AdminInboundReplay.Replayed,
            "unfinished" => AdminInboundReplay.Unfinished,
            "processed" => AdminInboundReplay.Processed,
            "expired" => AdminInboundReplay.Expired,
            "unknown_source" => AdminInboundReplay.UnknownSource,
            _ => AdminInboundReplay.NotFound,
        } : AdminInboundReplay.NotFound;
    }

    private async Task<List<string?>> CallAsync(string operation, bool write, string sql, Action<NpgsqlCommand> parameters, CancellationToken ct)
    {
        StaffAdmin.Running(current, Area, operation, write);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction() as NpgsqlTransaction;
        try
        {
            return await StaffAdmin.MarkedAsync<List<string?>>(connection, transaction, async () =>
            {
                await using var command = new NpgsqlCommand(sql, connection, transaction);
                parameters(command);
                var rows = new List<string?>();
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    rows.Add(reader.IsDBNull(0) ? null : reader.GetString(0));
                }
                return rows;
            }, ct);
        }
        catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.UndefinedFunction)
        {
            throw new InvalidOperationException(InboxChecks.AdminUninstalled.Format(operation), e);
        }
    }

    internal static AdminInboundRow Row(string? json, Func<string, TimeSpan?> window)
    {
        using var document = JsonDocument.Parse(json!);
        var row = document.RootElement;
        string? Text(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        DateTimeOffset? At(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetDateTimeOffset() : null;
        var source = Text("source") ?? "";
        var settled = At("settled_at");
        var replayable = row.GetProperty("replayable").GetBoolean();
        var code = Text("code");
        return new AdminInboundRow(row.GetProperty("id").GetGuid(), source, Text("connection"), Text("key_kind") == "vendor" ? AdminInboundKey.Vendor : AdminInboundKey.BodyHash,
            Text("state") switch
            {
                "processed" => InboundState.Processed,
                "failed" => InboundState.Failed,
                "refused" => InboundState.Refused,
                "rejected" => InboundState.Rejected,
                _ => InboundState.Pending,
            },
            // A hook's own code may say anything it was given; only Levee's are shown.
            code is not null && LeveeErrors.All.Contains(code) ? code : null,
            row.GetProperty("attempts").GetInt32(), row.GetProperty("max_attempts").GetInt32(),
            Text("via") switch { "poll" => AdminInboundVia.Poll, "socket" => AdminInboundVia.Socket, _ => AdminInboundVia.Webhook },
            At("received_at")!.Value, At("last_received_at")!.Value, settled, row.TryGetProperty("reopened", out var reopened) ? reopened.GetInt32() : 0,
            Text("scope"), Text("parent"), Text("partition"), Text("holder"), Text("handed_to"), replayable,
            replayable && settled is { } at && window(source) is { } w ? at + w : null);
    }
}

internal sealed record AdminInboundRow(Guid Id, string Source, string? Connection, AdminInboundKey KeyKind, InboundState State, string? Code, int Attempts,
    int MaxAttempts, AdminInboundVia Via, DateTimeOffset ReceivedAt, DateTimeOffset LastReceivedAt, DateTimeOffset? SettledAt, int Reopened, string? Scope,
    string? Parent, string? Partition, string? Holder, string? HandedTo, bool Replayable, DateTimeOffset? ReplayableUntil);

internal enum AdminInboundKey
{
    Vendor,
    BodyHash,
}

internal enum AdminInboundVia
{
    Webhook,
    Poll,
    Socket,
}

internal enum AdminInboundReplay
{
    NotFound,
    Replayed,
    Unfinished,
    Processed,
    Expired,
    UnknownSource,
}
