using Levee.Admin;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Sample.Adapters;
using Levee.Inbound;
using Levee.Webhooks;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Staff's reach into every tenant's deliveries as the app's own role, through the functions its admin operations call: a
/// vendor's received deliveries listed with their binding and never their payload, key or a hook's word, replayed by their
/// source within its window under the binding they were accepted with; a tenant's outbound deliveries listed by their
/// endpoint's origin alone and replayed only named with their tenant; nothing of it for a transaction Levee didn't mark.
/// </summary>
public sealed class StaffAdminDeliveriesTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Jobs = "public.oxbow_job";

    private const string Windows = """{"acme": 3600}""";

    private const string Queues = """{"acme": "default"}""";

    private sealed record Settings(bool Admin = true, bool Platform = true, string? Scope = null, bool Own = false);

    private async Task<T> AsAppAsync<T>(Settings settings, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> run)
    {
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        foreach (var (name, value) in new[]
                 {
                     ("levee.admin", settings.Admin ? StaffAdmin.Mark : null),
                     ("levee.platform", settings.Platform ? "on" : null),
                     ("levee.scope", settings.Scope),
                     ("levee.inbound", settings.Own ? InboundSchema.OwnInbound : null),
                 })
        {
            if (value is not null)
            {
                await using var set = new NpgsqlCommand("select set_config($1, $2, true)", connection, transaction) { Parameters = { new() { Value = name }, new() { Value = value } } };
                await set.ExecuteNonQueryAsync(Ct);
            }
        }
        var result = await run(connection, transaction);
        await transaction.CommitAsync(Ct);
        return result;
    }

    private static async Task<List<string>> RowsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, params object?[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var p in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = p ?? DBNull.Value });
        }
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetValue(0).ToString()!);
        }
        return rows;
    }

    private Task<List<string>> AdminAsync(string sql, params object?[] parameters) =>
        AsAppAsync(new Settings(), (c, t) => RowsAsync(c, t, sql, parameters));

    private static async Task<PostgresException> RefusedAsync(Func<Task> run) => await Assert.ThrowsAsync<PostgresException>(run);

    /// <summary>A vendor's delivery, accepted for <paramref name="scope"/> under a key and a payload worth hiding, then settled as <paramref name="state"/>.</summary>
    private async Task<Guid> SettledAsync(string scope, string state, string? holder = null, string code = "inbound.attempts_spent", string? settledAt = null)
    {
        var id = Guid.CreateVersion7();
        await AsAppAsync(new Settings(Admin: false, Platform: false, Own: true), (c, t) => RowsAsync(c, t,
            "select public.levee_inbound_accept($1::regclass, $2, 'acme', $3, 'vendor', 'evt_sk_live_KEY', 'c1', 'connection/c1', $4, null, null, 'sk_live_PAYLOAD', 'default', 5, $5)::text",
            Jobs, id, $"ns{Guid.NewGuid():N}", scope, holder));
        await postgres.ExecuteAsync($"""
            update levee_inbound set state = '{state}', code = '{code}', reason = 'the hook said sk_live_REASON', settled_at = {settledAt ?? "now()"},
              payload = case when '{state}' = 'processed' then null else payload end
            where id = '{id}';
            update oxbow_job set state = 'completed', finalized_at = now() where id = (select job_id from levee_inbound where id = '{id}');
            """);
        return id;
    }

    private Task<List<string>> ListInboundAsync(string? scope) =>
        AdminAsync("select r::text from public.levee_inbound_admin_list('acme', $1, null, null, null, 100, $2::jsonb) r", scope, Windows);

    private async Task<string> ReplayInboundAsync(Guid id, string source = "acme", string windows = Windows, string queues = Queues) =>
        (await AdminAsync("select public.levee_inbound_admin_replay($1, $2, $3::jsonb, $4::regclass, $5::jsonb)", id, source, windows, Jobs, queues)).Single();

    private static readonly StaffMember Staff = new("ops@platform.test", "session-1");

    private IHost Build()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(null).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, StaffAdminAccess>();
        builder.Services.AddScoped<IApprovals, ApproveAll>();
        return builder.Build();
    }

    private static async Task<T> SendAsync<T>(IHost host, IOperation<T> operation)
    {
        var sent = await host.Services.GetRequiredService<Dispatcher>().SendAsync(operation, Staff, Ct);
        Assert.True(sent.IsSuccess, sent.Error?.Message);
        return sent.Value;
    }

    [Fact]
    public async Task Staff_list_deliveries_a_page_at_a_time_and_replay_a_tenants_webhook_through_the_operations()
    {
        using var host = Build();
        var tenant = $"t{Guid.NewGuid():N}";
        var inbound = await SettledAsync(tenant, "failed");
        var (_, first) = await RecordedAsync(tenant);
        var (_, second) = await RecordedAsync(tenant);

        var received = await SendAsync(host, new ListInboundDeliveries(Scope: tenant));
        var page1 = await SendAsync(host, new ListWebhookDeliveries(Scope: tenant, Take: 1));
        var page2 = await SendAsync(host, new ListWebhookDeliveries(Scope: tenant, Before: page1.Next, Take: 1));
        var replayed = await SendAsync(host, new ReplayWebhookDelivery(tenant, first));

        Assert.Equal([inbound], received.Deliveries.Select(d => d.Id));
        Assert.Equal([second, first], page1.Deliveries.Concat(page2.Deliveries).Select(d => d.Id));
        Assert.Equal(WebhookReplayOutcome.Replayed, replayed);
        Assert.StartsWith("pending|", await DeliveryAsync(first), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Staff_list_every_scopes_and_holders_deliveries_with_their_binding_and_never_what_the_vendor_or_a_hook_said()
    {
        var (t1, t2) = ($"t{Guid.NewGuid():N}", $"t{Guid.NewGuid():N}");
        var failed = await SettledAsync(t1, "failed");
        var held = await SettledAsync(t2, "failed", holder: "h1", code: "app.sk_live_CODE");

        var listed = string.Join("\n", (await ListInboundAsync(null)).Concat(await ListInboundAsync(t2)));
        var rows = (await ListInboundAsync(null)).Select(r => InboundAdmin.Row(r, _ => TimeSpan.FromHours(1))).ToList();

        Assert.DoesNotContain("sk_live_PAYLOAD", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("sk_live_REASON", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("evt_sk_live_KEY", listed, StringComparison.Ordinal);
        var shownHeld = rows.Single(r => r.Id == held);
        Assert.Equal((t2, "h1", (string?)null, true), (shownHeld.Scope, shownHeld.Holder, shownHeld.Code, shownHeld.Replayable));
        Assert.NotNull(shownHeld.ReplayableUntil);
        Assert.Equal("inbound.attempts_spent", rows.Single(r => r.Id == failed).Code);
        Assert.DoesNotContain("sk_live_CODE", System.Text.Json.JsonSerializer.Serialize(rows), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Staff_replay_a_delivery_by_its_source_within_its_window_under_the_binding_it_was_accepted_with()
    {
        var tenant = $"t{Guid.NewGuid():N}";
        var held = await SettledAsync(tenant, "failed", holder: "h1");
        var processed = await SettledAsync(tenant, "processed");
        var pending = await SettledAsync(tenant, "pending");
        // Past its window, its payload still there: the sweep hasn't come by.
        var lapsed = await SettledAsync(tenant, "failed", settledAt: "now() - interval '2 hours'");
        var unknown = await SettledAsync(tenant, "failed");

        Assert.Equal("not_found", await ReplayInboundAsync(held, source: "other"));
        Assert.Equal("unknown_source", await ReplayInboundAsync(unknown, windows: "{}", queues: "{}"));
        Assert.Equal("processed", await ReplayInboundAsync(processed));
        Assert.Equal("unfinished", await ReplayInboundAsync(pending));
        Assert.Equal("expired", await ReplayInboundAsync(lapsed));
        Assert.Equal("replayed", await ReplayInboundAsync(held));
        Assert.Equal("unfinished", await ReplayInboundAsync(held));

        Assert.Equal($"pending|{tenant}|h1|0|2", await postgres.TextAsync(
            "select i.state || '|' || i.bound_scope || '|' || i.bound_holder || '|' || i.attempts || '|' || (select count(*) from oxbow_job j where j.kind = 'levee_inbound' and j.args ->> 'receipt' = i.id::text) from levee_inbound i where i.id = $1",
            held));
    }

    [Fact]
    public async Task Two_replays_of_one_delivery_at_once_process_it_once()
    {
        var id = await SettledAsync($"t{Guid.NewGuid():N}", "failed");

        var answers = await Task.WhenAll(ReplayInboundAsync(id), ReplayInboundAsync(id));

        Assert.Equal(["replayed", "unfinished"], answers.Order(StringComparer.Ordinal));
        Assert.Equal(2, await postgres.CountAsync(
            "select count(*) from oxbow_job j where j.kind = 'levee_inbound' and j.args ->> 'receipt' = $1", id.ToString()));
    }

    /// <summary>A tenant's endpoint, its path sealed as text worth hiding, and a delivery recorded for it.</summary>
    private async Task<(Guid Endpoint, Guid Delivery)> RecordedAsync(string scope, bool off = false, bool retired = false, bool claimed = false,
        string stored = "https://hooks.example.test#c2tfbGl2ZV9QQVRI")
    {
        var (endpoint, delivery) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await postgres.ExecuteAsync($$"""
            insert into levee_webhook_endpoint (id, scope, endpoint, names, subscribed_by, off_at, retired_at)
              values ('{{endpoint}}', '{{scope}}', '{{stored}}', array['notes.create'], 'ada', {{(off ? "now()" : "null")}}, {{(retired ? "now()" : "null")}});
            insert into levee_webhook_delivery (id, endpoint, scope, message, event, body, recorded_at, state, attempts, last_outcome, ended_at, claim, claimed_until)
              values ('{{delivery}}', '{{endpoint}}', '{{scope}}', '{{Guid.CreateVersion7()}}', 'notes.create', '{"data": "sk_live_BODY"}', now(), 'failed', 8,
                'app.sk_live_OUTCOME', now(), {{(claimed ? "gen_random_uuid(), now() + interval '5 minutes'" : "null, null")}});
            """);
        return (endpoint, delivery);
    }

    private async Task<string> ReplayWebhookAsync(string scope, Guid delivery) =>
        (await AdminAsync("select public.levee_webhook_admin_replay($1, $2)", scope, delivery)).Single();

    private Task<string> DeliveryAsync(Guid delivery) => postgres.TextAsync(
        "select state || '|' || replay_pending || '|' || budget || '|' || (next_at <= now()) from levee_webhook_delivery where id = $1", delivery);

    [Fact]
    public async Task Staff_list_every_tenants_outbound_deliveries_by_their_endpoints_origin_alone()
    {
        var tenant = $"t{Guid.NewGuid():N}";
        var (_, delivery) = await RecordedAsync(tenant);
        var (_, malformed) = await RecordedAsync(tenant, stored: "https://hooks.example.test/sk_live_ORIGIN#c2tfbGl2ZV9QQVRI");

        var raw = await AdminAsync("select r::text from public.levee_webhook_admin_deliveries($1, null, null, null, null, 100) r", tenant);
        var rows = raw.Select(WebhooksAdmin.Row).ToList();
        var shown = System.Text.Json.JsonSerializer.Serialize(rows);

        Assert.Equal(2, rows.Count);
        Assert.Equal("https://hooks.example.test", rows.Single(r => r.Id == delivery).Origin);
        Assert.Null(rows.Single(r => r.Id == malformed).Origin);
        Assert.All(rows, r => Assert.Null(r.LastOutcome));
        foreach (var secret in new[] { "sk_live_BODY", "sk_live_ORIGIN", "sk_live_OUTCOME", "c2tfbGl2ZV9QQVRI" })
        {
            Assert.DoesNotContain(secret, shown, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Staff_replay_a_tenants_delivery_only_named_with_its_tenant_as_the_tenants_own_replay_makes_it()
    {
        var (tenant, other) = ($"t{Guid.NewGuid():N}", $"t{Guid.NewGuid():N}");
        var (_, plain) = await RecordedAsync(tenant);
        var (_, off) = await RecordedAsync(tenant, off: true);
        var (_, retired) = await RecordedAsync(tenant, retired: true);
        var (_, claimed) = await RecordedAsync(tenant, claimed: true);

        Assert.Equal("not_found", await ReplayWebhookAsync(other, plain));
        Assert.Equal("failed|false|0|true", await DeliveryAsync(plain));
        Assert.Equal("retired", await ReplayWebhookAsync(tenant, retired));
        Assert.StartsWith("failed|", await DeliveryAsync(retired), StringComparison.Ordinal);
        Assert.Equal("replayed", await ReplayWebhookAsync(tenant, plain));
        Assert.Equal("pending|false|0|true", await DeliveryAsync(plain));
        Assert.Equal("held_off", await ReplayWebhookAsync(tenant, off));
        Assert.StartsWith("pending|", await DeliveryAsync(off), StringComparison.Ordinal);
        // On the wire: answered at once, and sent again with a whole budget once that attempt settles.
        Assert.Equal("replayed", await ReplayWebhookAsync(tenant, claimed));
        Assert.StartsWith("pending|true|", await DeliveryAsync(claimed), StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_transaction_but_Levees_marked_platform_one_reaches_the_deliveries_admin_functions()
    {
        var tenant = $"t{Guid.NewGuid():N}";
        var id = await SettledAsync(tenant, "failed");
        var (_, delivery) = await RecordedAsync(tenant);

        foreach (var settings in new[] { new Settings(Admin: false), new Settings(Platform: false, Scope: tenant) })
        {
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await RefusedAsync(() => AsAppAsync(settings, (c, t) => RowsAsync(c, t,
                "select public.levee_inbound_admin_replay($1, 'acme', $2::jsonb, $3::regclass, $4::jsonb)", id, Windows, Jobs, Queues)))).SqlState);
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await RefusedAsync(() => AsAppAsync(settings, (c, t) => RowsAsync(c, t,
                "select public.levee_webhook_admin_replay($1, $2)", tenant, delivery)))).SqlState);
        }
        // The helpers each entry point shares are the owner's: the app's role calls none of them.
        Assert.Equal("0,0,0,0", await postgres.TextAsync("""
            select concat_ws(',', has_function_privilege('app', 'public.levee_inbound_replay_of(uuid, regclass, text, integer)', 'execute')::int,
              has_function_privilege('app', 'public.levee_webhook_replay_of(uuid, text)', 'execute')::int,
              has_function_privilege('jobs', 'public.levee_inbound_admin_list(text, text, text, timestamptz, uuid, integer, jsonb)', 'execute')::int,
              has_function_privilege('drain', 'public.levee_webhook_admin_replay(text, uuid)', 'execute')::int)
            """));
    }
}
