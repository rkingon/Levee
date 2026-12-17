using System.Collections.Concurrent;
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
using Npgsql;
using Oxbow;

namespace Levee.IntegrationTests;

/// <summary>
/// A source's identity past one root and one cursor, as the app's role: a line polled per number under it, a source over two
/// tables whose Guids may match, and each sent text's status polled by its age, each kept in its connection's namespace.
/// </summary>
public sealed class InboundChildrenTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SystemPrincipal Setup = new("setup");

    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("levee-inbound-children-keys");

    public void Dispose() => _keys.Delete(recursive: true);

    private sealed record Database(string Owner, string App, string Jobs);

    private sealed record Host(WebApplication App, HttpClient Http, Dispatcher Dispatcher, InboundPoller Poller) : IAsyncDisposable
    {
        public InboundSource Source(string name) => App.Services.GetServices<InboundSource>().Single(s => s.Name == name);

        public Task<PollEnd> PollAsync(string source, Guid line, string? root = null, string? child = null, string? listed = null) =>
            Poller.PollAsync(Source(source), line, root, listed, child, Ct);

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await App.DisposeAsync();
        }
    }

    private async Task<Database> DatabaseAsync()
    {
        var name = $"inbound_children_{Guid.CreateVersion7():N}";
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

    /// <param name="sites">The two-root source with its sites' root; without, as a Host whose configuration hasn't it yet.</param>
    private async Task<Host> StartAsync(Database db, bool works = true, bool sites = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddDbContext<InboundRootsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<InboundRootsDb>();
        builder.Services.RemoveAll<Microsoft.Extensions.Options.IValidateOptions<VersionedOperations>>();
        builder.Services.AddDataProtection().PersistKeysToFileSystem(_keys).SetApplicationName("levee-inbound-children-tests");
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(db.Jobs), o =>
            {
                if (works)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 4 };
                }
            })
            .AddLeveeJobs().AddArgsEncryption(_ => { });
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        // Each poll is the test's own: the schedule's, or a job DueAsync queues, worked by this Host, would claim it first.
        builder.Services.AddSingleton(new InboundPollsHeld(() => true));
        builder.Services.AddSingleton<IAccessPolicy, HookLineAccess>();
        builder.Services.AddScoped<IHookLines, EfHookLines>();
        builder.Services.AddLeveeInbound<NumberHooks, HookBody>("lines", o =>
        {
            o.PollFrom<ProjectLine>(where: l => l.Enabled);
            o.PolledPer<ProjectLine, LineNumber>(n => n.Line, n => n.Number, where: n => n.Active);
            o.PolledBy<NumberPoll>(TimeSpan.FromHours(1));
        });
        builder.Services.AddLeveeInbound<KeptNumberHooks, HookBody>("kept", o =>
        {
            o.PollFrom<KeptLine>(where: l => l.Enabled);
            o.PolledPer<KeptLine, LineNumber>(n => n.Line, n => n.Number, where: n => n.Active);
            o.PolledBy<NumberPoll>(TimeSpan.FromHours(1));
        });
        builder.Services.AddLeveeInbound<MultiHooks, HookBody>("multi", o =>
        {
            o.ConnectFrom<ProjectLine, HookKey>("projects", [l => l.KeyA, l => l.KeyB], k => k.Secret, InboundKeyText.StandardWebhooks, where: l => l.Enabled);
            if (sites)
            {
                o.ConnectFrom<SiteLine, HookKey>("sites", [l => l.KeyA, l => l.KeyB], k => k.Secret, InboundKeyText.StandardWebhooks, where: l => l.Enabled);
            }
            o.PolledBy<MultiPoll>(TimeSpan.FromHours(1));
        });
        builder.Services.AddLeveeInbound<StatusHooks, HookBody>("statuses", o =>
        {
            o.PollFrom<ProjectLine>(where: l => l.Enabled);
            o.PolledPer<ProjectLine, SentText>(t => t.Line, t => t.VendorId, where: t => !t.Settled, age: t => t.SentAt);
            o.PolledBy<StatusPoll>(InboundCadence.ByAge((TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(1)), (TimeSpan.FromHours(6), TimeSpan.FromMinutes(15))));
        });
        builder.Services.AddLeveeInbound<ChannelHooks, HookBody>("channels", o =>
        {
            o.PollFrom<ProjectLine>(where: l => l.Enabled);
            o.PolledPer<ProjectLine, LineChannel>(c => c.Line, c => c.Name, where: c => c.Active);
            o.PolledBy<NumberPoll>(TimeSpan.FromHours(1));
        });
        builder.Services.AddLeveeInbound<AgedHooks, HookBody>("aged", o =>
        {
            o.PollFrom<ProjectLine>(where: l => l.Enabled);
            o.PolledPer<ProjectLine, AgedText>(t => t.Line, t => t.VendorId, age: t => t.SentAt);
            o.PolledBy<NumberPoll>(InboundCadence.ByAge((TimeSpan.FromHours(6), TimeSpan.FromMinutes(15))));
        });
        builder.Services.AddLeveeInbound<ThreadHooks, HookBody>("threads", o =>
        {
            o.PollFrom<ProjectLine>(where: l => l.Enabled);
            o.PolledPer<ProjectLine, LineThread>(t => t.Line, t => t.Name, where: t => t.Active);
            o.PolledBy<NumberPoll>(TimeSpan.FromHours(1));
        });
        builder.Services.AddLeveeInbound<LabelHooks, HookBody>("labels", o =>
        {
            o.PollFrom<ProjectLine>(where: l => l.Enabled);
            o.PolledPer<ProjectLine, LineLabel>(l => l.Line, l => l.Name, where: l => l.Active);
            o.PolledBy<NumberPoll>(TimeSpan.FromHours(1));
        });
        builder.Services.AddLeveeInbound<CodeHooks, HookBody>("codes", o =>
        {
            o.PollFrom<ProjectLine>(where: l => l.Enabled);
            o.PolledPer<ProjectLine, LineCode>(c => c.Line, c => c.Name, where: c => c.Active);
            o.PolledBy<NumberPoll>(TimeSpan.FromHours(1));
        });
        builder.Services.AddLeveeInbound<ExtensionHooks, HookBody>("extensions", o =>
        {
            o.PollFrom<ProjectLine>(where: l => l.Enabled);
            o.PolledPer<ProjectLine, LineExtension>(x => x.Line, x => x.Name);
            o.PolledBy<NumberPoll>(TimeSpan.FromHours(1));
        });
        builder.Services.AddLeveeInbound<WhereExtensionHooks, HookBody>("extensions-where", o =>
        {
            o.PollFrom<ProjectLine>(where: l => l.Enabled);
            o.PolledPer<ProjectLine, LineExtension>(x => x.Line, x => x.Name, where: x => x.Name != "");
            o.PolledBy<NumberPoll>(TimeSpan.FromHours(1));
        });
        builder.Services.AddLeveeInbound<VersionedNumberHooks, HookBody>("versioned", o =>
        {
            o.PollFrom<ProjectLine>(where: l => l.Enabled);
            o.PolledPer<ProjectLine, LineNumber>(n => n.Line, n => n.Number, where: n => n.Active && n.Version != 0);
            o.PolledBy<NumberPoll>(TimeSpan.FromHours(1));
        });
        builder.Services.AddLeveeInbound<InboxHooks, HookBody>("inbox", o =>
        {
            o.PollFrom<ProjectLine>(where: l => l.Enabled);
            o.PolledBy<InboxPoll>(TimeSpan.FromHours(1));
        });
        builder.Services.AddLeveeInbound<StartHooks, HookBody>("starts", o =>
        {
            o.PollFrom<ProjectLine>(where: l => l.Enabled);
            o.PolledBy<InboxPoll>(TimeSpan.FromHours(1));
        });
        var app = builder.Build();
        app.MapLeveeWebhook<MultiHooks>("/webhooks/multi/{connection}", "projects");
        if (sites)
        {
            app.MapLeveeWebhook<MultiHooks>("/webhooks/multi/sites/{connection}", "sites");
        }
        await app.StartAsync(Ct);
        return new(app, app.GetTestClient(), app.Services.GetRequiredService<Dispatcher>(), app.Services.GetRequiredService<InboundPoller>());
    }

    private static (string Text, byte[] Bytes) Key()
    {
        var bytes = RandomNumberGenerator.GetBytes(24);
        return ("whsec_" + Convert.ToBase64String(bytes), bytes);
    }

    private static async Task<byte[]> ConnectAsync(Host host, string kind, Guid line, string project = "acme")
    {
        var (text, bytes) = Key();
        Assert.True((await host.Dispatcher.SendAsync(new ChangeHookLine(kind, line, "connect", project, text), Setup, Ct)).IsSuccess);
        return bytes;
    }

    private static Task<object?> NumberAsync(Database db, Guid line, string number, string project = "acme", bool active = true) =>
        AcrossAsync(db, $"insert into line_numbers values (gen_random_uuid(), '{line}', '{project}', '{number}', {(active ? "true" : "false")})");

    private static async Task<HttpStatusCode> PostAsync(Host host, string route, byte[] key, string eventId, string text) =>
        (await host.Http.SendAsync(Levee.Testing.LeveeStandardWebhook.Delivery(route, key,
            System.Text.Json.JsonSerializer.Serialize(new HookBody("acme", null, text), System.Text.Json.JsonSerializerOptions.Web), eventId), Ct)).StatusCode;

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

    private static async Task<string> CursorsAsync(Database db, string source) =>
        (string)(await OwnerAsync(db.Owner,
            $"select coalesce(string_agg(split_part(namespace, '/', 2) || '#' || child || '=' || coalesce(cursor, '-'), ',' order by namespace, child), '') from levee_inbound_cursor where source = '{source}'"))!;

    private static async Task<string> HooksAsync(Database db) =>
        (string)(await AcrossAsync(db, "select coalesce(string_agg(source || ':' || event_id || ':' || body, ',' order by event_id), '') from hooks"))!;

    [Fact]
    public async Task A_line_is_polled_per_number_each_its_own_cursor_and_kept_in_the_lines_namespace()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await NumberAsync(db, line, "+15550001");
        await NumberAsync(db, line, "+15550002");
        // Each number's own feed names its events by a local id: qualified by the number, both are kept.
        NumberFeed.Of(line, "+15550001").Add("42");
        NumberFeed.Of(line, "+15550002").Add("42");

        var due = await host.Poller.DueAsync(host.Source("lines"), Ct);

        Assert.Equal(["+15550001", "+15550002"], due.Select(t => t.Child).Order());
        Assert.Equal(PollEnd.Gone, await host.PollAsync("lines", line));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("lines", line, child: "+15550001"));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("lines", line, child: "+15550002"));
        Assert.Equal("processed", await SettledAsync(db, "%2B15550001/42"));
        Assert.Equal("processed", await SettledAsync(db, "%2B15550002/42"));
        Assert.Equal($"{line:D}@scope:acme#+15550001=1,{line:D}@scope:acme#+15550002=1", await CursorsAsync(db, "lines"));
        Assert.Equal(1, (long)(await OwnerAsync(db.Owner, "select count(distinct namespace) from levee_inbound where source = 'lines'"))!);
    }

    /// <summary>A where reading the row's version (xmin, which a table's * leaves out) lists, polls by name and keeps a page.</summary>
    [Fact]
    public async Task A_where_reading_a_childs_version_lists_and_polls_it()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await NumberAsync(db, line, "+15550031");
        NumberFeed.Of(line, "+15550031").Add("1");

        var due = await host.Poller.DueAsync(host.Source("versioned"), Ct);

        Assert.Equal(["+15550031"], due.Select(t => t.Child));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("versioned", line, child: "+15550031"));
        Assert.Equal($"{line:D}@scope:acme#+15550031=1", await CursorsAsync(db, "versioned"));
    }

    [Fact]
    public async Task A_number_gone_or_left_out_is_no_longer_polled_and_its_cursor_is_swept_and_a_stale_listing_sweeps_none_claimed_since()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await NumberAsync(db, line, "+15550001");
        await NumberAsync(db, line, "+15550002");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("lines", line, child: "+15550001"));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("lines", line, child: "+15550002"));

        await AcrossAsync(db, "update line_numbers set active = false where number = '+15550002'");
        var listed = await host.Poller.ListAsync(host.Source("lines"), Ct);
        await AcrossAsync(db, "update line_numbers set active = true where number = '+15550002'");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("lines", line, child: "+15550002"));
        await host.Poller.DueAsync(host.Source("lines"), listed, Ct);

        Assert.Equal($"{line:D}@scope:acme#+15550001=0,{line:D}@scope:acme#+15550002=0", await CursorsAsync(db, "lines"));

        await AcrossAsync(db, "delete from line_numbers where number = '+15550002'");
        Assert.Equal(PollEnd.Gone, await host.PollAsync("lines", line, child: "+15550002"));
        await host.Poller.DueAsync(host.Source("lines"), Ct);

        Assert.Equal($"{line:D}@scope:acme#+15550001=0", await CursorsAsync(db, "lines"));
    }

    [Fact]
    public async Task Two_numbers_of_one_line_are_polled_at_once_each_under_its_own_lease()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await NumberAsync(db, line, "+15550001");
        await NumberAsync(db, line, "+15550002");
        var held = NumberFeed.Of(line, "+15550001");
        held.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        held.Add("a");
        NumberFeed.Of(line, "+15550002").Add("b");

        var reading = host.PollAsync("lines", line, child: "+15550001");
        await held.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(PollEnd.Held, await host.PollAsync("lines", line, child: "+15550001"));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("lines", line, child: "+15550002"));
        held.Gate.SetResult();
        Assert.Equal(PollEnd.Accepted, await reading);
        Assert.Equal($"{line:D}@scope:acme#+15550001=1,{line:D}@scope:acme#+15550002=1", await CursorsAsync(db, "lines"));
    }

    /// <summary>A number another project's row names under this line: no tenant's row names another's connection to be polled for it.</summary>
    [Fact]
    public async Task A_number_whose_owner_isnt_its_lines_is_neither_listed_nor_polled()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await NumberAsync(db, line, "+15550001");
        await NumberAsync(db, line, "+15559999", project: "rocket");
        NumberFeed.Of(line, "+15559999").Add("stolen");

        var due = await host.Poller.DueAsync(host.Source("lines"), Ct);

        Assert.Equal(["+15550001"], due.Select(t => t.Child));
        Assert.Equal(PollEnd.Gone, await host.PollAsync("lines", line, child: "+15559999"));
        Assert.Equal(0, NumberFeed.Of(line, "+15559999").Reads);
    }

    /// <summary>
    /// A line the platform keeps for a tenant (its table read-only to the tenant) binds the tenant's partition: a number in one of
    /// its scopes is its child, one in another tenant's isn't.
    /// </summary>
    [Fact]
    public async Task A_kept_lines_numbers_are_its_partitions_and_no_other_tenants()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        Assert.True((await host.Dispatcher.SendAsync(new ChangeHookLine("kept", line, "connect", "t1"), Setup, Ct)).IsSuccess);
        await NumberAsync(db, line, "+15550001", project: "t1:live");
        await NumberAsync(db, line, "+15550002", project: "t2:live");

        var listed = await host.Poller.ListAsync(host.Source("kept"), Ct);

        Assert.Equal([("+15550001", $"public.kept_lines/{line:D}@scope:t1")], listed.Targets.Select(t => (t.Child, t.Namespace)));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("kept", line, child: "+15550001"));
        Assert.Equal(PollEnd.Gone, await host.PollAsync("kept", line, child: "+15550002"));
    }

    /// <summary>
    /// One Guid in both tables, each its own key: each route verifies with its own root's key alone, keeps under its own namespace,
    /// and is processed against its own row; a poll job names its root, and one naming none, or a namespace that's no longer the
    /// row's, reads nothing.
    /// </summary>
    [Fact]
    public async Task One_guid_in_two_roots_tables_is_two_connections_each_resolved_by_its_route_its_receipt_and_its_job()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var shared = Guid.CreateVersion7();
        var projectKey = await ConnectAsync(host, "project", shared);
        var siteKey = await ConnectAsync(host, "site", shared);

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, $"/webhooks/multi/{shared:D}", projectKey, "m1", "a line's"));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, $"/webhooks/multi/sites/{shared:D}", siteKey, "m2", "a site's"));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(host, $"/webhooks/multi/sites/{shared:D}", projectKey, "m3", "the line's key on the site's route"));
        Assert.Equal("processed", await SettledAsync(db, "m1"));
        Assert.Equal("processed", await SettledAsync(db, "m2"));
        Assert.Equal($"m1:public.project_lines/{shared:D}@scope:acme,m2:public.site_lines/{shared:D}@scope:acme", (string?)await OwnerAsync(db.Owner,
            "select string_agg(event_key || ':' || namespace, ',' order by event_key) from levee_inbound where source = 'multi'"));

        var listed = await host.Poller.ListAsync(host.Source("multi"), Ct);
        Assert.Equal([("projects", $"public.project_lines/{shared:D}@scope:acme"), ("sites", $"public.site_lines/{shared:D}@scope:acme")],
            listed.Targets.Select(t => (t.Root!, t.Namespace)).Order());
        MultiFeed.Of("sites", shared).Add("s1");
        Assert.Equal(PollEnd.Gone, await host.PollAsync("multi", shared));
        Assert.Equal(PollEnd.Gone, await host.PollAsync("multi", shared, root: "sites", listed: $"public.project_lines/{shared:D}@scope:acme"));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("multi", shared, root: "sites", listed: $"public.site_lines/{shared:D}@scope:acme"));
        Assert.Equal("processed", await SettledAsync(db, "s1"));
        Assert.Equal(0, MultiFeed.Of("projects", shared).Reads);
        Assert.Equal($"public.site_lines/{shared:D}@scope:acme", (string?)await OwnerAsync(db.Owner, "select namespace from levee_inbound where event_key = 's1'"));

        await AcrossAsync(db, $"delete from site_lines where id = '{shared}'");
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, $"/webhooks/multi/{shared:D}", projectKey, "m4", "still the line's"));
        Assert.Equal("processed", await SettledAsync(db, "m4"));
    }

    [Fact]
    public async Task A_source_over_several_roots_mapped_by_one_route_naming_none_is_refused_as_its_route_is_mapped()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);

        var refused = Assert.Throws<InvalidOperationException>(() => host.App.MapLeveeWebhook<MultiHooks>("/webhooks/unnamed/{connection}"));

        Assert.Contains("names no root, and its source takes webhooks for several (projects, sites)", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A Host whose configuration hasn't the root a delivery was kept for leaves it, its attempts counting, for one that has.</summary>
    [Fact]
    public async Task A_delivery_for_a_root_this_host_hasnt_is_left_for_a_host_that_has()
    {
        var db = await DatabaseAsync();
        var shared = Guid.CreateVersion7();
        await using (var accepting = await StartAsync(db, works: false))
        {
            var siteKey = await ConnectAsync(accepting, "site", shared);
            Assert.Equal(HttpStatusCode.OK, await PostAsync(accepting, $"/webhooks/multi/sites/{shared:D}", siteKey, "k1", "a site's"));
        }
        await using (var older = await StartAsync(db, sites: false))
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while ((int)(await OwnerAsync(db.Owner, "select attempts from levee_inbound where event_key = 'k1'"))! < 1 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100, Ct);
            }
            Assert.Equal("pending", (string?)await OwnerAsync(db.Owner, "select state from levee_inbound where event_key = 'k1'"));
        }
        // A run the older Host left as it stopped, rescued as Oxbow would once its heartbeat lapsed.
        await OwnerAsync(db.Owner, "update oxbow_job set state = 'available', scheduled_at = clock_timestamp() where kind = 'levee_inbound' and state = 'running'");

        await using var host = await StartAsync(db);

        Assert.Equal("processed", await SettledAsync(db, "k1"));
    }

    /// <summary>A child keyed by bytes: the rows its <c>where</c> takes are compared by content, so a due child is listed, never dropped and its cursor swept.</summary>
    [Fact]
    public async Task A_child_keyed_by_bytes_is_listed_as_its_where_takes_it()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await AcrossAsync(db, $"insert into line_channels values ('\\x01', '{line}', 'acme', 'general', true), ('\\x02', '{line}', 'acme', 'archived', false)");

        var due = await host.Poller.DueAsync(host.Source("channels"), Ct);

        Assert.Equal(["general"], due.Select(t => t.Child));
    }

    /// <summary>An age the model keeps as Unix seconds, through its converter: read as the moment it is, so the young text is due and the old isn't.</summary>
    [Fact]
    public async Task An_age_kept_through_a_converter_is_read_as_the_moment_it_is()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await AcrossAsync(db, $"""
            insert into aged_texts values (gen_random_uuid(), '{line}', 'acme', 'tx-young', extract(epoch from now() - interval '1 hour')::bigint),
              (gen_random_uuid(), '{line}', 'acme', 'tx-old', extract(epoch from now() - interval '7 hours')::bigint)
            """);

        var due = await host.Poller.DueAsync(host.Source("aged"), Ct);

        Assert.Equal(["tx-young"], due.Select(t => t.Child));
    }

    /// <summary>A child keyed by a moment (<c>timestamptz</c>): the rows its <c>where</c> takes are its keys as the model reads them, so the active thread is due.</summary>
    [Fact]
    public async Task A_child_keyed_by_a_moment_is_listed_as_its_where_takes_it()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await AcrossAsync(db, $"""
            insert into line_threads values ('2026-01-01T00:00:00Z', '{line}', 'acme', 'open', true), ('2026-01-02T00:00:00Z', '{line}', 'acme', 'closed', false)
            """);

        var due = await host.Poller.DueAsync(host.Source("threads"), Ct);

        Assert.Equal(["open"], due.Select(t => t.Child));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("threads", line, child: "open"));
    }

    /// <summary>A child's vendor name kept through a converter: listed, and polled, by the name the model holds, never the text it's stored as.</summary>
    [Fact]
    public async Task A_name_kept_through_a_converter_is_listed_and_polled_by_the_name_it_is()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await AcrossAsync(db, $"insert into line_labels values (gen_random_uuid(), '{line}', 'acme', 'stored:general', true), (gen_random_uuid(), '{line}', 'acme', 'stored:archived', false)");

        var due = await host.Poller.DueAsync(host.Source("labels"), Ct);

        Assert.Equal(["general"], due.Select(t => t.Child));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("labels", line, child: "general"));
        Assert.Equal(PollEnd.Gone, await host.PollAsync("labels", line, child: "archived"));
    }

    /// <summary>
    /// A child its model's query filter hides is no child, a <c>where</c> given or not: never listed, and gone when named.
    /// </summary>
    [Theory]
    [InlineData("extensions")]
    [InlineData("extensions-where")]
    public async Task A_child_its_query_filter_hides_is_neither_listed_nor_polled_with_a_where_or_without(string source)
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await AcrossAsync(db, $"insert into line_extensions values (gen_random_uuid(), '{line}', 'acme', 'listed', true), (gen_random_uuid(), '{line}', 'acme', 'retired', false)");

        var due = await host.Poller.DueAsync(host.Source(source), Ct);

        Assert.Equal(["listed"], due.Select(t => t.Child));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(source, line, child: "listed"));
        Assert.Equal(PollEnd.Gone, await host.PollAsync(source, line, child: "retired"));
    }

    /// <summary>A label its <c>where</c> leaves out, holding a name its converter can't read: its sibling is listed and polled all the same.</summary>
    [Fact]
    public async Task A_child_left_out_whose_name_its_converter_cant_read_holds_back_no_sibling()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await AcrossAsync(db, $"insert into line_labels values (gen_random_uuid(), '{line}', 'acme', 'stored:general', true), (gen_random_uuid(), '{line}', 'acme', 'old', false)");

        var due = await host.Poller.DueAsync(host.Source("labels"), Ct);

        Assert.Equal(["general"], due.Select(t => t.Child));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("labels", line, child: "general"));
    }

    /// <summary>
    /// An extension its query filter hides, holding a name its converter can't read: listed or named, it's no child and is never
    /// read, and its sibling is polled, a <c>where</c> given or not.
    /// </summary>
    [Theory]
    [InlineData("extensions")]
    [InlineData("extensions-where")]
    public async Task A_child_its_query_filter_hides_whose_name_its_converter_cant_read_is_never_read_and_holds_back_no_sibling(string source)
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await AcrossAsync(db, $"insert into line_extensions values (gen_random_uuid(), '{line}', 'acme', 'listed', true), (gen_random_uuid(), '{line}', 'acme', '!bad', false)");

        var due = await host.Poller.DueAsync(host.Source(source), Ct);

        Assert.Equal(["listed"], due.Select(t => t.Child));
        Assert.Equal(PollEnd.Gone, await host.PollAsync(source, line, child: "!bad"));
        Assert.Equal(0, NumberFeed.Of(line, "!bad").Reads);
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(source, line, child: "listed"));
    }

    /// <summary>
    /// A code kept under a key from before its converter ("007") is the code its row is, matched by the key as it's stored; one
    /// left out whose key is that code written back ("7"), holding a name its converter can't read, and one whose key doesn't
    /// read at all, are never read, and hold back nothing.
    /// </summary>
    [Fact]
    public async Task A_child_matched_by_its_stored_key_and_none_left_out_read_whatever_their_keys_hold()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await AcrossAsync(db, $"""
            insert into line_codes values ('007', '{line}', 'acme', 'legacy', true), ('7', '{line}', 'acme', '!bad', false),
              ('99999999999999', '{line}', 'acme', 'past', false)
            """);

        var due = await host.Poller.DueAsync(host.Source("codes"), Ct);

        Assert.Equal(["legacy"], due.Select(t => t.Child));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("codes", line, child: "legacy"));
        Assert.Equal(PollEnd.Gone, await host.PollAsync("codes", line, child: "!bad"));
        Assert.Equal(PollEnd.Gone, await host.PollAsync("codes", line, child: "past"));
        Assert.Equal(0, NumberFeed.Of(line, "!bad").Reads + NumberFeed.Of(line, "past").Reads);
    }

    /// <summary>
    /// A text of another project's under the line, named as the line's own is, its age past what its converter reads: it's no
    /// child of the line's, so it's never read, and the line's own is listed and polled.
    /// </summary>
    [Fact]
    public async Task A_child_whose_owner_isnt_its_lines_and_whose_age_cant_be_read_holds_back_no_namesake()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await AcrossAsync(db, $"""
            insert into aged_texts values (gen_random_uuid(), '{line}', 'acme', 'tx-1', extract(epoch from now() - interval '1 hour')::bigint),
              (gen_random_uuid(), '{line}', 'rocket', 'tx-1', 1000000000000000)
            """);

        var due = await host.Poller.DueAsync(host.Source("aged"), Ct);

        Assert.Equal(["tx-1"], due.Select(t => t.Child));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("aged", line, child: "tx-1"));
    }

    /// <summary>
    /// A number changed by a change still holding its row as the page comes to be kept: the accept waits for it and reads the
    /// number as it's left. Retired, or moved to another line or project, nothing is kept and the cursor stays where it was;
    /// still the line's own (a new version of its row), the page is kept.
    /// </summary>
    [Theory]
    [InlineData("active = false", false)]
    [InlineData("line = gen_random_uuid()", false)]
    [InlineData("project = 'rocket'", false)]
    [InlineData("active = true", true)]
    public async Task A_number_changed_while_its_page_is_kept_is_waited_for_and_its_page_kept_only_while_its_still_the_lines(string change, bool kept)
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await NumberAsync(db, line, "+15550001");
        var feed = NumberFeed.Of(line, "+15550001");
        feed.Add("a");
        feed.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var polling = host.PollAsync("lines", line, child: "+15550001");
        await feed.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await using (var connection = new NpgsqlConnection(db.Owner))
        {
            await connection.OpenAsync(Ct);
            await using var changing = await connection.BeginTransactionAsync(Ct);
            await using (var platform = new NpgsqlCommand("select set_config('levee.platform', 'on', true)", connection, changing))
            {
                await platform.ExecuteNonQueryAsync(Ct);
            }
            await using (var update = new NpgsqlCommand($"update line_numbers set {change} where line = '{line}' and number = '+15550001'", connection, changing))
            {
                Assert.Equal(1, await update.ExecuteNonQueryAsync(Ct));
            }
            feed.Gate.SetResult();
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while ((long)(await OwnerAsync(db.Owner,
                "select count(*) from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock' and query like '%line_numbers%for share%'"))! == 0)
            {
                Assert.True(DateTime.UtcNow < deadline, "The accept never waited for the number.");
                await Task.Delay(50, Ct);
            }
            Assert.False(polling.IsCompleted);
            await changing.CommitAsync(Ct);
        }

        Assert.Equal(kept ? PollEnd.Accepted : PollEnd.Lost, await polling);
        Assert.Equal(kept ? 1L : 0L, (long)(await OwnerAsync(db.Owner, "select count(*) from levee_inbound where source = 'lines'"))!);
        Assert.Equal($"{line:D}@scope:acme#+15550001={(kept ? "1" : "-")}", await CursorsAsync(db, "lines"));
    }

    /// <summary>A number retired while the vendor's refusal of its read is answered: lost, nothing backed off.</summary>
    [Fact]
    public async Task A_number_retired_while_its_read_is_refused_is_lost_and_never_backed_off()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await NumberAsync(db, line, "+15550041");
        var feed = NumberFeed.Of(line, "+15550041");
        feed.Refuses = true;
        feed.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var polling = host.PollAsync("lines", line, child: "+15550041");
        await feed.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await AcrossAsync(db, $"update line_numbers set active = false where line = '{line}' and number = '+15550041'");
        feed.Gate.SetResult();

        Assert.Equal(PollEnd.Lost, await polling);
        Assert.Equal(0, (int)(await OwnerAsync(db.Owner, "select failures from levee_inbound_cursor where source = 'lines'"))!);
    }

    /// <summary>
    /// A refused read whose back-off can't be written (its number held past the role's lock timeout): failed and its claim given
    /// up, so the next tick polls it, never an exception out of the poll.
    /// </summary>
    [Fact]
    public async Task A_refused_read_whose_back_off_cant_be_written_fails_and_gives_up_its_claim()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"alter role app in database {new NpgsqlConnectionStringBuilder(db.Owner).Database} set lock_timeout = '200ms'");
        await using var host = await StartAsync(db, works: false);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await NumberAsync(db, line, "+15550051");
        var feed = NumberFeed.Of(line, "+15550051");
        feed.Refuses = true;
        feed.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var polling = host.PollAsync("lines", line, child: "+15550051");
        await feed.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await using (var connection = new NpgsqlConnection(db.Owner))
        {
            await connection.OpenAsync(Ct);
            await using var holding = await connection.BeginTransactionAsync(Ct);
            await using (var platform = new NpgsqlCommand("select set_config('levee.platform', 'on', true)", connection, holding))
            {
                await platform.ExecuteNonQueryAsync(Ct);
            }
            await using (var hold = new NpgsqlCommand($"select 1 from line_numbers where line = '{line}' for update", connection, holding))
            {
                await hold.ExecuteNonQueryAsync(Ct);
            }
            feed.Gate.SetResult();

            Assert.Equal(PollEnd.Failed, await polling);
            await holding.RollbackAsync(Ct);
        }
        Assert.Equal("0|", (string)(await OwnerAsync(db.Owner, "select failures || '|' || coalesce(claim::text, '') from levee_inbound_cursor where source = 'lines'"))!);
    }

    /// <summary>
    /// Each sent text's status polled by its age: due again at its age's step, unpolled past the last; a status already kept read
    /// again keeps nothing; and an earlier status's write retried after a later one committed leaves the later.
    /// </summary>
    [Fact]
    public async Task A_sent_texts_status_is_polled_by_its_age_and_written_once_never_back()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await AcrossAsync(db, $"""
            insert into sent_texts values (gen_random_uuid(), '{line}', 'acme', 'tx-young', now() - interval '1 hour', 'queued', false),
              (gen_random_uuid(), '{line}', 'acme', 'tx-old', now() - interval '7 hours', 'queued', false)
            """);

        var due = await host.Poller.DueAsync(host.Source("statuses"), Ct);
        Assert.Equal(["tx-young"], due.Select(t => t.Child));
        Assert.Equal(PollEnd.Gone, await host.PollAsync("statuses", line, child: "tx-old"));

        StatusHooks.Failing.TryAdd("tx-young/sent", 0);
        StatusFeed.Set("tx-young", "sent");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("statuses", line, child: "tx-young"));
        Assert.Equal(900, (int)(decimal)(await OwnerAsync(db.Owner,
            "select round(extract(epoch from next_at - at)) from levee_inbound_cursor where source = 'statuses' and child = 'tx-young'"))!);
        await OwnerAsync(db.Owner, "update levee_inbound_cursor set next_at = null where source = 'statuses'");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("statuses", line, child: "tx-young"));
        StatusFeed.Set("tx-young", "delivered");
        await OwnerAsync(db.Owner, "update levee_inbound_cursor set next_at = null where source = 'statuses'");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync("statuses", line, child: "tx-young"));
        Assert.Equal("processed", await SettledAsync(db, "tx-young/delivered"));
        StatusHooks.Failing.TryRemove("tx-young/sent", out _);

        Assert.Equal("processed", await SettledAsync(db, "tx-young/sent"));
        Assert.Equal("delivered|true", (string?)await AcrossAsync(db, "select status || '|' || settled from sent_texts where vendor_id = 'tx-young'"));
        Assert.Equal(2, (long)(await OwnerAsync(db.Owner, "select count(*) from levee_inbound where source = 'statuses'"))!);
        Assert.Empty(await host.Poller.DueAsync(host.Source("statuses"), Ct));
    }

    /// <summary>
    /// A page of one text's statuses, delivered at once: each reads the text before any saves, so all but one lose the race
    /// (store.stale); each loser is retried, reads what won, and the text ends at its last status with every status processed.
    /// </summary>
    [Fact]
    public async Task A_page_of_one_texts_statuses_delivered_at_once_ends_at_the_last_each_loser_retried()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await AcrossAsync(db, $"insert into sent_texts values (gen_random_uuid(), '{line}', 'acme', 'tx-raced', now() - interval '1 minute', 'queued', false)");
        StatusFeed.Set("tx-raced", "sent", "delivered", "failed");
        Racing.Hold("tx-raced", 3);

        Assert.Equal(PollEnd.Accepted, await host.PollAsync("statuses", line, child: "tx-raced"));

        Assert.Equal("processed", await SettledAsync(db, "tx-raced/sent"));
        Assert.Equal("processed", await SettledAsync(db, "tx-raced/delivered"));
        Assert.Equal("processed", await SettledAsync(db, "tx-raced/failed"));
        Assert.Equal("failed|true", (string?)await AcrossAsync(db, "select status || '|' || settled from sent_texts where vendor_id = 'tx-raced'"));
        Assert.True((int)(await OwnerAsync(db.Owner, "select max(attempts) from levee_inbound where source = 'statuses'"))! > 1);
    }

    /// <summary>
    /// Two first texts from one sender on one page, delivered at once: both find no conversation and start one, and the store
    /// refuses the second's as a duplicate (conflict); retried, it finds the first's and continues it.
    /// </summary>
    [Fact]
    public async Task Two_first_texts_from_one_sender_delivered_at_once_start_one_conversation_the_loser_retried()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        NumberFeed.Of(line, "inbox").Add("first");
        NumberFeed.Of(line, "inbox").Add("second");
        Racing.Hold(InboxPoll.Sender, 2);

        Assert.Equal(PollEnd.Accepted, await host.PollAsync("inbox", line));

        Assert.Equal("processed", await SettledAsync(db, "first"));
        Assert.Equal("processed", await SettledAsync(db, "second"));
        Assert.Equal(2, (int)(await AcrossAsync(db, $"select received from conversations where sender = '{InboxPoll.Sender}'"))!);
        Assert.True((int)(await OwnerAsync(db.Owner, "select max(attempts) from levee_inbound where source = 'inbox'"))! > 1);
    }

    /// <summary>
    /// A delivery whose write duplicates a row no other delivery is writing: retried once, as a race it may have lost, and
    /// refused the same on that fresh run, it ends refused with the store's code, its other attempts unspent.
    /// </summary>
    [Fact]
    public async Task A_write_that_duplicates_a_kept_row_is_refused_conflict_after_one_retry()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var line = Guid.CreateVersion7();
        await ConnectAsync(host, "project", line);
        await AcrossAsync(db, $"insert into conversations values (gen_random_uuid(), 'acme', '{InboxPoll.Sender}', 1)");
        NumberFeed.Of(line, "inbox").Add("started-twice");

        Assert.Equal(PollEnd.Accepted, await host.PollAsync("starts", line));

        Assert.Equal("refused|conflict", await SettledAsync(db, "started-twice"));
        Assert.Equal(2, (int)(await OwnerAsync(db.Owner, "select attempts from levee_inbound where event_key = 'started-twice'"))!);
    }
}

