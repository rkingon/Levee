using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.Inbound;
using Levee.Oxbow;
using Levee.Testing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;

namespace Levee.IntegrationTests;

/// <summary>
/// A vendor's socket held open by one node at a time, two nodes over one database, each as the app's role: a holder's
/// supervisor, its term as a long step with the connection's credential handed to its adapter, each envelope kept before it's
/// acknowledged, a superseded holder's refused and never acknowledged, a dead node's holder replaced, a cancelled one released.
/// </summary>
public sealed class HeldSocketTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>, IDisposable
{
    private readonly MeterWire _wire = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SystemPrincipal Setup = new("setup");

    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("levee-held-socket-keys");

    private readonly LogsHeard _logs = new();

    public void Dispose()
    {
        _wire.Dispose();
        _keys.Delete(recursive: true);
    }

    private sealed record Database(string Owner, string App, string Jobs);

    private sealed record Node(IHost Host, InboundSocketHolder Holder, InboundSource Source, Dispatcher Dispatcher) : IAsyncDisposable
    {
        public Task<HoldEnd> HoldAsync(Guid line, Guid? over, CancellationToken ct) => Holder.HoldAsync(Source, line, over, run: null, ct);

        public async ValueTask DisposeAsync()
        {
            // A node cut from its database stops as best it can: bounded, so a test that killed it isn't held by it.
            using var stopping = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                await Host.StopAsync(stopping.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or NpgsqlException or InvalidOperationException)
            {
            }
            Host.Dispose();
        }
    }

    private async Task<Database> DatabaseAsync()
    {
        var name = $"held_socket_{Guid.CreateVersion7():N}";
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

    private static async Task<object?> OwnerAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var platform = new NpgsqlCommand("select set_config('levee.platform', 'on', true)", connection, transaction);
        await platform.ExecuteNonQueryAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        var value = await command.ExecuteScalarAsync(Ct);
        await transaction.CommitAsync(Ct);
        return value;
    }

    /// <summary>
    /// A node: its own name, its holders on the "sockets" queue and deliveries on "default". Supervised, its supervisor starts
    /// holders on its own; otherwise a test holds by hand. Its connections may go through <paramref name="proxy"/>, to be cut.
    /// </summary>
    private async Task<Node> StartAsync(Database db, string name, bool supervised = false, TimeSpan? lease = null, TimeSpan? term = null, PostgresCut? proxy = null,
        TimeSpan? poll = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        var app = new NpgsqlConnectionStringBuilder(proxy?.Through(db.App) ?? db.App) { ApplicationName = $"held-{name}" }.ConnectionString;
        var jobs = new NpgsqlConnectionStringBuilder(proxy?.Through(db.Jobs) ?? db.Jobs) { ApplicationName = $"held-{name}-jobs" }.ConnectionString;
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddDbContext<InboundRootsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<InboundRootsDb>();
        builder.Services.RemoveAll<Microsoft.Extensions.Options.IValidateOptions<VersionedOperations>>();
        builder.Services.AddDataProtection().PersistKeysToFileSystem(_keys).SetApplicationName("levee-held-socket-tests");
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(jobs), o =>
            {
                o.Queues["default"] = new QueueOptions { MaxWorkers = 4 };
                o.Queues["sockets"] = new QueueOptions { MaxWorkers = 4 };
                o.FetchPollInterval = poll ?? o.FetchPollInterval;
            })
            .AddLeveeJobs().AddArgsEncryption(_ => { });
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, HookLineAccess>();
        builder.Services.AddScoped<IHookLines, EfHookLines>();
        builder.Services.AddSingleton(new SocketNode(name));
        builder.Services.AddSingleton<ILoggerProvider>(_logs);
        builder.Services.AddLeveeProvider<MeterApi>(http => http.BaseAddress = new Uri("https://meter.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _wire);
        builder.Services.AddLeveeInbound<SocketHooks, HookBody>("sockets", o =>
        {
            o.HoldFrom<ProjectLine>(where: l => l.Enabled);
            o.HeldBy<IProjectSocket>(TimeSpan.FromHours(1), "sockets");
            o.SocketTerm = term;
            o.SocketLease = lease ?? TimeSpan.FromMinutes(1);
            o.SocketSupervision = TimeSpan.FromSeconds(1);
        });
        if (!supervised)
        {
            builder.Services.AddSingleton(new InboundSocketsHeld(() => false));
        }
        var host = builder.Build();
        await host.StartAsync(Ct);
        return new(host, host.Services.GetRequiredService<InboundSocketHolder>(), host.Services.GetServices<InboundSource>().Single(),
            host.Services.GetRequiredService<Dispatcher>());
    }

    /// <summary>A project's line, its credential the key the vendor's socket is opened with.</summary>
    private static async Task<(Guid Line, string Secret)> LineAsync(Node node, string project = "acme")
    {
        var secret = "whsec_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        var line = Guid.CreateVersion7();
        Assert.True((await node.Dispatcher.SendAsync(new ChangeHookLine("project", line, "connect", project, secret), Setup, Ct)).IsSuccess);
        return (line, secret);
    }

    private static string Envelope(string id, string? cursor = null, string project = "acme") =>
        System.Text.Json.JsonSerializer.Serialize(new { id, cursor, body = new HookBody(project, null, id) }, System.Text.Json.JsonSerializerOptions.Web);

    private static string Ack(string id) => $$"""{"ack":"{{id}}"}""";

    /// <summary>Each delivery the socket kept, its key and the way it came in, by key.</summary>
    private static async Task<string> ReceiptsAsync(Database db) =>
        (string)(await OwnerAsync(db.Owner, "select coalesce(string_agg(event_key || ':' || via, ',' order by event_key), '') from levee_inbound where source = 'sockets'"))!;

    /// <summary>What processing wrote, each once.</summary>
    private static async Task<string> HooksAsync(Database db) =>
        (string)(await OwnerAsync(db.Owner, "select coalesce(string_agg(event_id, ',' order by event_id), '') from hooks where source = 'sockets'"))!;

    private static async Task<Guid?> ClaimAsync(Database db, Guid line) =>
        await OwnerAsync(db.Owner, $"select claim from levee_inbound_socket where source = 'sockets' and connection = '{line:D}'") as Guid?;

    private static async Task Until(Func<Task<bool>> done, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (!await done())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Never: {what}.");
            await Task.Delay(100, Ct);
        }
    }

