using System.Text.Json;
using System.Text.RegularExpressions;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using Levee.Admin;

namespace Levee.Webhooks;

/// <summary>
/// Staff's reach into every tenant's outbound deliveries, from Levee's admin operations' handlers alone, in the operation's own
/// transaction: what each delivery was and how it went (its endpoint by origin alone, never its body), and a replay named with
/// its tenant, made as the tenant's own replay makes it.
/// </summary>
internal sealed partial class WebhooksAdmin(DbContext db, CurrentOperation current)
{
    private const string Area = "tenants' webhooks";

    /// <summary>The admin operations that reach it, as a refusal names them.</summary>
    private const string Operations = "levee.webhooks.list or .replay";

    private string Schema => db.LeveeSchemaName();

    public async Task<IReadOnlyList<AdminWebhookDelivery>> ListAsync(string? scope, Guid? endpoint, WebhookDeliveryState? state, DateTimeOffset? beforeAt,
        Guid? beforeId, int take, CancellationToken ct)
    {
        var rows = await CallAsync(write: false,
            $"select r::text from {Schema}.levee_webhook_admin_deliveries(@scope, @endpoint, @state, @before_at, @before_id, @take) r", c =>
            {
                c.Parameters.Add(new NpgsqlParameter("scope", NpgsqlDbType.Text) { Value = (object?)scope ?? DBNull.Value });
                c.Parameters.Add(new NpgsqlParameter("endpoint", NpgsqlDbType.Uuid) { Value = (object?)endpoint ?? DBNull.Value });
                c.Parameters.Add(new NpgsqlParameter("state", NpgsqlDbType.Text)
                {
                    Value = state switch
                    {
                        null => DBNull.Value,
                        WebhookDeliveryState.Pending => "pending",
                        WebhookDeliveryState.Sent => "sent",
                        WebhookDeliveryState.Failed => "failed",
                        _ => "unknown",
                    },
                });
                c.Parameters.Add(new NpgsqlParameter("before_at", NpgsqlDbType.TimestampTz) { Value = beforeAt is { } at ? at.ToUniversalTime() : DBNull.Value });
                c.Parameters.Add(new NpgsqlParameter("before_id", NpgsqlDbType.Uuid) { Value = (object?)beforeId ?? DBNull.Value });
                c.Parameters.Add(new NpgsqlParameter<int>("take", Math.Clamp(take, 1, StaffAdmin.MostPage)));
            }, ct);
        return [.. rows.Select(Row)];
    }

    public async Task<WebhookReplayOutcome> ReplayAsync(string scope, Guid delivery, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        var rows = await CallAsync(write: true, $"select {Schema}.levee_webhook_admin_replay(@scope, @delivery)", c =>
        {
            c.Parameters.Add(new NpgsqlParameter<string>("scope", scope));
            c.Parameters.Add(new NpgsqlParameter<Guid>("delivery", delivery));
        }, ct);
        return rows is [var answer] ? answer switch
        {
            "replayed" => WebhookReplayOutcome.Replayed,
            "held_off" => WebhookReplayOutcome.HeldOff,
            "retired" => WebhookReplayOutcome.Retired,
            _ => WebhookReplayOutcome.NotFound,
        } : WebhookReplayOutcome.NotFound;
    }

    private async Task<List<string?>> CallAsync(bool write, string sql, Action<NpgsqlCommand> parameters, CancellationToken ct)
    {
        var running = StaffAdmin.Running(current, Area, Operations, write);
        try
        {
            return await StaffAdmin.ReadAsync(db.Database.GetDbConnection(), db.Database.CurrentTransaction?.GetDbTransaction(), sql,
                c => parameters((NpgsqlCommand)c), ct);
        }
        catch (System.Data.Common.DbException e) when (StaffAdmin.Uninstalled(e))
        {
            throw new InvalidOperationException(WebhookChecks.AdminUninstalled.Format(running.Descriptor.Name), e);
        }
    }

    internal static AdminWebhookDelivery Row(string? json)
    {
        using var document = JsonDocument.Parse(json!);
        var row = document.RootElement;
        string? Text(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        DateTimeOffset? At(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetDateTimeOffset() : null;
        bool Flag(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        var origin = TenantEndpoint.Read(Text("stored") ?? "").Origin;
        var outcome = Text("last_outcome");
        var message = Text("message");
        var name = Text("event");
        return new AdminWebhookDelivery(row.GetProperty("id").GetGuid(), row.GetProperty("endpoint").GetGuid(), origin == TenantEndpoint.Unreadable ? null : origin,
            Text("scope") ?? "", message is not null && MessageId().IsMatch(message) ? message : null, name is not null && EventName().IsMatch(name) ? name : null,
            At("recorded_at")!.Value,
            Text("state") switch
            {
                "pending" => WebhookDeliveryState.Pending,
                "sent" => WebhookDeliveryState.Sent,
                "failed" => WebhookDeliveryState.Failed,
                _ => WebhookDeliveryState.Unknown,
            },
            row.GetProperty("attempts").GetInt32(), At("next_at"), outcome is "ok" || (outcome is not null && LeveeErrors.All.Contains(outcome)) ? outcome : null, At("sent_at"),
            Flag("replay_pending"), Flag("endpoint_off"), Flag("endpoint_retired"));
    }

    // The webhook-id is an audit record's id, or an event it tracked: "{id}:{n}".
    [GeneratedRegex(@"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}(:[0-9]{1,6})?$", RegexOptions.CultureInvariant)]
    private static partial Regex MessageId();

    [GeneratedRegex(@"^[A-Za-z0-9_.:\- ]{1,200}$", RegexOptions.CultureInvariant)]
    private static partial Regex EventName();
}
