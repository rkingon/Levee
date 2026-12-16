using System.Net;
using System.Security.Cryptography;
using System.Text;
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
/// Two agents in one project, each holding its own vendor line (a row held by holder), as the app's role: each line's webhook,
/// poll and held socket are kept, deduped and processed as its agent, and never reach the sibling's rows or open its key.
/// </summary>
public sealed partial class InboundHeldTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Tenant = "acme";

    private static readonly TenantAgent Seven = new("agent-7@acme", Tenant, "agent:7");

    private static readonly TenantAgent Eight = new("agent-8@acme", Tenant, "agent:8");

    private static readonly ApiKey Project = new("key@acme", Tenant);

    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("levee-inbound-held-keys");

    private readonly OpeningsHeard _heard = new();

    /// <summary>The key the settings' connection holds.</summary>
    private static readonly byte[] SettingsKey = RandomNumberGenerator.GetBytes(24);

    public void Dispose() => _keys.Delete(recursive: true);

    private sealed record Database(string Owner, string App, string Jobs);

    private sealed record Host(WebApplication App, HttpClient Http, Dispatcher Dispatcher) : IAsyncDisposable
    {
        public InboundSource Source(string name) => App.Services.GetServices<InboundSource>().Single(s => s.Name == name);

        public Task<PollEnd> PollAsync(Guid line, string? child = null, string? source = null) =>
            App.Services.GetRequiredService<InboundPoller>().PollAsync(Source(source ?? (child is null ? "agent-polls" : "agent-numbers")), line, null, null, child, Ct);

        public Task<HoldEnd> HoldAsync(Guid line) => App.Services.GetRequiredService<InboundSocketHolder>().HoldAsync(Source("agent-sockets"), line, null, run: null, Ct);

        public IInboundQueue Queue => App.Services.GetRequiredService<IInboundQueue>();

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await App.DisposeAsync();
        }
    }

    private async Task<Database> DatabaseAsync()
    {
        var name = $"inbound_held_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            {OxbowSql.Sql}
            {LeveeSchema.ProcessJobTable()}
            {AgentLinesDb.Sql}
            {PostgresFixture.Held<AgentLinesDb>()}
            {PostgresFixture.Grants}
            """);
        return new(owner, app, new NpgsqlConnectionStringBuilder(postgres.Jobs) { Database = name }.ConnectionString);
    }

    /// <summary>As the owner, reaching every scope's and every holder's rows: row-level security binds the owner too.</summary>
    private static async Task<object?> OwnerAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var across = new NpgsqlCommand("select set_config('levee.platform', 'on', true), set_config('levee.holders', 'any', true)", connection, transaction))
        {
            await across.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        var value = await command.ExecuteScalarAsync(Ct);
        await transaction.CommitAsync(Ct);
        return value;
    }

    private async Task<Host> StartAsync(Database db, bool works = true, RootsGate? gate = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddDbContext<AgentLinesDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<AgentLinesDb>();
        // The probes' context maps none of the roots the shared catalog's versioned operations edit, and none is sent here.
        builder.Services.RemoveAll<Microsoft.Extensions.Options.IValidateOptions<VersionedOperations>>();
        builder.Services.AddDataProtection().PersistKeysToFileSystem(_keys).SetApplicationName("levee-inbound-held-tests");
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(db.Jobs), o =>
            {
                if (works)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 4 };
                    o.Queues["sockets"] = new QueueOptions { MaxWorkers = 2 };
                }
            })
            .AddLeveeJobs().AddArgsEncryption(_ => { });
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, AgentLineAccess>();
        builder.Services.AddScoped<IAgentLines, EfAgentLines>();
        builder.Services.AddSingleton<ICredentialOpenings>(_heard);
        builder.Services.AddLeveeInbound<AgentHooks, AgentBody>("agents", o =>
            o.ConnectFrom<AgentLine, HookKey>([l => l.KeyA, l => l.KeyB], k => k.Secret, InboundKeyText.StandardWebhooks, where: l => l.Enabled));
        builder.Services.AddLeveeInbound<AgentPollHooks, AgentBody>("agent-polls", o =>
        {
            o.PollFrom<AgentLine>(where: l => l.Enabled);
            o.PolledBy<AgentPoll>(TimeSpan.FromHours(1));
        });
        builder.Services.AddLeveeInbound<AgentNumberHooks, AgentBody>("agent-numbers", o =>
        {
            o.PollFrom<AgentLine>(where: l => l.Enabled);
            o.PolledPer<AgentLine, AgentNumber>(n => n.Line, n => n.Number);
            o.PolledBy<AgentPoll>(TimeSpan.FromHours(1));
        });
        builder.Services.AddLeveeInbound<AgentTagHooks, AgentBody>("agent-tags", o =>
        {
            o.PollFrom<AgentLine>(where: l => l.Enabled);
            o.PolledPer<AgentLine, AgentTag>(t => t.Line, t => t.Name);
            o.PolledBy<AgentPoll>(TimeSpan.FromHours(1));
        });
        builder.Services.AddLeveeInbound<AgentSocketHooks, AgentBody>("agent-sockets", o =>
        {
            o.HoldFrom<AgentLine>(where: l => l.Enabled);
            o.HeldBy<IAgentSocket>(TimeSpan.FromHours(1), "sockets");
        });
        // A connection from settings, its caller an agent: a holder its connection doesn't bind.
        builder.Services.AddLeveeInbound<AgentSettingsHooks, AgentBody>("agent-settings", o => o.Connect = (_, connection, _) =>
            ValueTask.FromResult<InboundConnection?>(new InboundConnection(Seven, InboundBinding.InScope(connection, Tenant), new InboundMaterial(SettingsKey))));
        // An unheld table's root before a held one's: a listing that stopped proving at the first would miss the held rows.
        builder.Services.AddLeveeInbound<TeamPollHooks, AgentBody>("team-polls", o =>
        {
            o.PollFrom<TeamLine>("team", where: t => t.Enabled);
            o.PollFrom<AgentLine>("agent", where: l => l.Enabled);
            o.PolledBy<AgentPoll>(TimeSpan.FromHours(1));
        });
        // Held by hand: no supervisor starts a holder.
        builder.Services.AddSingleton(new InboundSocketsHeld(() => false));
        if (gate is not null)
        {
            builder.Services.RemoveAll<IInboundRoots>();
            builder.Services.AddScoped<IInboundRoots>(sp => new GatedRoots(ActivatorUtilities.CreateInstance<PostgresInboundRoots>(sp), gate));
        }
        var app = builder.Build();
        app.MapLeveeWebhook<AgentHooks>("/webhooks/agents/{connection}");
        app.MapLeveeWebhook<AgentSettingsHooks>("/webhooks/agent-settings/{connection}");
        await app.StartAsync(Ct);
        return new(app, app.GetTestClient(), app.Services.GetRequiredService<Dispatcher>());
    }

    /// <summary>A line connected by <paramref name="by"/>, held by its holder (none for the project's own key), and its key's bytes.</summary>
    private static async Task<(Guid Line, byte[] Key)> LineAsync(Host host, Principal by, string? number = null, string? tag = null)
    {
        var bytes = RandomNumberGenerator.GetBytes(24);
        var line = Guid.CreateVersion7();
        var connected = await host.Dispatcher.SendAsync(new ConnectAgentLine(Tenant, line, "whsec_" + Convert.ToBase64String(bytes), number, tag), by, Ct);
        Assert.True(connected.IsSuccess, connected.IsSuccess ? "" : connected.Error.Message);
        return (line, bytes);
    }

    private static async Task<HttpStatusCode> PostAsync(Host host, Guid line, byte[] key, string eventId, AgentBody body) =>
        (await host.Http.SendAsync(Levee.Testing.LeveeStandardWebhook.Delivery($"/webhooks/agents/{line:D}", key,
            System.Text.Json.JsonSerializer.Serialize(body, System.Text.Json.JsonSerializerOptions.Web), eventId), Ct)).StatusCode;

    /// <summary>How each of an event's deliveries ended, by the holder it was bound to.</summary>
    private static async Task<string> SettledAsync(Database db, string eventId, int count = 1)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var states = (string)(await OwnerAsync(db.Owner, $"""
                select coalesce(string_agg(coalesce(bound_holder, 'none') || '=' || state || coalesce('|' || code, ''), ',' order by bound_holder nulls first), '')
                from levee_inbound where event_key = '{eventId}' and state <> 'pending'
                """))!;
            if (states.Split(',', StringSplitOptions.RemoveEmptyEntries).Length >= count || DateTime.UtcNow > deadline)
            {
                return states;
            }
            await Task.Delay(100, Ct);
        }
    }

    private static async Task<string> HooksAsync(Database db) =>
        (string)(await OwnerAsync(db.Owner,
            "select coalesce(string_agg(source || ':' || event_id || '@' || coalesce(agent, 'none') || ':' || body, ',' order by source, event_id, agent, body), '') from agent_hooks"))!;

    [Fact]
    public async Task An_agents_webhook_is_kept_under_its_holder_and_processed_as_it_the_same_event_for_two_agents_two_deliveries()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (seven, sevenKey) = await LineAsync(host, Seven);
        var (eight, eightKey) = await LineAsync(host, Eight);

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, seven, sevenKey, "e1", new AgentBody(Tenant, "to seven")));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, eight, eightKey, "e1", new AgentBody(Tenant, "to eight")));
        // The vendor's retry to seven's line is seven's duplicate alone.
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, seven, sevenKey, "e1", new AgentBody(Tenant, "to seven")));

        Assert.Equal("agent:7=processed,agent:8=processed", await SettledAsync(db, "e1", count: 2));
        Assert.Equal("agents:e1@agent:7:to seven,agents:e1@agent:8:to eight", await HooksAsync(db));
        // Each key opened as its own line's agent; told off the request's path, so all three webhooks' are waited for.
        Assert.Contains(await _heard.AtLeastAsync(3), o => o.Key == seven && o.Outcome == CredentialOpened.Opened
            && o.Caller is ConnectionInScope { Holder: "agent:7", Scope: Tenant });
        Assert.Equal($"public.agent_lines/{seven:D}@holder:{PostgresInboundRoots.HolderDigest("agent:7")}@scope:acme", await OwnerAsync(db.Owner,
            "select namespace from levee_inbound where bound_holder = 'agent:7'"));
        Assert.Equal(2L, await OwnerAsync(db.Owner, "select count(*) from levee_inbound where event_key = 'e1'"));
    }

    [Fact]
    public async Task An_agents_delivery_reaches_no_siblings_line_and_its_key_verifies_no_siblings_delivery()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (seven, sevenKey) = await LineAsync(host, Seven);
        var (eight, _) = await LineAsync(host, Eight);

        // Signed with seven's key, to eight's line: eight's own key alone verifies it, and nothing is kept.
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(host, eight, sevenKey, "x1", new AgentBody(Tenant, "forged")));
        Assert.Equal(0L, await OwnerAsync(db.Owner, "select count(*) from levee_inbound where event_key = 'x1'"));

        // Seven's delivery naming eight's line finds none; naming its own, it writes. Settled one at a time: touching seven
        // disables its line, which the source's where then leaves out, so a delivery of seven's still waiting is refused as moved.
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, seven, sevenKey, "t8", new AgentBody(Tenant, "touch", eight)));
        Assert.Equal("agent:7=refused|probe.unseen", await SettledAsync(db, "t8"));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, seven, sevenKey, "t7", new AgentBody(Tenant, "touch", seven)));
        Assert.Equal("agent:7=processed", await SettledAsync(db, "t7"));
        Assert.Equal("true", await OwnerAsync(db.Owner, $"select enabled::text from agent_lines where id = '{eight}'"));
        Assert.Equal("false", await OwnerAsync(db.Owner, $"select enabled::text from agent_lines where id = '{seven}'"));
    }

    [Fact]
    public async Task A_job_an_agents_delivery_enqueued_runs_as_its_holder_where_the_delivery_was()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (seven, sevenKey) = await LineAsync(host, Seven);

        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, seven, sevenKey, "j1", new AgentBody(Tenant, "later")));
        Assert.Equal("agent:7=processed", await SettledAsync(db, "j1"));
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!(await HooksAsync(db)).Contains("(job)", StringComparison.Ordinal) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }

        Assert.Equal("agents:j1@agent:7:later (job)", await HooksAsync(db));
        // Bound where the delivery was, its holder with it, and enqueued holding it.
        Assert.Equal("agent:7|agent:7", await OwnerAsync(db.Owner,
            "select string_agg((j.args -> 'bound' ->> 'holder') || '|' || (j.args ->> 'holder'), ',') from oxbow_job j where j.kind like 'levee_operation%'"));
    }

    [Fact]
    public async Task An_agent_lists_and_replays_its_own_deliveries_and_none_of_its_siblings()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (seven, sevenKey) = await LineAsync(host, Seven);
        var (eight, eightKey) = await LineAsync(host, Eight);
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, seven, sevenKey, "r7", new AgentBody(Tenant, "touch", eight)));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, eight, eightKey, "r8", new AgentBody(Tenant, "fine")));
        Assert.Equal("agent:7=refused|probe.unseen", await SettledAsync(db, "r7"));
        Assert.Equal("agent:8=processed", await SettledAsync(db, "r8"));
        var refused = Guid.Parse((string)(await OwnerAsync(db.Owner, "select id::text from levee_inbound where event_key = 'r7'"))!);

        Assert.Equal("r7:Refused", (await host.Dispatcher.SendAsync(new AgentDeliveries(Tenant, "agents"), Seven, Ct)).Value);
        Assert.Equal("r8:Processed", (await host.Dispatcher.SendAsync(new AgentDeliveries(Tenant, "agents"), Eight, Ct)).Value);
        Assert.Equal("", (await host.Dispatcher.SendAsync(new AgentDeliveries(Tenant, "agents"), Project, Ct)).Value);
        Assert.Equal(nameof(InboundReplay.NotFound), (await host.Dispatcher.SendAsync(new ReplayAgentDelivery(Tenant, refused), Eight, Ct)).Value);
        // Its own, eligible, and still not replayed by an operation declaring only a vendor's effect: replay is a write.
        Assert.Equal(InboxChecks.ReplayFromRead.Format("probe.agent_replay_outside"),
            (await host.Dispatcher.SendAsync(new ReplayAgentDeliveryOutside(Tenant, refused), Seven, Ct)).Value);
        Assert.Equal(nameof(InboundReplay.Replayed), (await host.Dispatcher.SendAsync(new ReplayAgentDelivery(Tenant, refused), Seven, Ct)).Value);
        Assert.Equal("agent:7=refused|probe.unseen", await SettledAsync(db, "r7"));
        Assert.Equal(1, await OwnerAsync(db.Owner, "select attempts from levee_inbound where event_key = 'r7'"));
    }

    [Fact]
    public async Task Each_agents_line_and_number_is_polled_under_its_own_cursor_and_processed_as_it()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        AgentPoll.Tenant = Tenant;
        var (seven, _) = await LineAsync(host, Seven, number: "n7");
        var (eight, _) = await LineAsync(host, Eight, number: "n8");
        // A number of eight's, named under seven's line: no line of seven's polls it.
        await OwnerAsync(db.Owner, $"insert into agent_numbers values (gen_random_uuid(), '{seven}', 'acme', 'agent:8', 'stray')");

        Assert.Equal(PollEnd.Accepted, await host.PollAsync(seven));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(eight));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(seven, "n7"));
        Assert.Equal(PollEnd.Gone, await host.PollAsync(seven, "stray"));
        Assert.Equal(PollEnd.Gone, await host.PollAsync(seven, "n8"));

        Assert.Equal("agent:7=processed,agent:8=processed", await SettledAsync(db, "evt-poll", count: 2));
        Assert.Equal("agent:7=processed", await SettledAsync(db, "evt-n7"));
        Assert.Equal(3L, await OwnerAsync(db.Owner, "select count(*) from levee_inbound_cursor where cursor = 'page-1'"));
        Assert.Equal(2L, await OwnerAsync(db.Owner, $"select count(*) from levee_inbound_cursor where namespace like '%@holder:{PostgresInboundRoots.HolderDigest("agent:7")}@%'"));
        Assert.Equal("agent-numbers:evt-n7@agent:7:polled,agent-polls:evt-poll@agent:7:polled,agent-polls:evt-poll@agent:8:polled", await HooksAsync(db));
    }

    [Fact]
    public async Task Each_agents_socket_is_held_under_its_own_claim_its_own_key_opened_and_processed_as_it()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        AgentPoll.Tenant = Tenant;
        var (seven, sevenKey) = await LineAsync(host, Seven);
        var (eight, eightKey) = await LineAsync(host, Eight);

        Assert.Equal(HoldEnd.Ended, await host.HoldAsync(seven));
        Assert.Equal(HoldEnd.Ended, await host.HoldAsync(eight));

        Assert.Equal("whsec_" + Convert.ToBase64String(sevenKey), AgentSockets.Opened[seven]);
        Assert.Equal("whsec_" + Convert.ToBase64String(eightKey), AgentSockets.Opened[eight]);
        Assert.Equal("agent:7=processed", await SettledAsync(db, $"sock-{seven:N}"));
        Assert.Equal("agent:8=processed", await SettledAsync(db, $"sock-{eight:N}"));
        Assert.Equal(1L, await OwnerAsync(db.Owner, $"select count(*) from levee_inbound_socket where namespace like '%@holder:{PostgresInboundRoots.HolderDigest("agent:7")}@%'"));
        Assert.Equal(1L, await OwnerAsync(db.Owner, $"select count(*) from levee_inbound_socket where namespace like '%@holder:{PostgresInboundRoots.HolderDigest("agent:8")}@%'"));
    }

    /// <summary>
    /// A Host from before held roots, through a rolling deploy: its accept, by the signature it was built against, keeps an unheld
    /// line's delivery, bound to no holder, and the new Host processes it as before.
    /// </summary>
    [Fact]
    public async Task An_accept_by_the_signature_before_held_roots_keeps_an_unheld_lines_delivery()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, key) = await LineAsync(host, Project);
        Assert.Equal(HttpStatusCode.OK, await PostAsync(host, line, key, "w1", new AgentBody(Tenant, "new host")));

        await using (var connection = new NpgsqlConnection(db.App))
        {
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            await using (var own = new NpgsqlCommand($"select set_config('levee.inbound', '{InboundSchema.OwnInbound}', true), set_config('levee.platform', 'on', true)",
                connection, transaction))
            {
                await own.ExecuteNonQueryAsync(Ct);
            }
            var payload = InboxEntry.Payload(host.Queue.Seal!, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new AgentBody(Tenant, "old host"),
                System.Text.Json.JsonSerializerOptions.Web));
            await using var accept = new NpgsqlCommand(
                "select public.levee_inbound_accept($1::regclass, $2, 'agents', $3, 'vendor', 'w2', $4, $5, 'acme', null, null, $6, 'default', 5)::text", connection, transaction);
            accept.Parameters.Add(new NpgsqlParameter { Value = host.Queue.Table });
            accept.Parameters.Add(new NpgsqlParameter { Value = Guid.CreateVersion7() });
            accept.Parameters.Add(new NpgsqlParameter { Value = $"public.agent_lines/{line:D}@scope:acme" });
            accept.Parameters.Add(new NpgsqlParameter { Value = line.ToString("D") });
            accept.Parameters.Add(new NpgsqlParameter { Value = $"connection/agents/public.agent_lines/{line:D}" });
            accept.Parameters.Add(new NpgsqlParameter { Value = payload });
            await accept.ExecuteScalarAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal("none=processed", await SettledAsync(db, "w1"));
        Assert.Equal("none=processed", await SettledAsync(db, "w2"));
        Assert.Equal("agents:w1@none:new host,agents:w2@none:old host", await HooksAsync(db));
    }

    /// <summary>A line given to another agent, its key rotated as the new one's: its key's bytes.</summary>
    private static async Task<byte[]> GiveAsync(Host host, Guid line, string? agent)
    {
        var bytes = RandomNumberGenerator.GetBytes(24);
        var given = await host.Dispatcher.SendAsync(new GiveAgentLine(Tenant, line, agent, "whsec_" + Convert.ToBase64String(bytes)), Project, Ct);
        Assert.True(given.IsSuccess, given.IsSuccess ? "" : given.Error.Message);
        return bytes;
    }

    /// <summary>
    /// One line, moved from agent 7 to agent 8: the same event id is another delivery under its new holder, its poll another
    /// cursor, and what agent 7's connection kept and hadn't processed is refused as a connection that's moved.
    /// </summary>
    [Fact]
    public async Task A_line_given_to_another_agent_is_another_connection_and_what_its_last_agent_kept_is_refused()
    {
        var db = await DatabaseAsync();
        AgentPoll.Tenant = Tenant;
        Guid line;
        await using (var idle = await StartAsync(db, works: false))
        {
            (line, var sevenKey) = await LineAsync(idle, Seven);
            Assert.Equal(HttpStatusCode.OK, await PostAsync(idle, line, sevenKey, "m1", new AgentBody(Tenant, "to seven")));
            Assert.Equal(PollEnd.Accepted, await idle.PollAsync(line));
            var eightKey = await GiveAsync(idle, line, "agent:8");
            Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(idle, line, sevenKey, "m2", new AgentBody(Tenant, "seven's key")));
            Assert.Equal(HttpStatusCode.OK, await PostAsync(idle, line, eightKey, "m1", new AgentBody(Tenant, "to eight")));
            Assert.Equal(PollEnd.Accepted, await idle.PollAsync(line));
        }
        await using var host = await StartAsync(db);

        Assert.Equal("agent:7=refused|inbound.binding_changed,agent:8=processed", await SettledAsync(db, "m1", count: 2));
        Assert.Equal("agent:7=refused|inbound.binding_changed,agent:8=processed", await SettledAsync(db, "evt-poll", count: 2));
        Assert.Equal(2L, await OwnerAsync(db.Owner, $"select count(*) from levee_inbound_cursor where connection = '{line:D}'"));
        Assert.Equal("agent-polls:evt-poll@agent:8:polled,agents:m1@agent:8:to eight", await HooksAsync(db));
    }

    /// <summary>
    /// A held line given to the project (held by none) between the read that found it and the one that opens its keys: no
    /// connection, and the project's new key never opened for agent 7's.
    /// </summary>
    [Fact]
    public async Task A_line_that_left_its_agent_after_it_was_found_opens_nothing()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        var (line, _) = await LineAsync(host, Seven);
        var source = host.Source("agents");
        var root = source.WebhookRoot(null)!;
        var dispatcher = host.Dispatcher;
        var found = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true) { EveryHolder = true }, new SystemPrincipal("levee.inbound"), "a test's read",
            (unit, token) => unit.GetRequiredService<IInboundRoots>().ReadAsync(source.Name, root, line, accepting: false, keyed: true, locking: false, token), Ct);
        Assert.Equal("agent:7", found!.Binding.Holder);
        await GiveAsync(host, line, null);
        var heard = (await _heard.AtLeastAsync(0)).Count;

        var opened = await dispatcher.InUnitAsync(new WorkScope(Tenant, ReadOnly: true) { Holder = "agent:7" }, new SystemPrincipal("levee.inbound"), "a test's read",
            (unit, token) => unit.GetRequiredService<IInboundRoots>().ReadAsync(source.Name, root, line, accepting: true, keyed: true, locking: false, token,
                expected: found.Binding), Ct);

        Assert.Null(opened);
        // Told off the read's path: given its time, nothing more is.
        await Task.Delay(500, Ct);
        Assert.Equal(heard, (await _heard.AtLeastAsync(0)).Count);
    }

    /// <summary>
    /// A held socket's line given to the project while its holder runs, before its adapter asks for its key: the handover finds
    /// the line no longer the one it took, and the project's key is never handed to agent 7's adapter.
    /// </summary>
    [Fact]
    public async Task A_held_sockets_line_that_left_its_agent_hands_its_adapter_nothing()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        AgentPoll.Tenant = Tenant;
        var (line, _) = await LineAsync(host, Seven);
        var gate = (At: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), Go: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        AgentSockets.Gates[line] = gate;
        var holding = host.HoldAsync(line);
        await gate.At.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        await GiveAsync(host, line, null);
        gate.Go.SetResult();

        Assert.Equal(HoldEnd.Superseded, await holding);
        Assert.False(AgentSockets.Opened.ContainsKey(line));
    }

    /// <summary>
    /// A child table held by holder after the Host proved it unheld: under a held root, it's proven again as it's read, so a
    /// sibling's child named under agent 7's line isn't polled.
    /// </summary>
    [Fact]
    public async Task A_child_table_held_since_it_was_proven_is_read_as_held_under_a_held_root()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);
        AgentPoll.Tenant = Tenant;
        var (line, _) = await LineAsync(host, Seven, tag: "t7");
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line, "t7", "agent-tags"));

        await OwnerAsync(db.Owner, $"""
            {LeveeSchema.HolderIsolation("agent_tags", "agent")}
            update agent_tags set agent = 'agent:7' where line = '{line}';
            insert into agent_tags values (gen_random_uuid(), '{line}', 'acme', 'agent:8', 'stray');
            """);

        Assert.Equal(PollEnd.Gone, await host.PollAsync(line, "stray", "agent-tags"));
        Assert.Equal(PollEnd.Accepted, await host.PollAsync(line, "t7", "agent-tags"));
    }

    /// <summary>
    /// A held delivery's write, its attempt the one running, its subject and scope its own: refused in the database unless its
    /// transaction holds exactly the delivery's holder, never a sibling, none, or every holder.
    /// </summary>
    [Fact]
    public async Task A_held_deliverys_write_is_held_by_the_database_to_its_holder_alone()
    {
        var db = await DatabaseAsync();
        Guid receipt;
        long job;
        await using (var idle = await StartAsync(db, works: false))
        {
            var (line, key) = await LineAsync(idle, Seven);
            Assert.Equal(HttpStatusCode.OK, await PostAsync(idle, line, key, "h1", new AgentBody(Tenant, "held")));
            receipt = Guid.Parse((string)(await OwnerAsync(db.Owner, "select id::text from levee_inbound where event_key = 'h1'"))!);
            job = (long)(await OwnerAsync(db.Owner, "select job_id from levee_inbound where event_key = 'h1'"))!;
        }
        var attempted = (DateTime)(await OwnerAsync(db.Owner,
            $"update oxbow_job set state = 'running', attempt = attempt + 1, attempted_at = clock_timestamp() where id = {job} returning attempted_at"))!;
        var subject = (string)(await OwnerAsync(db.Owner, "select subject from levee_inbound where event_key = 'h1'"))!;

        async Task<string> HoldAsync(string holder, string holders)
        {
            await using var connection = new NpgsqlConnection(db.App);
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            await using (var settings = new NpgsqlCommand("""
                select set_config('levee.scope', 'acme', true), set_config('levee.platform', 'off', true), set_config('levee.subject', $1, true),
                  set_config('levee.holder', $2, true), set_config('levee.holders', $3, true)
                """, connection, transaction))
            {
                settings.Parameters.Add(new NpgsqlParameter { Value = subject });
                settings.Parameters.Add(new NpgsqlParameter { Value = holder });
                settings.Parameters.Add(new NpgsqlParameter { Value = holders });
                await settings.ExecuteNonQueryAsync(Ct);
            }
            await using var command = new NpgsqlCommand("select public.levee_inbound_hold($1, 'public.oxbow_job'::regclass, $2, $3)", connection, transaction);
            command.Parameters.Add(new NpgsqlParameter { Value = receipt });
            command.Parameters.Add(new NpgsqlParameter { Value = job });
            command.Parameters.Add(new NpgsqlParameter { Value = DateTime.SpecifyKind(attempted, DateTimeKind.Utc) });
            try
            {
                await command.ExecuteNonQueryAsync(Ct);
                return "held";
            }
            catch (PostgresException e)
            {
                return e.SqlState;
            }
        }

        Assert.Equal("held", await HoldAsync("agent:7", ""));
        Assert.Equal("42501", await HoldAsync("agent:8", ""));
        Assert.Equal("42501", await HoldAsync("", ""));
        Assert.Equal("42501", await HoldAsync("", "any"));
        Assert.Equal("42501", await HoldAsync("agent:7", "any"));
    }

    /// <summary>A connection from settings whose caller holds a holder: no row names one, so nothing is kept, and the app's bug is said.</summary>
    [Fact]
    public async Task A_connection_from_settings_whose_caller_holds_a_holder_keeps_nothing()
    {
        var db = await DatabaseAsync();
        await using var host = await StartAsync(db);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => host.Http.SendAsync(Levee.Testing.LeveeStandardWebhook.Delivery(
            "/webhooks/agent-settings/s1", SettingsKey, System.Text.Json.JsonSerializer.Serialize(new AgentBody(Tenant, "settings"), System.Text.Json.JsonSerializerOptions.Web),
            "s1"), Ct));

        Assert.Contains("makes its caller a TenantAgent holding agent:7, and binds its deliveries to no holder", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(0L, await OwnerAsync(db.Owner, "select count(*) from levee_inbound where event_key = 's1'"));
    }
}