    /// <summary>Nothing more from the adapter on <paramref name="connection"/> but its close: no acknowledgement.</summary>
    private static async Task ClosedUnacknowledgedAsync(VendorSocketConnection connection)
    {
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        waiting.CancelAfter(TimeSpan.FromSeconds(30));
        Assert.Null(await connection.ReceiveAsync(waiting.Token));
    }

    [Fact]
    public void A_process_working_only_a_sources_holders_schedules_its_upkeep_on_the_sources_delivery_queue()
    {
        static IReadOnlyList<PeriodicJob> Upkeep(params string[] queues)
        {
            var services = new ServiceCollection();
            services.AddLeveeOperations(new ConfigurationBuilder().Build());
            services.AddLeveeOxbow(_ => null!, o =>
            {
                foreach (var queue in queues)
                {
                    o.Queues[queue] = new QueueOptions { MaxWorkers = 1 };
                }
            }).AddLeveeJobs();
            services.AddLeveeInbound<SocketHooks, HookBody>("sockets", o =>
            {
                o.HoldFrom<ProjectLine>(where: l => l.Enabled);
                o.HeldBy<IProjectSocket>(TimeSpan.FromHours(1), "sockets");
            });
            using var provider = services.BuildServiceProvider();
            return [.. provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<OxbowOptions>>().Value.PeriodicJobs
                .Where(j => j.Name is "levee_process_keys" or "levee_job_ends" or "levee_inbound_settle")];
        }

        // Oxbow's leader enqueues what it registers, so a holders-only leader schedules upkeep too, where deliveries are worked.
        Assert.Equal(["default", "default", "default"], Upkeep("sockets").Select(j => j.Options?.Queue));
        Assert.Equal(["default", "default", "default"], Upkeep("sockets", "default").Select(j => j.Options?.Queue));
    }

    /// <summary>
    /// Levee's upkeep, the inbox's settling and the webhooks' sending each go on the first queue worked that no holder occupies,
    /// whether the sources register before the jobs or after; a process working only holders' queues takes the first of their
    /// sources' delivery queues by name, whichever its holders' sort; one that works none schedules none.
    /// </summary>
    [Fact]
    public void Upkeep_and_webhook_sends_are_scheduled_apart_from_every_held_sockets_holders()
    {
        static Dictionary<string, string?> Upkeep(bool sourcesFirst, params string[] queues)
        {
            var services = new ServiceCollection();
            void Sources()
            {
                services.AddLeveeInbound<SocketHooks, HookBody>("sockets", o =>
                {
                    o.HoldFrom<ProjectLine>(where: l => l.Enabled);
                    o.HeldBy<IProjectSocket>(TimeSpan.FromHours(1), "a-holders");
                    o.Queue = "z-deliveries";
                });
                services.AddLeveeInbound<ProjectHooks, HookBody>("projects", o =>
                {
                    o.HoldFrom<ProjectLine>(where: l => l.Enabled);
                    o.HeldBy<IProjectSocket>(TimeSpan.FromHours(1), "z-holders");
                    o.Queue = "a-deliveries";
                });
            }
            if (sourcesFirst)
            {
                Sources();
            }
            services.AddLogging();
            services.AddLeveeOperations(new ConfigurationBuilder().Build(), o => o.Webhooks(w => w.Deliver(due => new DeliverHookEvent(due.Delivery, due.Scope))));
            services.AddLeveeOxbow(_ => null!, o =>
            {
                foreach (var queue in queues)
                {
                    o.Queues[queue] = new QueueOptions { MaxWorkers = 1 };
                }
            }).AddLeveeJobs();
            if (!sourcesFirst)
            {
                Sources();
            }
            using var provider = services.BuildServiceProvider();
            return provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<OxbowOptions>>().Value.PeriodicJobs
                .Where(j => j.Name is "levee_process_keys" or "levee_job_ends" or "levee_inbound_settle" or "levee_webhooks_send")
                .ToDictionary(j => j.Name!, j => j.Options?.Queue);
        }

        foreach (var sourcesFirst in new[] { true, false })
        {
            Assert.All(Upkeep(sourcesFirst, "a-holders", "default").Values, q => Assert.Equal("default", q));
            Assert.Equal(4, Upkeep(sourcesFirst, "a-holders", "default").Count);
            Assert.All(Upkeep(sourcesFirst, "z-holders", "a-holders").Values, q => Assert.Equal("a-deliveries", q));
            Assert.Equal(4, Upkeep(sourcesFirst, "z-holders", "a-holders").Count);
            Assert.Empty(Upkeep(sourcesFirst));
        }
    }

