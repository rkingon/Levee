using System.Net;
using System.Security.Cryptography;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Inbound;
using Levee.Oxbow;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Levee.Http;
using Npgsql;
using Oxbow;

namespace Levee.IntegrationTests;

/// <summary>
/// A vendor's connections polled into the inbox its webhook feeds, as the app's role: the lease taken in a short transaction,
/// the vendor read in none, and the page kept with its cursor in one transaction that holds the root, or nothing kept.
/// </summary>
public sealed class InboundPollTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SystemPrincipal Setup = new("setup");

    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("levee-inbound-poll-keys");

    private readonly Logs _logs = new();

    public void Dispose() => _keys.Delete(recursive: true);

    private sealed record Database(string Owner, string App, string Jobs);

    private sealed record Host(WebApplication App, HttpClient Http, Dispatcher Dispatcher, InboundPoller Poller, InboundSource Source) : IAsyncDisposable
    {
        /// <summary>The meter's wire, faked in this Host where the test asked for it.</summary>
        public Levee.Testing.VendorWire? Wire { get; init; }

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

    /// <summary>An installation <paramref name="release"/> made, as its own CLI printed it, its tables isolated as it isolated them, granted as it granted.</summary>
    private async Task<Database> InstalledAsync(string release)
    {
        var name = $"inbound_poll_{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"create database {name}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", release);
        // A release before 0.12.0 makes no partition's read-only table: its kept lines are a partition's own.
        var roots = Bare.Of(InboundRootsDb.Sql.Replace(LeveeSchema.PartitionReadOnly("kept_lines", "tenant"), LeveeSchema.PartitionIsolation("kept_lines", "tenant"),
            StringComparison.Ordinal));
        await OwnerAsync(owner, $"""
            {await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct)}
            {roots}
            {PostgresFixture.Held<InboundRootsDb>()}
            {await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct)}
            """);
        return new(owner, new NpgsqlConnectionStringBuilder(postgres.App) { Database = name }.ConnectionString,
            new NpgsqlConnectionStringBuilder(postgres.Jobs) { Database = name }.ConnectionString);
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
    /// <param name="wire">A vendor's wire faked in the Host, as a pipeline fixture fakes one: its polls are the test's to drive.</param>
    /// <param name="background">With the wire, polled on the schedule after all.</param>
    /// <param name="proxy">The Host's way to Postgres, to be cut as a node that dies is; its connections named <c>poll-{name}</c>.</param>
    /// <param name="poll">How seldom Oxbow polls the queue, so a job reaches its worker sooner only by its queue's wake.</param>
    private async Task<Host> StartAsync(Database db, bool works = true, bool keyless = false, TimeSpan? lease = null, bool wire = false, bool background = false,
        PostgresCut? proxy = null, string name = "node", TimeSpan? poll = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.AddProvider(_logs);
        builder.Configuration["Sample:BannedWords"] = "none";
        var appDb = new NpgsqlConnectionStringBuilder(proxy?.Through(db.App) ?? db.App) { ApplicationName = $"poll-{name}" }.ConnectionString;
        var jobsDb = new NpgsqlConnectionStringBuilder(proxy?.Through(db.Jobs) ?? db.Jobs) { ApplicationName = $"poll-{name}-jobs" }.ConnectionString;
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(appDb));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddDbContext<InboundRootsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<InboundRootsDb>();
        builder.Services.RemoveAll<Microsoft.Extensions.Options.IValidateOptions<VersionedOperations>>();
        builder.Services.AddDataProtection().PersistKeysToFileSystem(_keys).SetApplicationName("levee-inbound-poll-tests");
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(jobsDb), o =>
            {
                if (works)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 4 };
                }
                o.FetchPollInterval = poll ?? o.FetchPollInterval;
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
                o.PolledBy<ModePoll>(TimeSpan.FromSeconds(1));
                o.PollLease = lease ?? o.PollLease;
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
        Levee.Testing.VendorWire? faked = null;
        if (wire)
        {
            builder.Services.AddLeveeProvider<MeterApi>(http => http.BaseAddress = new Uri("https://meter.test/"));
            faked = Levee.Testing.VendorWireServiceCollectionExtensions.AddLeveeVendorWire(builder.Services, "meter");
            if (background)
            {
                faked.PollsInBackground();
            }
        }
        var app = builder.Build();
        if (!keyless)
        {
            app.MapLeveeWebhook<ProjectHooks>("/webhooks/projects/{connection}");
        }
        await app.StartAsync(Ct);
        return new(app, app.GetTestClient(), app.Services.GetRequiredService<Dispatcher>(), app.Services.GetRequiredService<InboundPoller>(),
            app.Services.GetServices<InboundSource>().Single()) { Wire = faked };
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

    private static void Vendor(Guid line, params string[] events) => VendorIn(line, "acme", events);

    private static void VendorIn(Guid line, string project, params string[] events)
    {
        var vendor = FakeVendor.Of(line);
        lock (vendor.Events)
        {
            vendor.Events.AddRange(events.Select(e => new VendorEvent(e, project, $"polled {e}")));
        }
    }

    private static async Task<HttpStatusCode> PostAsync(Host host, Guid line, byte[] key, string eventId, string? body = null) =>
        (await host.Http.SendAsync(Levee.Testing.LeveeStandardWebhook.Delivery($"/webhooks/projects/{line:D}", key,
            body ?? System.Text.Json.JsonSerializer.Serialize(new HookBody("acme", null, $"posted {eventId}"), System.Text.Json.JsonSerializerOptions.Web), eventId), Ct)).StatusCode;

    /// <summary>A delivery's reason and how many times a later copy took its place.</summary>
    private static async Task<string> RejectionAsync(Database db, string eventId) =>
        (string)(await OwnerAsync(db.Owner, $"select coalesce(reason, '-') || '|' || reopened from levee_inbound where event_key = '{eventId}'"))!;

    private static async Task<string> SettledAsync(Database db, string eventId, int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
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

    /// <summary>
    /// The app's mapping, not the vendor, kept the first copy from reading (snake_case against a camelCase record): it's said
    /// loudly, and the poll's copy of the same event, which Levee wrote from the record, takes its place and is processed.
    /// </summary>
    [Fact]
    public async Task A_delivery_whose_record_didnt_read_is_logged_and_a_later_copy_is_processed_in_its_place()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, key) = await LineAsync(host);

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, line, key, "r1", """{"project":"acme","message_text":"posted r1"}"""));
        Assert.Equal("rejected|inbound.unreadable", await SettledAsync(db, "r1"));
        Assert.Contains(_logs.Entries, e => e.Message.StartsWith("projects's delivery r1 didn't read as HookBody: it lacks", StringComparison.Ordinal)
            && e.Message.Contains("text", StringComparison.Ordinal) && e.Message.Contains("o.Naming", StringComparison.Ordinal)
            && e.Message.Contains("a member the vendor may leave out takes a default in the record (string? Phone = null)", StringComparison.Ordinal));
        Vendor(line, "r1");

        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        Assert.Equal("processed", await SettledAsync(db, "r1"));
        Assert.Equal("r1:poll", await ReceiptsAsync(db));
        Assert.Equal("acme:projects:r1:polled r1", await HooksAsync(db));
        Assert.Equal("-|1", await RejectionAsync(db, "r1"));
        Assert.Contains(_logs.Entries, e => e.Message == "projects's delivery r1, rejected as unreadable, came again: the copy takes its place and is processed");
        var seen = await host.Dispatcher.SendAsync(new ListProjectDeliveries(DateTimeOffset.UtcNow.AddHours(-1)), Setup, Ct);
        Assert.Equal(1, Assert.Single(seen.Value, d => d.EventId == "r1").Reopened);
    }

    /// <summary>
    /// An inbox from a 0.9.0 trial, polled but without the count of copies that took a rejected delivery's place: the Host
    /// doesn't start until it's upgraded, which keeps what was there, and then a later copy is processed in its place.
    /// </summary>
    [Fact]
    public async Task An_inbox_from_before_its_reopen_starts_only_once_upgraded_and_keeps_its_deliveries()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, """
            alter table levee_inbound drop column reopened;
            insert into levee_inbound (id, source, namespace, key_kind, event_key, connection, subject, bound_scope, state, max_attempts)
              values (gen_random_uuid(), 'projects', 'ns-old', 'vendor', 'k-old', 'c1', 'connection/c1', 'acme', 'processed', 3);
            """);

        var refused = await Record.ExceptionAsync(() => StartAsync(db));
        await OwnerAsync(db.Owner, $"{PostgresFixture.SchemaUpgrade}\n{PostgresFixture.Modules}\n{PostgresFixture.Grants}");
        await using var host = await StartAsync(db);

        Assert.Contains("public's inbox is from before 0.9.0", refused?.Message, StringComparison.Ordinal);
        Assert.Equal("processed|0", (string?)await OwnerAsync(db.Owner, "select state || '|' || reopened from levee_inbound where event_key = 'k-old'"));
        var (line, key) = await LineAsync(host);
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, line, key, "o1", """{"project":"acme"}"""));
        Assert.Equal("rejected|inbound.unreadable", await SettledAsync(db, "o1"));
        Vendor(line, "o1");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Equal("processed", await SettledAsync(db, "o1"));
    }

    /// <summary>A copy that still doesn't read is rejected again and said again; what's said and kept in the clear quotes no value of it.</summary>
    [Fact]
    public async Task A_later_copy_that_still_doesnt_read_is_rejected_again_and_nothing_said_of_it_carries_its_values()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, key) = await LineAsync(host);
        const string Unread = """{"project":"acme","account":null,"text":4242424}""";

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, line, key, "u1", Unread));
        Assert.Equal("rejected|inbound.unreadable", await SettledAsync(db, "u1"));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, line, key, "u1", Unread));
        await StepHosts.EventuallyAsync(async () => (await RejectionAsync(db, "u1")).EndsWith("|1", StringComparison.Ordinal)
            && await SettledAsync(db, "u1") == "rejected|inbound.unreadable"
            && _logs.Entries.Count(e => e.Message.StartsWith("projects's delivery u1 didn't read", StringComparison.Ordinal)) == 2);

        Assert.Equal("The delivery didn't read as HookBody: its text didn't read as String.|1", await RejectionAsync(db, "u1"));
        // The value whole, as a word: the hex of an id beside it in a log can hold its digits.
        Assert.DoesNotContain(_logs.Entries, e => System.Text.RegularExpressions.Regex.IsMatch(e.Message, @"\b4242424\b"));
        Assert.Equal("", await HooksAsync(db));
    }

    /// <summary>Only a delivery whose record didn't read is taken over: one processed, refused or failed ran its hook, so a copy is its duplicate.</summary>
    [Theory]
    [InlineData("processed")]
    [InlineData("refused")]
    [InlineData("failed")]
    public async Task A_later_copy_of_a_delivery_that_ended_any_other_way_is_its_duplicate(string ended)
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, key) = await LineAsync(host);
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, line, key, "d1"));
        Assert.Equal("processed", await SettledAsync(db, "d1"));
        await OwnerAsync(db.Owner, $"update levee_inbound set state = '{ended}' where event_key = 'd1'");
        Vendor(line, "d1");

        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        Assert.StartsWith(ended, await SettledAsync(db, "d1"), StringComparison.Ordinal);
        Assert.Equal("d1:webhook", await ReceiptsAsync(db));
        Assert.EndsWith("|0", await RejectionAsync(db, "d1"), StringComparison.Ordinal);
        Assert.Equal("acme:projects:d1:posted d1", await HooksAsync(db));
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
        // The other poll's claim: a lost poll releases only its own.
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
        Assert.Equal("-|0|False|", await CursorsAsync(db));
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
        Assert.Equal("-|0|False|", await CursorsAsync(db));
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

    /// <summary>
    /// A poll is held as a delivery's hook is: a Composition service it calls that sends as its own (the platform's setup, whom
    /// the policy lets turn any line off) is refused before that send runs.
    /// </summary>
    [Fact]
    public async Task A_poll_that_sends_as_another_caller_is_refused_before_that_send_runs()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host);
        Vendor(line, "s1");
        FakeVendor.Of(line).DisablesAsSetup = true;

        Assert.Equal(PollEnd.Failed, await host.PollAsync(line));

        Assert.Equal("True", (await AcrossAsync(db, $"select enabled from project_lines where id = '{line}'"))!.ToString());
        Assert.Equal("", await ReceiptsAsync(db));
        Assert.Contains(_logs.Entries, e => e.Exception?.Message.StartsWith(
            "HookPoll.PollAsync, run for a vendor's delivery, sent probe.hook_line as a SystemPrincipal", StringComparison.Ordinal) == true);
    }

    /// <summary>
    /// Its queue polled once a minute and the fan-out driven here, never by a job: the connection's poll, and then its delivery,
    /// run within moments only because each job's insert wakes the queue.
    /// </summary>
    [Fact]
    public async Task A_fan_outs_poll_job_starts_as_the_fan_out_commits_not_at_the_queues_next_poll()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, poll: TimeSpan.FromMinutes(1));
        var (line, _) = await LineAsync(host);
        Vendor(line, "prompt1");
        // Past the producer's first fetch and the fan-out the start runs, either of which would find a job by itself.
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);

        Assert.Equal([line], (await host.Poller.DueAsync(host.Source, Ct)).Select(t => t.Key));
        var due = DateTime.UtcNow;

        Assert.Equal("processed", await SettledAsync(db, "prompt1", seconds: 20));
        TestContext.Current.TestOutputHelper?.WriteLine($"fan-out to processed: {(DateTime.UtcNow - due).TotalMilliseconds:F0} ms");
    }

    /// <summary>
    /// Two fan-outs of a source may overlap: one that listed before a connection was made sweeps nothing of the cursor a later
    /// one's poll made since.
    /// </summary>
    [Fact]
    public async Task A_fan_out_that_listed_before_a_connection_was_made_leaves_the_cursor_its_poll_made_since()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var listed = await host.Poller.ListAsync(host.Source, Ct);
        var (line, _) = await LineAsync(host);
        Vendor(line, "r1");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        Assert.Empty(await host.Poller.DueAsync(host.Source, listed, Ct));

        Assert.Equal("1|0|False|", await CursorsAsync(db));
    }

    [Fact]
    public async Task A_connection_gone_is_no_longer_polled_and_its_cursor_is_swept()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (kept, _) = await LineAsync(host);
        var (deleted, _) = await LineAsync(host);
        foreach (var line in new[] { kept, deleted })
        {
            Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        }

        await AcrossAsync(db, $"delete from project_lines where id = '{deleted}'");

        Assert.Equal([kept], (await host.Poller.DueAsync(host.Source, Ct)).Select(t => t.Key));
        Assert.Equal($"public.project_lines/{kept:D}@scope:acme", (string)(await OwnerAsync(db.Owner, "select string_agg(namespace, ',') from levee_inbound_cursor"))!);
        Assert.Equal(PollEnd.Gone, await host.PollAsync(deleted));
    }

    [Fact]
    public async Task A_connection_where_leaves_out_isnt_polled_and_keeps_its_cursor_to_resume_from_when_it_returns()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var (line, _) = await LineAsync(host);
        Vendor(line, "f1");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        Assert.True((await host.Dispatcher.SendAsync(new ChangeHookLine("project", line, "disable"), Setup, Ct)).IsSuccess);
        Assert.Empty(await host.Poller.DueAsync(host.Source, Ct));
        Assert.Equal(PollEnd.Gone, await host.PollAsync(line));
        Assert.Equal("1|0|False|", await CursorsAsync(db));

        Assert.True((await host.Dispatcher.SendAsync(new ChangeHookLine("project", line, "enable"), Setup, Ct)).IsSuccess);
        Vendor(line, "f2");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        Assert.Equal("f1:poll,f2:poll", await ReceiptsAsync(db));
        Assert.Equal("2|0|False|", await CursorsAsync(db));
    }

    [Fact]
    public async Task A_cursor_kept_before_cursors_were_bound_is_resumed_from_for_a_root_with_no_grant()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var (line, _) = await LineAsync(host);
        Vendor(line, "u1");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        // As 0.21.0 left it: bound to nothing.
        await OwnerAsync(db.Owner, "update levee_inbound_cursor set bound = null");

        Vendor(line, "u2");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));

        Assert.Equal("u1:poll,u2:poll", await ReceiptsAsync(db));
        Assert.Equal("{}", (string)(await OwnerAsync(db.Owner, "select bound::text from levee_inbound_cursor"))!);
    }

    [Fact]
    public async Task A_fan_out_from_before_bound_cursors_sweeps_none_a_Host_of_this_release_bound()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var (bound, _) = await LineAsync(host);
        var (unbound, _) = await LineAsync(host);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(bound));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(unbound));
        await OwnerAsync(db.Owner, $"update levee_inbound_cursor set bound = null where connection = '{unbound}'");
        foreach (var line in new[] { bound, unbound })
        {
            Assert.True((await host.Dispatcher.SendAsync(new ChangeHookLine("project", line, "disable"), Setup, Ct)).IsSuccess);
        }
        var dead = (string)(await OwnerAsync(db.Owner,
            "select string_agg(format('(%L, %L)', namespace, xmin::text), ', ') from levee_inbound_cursor"))!;

        await using (var connection = new NpgsqlConnection(db.App))
        {
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            await using var setup = new NpgsqlCommand("select set_config('levee.inbound', 'levee', true), set_config('levee.platform', 'on', true)", connection, transaction);
            await setup.ExecuteNonQueryAsync(Ct);
            // As a Host of 0.21.0 sweeps: every cursor its listing didn't name.
            await using var due = new NpgsqlCommand($"""
                select count(*) from levee_inbound_poll_due('oxbow_job'::regclass, 'projects', 'default', array[]::text[], array[]::text[], array[]::text[], array[]::text[],
                  (select array_agg(d.n) from (values {dead}) d(n, v)), (select array_agg(''::text) from (values {dead}) d(n, v)),
                  (select array_agg(d.v) from (values {dead}) d(n, v)), interval '1 minute')
                """, connection, transaction);
            await due.ExecuteScalarAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(bound.ToString("D"), (string)(await OwnerAsync(db.Owner, "select string_agg(connection, ',') from levee_inbound_cursor"))!);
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
        Assert.Equal("t1:live", vendor.Scopes.First());
        // No webhook reaches it.
        Assert.Contains("is mapped as a webhook, but its source takes none",
            Assert.Throws<InvalidOperationException>(() => host.App.MapLeveeWebhook<PolledModeHooks>("/webhooks/modes/{connection}")).Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A node that dies mid-fan-out leaves its job running until Oxbow rescues it, an hour by default: the next node's fan-outs,
    /// one each <c>every</c>, aren't held back by it, and the source is polled on.
    /// </summary>
    [Fact]
    public async Task A_fan_out_left_running_by_a_node_that_died_holds_back_no_later_one()
    {
        var db = await DatabaseAsync();
        await using var proxy = PostgresCut.To(db.App);
        var a = await StartAsync(db, keyless: true, proxy: proxy, name: "a");

        // A dies mid-fan-out: held waiting on the cursors, then cut from its database, its fan-out's job left running.
        await using (var holding = new NpgsqlConnection(db.Owner))
        {
            await holding.OpenAsync(Ct);
            await using var transaction = await holding.BeginTransactionAsync(Ct);
            await using (var hold = new NpgsqlCommand("lock table levee_inbound_cursor in share mode", holding, transaction))
            {
                await hold.ExecuteNonQueryAsync(Ct);
            }
            await StepHosts.EventuallyAsync(async () => await OwnerAsync(db.Owner, """
                select true from pg_locks l join pg_stat_activity s using (pid) where not l.granted and s.application_name = 'poll-a'
                """) is true);
            proxy.Cut();
        }
        var stopping = a.DisposeAsync();
        var fanOut = (long)(await OwnerAsync(db.Owner, "select id from oxbow_job where kind = 'levee_inbound_poll' and state = 'running'"))!;

        await using var b = await StartAsync(db, keyless: true, name: "b");
        var (line, _) = await LineAsync(b, project: "t1", keyed: false, kind: "mode");
        VendorIn(line, "t1", "f1");

        Assert.Equal("processed", await SettledAsync(db, "f1", seconds: 90));
        Assert.Equal("running", await OwnerAsync(db.Owner, $"select state::text from oxbow_job where id = {fanOut}"));
        await stopping;
    }

    /// <summary>
    /// A node that dies mid-poll leaves its connection's poll job running until Oxbow rescues it: once its lease lapses, the
    /// connection is polled again, and never by two at once before.
    /// </summary>
    [Fact]
    public async Task A_connections_poll_left_running_by_a_node_that_died_holds_back_its_next_once_its_lease_lapses()
    {
        var db = await DatabaseAsync();
        await using var proxy = PostgresCut.To(db.App);
        // Long enough that A, its read cancelled at four fifths of it, is cut while it still reads on a loaded machine.
        var lease = TimeSpan.FromSeconds(10);
        var a = await StartAsync(db, keyless: true, lease: lease, proxy: proxy, name: "a");
        var (line, _) = await LineAsync(a, project: "t1", keyed: false, kind: "mode");
        var vendor = FakeVendor.Of(line);
        vendor.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        VendorIn(line, "t1", "c1");

        // A dies mid-poll, reading the vendor under its lease: its job left running, its lease live until it lapses.
        await vendor.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        vendor.Gate = null;
        proxy.Cut();
        var stopping = a.DisposeAsync();
        var poll = (long)(await OwnerAsync(db.Owner, "select id from oxbow_job where kind = 'levee_inbound_poll_connection' and state = 'running'"))!;
        var leased = await OwnerAsync(db.Owner, "select claimed_until from levee_inbound_cursor where claim is not null");
        Assert.NotNull(leased);
        Assert.Equal("", await ReceiptsAsync(db, "modes"));

        await using var b = await StartAsync(db, keyless: true, lease: lease, name: "b");

        Assert.Equal("processed", await SettledAsync(db, "c1", seconds: 90));
        Assert.Equal("running", await OwnerAsync(db.Owner, $"select state::text from oxbow_job where id = {poll}"));
        // Never while A's lease was live: the poll that read it again was made only once the lease lapsed.
        Assert.Equal(true, await OwnerAsync(db.Owner, $"""
            select min(created_at) >= '{(DateTime)leased:O}'::timestamptz from oxbow_job where kind = 'levee_inbound_poll_connection' and id <> {poll}
            """));
        await stopping;
    }

    /// <summary>
    /// 0.10.0's fan-out held a connection back behind a poll its node left running: a Host that polls doesn't start on it, and
    /// once the owner upgrades and grants, the roles 0.10.0 made poll it.
    /// </summary>
    [Fact]
    public async Task A_polled_host_starts_on_a_0_10_0_inbox_only_once_upgraded_and_polls_as_the_roles_0_10_0_made()
    {
        var db = await InstalledAsync("0.10.0");

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(db, keyless: true));
        Assert.Contains("is from before 0.11.0, which polls a connection again once a poll a node left running holds its lease no longer", refused.Message,
            StringComparison.Ordinal);

        await OwnerAsync(db.Owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(db.Owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        await using var host = await StartAsync(db, keyless: true);
        var (line, _) = await LineAsync(host, project: "t1", keyed: false, kind: "mode");
        VendorIn(line, "t1", "u1");

        Assert.Equal("processed", await SettledAsync(db, "u1"));
    }

    /// <summary>
    /// A 0.11.0 inbox: a Host of 0.12.0 starts on it only once it's upgraded; a poll a 0.11.0 Host claimed before the upgrade keeps
    /// its page through 0.11.0's own signatures after it, as the connection's cursor whole, beside a child's of its own.
    /// </summary>
    [Fact]
    public async Task A_polled_host_starts_on_a_0_11_0_inbox_only_once_upgraded_and_a_poll_claimed_before_keeps_its_page_after()
    {
        var db = await InstalledAsync("0.11.0");
        var ns = $"public.mode_lines/{Guid.CreateVersion7():D}@scope:t1";
        async Task<string?> AsRuntimeAsync(string sql, params object[] parameters)
        {
            await using var connection = new NpgsqlConnection(db.App);
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            await using (var mark = new NpgsqlCommand("select set_config('levee.inbound', 'levee', true), set_config('levee.platform', 'on', true)", connection, transaction))
            {
                await mark.ExecuteNonQueryAsync(Ct);
            }
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            foreach (var p in parameters)
            {
                command.Parameters.Add(new NpgsqlParameter { Value = p });
            }
            var value = (await command.ExecuteScalarAsync(Ct))?.ToString();
            await transaction.CommitAsync(Ct);
            return value;
        }
        var claimed = await AsRuntimeAsync("select (levee_inbound_poll_claim('modes', $1, 'c1', interval '5 minutes') ->> 'claim')", ns);

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(db, keyless: true));
        Assert.Contains("is from before 0.12.0, which keeps a cursor per child of a connection", refused.Message, StringComparison.Ordinal);

        await OwnerAsync(db.Owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(db.Owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        var child = await AsRuntimeAsync("select (levee_inbound_poll_claim('modes', $1, 'n1', 'c1', interval '5 minutes') ->> 'claim')", ns);
        var kept = await AsRuntimeAsync("""
            select levee_inbound_poll_accept('public.oxbow_job'::regclass, 'modes', $1, $2::uuid, null, 'next', '[]'::jsonb, 'c1', 'connection/c1', 't1', null, null,
              'default', 5) ->> 'held'
            """, ns, claimed!);

        Assert.Equal("true", kept);
        Assert.NotNull(child);
        Assert.Equal("|next|f,n1|-|t", (string?)await OwnerAsync(db.Owner,
            "select string_agg(child || '|' || coalesce(cursor, '-') || '|' || (claim is not null)::text::char, ',' order by child) from levee_inbound_cursor"));
        await using var host = await StartAsync(db, keyless: true);
        var (line, _) = await LineAsync(host, project: "t1", keyed: false, kind: "mode");
        VendorIn(line, "t1", "u1");

        Assert.Equal("processed", await SettledAsync(db, "u1"));
    }

    /// <summary>
    /// A partition's connection polled: read in a scope of its partition, kept bound to the partition under the namespace its
    /// owner's scope always named, each event processed in the subscope it names; a read or a write in another partition refused.
    /// </summary>
    [Fact]
    public async Task A_partitions_connection_is_polled_and_processed_in_any_scope_of_its_partition_and_no_other()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false, keyless: true);
        var (line, _) = await LineAsync(host, project: "t1", keyed: false, kind: "mode");
        var (astray, _) = await LineAsync(host, project: "t1", keyed: false, kind: "mode");
        VendorIn(line, "t1:test", "p1");
        VendorIn(line, "t2:live", "p2");
        FakeVendor.Of(astray).ReadIn = "t2:live";

        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line));
        Assert.Equal(PollEnd.Refused, await host.PollAsync(astray));

        Assert.Equal("t1:live", Assert.Single(FakeVendor.Of(line).Scopes));
        Assert.Equal(0, FakeVendor.Of(astray).Reads);
        Assert.Equal($"t1|{line:D}@scope:t1", (string?)await OwnerAsync(db.Owner,
            "select string_agg(distinct bound_partition || '|' || split_part(namespace, '/', 2), ',') from levee_inbound where source = 'modes' and bound_scope is null"));
        await using var working = await StartAsync(db, keyless: true);
        Assert.Equal("processed", await SettledAsync(db, "p1"));
        Assert.Equal($"refused|{LeveeErrors.ScopeViolation}", await SettledAsync(db, "p2"));
        Assert.Equal("t1:test:modes:p1:polled p1", await HooksAsync(db));
    }

    /// <summary>
    /// A Host with a faked vendor's wire, as a pipeline fixture's is, polls nothing on its schedule (a poll would take the answers
    /// other tests queued): not its fan-out, not a connection's poll already queued. The test drives each poll through the wire.
    /// </summary>
    [Fact]
    public async Task A_host_with_a_faked_wire_polls_only_when_a_test_drives_it()
    {
        var db = await DatabaseAsync();
        await using (var seeding = await StartAsync(db, works: false, keyless: true))
        {
            var (queued, _) = await LineAsync(seeding, project: "t1", keyed: false, kind: "mode");
            await OwnerAsync(db.Owner, $"""
                select set_config('levee.platform', 'on', true);
                insert into oxbow_job (kind, args, queue, max_attempts) values ('levee_inbound_poll_connection', jsonb_build_object('source', 'modes', 'connection', '{queued}'), 'default', 1)
                """);
            VendorIn(queued, "t1", "q1");
        }
        await using var host = await StartAsync(db, keyless: true, wire: true);
        var (line, _) = await LineAsync(host, project: "t1", keyed: false, kind: "mode");
        VendorIn(line, "t1", "w1");

        await StepHosts.EventuallyAsync(async () => (long)(await OwnerAsync(db.Owner, "select count(*) from oxbow_job where kind = 'levee_inbound_poll_connection' and state = 'completed'"))! >= 1);
        await Task.Delay(2500, Ct);

        Assert.DoesNotContain(host.App.Services.GetRequiredService<IOptions<OxbowOptions>>().Value.PeriodicJobs, j => (j.Name ?? "").StartsWith("levee_inbound_poll:", StringComparison.Ordinal));
        Assert.Equal("", await ReceiptsAsync(db, "modes"));
        Assert.Equal(Levee.Testing.InboundPollEnd.Kept, await host.Wire!.PollAsync("modes", line, Ct));
        Assert.Equal("processed", await SettledAsync(db, "w1"));
        Assert.Contains("No source named projects is polled in this Host; those that are: modes.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => host.Wire.PollAsync("projects", line, Ct))).Message, StringComparison.Ordinal);
    }

    /// <summary>Told during composition, a Host with a faked wire polls on its schedule after all.</summary>
    [Fact]
    public async Task A_host_whose_wire_polls_in_the_background_polls_on_its_schedule()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, keyless: true, wire: true, background: true);
        var (line, _) = await LineAsync(host, project: "t1", keyed: false, kind: "mode");
        VendorIn(line, "t1", "b1");

        Assert.Equal("processed", await SettledAsync(db, "b1"));
    }

    /// <summary>
    /// A connection whose root the app keeps past its partition's ending, ended after its poll was due: the poll reads nothing
    /// from the vendor and keeps nothing, and a delivery its webhook brings after is answered as kept, nothing kept.
    /// </summary>
    [Fact]
    public async Task A_connection_whose_partition_ended_after_its_poll_was_due_reads_and_keeps_nothing_and_its_webhook_keeps_nothing()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var project = $"solo{Guid.NewGuid():N}";
        var (line, key) = await LineAsync(host, project: project);
        VendorIn(line, project, "e1");
        Assert.Contains(line, (await host.Poller.DueAsync(host.Source, Ct)).Select(t => t.Key));
        await OwnerAsync(db.Owner, LeveeSchema.KeepAfterEnding("project_lines", "The app keeps its connections for the vendor's own records.", KeptFor.Days(30)));

        await using (var connection = new NpgsqlConnection(db.App))
        {
            await connection.OpenAsync(Ct);
            await using var ending = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Ct);
            await using var command = new NpgsqlCommand($"""
                select set_config('levee.scope', '{project}', true), set_config('levee.subject', 'ada', true), set_config('levee.ends', 'on', true),
                  levee_partition_fence('{project}', 'exclusive');
                select o_refused from levee_partition_end();
                select count(*) from levee_partition_end_finish();
                """, connection, ending);
            await command.ExecuteNonQueryAsync(Ct);
            await ending.CommitAsync(Ct);
        }
        var polled = await host.PollAsync(line);
        var posted = await PostAsync(host, line, key, "w1");

        Assert.Equal(PollEnd.Gone, polled);
        Assert.Equal(0, FakeVendor.Of(line).Reads);
        Assert.Equal(HttpStatusCode.OK, posted);
        Assert.Equal("", await ReceiptsAsync(db));
        Assert.Equal(0L, await OwnerAsync(db.Owner, "select count(*) from levee_inbound_cursor"));
    }
}