/// <summary>
/// Holds the first runs of a key's writes until each has read what it writes, so they race to save it; a run after them (a
/// retry) passes, as does one of a key no test holds.
/// </summary>
internal static class Racing
{
    private sealed class Held(int runs)
    {
        public int Left = runs;

        public TaskCompletionSource All { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static readonly ConcurrentDictionary<string, Held> Keys = new();

    public static void Hold(string key, int runs) => Keys[key] = new Held(runs);

    public static async Task ArriveAsync(string key, CancellationToken ct)
    {
        if (!Keys.TryGetValue(key, out var held))
        {
            return;
        }
        var left = Interlocked.Decrement(ref held.Left);
        if (left < 0)
        {
            return;
        }
        if (left == 0)
        {
            held.All.TrySetResult();
        }
        await held.All.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
    }
}

/// <summary>A number's own feed under a line, each event a local id: what a test extends, holds open, and counts reads of.</summary>
internal sealed class NumberFeed
{
    private static readonly ConcurrentDictionary<string, NumberFeed> Feeds = new();

    public static NumberFeed Of(Guid line, string number) => Feeds.GetOrAdd($"{line:D}/{number}", _ => new NumberFeed());

    private readonly List<string> _events = [];
    private int _reads;

    public int Reads => Volatile.Read(ref _reads);