    [Fact]
    public async Task A_superseded_holders_envelope_is_refused_and_never_acknowledged_and_its_successors_is()
    {
        var db = await DatabaseAsync();
        await using var vendor = await VendorSocket.StartAsync(Ct);
        await using var a = await StartAsync(db, "a");
        await using var b = await StartAsync(db, "b");
        var (line, secret) = await LineAsync(a);
        SocketVendor.For(line, vendor.Url);
        using var holdingA = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var heldA = a.HoldAsync(line, over: null, holdingA.Token);
        var onA = await vendor.ConnectedAsync(Ct).WaitAsync(TimeSpan.FromSeconds(45), Ct);
        // Connected with the line's own credential, opened in the adapter's call.
        Assert.Equal($"Bearer {secret}", onA.Header("Authorization"));
        await onA.SendAsync(Envelope("e1"), Ct);
        Assert.Equal(Ack("e1"), await onA.ReceiveAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));

        // B was started to take over A's claim: it does, once nothing of A's is in flight, and connects.
        using var holdingB = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var heldB = b.HoldAsync(line, over: await ClaimAsync(db, line), holdingB.Token);
        var onB = await vendor.ConnectedAsync(Ct).WaitAsync(TimeSpan.FromSeconds(45), Ct);
        await onA.SendAsync(Envelope("e2"), Ct);

        // A's envelope keeps nothing and is never acknowledged: its hold ends, its socket closed unanswered.
        Assert.Equal(HoldEnd.Superseded, await heldA.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        await ClosedUnacknowledgedAsync(onA);
        Assert.Equal("e1:socket", await ReceiptsAsync(db));
        // The vendor sends it again to the socket still open: kept, then acknowledged there.
        await onB.SendAsync(Envelope("e2"), Ct);
        Assert.Equal(Ack("e2"), await onB.ReceiveAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));
        Assert.Equal("e1:socket,e2:socket", await ReceiptsAsync(db));
        await holdingB.CancelAsync();
        Assert.Equal(HoldEnd.Ended, await heldB.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        await Until(async () => await HooksAsync(db) == "e1,e2", "both processed");
        Assert.Equal(["a", "b"], SocketVendor.Of(line).Nodes);
    }

    /// <summary>
    /// The holders' queue polled every 3 minutes: the holder the supervisor queues reaches its worker before then only because its
    /// insert wakes the queue, however long the queue's leader takes to start supervising. How long it took is written out.
    /// </summary>
    [Fact]
    public async Task A_holder_the_supervisor_queues_starts_as_it_commits_not_at_the_queues_next_poll()
    {
        var db = await DatabaseAsync();
        await using var vendor = await VendorSocket.StartAsync(Ct);
        await using var node = await StartAsync(db, "prompt", supervised: true, poll: TimeSpan.FromMinutes(3));
        // Past the holders' producer's first fetch as it starts, which would find a holder by itself.
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        var (line, _) = await LineAsync(node);
        SocketVendor.For(line, vendor.Url);
        var connected = DateTime.UtcNow;

        await vendor.ConnectedAsync(Ct).WaitAsync(TimeSpan.FromSeconds(90), Ct);
        TestContext.Current.TestOutputHelper?.WriteLine($"connected to held: {(DateTime.UtcNow - connected).TotalMilliseconds:F0} ms");
    }

    [Fact]
    public async Task A_holder_killed_mid_term_is_replaced_by_the_supervisor_and_nothing_it_accepted_is_lost()
    {
        var db = await DatabaseAsync();
        await using var vendor = await VendorSocket.StartAsync(Ct);
        await using var proxy = PostgresCut.To(db.App);
        var lease = TimeSpan.FromSeconds(6);
        var a = await StartAsync(db, "a", supervised: true, lease: lease, proxy: proxy);
        var (line, _) = await LineAsync(a);
        SocketVendor.For(line, vendor.Url);
        // A's own supervisor starts its holder, a job on A's worker.
        var onA = await vendor.ConnectedAsync(Ct).WaitAsync(TimeSpan.FromSeconds(45), Ct);
        await onA.SendAsync(Envelope("e1", cursor: "1"), Ct);
        var first = await onA.ReceiveAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.True(first == Ack("e1"), string.Join("\n", _logs.Lines.TakeLast(60)));
        await onA.SendAsync(Envelope("e2", cursor: "2"), Ct);
        Assert.Equal(Ack("e2"), await onA.ReceiveAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));
        await Until(async () => await HooksAsync(db) == "e1,e2", "A processed what it kept");

