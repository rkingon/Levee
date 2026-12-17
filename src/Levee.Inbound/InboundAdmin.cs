using System.Text.Json;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using Levee.Admin;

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

    public async Task<IReadOnlyList<AdminInboundDelivery>> ListAsync(string? source, string? scope, InboundState? state, DateTimeOffset? beforeAt, Guid? beforeId,
        int take, CancellationToken ct)
    {
        var rows = await CallAsync("levee.inbound.list", write: false,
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

    public async Task<InboundReplayOutcome> ReplayAsync(Guid delivery, string source, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var queue = queues.FirstOrDefault()?.Table;
        var routes = JsonSerializer.Serialize(sources.ToDictionary(s => s.Name, s => s.Options.Queue, StringComparer.Ordinal));
        var rows = await CallAsync("levee.inbound.replay", write: true,
            $"select {Schema}.levee_inbound_admin_replay(@receipt, @source, @windows::jsonb, @jobs::regclass, @queues::jsonb)", c =>
            {
                c.Parameters.Add(new NpgsqlParameter<Guid>("receipt", delivery));
                c.Parameters.Add(new NpgsqlParameter<string>("source", source));
                c.Parameters.Add(new NpgsqlParameter<string>("windows", Windows()));
                c.Parameters.Add(new NpgsqlParameter("jobs", NpgsqlDbType.Text) { Value = (object?)queue ?? DBNull.Value });
                c.Parameters.Add(new NpgsqlParameter<string>("queues", routes));
            }, ct);
        return rows is [var answer] ? answer switch
        {
            "replayed" => InboundReplayOutcome.Replayed,
            "no_queue" => throw new InvalidOperationException(InboxChecks.Unsealed.Format("any")),
            "unfinished" => InboundReplayOutcome.Unfinished,
            "processed" => InboundReplayOutcome.Processed,
            "expired" => InboundReplayOutcome.Expired,
            "unknown_source" => InboundReplayOutcome.UnknownSource,
            _ => InboundReplayOutcome.NotFound,
        } : InboundReplayOutcome.NotFound;
    }

    private async Task<List<string?>> CallAsync(string operation, bool write, string sql, Action<NpgsqlCommand> parameters, CancellationToken ct)
    {
        var running = StaffAdmin.Running(current, Area, operation, write);
        try
        {
            return await StaffAdmin.ReadAsync(db.Database.GetDbConnection(), db.Database.CurrentTransaction?.GetDbTransaction(), sql,
                c => parameters((NpgsqlCommand)c), ct);
        }
        catch (System.Data.Common.DbException e) when (StaffAdmin.Uninstalled(e))
        {
            throw new InvalidOperationException(InboxChecks.AdminUninstalled.Format(running.Descriptor.Name), e);
        }
    }

    internal static AdminInboundDelivery Row(string? json, Func<string, TimeSpan?> window)
    {
        using var document = JsonDocument.Parse(json!);
        var row = document.RootElement;
        string? Text(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        DateTimeOffset? At(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetDateTimeOffset() : null;
        var source = Text("source") ?? "";
        var settled = At("settled_at");
        var replayable = row.GetProperty("replayable").GetBoolean();
        var code = Text("code");
        // A connection is kept as the text its route carried; only one that reads as a connection's id is shown.
        var connection = Guid.TryParse(Text("connection"), out var id) ? id.ToString() : null;
        return new AdminInboundDelivery(row.GetProperty("id").GetGuid(), source, connection, Text("key_kind") == "vendor" ? AdminInboundKey.Vendor : AdminInboundKey.BodyHash,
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