    public TaskCompletionSource? Gate { get; set; }

    /// <summary>Whether the vendor refuses the read once its gate opens.</summary>
    public bool Refuses { get; set; }

    public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Add(string id)
    {
        lock (_events)
        {
            _events.Add(id);
        }
    }

    public async Task<VendorEvents> ReadAsync(string? cursor, CancellationToken ct)
    {
        Interlocked.Increment(ref _reads);
        if (Gate is { } gate)
        {
            Waiting.TrySetResult();
            await gate.Task.WaitAsync(ct);
        }
        var from = cursor is null ? 0 : int.Parse(cursor, System.Globalization.CultureInfo.InvariantCulture);
        List<string> page;
        lock (_events)
        {
            page = [.. _events.Skip(from)];
        }
        return new VendorEvents([.. page.Select(id => new VendorEvent(id, "acme", $"polled {id}"))], (from + page.Count).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}

/// <summary>A feed per root and connection, for a source over two tables whose Guids may match.</summary>
internal static class MultiFeed
{
    private static readonly ConcurrentDictionary<string, NumberFeed> Feeds = new();

    public static NumberFeed Of(string root, Guid connection) => Feeds.GetOrAdd($"{root}/{connection:D}", _ => new NumberFeed());
}

/// <summary>Each sent text's statuses at its vendor, oldest first.</summary>
internal static class StatusFeed
{
    private static readonly ConcurrentDictionary<string, string[]> Statuses = new();

    public static void Set(string vendorId, params string[] statuses) => Statuses[vendorId] = statuses;

    public static string[] Of(string vendorId) => Statuses.TryGetValue(vendorId, out var statuses) ? statuses : [];
}

/// <summary>A number's events since its cursor, read as its line: a read, in its caller's scope.</summary>
[Operation("probe.number_events", "root.hook", CallerScoped = true, Errors = ["vendor.refused"])]
public sealed record ReadNumberEvents(Guid Line, string Feed, string? Cursor) : IOperation<VendorEvents>;

internal sealed class ReadNumberEventsHandler : IOperationHandler<ReadNumberEvents, VendorEvents>
{
    public async Task<Result<VendorEvents>> HandleAsync(ReadNumberEvents operation, OperationContext context, CancellationToken ct)
    {
        var feed = operation.Feed.StartsWith("root:", StringComparison.Ordinal)
            ? MultiFeed.Of(operation.Feed["root:".Length..], operation.Line)
            : NumberFeed.Of(operation.Line, operation.Feed);
        var read = await feed.ReadAsync(operation.Cursor, ct);
        return feed.Refuses ? Error.Forbidden("vendor.refused", "The vendor refused the read.") : read;
    }
}

/// <summary>A sent text's status at its vendor, read as its line.</summary>
[Operation("probe.sent_status_read", "root.hook", CallerScoped = true)]
public sealed record ReadSentStatus(Guid Line, string VendorId) : IOperation<SentStatus>;

public sealed record SentStatus(string[] Statuses);

internal sealed class ReadSentStatusHandler : IOperationHandler<ReadSentStatus, SentStatus>
{
    public Task<Result<SentStatus>> HandleAsync(ReadSentStatus operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<SentStatus>>(new SentStatus(StatusFeed.Of(operation.VendorId)));
}

/// <summary>A number's events, each named by the number and its local id, escaped apart, as its webhook would name them.</summary>
internal sealed class NumberPoll : IInboundPoll<HookBody>
{
    public async Task<Result<InboundPage<HookBody>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        (await poll.ReadAsync(new ReadNumberEvents(poll.Connection, poll.Child!, poll.Cursor), ct))
            .Map(page => new InboundPage<HookBody>(
                [.. page.Events.Select(e => new InboundPolled<HookBody>($"{Uri.EscapeDataString(poll.Child!)}/{Uri.EscapeDataString(e.Id)}", new HookBody(e.Project, null, e.Text)))],
                page.Next));
}

internal sealed class NumberHooks : IInboundHook<HookBody>
{
    public async Task<Result<Unit>> DeliverAsync(HookBody record, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var written = await send.WriteAsync("record", new RecordHook(record.Project!, "lines", delivery.EventId, record.Text), ct);
        return written.IsSuccess ? Unit.Value : written.Error;
    }
}

/// <summary>The numbers of a line the platform keeps for a tenant.</summary>
internal sealed class KeptNumberHooks : IInboundHook<HookBody>
{
    public async Task<Result<Unit>> DeliverAsync(HookBody record, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var written = await send.WriteAsync("record", new RecordHook(record.Project!, "kept", delivery.EventId, record.Text), ct);
        return written.IsSuccess ? Unit.Value : written.Error;
    }
}

/// <summary>A source over a project's lines and its sites: each root's feed read apart.</summary>
internal sealed class MultiPoll : IInboundPoll<HookBody>
{
    public async Task<Result<InboundPage<HookBody>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        (await poll.ReadAsync(new ReadNumberEvents(poll.Connection, $"root:{poll.Root}", poll.Cursor), ct))
            .Map(page => new InboundPage<HookBody>([.. page.Events.Select(e => new InboundPolled<HookBody>(e.Id, new HookBody(e.Project, null, e.Text)))], page.Next));
}

internal sealed class MultiHooks() : HookSource("multi");

/// <summary>
/// A sent text's statuses since the one the cursor names (all of them, when it names none the vendor has), each an event named
/// by the text and the status, escaped apart; the last is the cursor.
/// </summary>
internal sealed class StatusPoll : IInboundPoll<HookBody>
{
    public async Task<Result<InboundPage<HookBody>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        (await poll.ReadAsync(new ReadSentStatus(poll.Connection, poll.Child!), ct))
            .Map(read => read.Statuses[(Array.IndexOf(read.Statuses, poll.Cursor) + 1)..] is { Length: > 0 } since
                ? new InboundPage<HookBody>([.. since.Select(status => new InboundPolled<HookBody>($"{Uri.EscapeDataString(poll.Child!)}/{Uri.EscapeDataString(status)}",
                    new HookBody("acme", poll.Child, status)))], since[^1])
                : new InboundPage<HookBody>([], poll.Cursor));
}

/// <summary>A source whose tests list what it polls: what it keeps is recorded as a line's is.</summary>
internal abstract class RecordedHooks(string name) : IInboundHook<HookBody>
{
    public async Task<Result<Unit>> DeliverAsync(HookBody record, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var written = await send.WriteAsync("record", new RecordHook(record.Project!, name, delivery.EventId, record.Text), ct);
        return written.IsSuccess ? Unit.Value : written.Error;
    }
}

internal sealed class ChannelHooks() : RecordedHooks("channels");

internal sealed class AgedHooks() : RecordedHooks("aged");

internal sealed class ThreadHooks() : RecordedHooks("threads");

internal sealed class LabelHooks() : RecordedHooks("labels");

internal sealed class CodeHooks() : RecordedHooks("codes");

internal sealed class ExtensionHooks() : RecordedHooks("extensions");

internal sealed class VersionedNumberHooks() : RecordedHooks("versioned");

internal sealed class WhereExtensionHooks() : RecordedHooks("extensions-where");

/// <summary>A line's inbox, every text on it from one sender: each a delivery of its own, as it's named.</summary>
internal sealed class InboxPoll : IInboundPoll<HookBody>
{
    public const string Sender = "+15550100";

    public async Task<Result<InboundPage<HookBody>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        (await poll.ReadAsync(new ReadNumberEvents(poll.Connection, "inbox", poll.Cursor), ct))
            .Map(page => new InboundPage<HookBody>([.. page.Events.Select(e => new InboundPolled<HookBody>(e.Id, new HookBody(e.Project, Sender, e.Text)))], page.Next));
}

/// <summary>A text received, counted on its sender's conversation, which the first text starts.</summary>
internal sealed class InboxHooks : IInboundHook<HookBody>
{
    public async Task<Result<Unit>> DeliverAsync(HookBody record, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var received = await send.WriteAsync("receive", new ReceiveText(record.Project!, record.Account!), ct);
        return received.IsSuccess ? Unit.Value : received.Error;
    }
}

/// <summary>A text received as the start of its sender's conversation, whether or not one is kept already.</summary>
internal sealed class StartHooks : IInboundHook<HookBody>
{
    public async Task<Result<Unit>> DeliverAsync(HookBody record, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var started = await send.WriteAsync("start", new StartConversation(record.Project!, record.Account!), ct);
        return started.IsSuccess ? Unit.Value : started.Error;
    }
}

/// <summary>A status written as its text's project's, its transition the app's: a status never moves back.</summary>
internal sealed class StatusHooks : IInboundHook<HookBody>
{
    /// <summary>The deliveries that fail as a failure that may pass, while a test holds them.</summary>
    public static readonly ConcurrentDictionary<string, byte> Failing = new();

    public async Task<Result<Unit>> DeliverAsync(HookBody record, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        if (Failing.ContainsKey(delivery.EventId))
        {
            return Error.Unavailable("probe.later", "Not yet.");
        }
        var written = await send.WriteAsync("status", new TrackSentText(record.Project!, record.Account!, record.Text), ct);
        return written.IsSuccess ? Unit.Value : written.Error;
    }
}