        // A dies mid-supervision: its supervisor held waiting on the source's lock, then cut from its database, so its supervisor's
        // job and its holder's are left running, its claim live until its lease lapses.
        await using (var supervising = new NpgsqlConnection(db.Owner))
        {
            await supervising.OpenAsync(Ct);
            var key = $"hashtext('{InboundSchema.InboundSocketJobKind}'), hashtext('sockets')";
            await using var hold = new NpgsqlCommand($"select pg_advisory_lock({key})", supervising);
            await hold.ExecuteNonQueryAsync(Ct);
            await Until(async () => await OwnerAsync(db.Owner, $"""
                select true from pg_stat_activity where application_name = 'held-a' and {supervising.ProcessID} = any(pg_blocking_pids(pid))
                """) is true, "A's supervisor waiting");
            proxy.Cut();
            // Released here: a pooled connection's session is reset only when it's next used, not as it's disposed.
            await using var release = new NpgsqlCommand($"select pg_advisory_unlock({key})", supervising);
            Assert.Equal(true, await release.ExecuteScalarAsync(Ct));
        }
        await onA.SendAsync(Envelope("e3", cursor: "3"), Ct);
        await ClosedUnacknowledgedAsync(onA);
        var stopping = a.DisposeAsync();
        Assert.Equal("running", await OwnerAsync(db.Owner, $"select state::text from oxbow_job where kind = '{InboundSchema.InboundSocketJobKind}' and args ->> 'over' is null"));
        var supervisor = (long)(await OwnerAsync(db.Owner, "select id from oxbow_job where kind = 'levee_inbound_socket' and state = 'running'"))!;

