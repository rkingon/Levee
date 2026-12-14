using System.Net;
using System.Security.Cryptography;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Inbound;
using Levee.Oxbow;
using Levee.Testing;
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
/// A source connecting from the app's own root, as the app's role: the root read by Levee, its delivery bound where the row's
/// isolation puts it, verified with the keys sealed on it, opened as it's accepted and never as it's processed.
/// </summary>
public sealed class InboundConnectionTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SystemPrincipal Setup = new("setup");

    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("levee-inbound-roots-keys");

    private readonly OpeningsHeard _heard = new();

    public void Dispose() => _keys.Delete(recursive: true);

    private sealed record Database(string Owner, string App, string Jobs);

    private sealed record Host(WebApplication App, CountingRing Ring, HttpClient Http, Dispatcher Dispatcher) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await App.DisposeAsync();
        }
    }

    private async Task<Database> DatabaseAsync()
    {
        var name = $"inbound_roots_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            {OxbowSql.Sql}
            {LeveeSchema.ProcessJobTable()}
            {InboundRootsDb.Sql}
            {PostgresFixture.Held<InboundRootsDb>()}
            {PostgresFixture.Grants}
            select set_config('levee.platform', 'on', true);
            insert into projects values ('acme', 'org-a'), ('rocket', 'org-a'), ('comet', 'org-b');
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
            // Row-level security binds the owner too.
            await using var platform = new NpgsqlCommand("select set_config('levee.platform', 'on', true)", connection, transaction);
            await platform.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        var value = await command.ExecuteScalarAsync(Ct);
        await transaction.CommitAsync(Ct);
        return value;
    }

    private static Task<object?> AcrossAsync(Database db, string sql) => OwnerAsync(db.Owner, sql, across: true);

    private WebApplication Build(Database db, bool works = true, string queue = "default", Action<IServiceCollection>? sources = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddDbContext<InboundRootsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<InboundRootsDb>();
        // The probes' context maps none of the roots the shared catalog's versioned operations edit, and none is sent here.
        builder.Services.RemoveAll<Microsoft.Extensions.Options.IValidateOptions<VersionedOperations>>();
        builder.Services.AddDataProtection().PersistKeysToFileSystem(_keys).SetApplicationName("levee-inbound-roots-tests");
        // Registered last, so it's the ring Levee and Oxbow are handed.
        builder.Services.AddSingleton(_ => new CountingRing(DataProtectionProvider.Create(_keys, ring => ring.SetApplicationName("levee-inbound-roots-tests"))));
        builder.Services.AddSingleton<IDataProtectionProvider>(sp => sp.GetRequiredService<CountingRing>());
        builder.Services.AddSingleton<ICredentialOpenings>(_heard);
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(db.Jobs), o =>
            {
                if (works)
                {
                    o.Queues[queue] = new QueueOptions { MaxWorkers = 4 };
                }
            })
            .AddLeveeJobs().AddArgsEncryption(_ => { });
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, HookLineAccess>();
        builder.Services.AddScoped<IHookLines, EfHookLines>();
        if (sources is not null)
        {
            sources(builder.Services);
        }
        else
        {
            builder.Services.AddLeveeInbound<ProjectHooks, HookBody>("projects", o =>
            {
                o.Queue = queue;
                o.ConnectFrom<ProjectLine, HookKey>([l => l.KeyA, l => l.KeyB], k => k.Secret, InboundKeyText.StandardWebhooks, where: l => l.Enabled);
            });
            builder.Services.AddLeveeInbound<OrgHooks, HookBody>("orgs", o =>
            {
                o.Queue = queue;
                o.ConnectFrom<OrgLine, HookKey>([l => l.KeyA, l => l.KeyB], k => k.Secret, InboundKeyText.Base64, where: l => l.Enabled, account: l => l.Profile);
            });
            builder.Services.AddLeveeInbound<TelnyxHooks, HookBody>("telnyx", o =>
            {
                o.Queue = queue;
                o.ConnectFrom<OrgLine, HookKey>([l => l.KeyA, l => l.KeyB], k => k.Secret, InboundKeyText.Base64, where: l => l.Enabled, account: l => l.Profile);
            });
            builder.Services.AddLeveeInbound<TelnyxNowHooks, HookBody>("telnyx-now", o =>
            {
                o.Queue = queue;
                o.ConnectFrom<OrgLine, HookKey>([l => l.KeyA, l => l.KeyB], k => k.Secret, InboundKeyText.Base64, where: l => l.Enabled, account: l => l.Profile);
            });
            builder.Services.AddLeveeInbound<CmsHooks, HookBody>("cms", o =>
            {
                o.Queue = queue;
                o.ConnectFrom<PlatformAccount, HookKey>([a => a.KeyA, a => a.KeyB], k => k.Secret, InboundKeyText.StandardWebhooks, where: a => a.Vendor == "cms");
            });
            builder.Services.AddLeveeInbound<SchedulerHooks, HookBody>("scheduler", o =>
            {
                o.Queue = queue;
                o.ConnectFrom<PlatformAccount, HookKey>([a => a.KeyA, a => a.KeyB], k => k.Secret, InboundKeyText.StandardWebhooks);
            });
            builder.Services.AddLeveeInbound<ModeHooks, HookBody>("modes", o =>
            {
                o.Queue = queue;
                o.ConnectFrom<ModeLine, HookKey>([l => l.KeyA, l => l.KeyB], k => k.Secret, InboundKeyText.StandardWebhooks);
            });
            builder.Services.AddLeveeInbound<KeptHooks, HookBody>("kept", o =>
            {
                o.Queue = queue;
                o.ConnectFrom<KeptLine, HookKey>([l => l.KeyA, l => l.KeyB], k => k.Secret, InboundKeyText.StandardWebhooks);
            });
        }
        var app = builder.Build();
        if (sources is null)
        {
            app.MapLeveeWebhook<ProjectHooks>("/webhooks/projects/{connection}");
            app.MapLeveeWebhook<OrgHooks>("/webhooks/orgs/{connection}");
            app.MapLeveeWebhook<TelnyxHooks>("/webhooks/telnyx/{connection}");
            app.MapLeveeWebhook<TelnyxNowHooks>("/webhooks/telnyx-now/{connection}");
            app.MapLeveeWebhook<CmsHooks>("/webhooks/cms/{connection}");
            app.MapLeveeWebhook<SchedulerHooks>("/webhooks/scheduler/{connection}");
            app.MapLeveeWebhook<ModeHooks>("/webhooks/modes/{connection}");
            app.MapLeveeWebhook<KeptHooks>("/webhooks/kept/{connection}");
        }
        return app;
    }

    private async Task<Host> StartAsync(Database db, bool works = true, string queue = "default")
    {
        var app = Build(db, works, queue);
        await app.StartAsync(Ct);
        return new(app, app.Services.GetRequiredService<CountingRing>(), app.GetTestClient(), app.Services.GetRequiredService<Dispatcher>());
    }

    /// <summary>A key as the vendor issues it, and its bytes, which sign.</summary>
    private static (string Text, byte[] Bytes) Key(bool standard = true)
    {
        var bytes = RandomNumberGenerator.GetBytes(24);
        return ((standard ? "whsec_" : "") + Convert.ToBase64String(bytes), bytes);
    }

    private static async Task ChangeAsync(Host host, ChangeHookLine change) =>
        Assert.True((await host.Dispatcher.SendAsync(change, Setup, Ct)).IsSuccess);

    private static async Task<HttpStatusCode> PostAsync(Host host, string source, Guid line, byte[] key, string eventId, HookBody body) =>
        (await host.Http.SendAsync(Levee.Testing.LeveeStandardWebhook.Delivery($"/webhooks/{source}/{line:D}", key,
            System.Text.Json.JsonSerializer.Serialize(body, System.Text.Json.JsonSerializerOptions.Web), eventId), Ct)).StatusCode;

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

    /// <summary>What's kept of an event: its deliveries and their processing jobs, none when it was refused at the door.</summary>
    private static async Task<long> KeptAsync(Database db, string eventId) =>
        (long)(await OwnerAsync(db.Owner, $"""
            select (select count(*) from levee_inbound where event_key = '{eventId}')
              + (select count(*) from oxbow_job j join levee_inbound i on (j.args->>'receipt')::uuid = i.id where i.event_key = '{eventId}')
            """))!;

    private static async Task<string> HooksAsync(Database db, string table = "hooks") =>
        (string)(await AcrossAsync(db, $"select coalesce(string_agg({(table == "hooks" ? "scope || ':' || " : "")}source || ':' || event_id, ',' order by event_id), '') from {table}"))!;

    [Fact]
    public async Task A_projects_delivery_is_verified_with_its_sealed_key_and_processed_as_its_connection_in_its_scope()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (text, bytes) = Key();
        var line = Guid.CreateVersion7();
        // Stored as the vendor's project was named; the model reads it back lowercased, the database's text binds it.
        await ChangeAsync(host, new ChangeHookLine("project", line, "connect", "Acme", text));
        await AcrossAsync(db, "insert into projects values ('Acme', 'org-a')");

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "projects", line, bytes, "p1", new HookBody("Acme", null, "hello")));
        Assert.Equal("processed", await SettledAsync(db, "p1"));

        Assert.Equal("Acme:projects:p1", await HooksAsync(db));
        Assert.Equal($"connection/projects/public.project_lines/{line:D}",
            (string)(await OwnerAsync(db.Owner, "select subject from levee_inbound where event_key = 'p1'"))!);
        Assert.Equal($"public.project_lines/{line:D}@scope:Acme", (string)(await OwnerAsync(db.Owner, "select namespace from levee_inbound where event_key = 'p1'"))!);
        // A vendor's account is no one's: its writes are recorded as the platform acting, with the key it was verified by.
        Assert.Equal("system|api_key", (string)(await OwnerAsync(db.Owner,
            "select subject_kind || '|' || credential from levee_audit where operation = 'probe.hook_record' and scope = 'Acme'"))!);
        Assert.Equal(0, await OwnerAsync(db.Owner, $"select count(*)::int from project_lines where position('{text}'::bytea in key_a) > 0"));
    }

    [Fact]
    public async Task A_job_a_connections_delivery_enqueues_is_recorded_as_no_ones_with_no_authority_of_the_systems()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (text, bytes) = Key();
        var line = Guid.CreateVersion7();
        await ChangeAsync(host, new ChangeHookLine("project", line, "connect", "acme", text));

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "projects", line, bytes, "j1", new HookBody("acme", null, "later")));
        Assert.Equal("processed", await SettledAsync(db, "j1"));
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await HooksAsync(db) == "" && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }

        Assert.Equal("acme:projects:j1", await HooksAsync(db));
        // The job's own write: recorded as the connection's kind, run as a job of no system's.
        Assert.Equal("system", (string)(await OwnerAsync(db.Owner,
            "select subject_kind from levee_audit where operation = 'probe.hook_record' and scope = 'acme'"))!);
        Assert.Equal($"false|{(int)SubjectKind.System}", (string)(await OwnerAsync(db.Owner,
            "select (args->>'system') || '|' || (args->>'kind') from oxbow_job where kind = 'levee_operation' and args->>'operation' = 'probe.hook_record'"))!);
    }

    [Fact]
    public async Task An_organizations_delivery_is_processed_under_its_parent_and_written_into_its_project()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (text, bytes) = Key(standard: false);
        var line = Guid.CreateVersion7();
        await ChangeAsync(host, new ChangeHookLine("org", line, "connect", "org-a", text, Account: "profile-a"));

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "orgs", line, bytes, "o1", new HookBody("rocket", "profile-a", "hi")));
        Assert.Equal("processed", await SettledAsync(db, "o1"));
        // A project under another organization: refused where the database pins the parent.
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "orgs", line, bytes, "o2", new HookBody("comet", "profile-a", "elsewhere")));

        Assert.StartsWith("refused|", await SettledAsync(db, "o2"), StringComparison.Ordinal);
        Assert.Equal("rocket:orgs:o1", await HooksAsync(db));
    }

    [Fact]
    public async Task An_organizations_delivery_writes_into_a_subscope_of_its_project_and_none_of_another_organizations()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (text, bytes) = Key(standard: false);
        var line = Guid.CreateVersion7();
        await ChangeAsync(host, new ChangeHookLine("org", line, "connect", "org-a", text, Account: "profile-a"));

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "orgs", line, bytes, "s1", new HookBody("rocket:live", "profile-a", "live")));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "orgs", line, bytes, "s2", new HookBody("comet:live", "profile-a", "another organization's")));

        Assert.Equal("processed", await SettledAsync(db, "s1"));
        Assert.Equal($"refused|{LeveeErrors.ParentElsewhere}", await SettledAsync(db, "s2"));
        Assert.Equal("rocket:live:orgs:s1", await HooksAsync(db));
    }

    [Fact]
    public async Task One_vendor_accounts_key_on_two_lines_verifies_only_the_profile_its_route_names()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (text, bytes) = Key(standard: false);
        var (a, b) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await ChangeAsync(host, new ChangeHookLine("org", a, "connect", "org-a", text, Account: "profile-a"));
        await ChangeAsync(host, new ChangeHookLine("org", b, "connect", "org-b", text, Account: "profile-b"));

        // A's signed delivery, replayed to B's route.
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(host, "orgs", b, bytes, "x1", new HookBody("comet", "profile-a", "A's")));

        Assert.Equal(0, await KeptAsync(db, "x1"));
    }

    [Fact]
    public async Task An_ed25519_delivery_verifies_with_the_lines_sealed_public_key_and_only_on_the_line_whose_profile_it_names()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        // Signed apart from Levee, by OpenSSL (`openssl pkeyutl -sign -rawin`), over "1765132200|" and the body.
        const string Key = "Eb132kc3te/21Xgp2YRt2U3jBvqchqpkQ3iX7TSC8lM=";
        const string Body = """{"id":"t1","project":"rocket","account":"profile-a","text":"hi"}""";
        const string Signature = "wUy/NbY5InKgZEb4J8dT0yZU5iqMZpJfG+lxwVv+dZBp8eNgefApxvNagJE/Tp0dlm6APAVqBqffBuFSxIPNBQ==";
        var (a, b) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await ChangeAsync(host, new ChangeHookLine("org", a, "connect", "org-a", Key, Account: "profile-a"));
        await ChangeAsync(host, new ChangeHookLine("org", b, "connect", "org-b", Key, Account: "profile-b"));

        async Task<HttpStatusCode> PostAsync(Guid line)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/webhooks/telnyx/{line:D}") { Content = new StringContent(Body, System.Text.Encoding.UTF8, "application/json") };
            request.Headers.Add("telnyx-signature-ed25519", Signature);
            request.Headers.Add("telnyx-timestamp", "1765132200");
            return (await host.Http.SendAsync(request, Ct)).StatusCode;
        }

        // A's delivery, replayed to B's route: B's key is the same, its profile isn't.
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(b));
        Assert.Equal(0, await KeptAsync(db, "t1"));

        Assert.Equal(HttpStatusCode.OK, await PostAsync(a));
        Assert.Equal("processed", await SettledAsync(db, "t1"));
        Assert.Equal("rocket:telnyx:t1", await HooksAsync(db));
    }

    [Fact]
    public async Task An_ed25519_delivery_a_test_signs_at_the_Hosts_time_posts_through_the_route_and_is_processed()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        var line = Guid.CreateVersion7();
        await ChangeAsync(host, new ChangeHookLine("org", line, "connect", "org-a", Convert.ToBase64String(LeveeEd25519Webhook.PublicKey(key)), Account: "profile-a"));
        const string Body = """{"id":"n1","project":"rocket","account":"profile-a","text":"hi"}""";

        using var stale = LeveeEd25519Webhook.Delivery($"/webhooks/telnyx-now/{line:D}", key, Body, "telnyx-signature-ed25519", InboundSignatureText.Base64,
            "telnyx-timestamp", "|", DateTimeOffset.UtcNow.AddMinutes(-10));
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Http.SendAsync(stale, Ct)).StatusCode);
        using var fresh = LeveeEd25519Webhook.Delivery($"/webhooks/telnyx-now/{line:D}", key, Body, "telnyx-signature-ed25519", InboundSignatureText.Base64,
            "telnyx-timestamp", "|");
        Assert.Equal(HttpStatusCode.OK, (await host.Http.SendAsync(fresh, Ct)).StatusCode);

        Assert.Equal("processed", await SettledAsync(db, "n1"));
        Assert.Equal("rocket:telnyx-now:n1", await HooksAsync(db));
    }

    [Fact]
    public async Task The_platforms_account_runs_as_the_system_named_for_its_source_and_another_source_on_it_is_its_own_caller()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (text, bytes) = Key();
        var account = Guid.CreateVersion7();
        await ChangeAsync(host, new ChangeHookLine("platform", account, "connect", "cms", text));

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "cms", account, bytes, "c1", new HookBody(null, null, "published")));
        Assert.Equal("processed", await SettledAsync(db, "c1"));
        // The same row, through the scheduler's source: the system too, but a caller the policy doesn't grant the CMS's work.
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "scheduler", account, bytes, "s1", new HookBody(null, null, "tick")));

        Assert.Equal("refused|access.denied", await SettledAsync(db, "s1"));
        Assert.Equal("cms:c1", await HooksAsync(db, "platform_hooks"));
    }

    [Fact]
    public async Task A_source_whose_where_leaves_the_row_out_answers_401()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (text, bytes) = Key();
        var account = Guid.CreateVersion7();
        await ChangeAsync(host, new ChangeHookLine("platform", account, "connect", "scheduler", text));

        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(host, "cms", account, bytes, "w1", new HookBody(null, null, "not the cms's")));
        Assert.Equal(0, await KeptAsync(db, "w1"));
    }

    /// <summary>A root its model's query filter hides is no connection, a <c>where</c> given or not: its delivery answers 401, its poll reads nothing.</summary>
    [Theory]
    [InlineData("filtered")]
    [InlineData("filtered-where")]
    public async Task A_root_its_query_filter_hides_is_no_connection_to_a_delivery_or_a_poll_with_a_where_or_without(string source)
    {
        var db = await DatabaseAsync();
        var app = Build(db, works: false, sources: services =>
        {
            services.AddLeveeInbound<FilteredHooks, HookBody>("filtered", o =>
            {
                o.ConnectFrom<FilteredLine, HookKey>([l => l.KeyA, l => l.KeyB], k => k.Secret, InboundKeyText.StandardWebhooks);
                o.PolledBy<EmptyPoll>(TimeSpan.FromHours(1));
            });
            services.AddLeveeInbound<WhereFilteredHooks, HookBody>("filtered-where", o =>
            {
                o.ConnectFrom<FilteredLine, HookKey>([l => l.KeyA, l => l.KeyB], k => k.Secret, InboundKeyText.StandardWebhooks, where: l => l.Project != "");
                o.PolledBy<EmptyPoll>(TimeSpan.FromHours(1));
            });
        });
        app.MapLeveeWebhook<FilteredHooks>("/webhooks/filtered/{connection}");
        app.MapLeveeWebhook<WhereFilteredHooks>("/webhooks/filtered-where/{connection}");
        await app.StartAsync(Ct);
        await using var host = new Host(app, app.Services.GetRequiredService<CountingRing>(), app.GetTestClient(), app.Services.GetRequiredService<Dispatcher>());
        var poller = app.Services.GetRequiredService<InboundPoller>();
        var polled = app.Services.GetServices<InboundSource>().Single(s => s.Name == source);
        var (text, bytes) = Key();
        var (on, off) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await ChangeAsync(host, new ChangeHookLine("filtered", on, "connect", "acme", text));
        await ChangeAsync(host, new ChangeHookLine("filtered", off, "connect", "acme", text));
        await ChangeAsync(host, new ChangeHookLine("filtered", off, "disable"));

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, source, on, bytes, "f1", new HookBody("acme", null, "on")));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(host, source, off, bytes, "f2", new HookBody("acme", null, "off")));
        Assert.Equal(0, await KeptAsync(db, "f2"));
        Assert.Equal(PollEnd.Accepted, await poller.PollAsync(polled, on, Ct));
        Assert.Equal(PollEnd.Gone, await poller.PollAsync(polled, off, Ct));
    }

    [Fact]
    public async Task During_a_rotation_both_keys_verify_and_once_it_ends_only_the_new_one_does()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (old, oldBytes) = Key();
        var (next, nextBytes) = Key();
        var line = Guid.CreateVersion7();
        await ChangeAsync(host, new ChangeHookLine("project", line, "connect", "acme", old));
        await ChangeAsync(host, new ChangeHookLine("project", line, "rotate", Secret: next));

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "projects", line, oldBytes, "r1", new HookBody("acme", null, "old")));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "projects", line, nextBytes, "r2", new HookBody("acme", null, "new")));
        await ChangeAsync(host, new ChangeHookLine("project", line, "end-overlap"));

        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(host, "projects", line, oldBytes, "r3", new HookBody("acme", null, "old again")));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "projects", line, nextBytes, "r4", new HookBody("acme", null, "new again")));
        // And the next rotation writes the slot the overlap emptied.
        var (third, thirdBytes) = Key();
        await ChangeAsync(host, new ChangeHookLine("project", line, "rotate", Secret: third));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "projects", line, nextBytes, "r5", new HookBody("acme", null, "new still")));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "projects", line, thirdBytes, "r6", new HookBody("acme", null, "third")));
        Assert.Equal(0, await KeptAsync(db, "r3"));
    }

    [Fact]
    public async Task A_key_the_ring_cant_reach_answers_503_keeps_nothing_and_processing_opens_no_key()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (text, bytes) = Key();
        var line = Guid.CreateVersion7();
        await ChangeAsync(host, new ChangeHookLine("project", line, "connect", "acme", text));

        var before = host.Ring.Opens;
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "projects", line, bytes, "k1", new HookBody("acme", null, "first")));
        Assert.Equal("processed", await SettledAsync(db, "k1"));
        var opened = host.Ring.Opens - before;
        host.Ring.Unreachable = true;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, await PostAsync(host, "projects", line, bytes, "k2", new HookBody("acme", null, "while it's down")));
        Assert.Equal(0, await KeptAsync(db, "k2"));
        // Accepted once: one open. Processed: none, so a delivery accepted before an outage still processes in it.
        Assert.Equal(1, opened);
        Assert.Equal([CredentialOpened.Opened, CredentialOpened.Unavailable], (await _heard.AtLeastAsync(2)).Select(o => o.Outcome).Order());
    }

    [Fact]
    public async Task Each_key_tried_as_a_delivery_is_accepted_is_told_with_its_own_outcome_as_the_connections_caller()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (text, bytes) = Key();
        var (next, _) = Key();
        var (other, _) = Key();
        var (line, elsewhere) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await ChangeAsync(host, new ChangeHookLine("project", line, "connect", "acme", text));
        await ChangeAsync(host, new ChangeHookLine("project", line, "rotate", Secret: next));
        await ChangeAsync(host, new ChangeHookLine("project", elsewhere, "connect", "acme", other));
        await AcrossAsync(db, $"update project_lines set key_b = (select key_a from project_lines where id = '{elsewhere}') where id = '{line}'");

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "projects", line, bytes, "o1", new HookBody("acme", null, "one usable")));
        Assert.Equal("processed", await SettledAsync(db, "o1"));

        var told = await _heard.AtLeastAsync(2);
        Assert.Equal([("key_a", CredentialOpened.Opened), ("key_b", CredentialOpened.Unreadable)], told.Select(o => (o.Column, o.Outcome)).Order());
        Assert.All(told, o => Assert.Equal((typeof(ProjectLine), "projects", line, (OperationDescriptor?)null, (string?)null),
            (o.Root, o.Source, o.Key, o.Operation, o.Provider)));
        Assert.All(told, o => Assert.IsType<ConnectionInScope>(o.Caller));
    }

    [Fact]
    public async Task A_key_that_wont_open_under_its_own_row_answers_401_and_keeps_nothing()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (text, bytes) = Key();
        var (other, otherBytes) = Key();
        var (line, elsewhere) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await ChangeAsync(host, new ChangeHookLine("project", line, "connect", "acme", text));
        await ChangeAsync(host, new ChangeHookLine("project", elsewhere, "connect", "acme", other));
        await AcrossAsync(db, $"update project_lines set key_a = (select key_a from project_lines where id = '{elsewhere}') where id = '{line}'");

        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(host, "projects", line, otherBytes, "u1", new HookBody("acme", null, "copied")));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(host, "projects", line, bytes, "u2", new HookBody("acme", null, "its own")));
        Assert.Equal(0, await KeptAsync(db, "u1") + await KeptAsync(db, "u2"));
    }

    [Theory]
    [InlineData("no key")]
    [InlineData("disabled")]
    [InlineData("deleted")]
    [InlineData("not a key")]
    public async Task A_line_with_no_key_turned_off_gone_or_misnamed_answers_401_and_keeps_nothing(string what)
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (text, bytes) = Key();
        var line = Guid.CreateVersion7();
        await ChangeAsync(host, new ChangeHookLine("project", line, "connect", "acme", text));
        switch (what)
        {
            case "no key":
                await ChangeAsync(host, new ChangeHookLine("project", line, "disconnect"));
                break;
            case "disabled":
                await ChangeAsync(host, new ChangeHookLine("project", line, "disable"));
                break;
            case "deleted":
                await AcrossAsync(db, $"delete from project_lines where id = '{line}'");
                break;
        }
        var route = what == "not a key" ? line.ToString("N") : line.ToString("D");

        var answered = (await host.Http.SendAsync(Levee.Testing.LeveeStandardWebhook.Delivery($"/webhooks/projects/{route}", bytes,
            System.Text.Json.JsonSerializer.Serialize(new HookBody("acme", null, what), System.Text.Json.JsonSerializerOptions.Web), "n1"), Ct)).StatusCode;

        Assert.Equal(HttpStatusCode.Unauthorized, answered);
        Assert.Equal(0, await KeptAsync(db, "n1"));
    }

    [Fact]
    public async Task A_line_moved_to_another_organization_isnt_processed_as_its_new_owner_and_its_unchanged_key_is_the_new_owners()
    {
        var db = await DatabaseAsync();
        var (text, bytes) = Key(standard: false);
        var line = Guid.CreateVersion7();
        await using (var accepting = await StartAsync(db, works: false, queue: "held"))
        {
            await ChangeAsync(accepting, new ChangeHookLine("org", line, "connect", "org-a", text, Account: "profile-a"));
            Assert.Equal(HttpStatusCode.OK, await PostAsync(accepting, "orgs", line, bytes, "m1", new HookBody("rocket", "profile-a", "A's")));
        }
        await AcrossAsync(db, $"update org_lines set org_id = 'org-b' where id = '{line}'");

        await using var host = await StartAsync(db, queue: "held");

        Assert.Equal($"refused|{LeveeErrors.InboundBindingChanged}", await SettledAsync(db, "m1"));
        // Moving a line moves its vendor account, and whoever holds its key: a delivery signed with it now is the new owner's.
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "orgs", line, bytes, "m2", new HookBody("comet", "profile-a", "B's")));
        Assert.Equal("processed", await SettledAsync(db, "m2"));
        // Until the new owner rotates both slots away from it.
        var (fresh, _) = Key(standard: false);
        await ChangeAsync(host, new ChangeHookLine("org", line, "rotate", Secret: fresh));
        await ChangeAsync(host, new ChangeHookLine("org", line, "end-overlap"));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(host, "orgs", line, bytes, "m3", new HookBody("comet", "profile-a", "old key")));
        Assert.Equal("comet:orgs:m2", await HooksAsync(db));
    }

    [Fact]
    public async Task A_partitions_line_writes_in_any_scope_of_its_partition_and_no_other_and_a_malformed_owner_is_no_connection()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (text, bytes) = Key();
        var (line, malformed) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await ChangeAsync(host, new ChangeHookLine("mode", line, "connect", "t1", text));
        await ChangeAsync(host, new ChangeHookLine("mode", malformed, "connect", "t1:live", text));

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "modes", line, bytes, "d1", new HookBody("t1", null, "the partition")));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "modes", line, bytes, "d2", new HookBody("t1:test", null, "a subscope")));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "modes", line, bytes, "d3", new HookBody(null, null, "the hook's own")));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "modes", line, bytes, "d4", new HookBody("t1:test", null, "later")));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "modes", line, bytes, "d5", new HookBody("t2:live", null, "another partition")));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "modes", line, bytes, "d6", new HookBody("t10", null, "a partition it prefixes")));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(host, "modes", malformed, bytes, "d7", new HookBody("t1:live", null, "malformed")));

        Assert.Equal("processed", await SettledAsync(db, "d1"));
        Assert.Equal("processed", await SettledAsync(db, "d2"));
        Assert.Equal("processed", await SettledAsync(db, "d3"));
        Assert.Equal("processed", await SettledAsync(db, "d4"));
        Assert.Equal($"refused|{LeveeErrors.ScopeViolation}", await SettledAsync(db, "d5"));
        Assert.Equal($"refused|{LeveeErrors.ScopeViolation}", await SettledAsync(db, "d6"));
        Assert.Equal("t1", (string?)await OwnerAsync(db.Owner, "select string_agg(distinct bound_partition, ',') from levee_inbound where bound_scope is null"));
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!(await HooksAsync(db)).Contains("d4", StringComparison.Ordinal) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.Equal("t1:modes:d1,t1:test:modes:d2,t1:live:modes:d3,t1:test:modes:d4", await HooksAsync(db));
    }

    /// <summary>
    /// A line on a table its partition reads and only the platform writes: bound to the partition, as a line its partition writes
    /// is, its deliveries written in any scope of it and no other.
    /// </summary>
    [Fact]
    public async Task A_line_the_platform_keeps_for_a_partition_binds_to_the_partition_and_writes_in_any_of_its_scopes_and_no_other()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (text, bytes) = Key();
        var line = Guid.CreateVersion7();
        await ChangeAsync(host, new ChangeHookLine("kept", line, "connect", "t1", text));

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "kept", line, bytes, "r1", new HookBody("t1:test", null, "a subscope")));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "kept", line, bytes, "r2", new HookBody(null, null, "the hook's own")));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, "kept", line, bytes, "r3", new HookBody("t2:live", null, "another partition")));

        Assert.Equal("processed", await SettledAsync(db, "r1"));
        Assert.Equal("processed", await SettledAsync(db, "r2"));
        Assert.Equal($"refused|{LeveeErrors.ScopeViolation}", await SettledAsync(db, "r3"));
        Assert.Equal($"public.kept_lines/{line:D}@scope:t1|t1|", (string)(await OwnerAsync(db.Owner,
            "select namespace || '|' || bound_partition || '|' || coalesce(bound_scope, '') from levee_inbound where event_key = 'r1'"))!);
        Assert.Equal("t1:test:kept:r1,t1:live:kept:r2", await HooksAsync(db));
    }

    /// <summary>
    /// A delivery accepted before a partition's root bound the partition whole, bound to the partition's own key: processed
    /// after the upgrade as it was accepted, in that key alone.
    /// </summary>
    [Fact]
    public async Task A_delivery_kept_bound_to_a_partitions_own_key_stays_held_to_that_key()
    {
        var db = await DatabaseAsync();
        var (text, bytes) = Key();
        var line = Guid.CreateVersion7();
        await using (var accepting = await StartAsync(db, works: false))
        {
            await ChangeAsync(accepting, new ChangeHookLine("mode", line, "connect", "t1", text));
            Assert.Equal(HttpStatusCode.OK, await PostAsync(accepting, "modes", line, bytes, "k1", new HookBody("t1", null, "its own key")));
            Assert.Equal(HttpStatusCode.OK, await PostAsync(accepting, "modes", line, bytes, "k2", new HookBody("t1:live", null, "a subscope")));
        }
        await OwnerAsync(db.Owner, "update levee_inbound set bound_scope = bound_partition, bound_partition = null");

        await using var host = await StartAsync(db);

        Assert.Equal("processed", await SettledAsync(db, "k1"));
        Assert.Equal($"refused|{LeveeErrors.ScopeViolation}", await SettledAsync(db, "k2"));
        Assert.Equal("t1:modes:k1", await HooksAsync(db));
    }

    [Fact]
    public async Task A_source_whose_root_isnt_mapped_or_whose_table_isnt_isolated_as_Levees_doesnt_start()
    {
        var db = await DatabaseAsync();
        await using var app = Build(db, sources: services =>
        {
            services.AddLeveeInbound<RogueHooks, HookBody>("rogue", o => o.ConnectFrom<RogueLine, HookKey>([l => l.KeyA], k => k.Secret));
            services.AddLeveeInbound<UnmappedHooks, HookBody>("unmapped", o => o.ConnectFrom<UnmappedLine, HookKey>([l => l.KeyA], k => k.Secret));
        });

        var problems = new List<string>();
        foreach (var check in app.Services.GetServices<ILeveeStartCheck>())
        {
            problems.AddRange(await check.ProblemsAsync(app.Services, Ct));
        }

        Assert.Contains(problems, p => p.StartsWith("The inbound source rogue connects from RogueLine, but its table \"rogue_lines\" isn't isolated", StringComparison.Ordinal)
            && p.Contains("its policies (levee_scope, rogue_reads) aren't one of Levee's isolations", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("The inbound source unmapped connects from UnmappedLine, which InboundRootsDb doesn't map.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sources_whose_roots_are_mapped_and_isolated_as_Levees_start()
    {
        var db = await DatabaseAsync();
        await using var app = Build(db);

        var problems = new List<string>();
        foreach (var check in app.Services.GetServices<ILeveeStartCheck>())
        {
            problems.AddRange(await check.ProblemsAsync(app.Services, Ct));
        }

        Assert.Empty(problems);
    }
}
