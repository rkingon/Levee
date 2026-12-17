using System.Text.Json;
using System.Text.RegularExpressions;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Levee.Events;

/// <summary>
/// Staff's view of the drains, from Levee's admin operations' handlers alone, in the operation's own transaction: each drain's
/// place in the audit, what it rejected (which event, never the event as kept nor why its receiver refused it), and a rejected
/// event asked of its drain again. A cursor past a record says the drain read it, not that its receiver took it.
/// </summary>
internal sealed partial class EventsAdmin(DbContext db, CurrentOperation current, IEnumerable<DrainRegistration> declared)
{
    private const string Area = "the drains";

    private string Schema => db.LeveeSchemaName();

    public async Task<IReadOnlyList<AdminDrainRow>> DrainsAsync(string operation, CancellationToken ct)
    {
        var rows = (await CallAsync(operation, write: false, $"select r::text from {Schema}.levee_event_admin_drains() r", _ => { }, ct)).Select(Drain).ToList();
        // A drain declared here whose job hasn't yet run has no cursor: shown as not started.
        foreach (var name in declared.Select(d => d.Name).Where(n => rows.All(r => r.Drain != n)))
        {
            rows.Add(new AdminDrainRow(name, AdminDrainPhase.NotStarted, null, null, null, false, 0, 0, Declared: true));
        }
        var names = declared.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        return [.. rows.Select(r => r with { Declared = names.Contains(r.Drain) }).OrderBy(r => r.Drain, StringComparer.Ordinal)];
    }

    public async Task<IReadOnlyList<AdminRejectedRow>> RejectedAsync(string? drain, DateTimeOffset? beforeAt, string? beforeEvent, int take, string operation,
        CancellationToken ct)
    {
        var rows = await CallAsync(operation, write: false,
            $"select r::text from {Schema}.levee_event_admin_rejected(@drain, @before_at, @before_event, @take) r", c =>
            {
                c.Parameters.Add(new NpgsqlParameter("drain", NpgsqlDbType.Text) { Value = (object?)drain ?? DBNull.Value });
                c.Parameters.Add(new NpgsqlParameter("before_at", NpgsqlDbType.TimestampTz) { Value = beforeAt is { } at ? at.ToUniversalTime() : DBNull.Value });
                c.Parameters.Add(new NpgsqlParameter("before_event", NpgsqlDbType.Text) { Value = (object?)beforeEvent ?? DBNull.Value });
                c.Parameters.Add(new NpgsqlParameter<int>("take", Math.Clamp(take, 1, StaffAdmin.MostPage)));
            }, ct);
        return [.. rows.Select(Rejected)];
    }

    public async Task<AdminEventReplay> ReplayAsync(string drain, string eventId, string operation, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(drain);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        var rows = await CallAsync(operation, write: true, $"select {Schema}.levee_event_admin_replay(@drain, @event)", c =>
        {
            c.Parameters.Add(new NpgsqlParameter<string>("drain", drain));
            c.Parameters.Add(new NpgsqlParameter<string>("event", eventId));
        }, ct);
        return rows is [var answer] ? answer switch
        {
            "requested" => AdminEventReplay.Requested,
            "asked" => AdminEventReplay.Asked,
            _ => AdminEventReplay.NotFound,
        } : AdminEventReplay.NotFound;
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
            throw new InvalidOperationException(DrainChecks.AdminUninstalled.Format(operation), e);
        }
    }

    private static readonly Guid Unread = Guid.Empty;

    // Where a pass that read past everything leaves the cursor: no record is there.
    private static readonly Guid PastAll = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");

    internal static AdminDrainRow Drain(string? json)
    {
        using var document = JsonDocument.Parse(json!);
        var row = document.RootElement;
        string? Text(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        Guid? Id(string name) => Text(name) is { } id && Guid.TryParse(id, out var guid) && guid != Unread && guid != PastAll ? guid : null;
        DateTimeOffset? At(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetDateTimeOffset() : null;
        var phase = Text("phase") switch
        {
            "before" => AdminDrainPhase.Before,
            "pass" => AdminDrainPhase.Pass,
            _ => AdminDrainPhase.Txid,
        };
        var at = phase == AdminDrainPhase.Pass ? Id("pass_id") : Id("id");
        return new AdminDrainRow(Text("drain") ?? "", phase, at, at is null ? null : At("at"), phase == AdminDrainPhase.Before ? At("before_at") : null,
            row.TryGetProperty("in_flight", out var flight) && flight.ValueKind == JsonValueKind.True,
            row.GetProperty("rejected").GetInt32(), row.GetProperty("asked").GetInt32(), Declared: false);
    }

    internal static AdminRejectedRow Rejected(string? json)
    {
        using var document = JsonDocument.Parse(json!);
        var row = document.RootElement;
        string? Text(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        string? Named(string name) => Text(name) is { } text && Name().IsMatch(text) ? text : null;
        var occurred = Text("occurred_at") is { } o && DateTimeOffset.TryParse(o, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var when)
            ? when : (DateTimeOffset?)null;
        var id = Text("event_id");
        return new AdminRejectedRow(Text("drain") ?? "", id is not null && EventId().IsMatch(id) ? id : null, Text("source") is "observed" ? "observed" : "committed",
            row.GetProperty("at").GetDateTimeOffset(), Named("event"), Named("kind"), Named("operation"), Text("scope"), occurred,
            row.TryGetProperty("asked", out var asked) && asked.ValueKind == JsonValueKind.True);
    }

    [GeneratedRegex(@"^[A-Za-z0-9_.:\- ]{1,200}$", RegexOptions.CultureInvariant)]
    private static partial Regex Name();

    // An audit record's id, an event it tracked ("{id}:{n}"), or an observed fact's own id.
    [GeneratedRegex(@"^[0-9A-Za-z\-]{1,64}(:[0-9]{1,6})?$", RegexOptions.CultureInvariant)]
    private static partial Regex EventId();
}

internal sealed record AdminDrainRow(string Drain, AdminDrainPhase Phase, Guid? At, DateTimeOffset? AtRecordedAt, DateTimeOffset? Before, bool InFlight,
    int Rejected, int Asked, bool Declared);

internal enum AdminDrainPhase
{
    NotStarted,
    Before,
    Txid,
    Pass,
}

internal sealed record AdminRejectedRow(string Drain, string? EventId, string Source, DateTimeOffset RejectedAt, string? Event, string? Kind, string? Operation,
    string? Scope, DateTimeOffset? OccurredAt, bool Asked);

internal enum AdminEventReplay
{
    NotFound,
    Requested,
    Asked,
}