        // B's supervisor replaces it over the lapsed claim, while A's jobs still say they're running.
        await using var b = await StartAsync(db, "b", supervised: true, lease: lease);
        var onB = await vendor.ConnectedAsync(Ct).WaitAsync(TimeSpan.FromSeconds(45), Ct);
        Assert.Equal("running", await OwnerAsync(db.Owner, $"select state::text from oxbow_job where kind = '{InboundSchema.InboundSocketJobKind}' and args ->> 'over' is null"));
        Assert.Equal("running", await OwnerAsync(db.Owner, $"select state::text from oxbow_job where id = {supervisor}"));
        // Resumed from what A last committed, never past what it didn't.
        Assert.Equal("2", await OwnerAsync(db.Owner, $"select cursor from levee_inbound_socket where connection = '{line:D}'"));
        await onB.SendAsync(Envelope("e3", cursor: "3"), Ct);
        Assert.Equal(Ack("e3"), await onB.ReceiveAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));
        await onB.SendAsync(Envelope("e4", cursor: "4"), Ct);
        Assert.Equal(Ack("e4"), await onB.ReceiveAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));
        Assert.Equal("e1:socket,e2:socket,e3:socket,e4:socket", await ReceiptsAsync(db));
        await Until(async () => await HooksAsync(db) == "e1,e2,e3,e4", "every envelope processed once");
        Assert.Equal(["a", "b"], SocketVendor.Of(line).Nodes);
        await stopping;
    }

    [Fact]
    public async Task A_holder_cancelled_from_another_node_ends_its_hold_and_releases_its_claim_at_once()
    {
        var db = await DatabaseAsync();
        await using var vendor = await VendorSocket.StartAsync(Ct);
        await using var a = await StartAsync(db, "a", supervised: true, lease: TimeSpan.FromSeconds(6));
        var (line, _) = await LineAsync(a);
        SocketVendor.For(line, vendor.Url);
        var onA = await vendor.ConnectedAsync(Ct).WaitAsync(TimeSpan.FromSeconds(45), Ct);
        await Task.Delay(TimeSpan.FromSeconds(9), Ct);
        Assert.False(onA.Closed, string.Join("\n", _logs.Lines));
        var job = (long)(await OwnerAsync(db.Owner, $"select id from oxbow_job where kind = '{InboundSchema.InboundSocketJobKind}' and state = 'running'"))!;
        await onA.SendAsync(Envelope("e1"), Ct);
        Assert.Equal(Ack("e1"), await onA.ReceiveAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));
        Assert.NotNull(await ClaimAsync(db, line));

        // Oxbow's cancel, as its client on another node sends it: the row marked, then the running node told to read it.
        await OwnerAsync(db.Owner, $"""
            with marked as (
              update oxbow_job set metadata = jsonb_set(metadata, '{"{cancel_attempted_at}"}', to_jsonb(now()), true) where id = {job} returning id)
            select pg_notify('public.oxbow_control', json_build_object('action', 'cancel', 'job_id', id, 'queue', 'sockets')::text) from marked;
            """);

        await ClosedUnacknowledgedAsync(onA);
        // Released as it ended, not left to lapse: the next holder needn't wait out its lease.
        await Until(async () => await ClaimAsync(db, line) is null, "the claim released");
        Assert.Single(SocketVendor.Of(line).Nodes);
    }

    [Fact]
    public async Task A_connection_left_out_by_where_ends_its_hold_at_the_next_renewal()
    {
        var db = await DatabaseAsync();
        await using var vendor = await VendorSocket.StartAsync(Ct);
        await using var a = await StartAsync(db, "a", lease: TimeSpan.FromSeconds(6));
        var (line, _) = await LineAsync(a);
        SocketVendor.For(line, vendor.Url);
        var held = a.HoldAsync(line, over: null, Ct);
        var onA = await vendor.ConnectedAsync(Ct).WaitAsync(TimeSpan.FromSeconds(45), Ct);
        // Kept past several leases by its renewals, while its root takes it.
        await Task.Delay(TimeSpan.FromSeconds(9), Ct);
        Assert.False(held.IsCompleted, string.Join("\n", _logs.Lines));

        Assert.True((await a.Dispatcher.SendAsync(new ChangeHookLine("project", line, "disable"), Setup, Ct)).IsSuccess);

        // No envelope needed: the renewal holds the root, finds it left out, and ends the hold.
        Assert.Equal(HoldEnd.Superseded, await held.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        await ClosedUnacknowledgedAsync(onA);
        Assert.Null(await ClaimAsync(db, line));
    }

    [Fact]
    public async Task A_superseded_holders_handover_is_refused_by_its_claim_before_the_key_ring_and_its_adapter_never_holds_the_credential()
    {
        var db = await DatabaseAsync();
        await using var vendor = await VendorSocket.StartAsync(Ct);
        await using var a = await StartAsync(db, "a");
        var (line, _) = await LineAsync(a);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SocketVendor.For(line, vendor.Url, url => SocketVendor.With(url, gate));
        var held = a.HoldAsync(line, over: null, Ct);
        await SocketVendor.Of(line).AtGate.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // Taken over between its take and its handover: the handover's read holds the claim, and it isn't A's.
        var over = await a.Holder.TakeAsync(a.Source, line, await ClaimAsync(db, line), TimeSpan.FromMinutes(1), TimeSpan.FromHours(1), Ct);
        Assert.NotNull(over);
        gate.SetResult();

        Assert.Equal(HoldEnd.Superseded, await held.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        Assert.Equal(0, SocketVendor.Of(line).Uses);
        Assert.Equal(over!.Claim, await ClaimAsync(db, line));
    }

    /// <summary>How a held socket's claim stands as its adapter's billed read goes out.</summary>
    public enum ClaimAtBill
    {
        Live,
        Lapsed,
        Replaced,
    }

    /// <summary>
    /// A held socket's billed send is fenced by its claim in the send's own record transaction (held for share, its token and
    /// its expiry checked), so a holder whose claim lapsed with no successor yet, or was taken over, records and sends nothing:
    /// no fence on its job's attempt is needed beside it.
    /// </summary>
    [Theory]
    [InlineData(ClaimAtBill.Live)]
    [InlineData(ClaimAtBill.Lapsed)]
    [InlineData(ClaimAtBill.Replaced)]
    public async Task A_held_sockets_billed_send_is_recorded_and_sent_only_under_its_live_claim(ClaimAtBill claim)
    {
        var db = await DatabaseAsync();
        await using var vendor = await VendorSocket.StartAsync(Ct);
        // A lease long past the test, so no renewal runs between the take and the send: only the send's own fence judges it.
        await using var a = await StartAsync(db, "a", lease: TimeSpan.FromMinutes(30));
        var (line, _) = await LineAsync(a);
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SocketVendor.For(line, vendor.Url, url => SocketVendor.With(url, billGate: go));
        _wire.Answers($"socket-{line:N}", 4m);
        var held = a.HoldAsync(line, over: null, Ct);
        await SocketVendor.Of(line).AtBill.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var taken = await ClaimAsync(db, line);
        Assert.NotNull(taken);

        if (claim == ClaimAtBill.Lapsed)
        {
            await OwnerAsync(db.Owner, $"update levee_inbound_socket set claimed_until = clock_timestamp() - interval '1 second' where source = 'sockets' and connection = '{line:D}'");
        }
        else if (claim == ClaimAtBill.Replaced)
        {
            Assert.NotNull(await a.Holder.TakeAsync(a.Source, line, taken, TimeSpan.FromMinutes(30), TimeSpan.FromHours(1), Ct));
        }
        go.SetResult();
        var (value, thrown) = await SocketVendor.Of(line).Billed.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var end = await held.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var records = (string)(await OwnerAsync(db.Owner, "select coalesce(string_agg(id::text || '|' || provider || '|' || action, ','), '') from levee_billed_send"))!;
        if (claim == ClaimAtBill.Live)
        {
            Assert.Equal((4m, null), (value, thrown));
            Assert.Equal(HoldEnd.Ended, end);
            Assert.Equal($"{Assert.Single(_wire.Sent).SendId}|meter|reading", records);
        }
        else
        {
            Assert.IsType<AttemptSuperseded>(thrown);
            Assert.Equal(HoldEnd.Superseded, end);
            Assert.Empty(_wire.Sent);
            Assert.Equal("", records);
        }
    }

    [Fact]
    public async Task A_held_sockets_adapter_is_handed_its_own_connections_credential_alone_and_it_reads_nothing_after_its_call()
    {
        var db = await DatabaseAsync();
        await using var vendor = await VendorSocket.StartAsync(Ct);
        await using var a = await StartAsync(db, "a");
        var (line, secret) = await LineAsync(a);
        var (other, otherSecret) = await LineAsync(a);
        SocketVendor.For(line, vendor.Url, url => SocketVendor.With(url, opensInstead: other));

        // Another line in the same scope, which its caller reads: refused before anything's read, as the claim is on this one.
        Assert.Equal(HoldEnd.Failed, await a.HoldAsync(line, over: null, Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));
        Assert.Equal(0, SocketVendor.Of(line).Uses);
        Assert.Contains(_logs.Lines, l => l.Contains("while it holds the socket of ProjectLine", StringComparison.Ordinal));

        SocketVendor.For(line, vendor.Url);
        using var holding = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var held = a.HoldAsync(line, over: null, holding.Token);
        var onA = await vendor.ConnectedAsync(Ct).WaitAsync(TimeSpan.FromSeconds(45), Ct);
        await onA.SendAsync(Envelope("e1"), Ct);
        Assert.Equal(Ack("e1"), await onA.ReceiveAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));
        await holding.CancelAsync();
        Assert.Equal(HoldEnd.Ended, await held.WaitAsync(TimeSpan.FromSeconds(30), Ct));

        // Read once its call ended, even by an adapter that kept it: refused.
        Assert.Contains("ended", SocketVendor.Of(line).Late, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, SocketVendor.Of(line).Late, StringComparison.Ordinal);
        // Nowhere Levee keeps anything of the hold: its jobs, its claim, its receipts, its logs.
        var kept = (string)(await OwnerAsync(db.Owner, """
            select coalesce((select string_agg(j.args::text || j.metadata::text || coalesce(j.errors::text, ''), '') from oxbow_job j), '')
              || coalesce((select string_agg(to_jsonb(s)::text, '') from levee_inbound_socket s), '')
              || coalesce((select string_agg(i.event_key || i.connection || i.subject || coalesce(i.payload, ''), '') from levee_inbound i), '')
            """))!;
        Assert.DoesNotContain(secret, kept, StringComparison.Ordinal);
        Assert.DoesNotContain(otherSecret, kept, StringComparison.Ordinal);
        Assert.DoesNotContain(_logs.Lines, l => l.Contains(secret, StringComparison.Ordinal) || l.Contains(otherSecret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_acknowledgement_that_fails_ends_the_hold_and_the_envelope_the_vendor_sends_again_is_a_duplicate_it_acknowledges()
    {
        var db = await DatabaseAsync();
        await using var vendor = await VendorSocket.StartAsync(Ct);
        await using var a = await StartAsync(db, "a");
        var (line, _) = await LineAsync(a);
        var socket = SocketVendor.For(line, vendor.Url);
        socket.AckFails = true;
        var held = a.HoldAsync(line, over: null, Ct);
        var onA = await vendor.ConnectedAsync(Ct).WaitAsync(TimeSpan.FromSeconds(45), Ct);
        await onA.SendAsync(Envelope("e1", cursor: "1"), Ct);

        // Kept, but the vendor wasn't told: nothing after it is admitted, and the hold ends.
        Assert.Equal(HoldEnd.Failed, await held.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        await ClosedUnacknowledgedAsync(onA);
        Assert.Equal("e1:socket", await ReceiptsAsync(db));

        socket.AckFails = false;
        using var holding = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var again = a.HoldAsync(line, over: null, holding.Token);
        var onNext = await vendor.ConnectedAsync(Ct).WaitAsync(TimeSpan.FromSeconds(45), Ct);
        await onNext.SendAsync(Envelope("e1", cursor: "1"), Ct);
        Assert.Equal(Ack("e1"), await onNext.ReceiveAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));
        Assert.Equal("e1:socket", await ReceiptsAsync(db));
        await holding.CancelAsync();
        await again.WaitAsync(TimeSpan.FromSeconds(30), Ct);
    }

    [Fact]
    public async Task An_envelope_over_max_bytes_isnt_kept_or_acknowledged_and_ends_the_hold_where_its_cursor_was()
    {
        var db = await DatabaseAsync();
        await using var vendor = await VendorSocket.StartAsync(Ct);
        await using var a = await StartAsync(db, "a");
        var (line, _) = await LineAsync(a);
        SocketVendor.For(line, vendor.Url);
        var held = a.HoldAsync(line, over: null, Ct);
        var onA = await vendor.ConnectedAsync(Ct).WaitAsync(TimeSpan.FromSeconds(45), Ct);
        await onA.SendAsync(Envelope("e1", cursor: "1"), Ct);
        Assert.Equal(Ack("e1"), await onA.ReceiveAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));

        // The holder may end the hold and close the socket before the vendor has written all of it: the write isn't what's held here.
        await Record.ExceptionAsync(() => onA.SendAsync(System.Text.Json.JsonSerializer.Serialize(new { id = "big", cursor = "2", body = new HookBody("acme", null, new string('x', 300 * 1024)) }), Ct));

        Assert.Equal(HoldEnd.Ended, await held.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        await ClosedUnacknowledgedAsync(onA);
        Assert.Equal("e1:socket", await ReceiptsAsync(db));
        // The next holder resumes after the last envelope kept, not past the one that wasn't.
        Assert.Equal("1", await OwnerAsync(db.Owner, $"select cursor from levee_inbound_socket where connection = '{line:D}'"));
    }

    [Fact]
    public async Task An_envelope_with_no_event_id_ends_the_hold_so_one_after_it_is_never_kept_though_its_adapter_goes_on()
    {
        var db = await DatabaseAsync();
        await using var vendor = await VendorSocket.StartAsync(Ct);
        await using var a = await StartAsync(db, "a");
        var (line, _) = await LineAsync(a);
        SocketVendor.For(line, vendor.Url).GoesOn = true;
        var held = a.HoldAsync(line, over: null, Ct);
        var onA = await vendor.ConnectedAsync(Ct).WaitAsync(TimeSpan.FromSeconds(45), Ct);
        await onA.SendAsync(Envelope("e1", cursor: "1"), Ct);
        Assert.Equal(Ack("e1"), await onA.ReceiveAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));

        await onA.SendAsync(Envelope("", cursor: "2"), Ct);
        // The holder may have closed the socket by now: what's held is that nothing after the refused envelope is kept.
        await Record.ExceptionAsync(() => onA.SendAsync(Envelope("e3", cursor: "3"), Ct));

        Assert.Equal(HoldEnd.Ended, await held.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        await ClosedUnacknowledgedAsync(onA);
        Assert.Equal("e1:socket", await ReceiptsAsync(db));
        Assert.Equal("1", await OwnerAsync(db.Owner, $"select cursor from levee_inbound_socket where connection = '{line:D}'"));
    }

    [Fact]
    public async Task A_holders_term_is_held_by_the_database_a_renewal_extends_nothing_past_it_and_an_infinite_one_is_refused()
    {
        var db = await DatabaseAsync();
        await using var a = await StartAsync(db, "a");
        var (line, _) = await LineAsync(a);
        var hold = await a.Holder.TakeAsync(a.Source, line, null, TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(2), Ct);
        Assert.NotNull(hold);

        Assert.True(await a.Holder.RenewAsync(hold!, TimeSpan.FromMinutes(5), Ct));
        Assert.Equal(true, await OwnerAsync(db.Owner, $"select claimed_until = held_until from levee_inbound_socket where connection = '{line:D}'"));
        await Task.Delay(TimeSpan.FromSeconds(2.5), Ct);
        // Past its term: no renewal keeps it, no accept is kept under it, and another takes it with no handover.
        Assert.False(await a.Holder.RenewAsync(hold!, TimeSpan.FromMinutes(5), Ct));
        Assert.Equal(SocketAnswer.Superseded, await a.Holder.AcceptAsync(hold!, "late", System.Text.Encoding.UTF8.GetBytes("{}"), null, Ct));
        Assert.NotNull(await a.Holder.TakeAsync(a.Source, line, null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(1), Ct));

        // An infinite interval is Postgres 17's: before it, none can be written.
        if ((int)(await OwnerAsync(db.Owner, "select current_setting('server_version_num')::int"))! >= 170000)
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(db.Owner, $"""
                select set_config('levee.inbound', '{InboundSchema.OwnInbound}', true);
                select public.levee_inbound_socket_take('sockets', 'n', '{line:D}', null, interval '1 minute', 'infinity'::interval);
                """));
            Assert.Equal("22023", refused.SqlState);
        }
    }

    [Fact]
    public async Task A_dead_successor_still_running_doesnt_block_a_replacement_over_the_lapsed_claim()
    {
        var db = await DatabaseAsync();
        await using var vendor = await VendorSocket.StartAsync(Ct);
        var lease = TimeSpan.FromSeconds(6);
        var a = await StartAsync(db, "a", lease: lease);
        var (line, _) = await LineAsync(a);
        var stale = await a.Holder.TakeAsync(a.Source, line, null, lease, TimeSpan.FromHours(1), Ct);
        // Stopped, so B leads Oxbow's schedule and supervises: a node that holds its supervision runs none of its schedule.
        await a.DisposeAsync();
        // As a successor's job left it, its node dead before it took the claim: running, begun past the lease.
        await OwnerAsync(db.Owner, $"""
            insert into oxbow_job (kind, args, queue, max_attempts, state, attempt, attempted_at, attempted_by)
              values ('{InboundSchema.InboundSocketJobKind}', jsonb_build_object('source', 'sockets', 'connection', '{line:D}', 'over', '{stale!.Claim}'),
                'parked', 1, 'running', 1, now() - interval '10 seconds', array['gone']);
            """);
        SocketVendor.For(line, vendor.Url);

        await using var b = await StartAsync(db, "b", supervised: true, lease: lease);

        await vendor.ConnectedAsync(Ct).WaitAsync(TimeSpan.FromSeconds(45), Ct);
        Assert.Equal(["b"], SocketVendor.Of(line).Nodes);
        Assert.Equal(2L, await OwnerAsync(db.Owner, $"select count(*) from oxbow_job where kind = '{InboundSchema.InboundSocketJobKind}' and args ->> 'over' = '{stale.Claim}'"));
    }

    [Fact]
    public async Task The_sweep_spares_a_claim_row_changed_since_its_listing_saw_it()
    {
        var db = await DatabaseAsync();
        await using var a = await StartAsync(db, "a");
        var (line, _) = await LineAsync(a);
        var hold = await a.Holder.TakeAsync(a.Source, line, null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(1), Ct);
        await a.Holder.ReleaseAsync(hold!, Ct);
        var seen = (string)(await OwnerAsync(db.Owner, $"select xmin::text from levee_inbound_socket where connection = '{line:D}'"))!;
        // Changed after the listing saw it dead and unnamed: taken, its envelope's cursor committed, released again.
        var again = await a.Holder.TakeAsync(a.Source, line, null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(1), Ct);
        Assert.Equal(SocketAnswer.Accepted, await a.Holder.AcceptAsync(again!, "e1", System.Text.Encoding.UTF8.GetBytes("""{"project":"acme","text":"e1"}"""), "7", Ct));
        await a.Holder.ReleaseAsync(again!, Ct);
        var jobs = a.Host.Services.GetRequiredService<IInboundQueue>().Table;

        await OwnerAsync(db.Owner, $"""
            select set_config('levee.inbound', '{InboundSchema.OwnInbound}', true);
            select count(*) from public.levee_inbound_socket_due('{jobs}'::regclass, 'sockets', 'default', array[]::text[], array[]::text[],
              array['{hold!.Namespace}'], array['{seen}'], interval '2 seconds', interval '1 minute')
            """);

        Assert.Equal("7", await OwnerAsync(db.Owner, $"select cursor from levee_inbound_socket where connection = '{line:D}'"));
        var now = (string)(await OwnerAsync(db.Owner, $"select xmin::text from levee_inbound_socket where connection = '{line:D}'"))!;
        await OwnerAsync(db.Owner, $"""
            select set_config('levee.inbound', '{InboundSchema.OwnInbound}', true);
            select count(*) from public.levee_inbound_socket_due('{jobs}'::regclass, 'sockets', 'default', array[]::text[], array[]::text[],
              array['{hold.Namespace}'], array['{now}'], interval '2 seconds', interval '1 minute')
            """);
        Assert.Null(await OwnerAsync(db.Owner, $"select cursor from levee_inbound_socket where connection = '{line:D}'"));
    }

    [Fact]
    public async Task The_claim_fence_refuses_a_released_claim_in_the_app_roles_own_transaction()
    {
        var db = await DatabaseAsync();
        await using var a = await StartAsync(db, "a");
        var (line, _) = await LineAsync(a);
        var hold = await a.Holder.TakeAsync(a.Source, line, null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(1), Ct);
        await a.Holder.ReleaseAsync(hold!, Ct);

        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand($"""
            select set_config('levee.inbound', '{InboundSchema.OwnInbound}', true), set_config('levee.scope', 'acme', true);
            select public.levee_inbound_socket_fence('sockets', '{hold!.Namespace}', '{hold.Claim}');
            """, connection, transaction);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
        Assert.Equal("LVJ01", refused.SqlState);
    }

    /// <summary>Every line the Host logs, formatted, for what it must never say.</summary>
    private sealed class LogsHeard : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public IReadOnlyList<string> Lines => [.. _lines];

        public ILogger CreateLogger(string categoryName) => new Heard(this);

        public void Dispose()
        {
        }

        private sealed class Heard(LogsHeard heard) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                heard._lines.Enqueue($"{formatter(state, exception)} {exception}");
        }
    }
}

