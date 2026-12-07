using System.Net;
using System.Security.Cryptography;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Oxbow;

namespace Levee.IntegrationTests;

/// <summary>
/// A vendor's connections polled into the inbox its webhook feeds, as the app's role: the lease taken in a short transaction,
/// the vendor read in none, and the page kept with its cursor in one transaction that holds the root, or nothing kept.
/// </summary>
public sealed class InboundPollTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SystemPrincipal Setup = new("setup");

    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("levee-inbound-poll-keys");

    public void Dispose() => _keys.Delete(recursive: true);

    private sealed record Database(string Owner, string App, string Jobs);

    private sealed record Host(WebApplication App, HttpClient Http, Dispatcher Dispatcher, InboundPoller Poller, InboundSource Source) : IAsyncDisposable
    {
        public Task<PollEnd> PollAsync(Guid line) => Poller.PollAsync(Source, line, Ct);

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await App.DisposeAsync();
        }
    }

    private async Task<Database> DatabaseAsync()
    {
        var name = $"inbound_poll_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            {OxbowSql.Sql}
            {LeveeSchema.ProcessJobTable()}
            {InboundRootsDb.Sql}
            {PostgresFixture.Held<InboundRootsDb>()}
            {PostgresFixture.Grants}
            select set_config('levee.platform', 'on', true);
            insert into projects values ('acme', 'org-a'), ('rocket', 'org-a');
            """);
        return new(owner, app, new NpgsqlConnectionStringBuilder(postgres.Jobs) { Database = name }.ConnectionString);
    }

    private static async Task<object?> OwnerAsync(string owner, string sql, bool across = false)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        if (across)
        {
            await using var platform = new NpgsqlCommand("select set_config('levee.platform', 'on', true)", connection, transaction);
            await platform.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        var value = await command.ExecuteScalarAsync(Ct);
        await transaction.CommitAsync(Ct);
        return value;
    }

    private static Task<object?> AcrossAsync(Database db, string sql) => OwnerAsync(db.Owner, sql, across: true);

    /// <summary>
    /// The projects' vendor, a webhook and a poll on the same root, polled every hour so only the test polls it; or, polled
    /// every second through Oxbow, the modes' vendor with no webhook.
    /// </summary>
    private async Task<Host> StartAsync(Database db, bool works = true, bool keyless = false, TimeSpan? lease = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddDbContext<InboundRootsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<InboundRootsDb>();
        builder.Services.RemoveAll<Microsoft.Extensions.Options.IValidateOptions<VersionedOperations>>();
        builder.Services.AddDataProtection().PersistKeysToFileSystem(_keys).SetApplicationName("levee-inbound-poll-tests");
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(db.Jobs), o =>
            {
                if (works)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 4 };
                }
            })
            .AddLeveeJobs().AddArgsEncryption(_ => { });
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, HookLineAccess>();
        builder.Services.AddScoped<IHookLines, EfHookLines>();
        if (keyless)
        {
            builder.Services.AddLeveeInbound<PolledModeHooks, HookBody>("modes", o =>
            {
                o.PollFrom<ModeLine>(where: l => l.Enabled);
                o.PolledBy<HookPoll>(TimeSpan.FromSeconds(1));
            });
        }
        else
        {
            builder.Services.AddLeveeInbound<ProjectHooks, HookBody>("projects", o =>
            {
                o.ConnectFrom<ProjectLine, HookKey>([l => l.KeyA, l => l.KeyB], k => k.Secret, InboundKeyText.StandardWebhooks, where: l => l.Enabled);
                o.PolledBy<HookPoll>(TimeSpan.FromHours(1));
                o.PollLease = lease ?? o.PollLease;
            });
        }
        var app = builder.Build();
        if (!keyless)
        {
            app.MapLeveeWebhook<ProjectHooks>("/webhooks/projects/{connection}");
        }
        await app.StartAsync(Ct);
        return new(app, app.GetTestClient(), app.Services.GetRequiredService<Dispatcher>(), app.Services.GetRequiredService<InboundPoller>(),
            app.Services.GetServices<InboundSource>().Single());
    }

    private static (string Text, byte[] Bytes) Key()
    {
        var bytes = RandomNumberGenerator.GetBytes(24);
        return ("whsec_" + Convert.ToBase64String(bytes), bytes);
    }

    /// <summary>A project's line, connected with a webhook key, or with none.</summary>
    private static async Task<(Guid Line, byte[] Key)> LineAsync(Host host, string project = "acme", bool keyed = true, string kind = "project")
    {
        var (text, bytes) = Key();
        var line = Guid.CreateVersion7();
        Assert.True((await host.Dispatcher.SendAsync(new ChangeHookLine(kind, line, "connect", project, keyed ? text : null), Setup, Ct)).IsSuccess);
        return (line, bytes);
    }

    private static void Vendor(Guid line, params string[] events)
    {
        var vendor = FakeVendor.Of(line);
        lock (vendor.Events)
        {
            vendor.Events.AddRange(events.Select(e => new VendorEvent(e, "acme", $"polled {e}")));
        }
    }

    private static async Task<HttpStatusCode> PostAsync(Host host, Guid line, byte[] key, string eventId) =>
        (await host.Http.SendAsync(Levee.Testing.LeveeStandardWebhook.Delivery($"/webhooks/projects/{line:D}", key,
            System.Text.Json.JsonSerializer.Serialize(new HookBody("acme", null, $"posted {eventId}"), System.Text.Json.JsonSerializerOptions.Web), eventId), Ct)).StatusCode;

    private static async Task<string> SettledAsync(Database db, string eventId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var state = (string)(await OwnerAsync(db.Owner,
                $"select coalesce(max(case when state <> 'pending' then state || coalesce('|' || code, '') end), '') from levee_inbound where event_key = '{eventId}'"))!;
            if (state != "" || DateTime.UtcNow > deadline)
            {
                return state;
            }
            await Task.Delay(100, Ct);
        }
    }

    /// <summary>The source's deliveries, each its key and the way it came in, oldest first.</summary>
    private static async Task<string> ReceiptsAsync(Database db, string source = "projects") =>
        (string)(await OwnerAsync(db.Owner,
            $"select coalesce(string_agg(event_key || ':' || via, ',' order by received_at, event_key), '') from levee_inbound where source = '{source}'"))!;

    /// <summary>What the hooks wrote, each its scope, source and event.</summary>
    private static async Task<string> HooksAsync(Database db) =>
        (string)(await AcrossAsync(db, "select coalesce(string_agg(scope || ':' || source || ':' || event_id || ':' || body, ',' order by event_id), '') from hooks"))!;

    private static async Task<string> CursorsAsync(Database db, string source = "projects") =>
        (string)(await OwnerAsync(db.Owner,
            $"select coalesce(string_agg(coalesce(cursor, '-') || '|' || failures || '|' || case when claim is not null then 'True' else 'False' end || '|' || case when next_at > clock_timestamp() then 'True' else '' end, ',' order by namespace), '') from levee_inbound_cursor where source = '{source}'"))!;

    [Fact]
    public async Task A_webhooks_delivery_the_poll_finds_again_is_one_delivery_processed_once()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, key) = await LineAsync(host);
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, line, key, "w1"));
        Assert.Equal("processed", await SettledAsync(db, "w1"));
        Vendor(line, "w1", "w2");

        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        Assert.Equal("processed", await SettledAsync(db, "w2"));
        Assert.Equal("w1:webhook,w2:poll", await ReceiptsAsync(db));
        Assert.Equal("acme:projects:w1:posted w1,acme:projects:w2:polled w2", await HooksAsync(db));
        Assert.Equal("2|0|False|", await CursorsAsync(db));
    }

    [Fact]
    public async Task A_polled_delivery_the_webhook_brings_again_is_answered_as_its_duplicate_and_processed_once()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, key) = await LineAsync(host);
        Vendor(line, "p1");

        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Equal("processed", await SettledAsync(db, "p1"));

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, line, key, "p1"));
        Assert.Equal("p1:poll", await ReceiptsAsync(db));
        Assert.Equal("acme:projects:p1:polled p1", await HooksAsync(db));
        // The vendor's read ran as the connection, in its scope.
        Assert.Equal(["acme"], FakeVendor.Of(line).Scopes);
    }

    [Fact]
    public async Task A_page_that_overlaps_what_was_kept_keeps_only_what_wasnt_and_moves_the_cursor_on()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        Vendor(line, "o1");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Equal("processed", await SettledAsync(db, "o1"));
        // The vendor's cursor lags: its next page repeats the last event.
        await AcrossAsync(db, "update levee_inbound_cursor set cursor = '0'");
        Vendor(line, "o2");

        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        Assert.Equal("processed", await SettledAsync(db, "o2"));
        Assert.Equal("o1:poll,o2:poll", await ReceiptsAsync(db));
        Assert.Equal("acme:projects:o1:polled o1,acme:projects:o2:polled o2", await HooksAsync(db));
        Assert.Equal("2|0|False|", await CursorsAsync(db));
    }

    [Fact]
    public async Task A_poll_whose_lease_another_took_while_it_read_keeps_nothing_and_leaves_the_cursor()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        Vendor(line, "l1");
        var vendor = FakeVendor.Of(line);
        vendor.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var polling = host.PollAsync(line);
        await vendor.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // Its lease passed and another poll took the connection.
        await OwnerAsync(db.Owner, "update levee_inbound_cursor set claim = gen_random_uuid()");
        vendor.Gate.SetResult();

        Assert.Equal(PollEnd.Lost, await polling);
        Assert.Equal("", await ReceiptsAsync(db));
        Assert.Equal("-|0|True|", await CursorsAsync(db));
    }

    [Fact]
    public async Task A_poll_past_its_lease_is_cancelled_keeps_nothing_and_releases_the_connection()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, lease: TimeSpan.FromSeconds(2));
        var (line, _) = await LineAsync(host);
        Vendor(line, "c1");
        var vendor = FakeVendor.Of(line);
        vendor.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.Equal(PollEnd.Lapsed, await host.PollAsync(line));
        Assert.Equal("", await ReceiptsAsync(db));
        Assert.Equal("-|0|False|", await CursorsAsync(db));

        vendor.Gate = null;
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Equal("c1:poll", await ReceiptsAsync(db));
    }

    [Fact]
    public async Task A_connection_reassigned_while_its_poll_reads_keeps_nothing_and_leaves_the_cursor()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        Vendor(line, "r1");
        var vendor = FakeVendor.Of(line);
        vendor.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var polling = host.PollAsync(line);
        await vendor.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await AcrossAsync(db, $"update project_lines set project = 'rocket' where id = '{line}'");
        vendor.Gate.SetResult();

        Assert.Equal(PollEnd.Lost, await polling);
        Assert.Equal("", await ReceiptsAsync(db));
        Assert.Equal("-|0|True|", await CursorsAsync(db));
    }

    [Fact]
    public async Task A_change_holding_the_root_as_the_page_is_kept_is_waited_for_and_the_page_isnt_kept_as_the_connection_it_no_longer_is()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        Vendor(line, "x1");
        var vendor = FakeVendor.Of(line);
        vendor.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var polling = host.PollAsync(line);
        await vendor.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // The change holds the row, uncommitted, as the page comes to be kept: unheld, the accept would read the row as it was.
        await using (var connection = new NpgsqlConnection(db.Owner))
        {
            await connection.OpenAsync(Ct);
            await using var change = await connection.BeginTransactionAsync(Ct);
            await using (var platform = new NpgsqlCommand("select set_config('levee.platform', 'on', true)", connection, change))
            {
                await platform.ExecuteNonQueryAsync(Ct);
            }
            await using (var update = new NpgsqlCommand($"update project_lines set project = 'rocket' where id = '{line}'", connection, change))
            {
                await update.ExecuteNonQueryAsync(Ct);
            }
            vendor.Gate.SetResult();
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while ((long)(await OwnerAsync(db.Owner, "select count(*) from pg_stat_activity where wait_event_type = 'Lock' and query like '%for share%'"))! == 0)
            {
                Assert.True(DateTime.UtcNow < deadline, "The accept never waited for the root.");
                await Task.Delay(50, Ct);
            }
            Assert.False(polling.IsCompleted);
            await change.CommitAsync(Ct);
        }

        Assert.Equal(PollEnd.Lost, await polling);
        Assert.Equal("", await ReceiptsAsync(db));
        Assert.Equal("-|0|True|", await CursorsAsync(db));
    }

    [Fact]
    public async Task A_page_that_fails_part_way_keeps_none_of_it_and_is_read_again_from_the_same_cursor()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var (line, _) = await LineAsync(host);
        Vendor(line, "f1", "boom", "f3");
        await OwnerAsync(db.Owner, """
            create function boom() returns trigger language plpgsql as $$
            begin
              if new.event_key = 'boom' then
                raise exception 'The disk filled.';
              end if;
              return new;
            end $$;
            create trigger boom before insert on levee_inbound for each row execute function boom();
            """);

        Assert.Equal(PollEnd.Failed, await host.PollAsync(line));
        Assert.Equal("", await ReceiptsAsync(db));
        Assert.Equal("-|0|False|", await CursorsAsync(db));

        await OwnerAsync(db.Owner, "drop trigger boom on levee_inbound");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Equal("f1:poll,boom:poll,f3:poll", await ReceiptsAsync(db));
        Assert.Equal("3|0|False|", await CursorsAsync(db));
    }

    [Fact]
    public async Task A_refused_poll_backs_its_connection_off_and_a_poll_after_reads_nothing_until_it_passes()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        Vendor(line, "b1");
        var vendor = FakeVendor.Of(line);
        vendor.Refuse = Error.Forbidden("vendor.refused", "The vendor refused the connection's key.");

        Assert.Equal(PollEnd.Refused, await host.PollAsync(line));
        Assert.Equal("-|1|False|True", await CursorsAsync(db));
        Assert.Equal(PollEnd.Held, await host.PollAsync(line));
        Assert.Equal(1, vendor.Reads);
        Assert.Empty(await host.Poller.DueAsync(host.Source, Ct));

        vendor.Refuse = null;
        await OwnerAsync(db.Owner, "update levee_inbound_cursor set next_at = clock_timestamp()");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Equal("1|0|False|", await CursorsAsync(db));
    }

    [Fact]
    public async Task A_connection_gone_or_left_out_by_where_is_no_longer_polled_and_its_cursor_is_swept()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (kept, _) = await LineAsync(host);
        var (disabled, _) = await LineAsync(host);
        var (deleted, _) = await LineAsync(host);
        foreach (var line in new[] { kept, disabled, deleted })
        {
            Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        }
        Assert.Equal(3L, await OwnerAsync(db.Owner, "select count(*) from levee_inbound_cursor"));

        Assert.True((await host.Dispatcher.SendAsync(new ChangeHookLine("project", disabled, "disable"), Setup, Ct)).IsSuccess);
        await AcrossAsync(db, $"delete from project_lines where id = '{deleted}'");

        Assert.Equal([kept], await host.Poller.DueAsync(host.Source, Ct));
        Assert.Equal($"public.project_lines/{kept:D}@scope:acme", (string)(await OwnerAsync(db.Owner, "select string_agg(namespace, ',') from levee_inbound_cursor"))!);
        Assert.Equal(PollEnd.Gone, await host.PollAsync(disabled));
        Assert.Equal(PollEnd.Gone, await host.PollAsync(deleted));
    }

    [Fact]
    public async Task A_root_with_no_webhook_key_is_polled_and_processed_while_its_webhook_answers_401()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, key) = await LineAsync(host, keyed: false);
        Vendor(line, "k1");

        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        Assert.Equal("processed", await SettledAsync(db, "k1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(host, line, key, "k2"));
        Assert.Equal("k1:poll", await ReceiptsAsync(db));
    }

    [Fact]
    public async Task A_polled_delivery_whose_root_where_leaves_out_by_its_processing_is_refused_as_its_binding_changed()
    {
        var db = await DatabaseAsync();
        Guid line;
        await using (var accepting = await StartAsync(db, works: false))
        {
            (line, _) = await LineAsync(accepting);
            Vendor(line, "d1");
            Assert.Equal(PollEnd.Accepted, await accepting.PollAsync(line));
            Assert.True((await accepting.Dispatcher.SendAsync(new ChangeHookLine("project", line, "disable"), Setup, Ct)).IsSuccess);
        }

        await using var host = await StartAsync(db);

        Assert.Equal($"refused|{LeveeErrors.InboundBindingChanged}", await SettledAsync(db, "d1"));
        Assert.Equal("", await HooksAsync(db));
    }

    [Fact]
    public async Task A_vendor_with_no_webhook_is_polled_on_its_schedule_and_processed_as_its_connection()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, keyless: true);
        var (line, _) = await LineAsync(host, project: "t1", keyed: false, kind: "mode");
        var vendor = FakeVendor.Of(line);
        lock (vendor.Events)
        {
            vendor.Events.Add(new VendorEvent("m1", "t1", "polled m1"));
        }

        Assert.Equal("processed", await SettledAsync(db, "m1"));
        Assert.Equal("t1:modes:m1:polled m1", await HooksAsync(db));
        Assert.Equal("m1:poll", await ReceiptsAsync(db, "modes"));
        Assert.Equal("t1", vendor.Scopes.First());
        // No webhook reaches it.
        Assert.Contains("is mapped as a webhook, but its source takes none",
            Assert.Throws<InvalidOperationException>(() => host.App.MapLeveeWebhook<PolledModeHooks>("/webhooks/modes/{connection}")).Message, StringComparison.Ordinal);
    }
}