/// <summary>
/// A node's way to Postgres a test can cut, as a node that dies is cut from it: every connection through it closed at once and
/// none taken after, so what the node held is left as it was, its claim to lapse and its job to say it's running.
/// </summary>
internal sealed class PostgresCut : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly string _host;
    private readonly int _port;
    private readonly ConcurrentBag<TcpClient> _open = [];
    private readonly CancellationTokenSource _cut = new();

    private PostgresCut(string host, int port)
    {
        _host = host;
        _port = port;
        _listener.Start();
        _ = AcceptAsync();
    }

    public static PostgresCut To(string connectionString)
    {
        var server = new NpgsqlConnectionStringBuilder(connectionString);
        return new PostgresCut(server.Host!, server.Port);
    }

    public string Through(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Port = ((IPEndPoint)_listener.LocalEndpoint).Port, Pooling = true }.ConnectionString;

    public void Cut()
    {
        _cut.Cancel();
        _listener.Stop();
        foreach (var client in _open)
        {
            client.Dispose();
        }
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (!_cut.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_cut.Token);
                var server = new TcpClient();
                await server.ConnectAsync(_host, _port, _cut.Token);
                _open.Add(client);
                _open.Add(server);
                _ = PumpAsync(client.GetStream(), server.GetStream());
                _ = PumpAsync(server.GetStream(), client.GetStream());
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task PumpAsync(NetworkStream from, NetworkStream to)
    {
        try
        {
            await from.CopyToAsync(to, _cut.Token);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
    }

    public ValueTask DisposeAsync()
    {
        if (!_cut.IsCancellationRequested)
        {
            Cut();
        }
        _cut.Dispose();
        return ValueTask.CompletedTask;
    }
}
