using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Work an organization's webhook hands one of its projects, through the pipeline as the app's own role: held to the
/// organization as each unit of work opens, deduplicated and routed by claims across its projects, and read at its level.
/// Each test in a database of its own, since a schema has one hierarchy.
/// </summary>
public sealed class ParentWorkTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Acme = "acme";
    private const string Globex = "globex";
    private const string Rocket = "rocket";
    private const string Comet = "comet";
    private const string Zephyr = "zephyr";

    private readonly MeterWire _wire = new();

    public void Dispose() => _wire.Dispose();

    private sealed record Database(string Name, string Owner, string App, string Jobs);

    /// <summary>
    /// Acme over Rocket and Comet, Globex over Zephyr; each organization's keywords its own, plans every scope's, texts each
    /// project's.
    /// </summary>
    private async Task<Database> DatabaseAsync()
    {
        var name = $"parent_work_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            {OxbowSql.Sql}
            {LeveeSchema.ProcessJobTable()}
            create table projects (id text primary key, organization_id text not null);
            {LeveeSchema.ParentIsolation("projects", "organization_id")}
            {LeveeSchema.ScopeParents("projects", "id", "organization_id")}
            create table org_keywords (id uuid primary key, organization_id text not null, word text not null, project text not null);
            {LeveeSchema.ParentIsolation("org_keywords", "organization_id")}
            create table plans (id uuid primary key, name text not null);
            {LeveeSchema.Shared("plans")}
            create table texts (id uuid primary key, project text not null, event_id text, body text not null);
            {LeveeSchema.PartitionIsolation("texts", "project")}
            {PostgresFixture.Grants}
            select set_config('levee.platform', 'on', true);
            insert into projects values ('{Rocket}', '{Acme}'), ('{Comet}', '{Acme}'), ('{Zephyr}', '{Globex}');
            insert into org_keywords values (gen_random_uuid(), '{Acme}', 'rocket', '{Rocket}'), (gen_random_uuid(), '{Acme}', 'comet', '{Comet}'),
              (gen_random_uuid(), '{Globex}', 'zephyr', '{Zephyr}');
            insert into plans values (gen_random_uuid(), 'free'), (gen_random_uuid(), 'pro');
            """);
        return new(name, owner, app, new NpgsqlConnectionStringBuilder(postgres.Jobs) { Database = name }.ConnectionString);
    }

    private static async Task OwnerAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    private static async Task<object?> OwnerScalarAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static Task MoveAsync(Database db, string project, string organization) =>
        OwnerAsync(db.Owner, $"select set_config('levee.platform', 'on', true); update projects set organization_id = '{organization}' where id = '{project}';");

    private static async Task<string> ClaimsAsync(Database db) => (string)(await OwnerScalarAsync(db.Owner,
        "select coalesce(string_agg(parent || '/' || kind || '/' || key || '>' || partition, ',' order by parent, kind, key), '') from levee_partition_claim"))!;

    /// <summary>As the owner, across scopes: row-level security binds the owner too.</summary>
    private static async Task<object?> AcrossScalarAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var across = new NpgsqlCommand("select set_config('levee.platform', 'on', true)", connection, transaction))
        {
            await across.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static Task<object?> TextsAsync(Database db, string project) => AcrossScalarAsync(db.Owner,
        $"select coalesce(string_agg(coalesce(event_id, body), ',' order by event_id, body), '') from texts where project = '{project}'");

    /// <param name="sample">The Sample's context, whose roots the catalog's versioned operations name, for a Host that starts.</param>
    private IHost Build(Database db, ParentWorkHooks? hooks = null, bool billed = true, bool sample = false)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        if (sample)
        {
            builder.Services.AddDbContext<Sample.Adapters.SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            builder.Services.AddLeveePostgres<Sample.Adapters.SampleDbContext>();
        }
        else
        {
            builder.Services.AddDbContext<ParentWorkDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            builder.Services.AddLeveePostgres<ParentWorkDb>();
        }
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(db.Jobs)).AddLeveeJobs();
        builder.Services.AddSingleton<IParentWorkHooks>(hooks ?? new ParentWorkHooks());
        builder.Services.AddSingleton<IAccessPolicy, ParentWorkAccess>();
        if (billed)
        {
            builder.Services.AddLeveeProvider<MeterApi>(http => http.BaseAddress = new Uri("https://meter.test/")).ConfigurePrimaryHttpMessageHandler(() => _wire);
        }
        return builder.Build();
    }

    private static Connection Webhook(string organization) => new($"connection-of-{organization}", organization);

    /// <summary>
    /// The webhook's route, as a Host's hand-written one sends it: where the routing read says (or <paramref name="to"/>,
    /// before routing switches on), then once more to the project holding the conversation, if it's elsewhere.
    /// </summary>
    private static async Task<Result<ProbeReceived>> DeliverAsync(Dispatcher dispatcher, Connection caller, string eventId, string conversation, string keyword,
        string? to = null)
    {
        var project = to ?? (await dispatcher.SendAsync(new RouteProbeText(conversation, keyword), caller, Ct)).Value.Project!;
        var sent = await dispatcher.SendAsync(new ReceiveProbeText(project, eventId, conversation, $"text {eventId}"), caller, Ct);
        return sent.Error is { Code: "routing.elsewhere", Fields: { } fields } && fields["project"] is [var elsewhere]
            ? await dispatcher.SendAsync(new ReceiveProbeText(elsewhere, eventId, conversation, $"text {eventId}"), caller, Ct)
            : sent;
    }

    [Fact]
    public async Task A_connection_writes_in_its_organizations_projects_and_is_refused_in_another_or_one_with_no_parent()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var mine = await dispatcher.SendAsync(new ReceiveProbeText(Rocket, "e-1", "c-1", "hi"), Webhook(Acme), Ct);
        var theirs = await dispatcher.SendAsync(new ReceiveProbeText(Zephyr, "e-2", "c-2", "hi"), Webhook(Acme), Ct);
        var nowhere = await dispatcher.SendAsync(new ReceiveProbeText("nowhere", "e-3", "c-3", "hi"), Webhook(Acme), Ct);
        var unheld = await dispatcher.SendAsync(new ReceiveProbeText(Rocket, "e-4", "c-4", "hi"), Webhook(" "), Ct);

        Assert.True(mine.IsSuccess, mine.Error?.Message);
        Assert.Equal([LeveeErrors.ParentElsewhere, LeveeErrors.ParentElsewhere, LeveeErrors.ParentElsewhere],
            new[] { theirs, nowhere, unheld }.Select(r => r.Error?.Code));
        Assert.Equal("e-1", await TextsAsync(db, Rocket));
        Assert.Equal("", await TextsAsync(db, Zephyr));
        Assert.Equal("acme/dedup/event:e-1>rocket,acme/route/conversation:c-1>rocket", await ClaimsAsync(db));
    }

    [Fact]
    public async Task A_move_between_its_authorization_and_its_pin_refuses_the_write()
    {
        var db = await DatabaseAsync();
        var hooks = new ParentWorkHooks();
        using var host = Build(db, hooks);
        hooks.Authorizing = () => MoveAsync(db, Rocket, Globex);

        var moved = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReceiveProbeText(Rocket, "e-1", "c-1", "hi"), Webhook(Acme), Ct);

        Assert.Equal(LeveeErrors.ParentElsewhere, moved.Error?.Code);
        Assert.Equal("", await TextsAsync(db, Rocket));
        Assert.Equal("", await ClaimsAsync(db));
    }

    /// <summary>
    /// The project's mapping row is held from the pin to the commit: a move waits for the write and its claims, then takes the
    /// project's routes with it and leaves the organization's events.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_move_after_the_pin_waits_for_the_write_to_commit_then_drops_its_routes_and_keeps_its_events(bool claims)
    {
        var db = await DatabaseAsync();
        var (entered, release) = (new TaskCompletionSource(), new TaskCompletionSource());
        var hooks = new ParentWorkHooks { Writing = async () => { entered.SetResult(); await release.Task; } };
        using var host = Build(db, hooks);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var writing = claims
            ? dispatcher.SendAsync(new ReceiveProbeText(Rocket, "e-1", "c-1", "hi"), Webhook(Acme), Ct).ContinueWith(t => t.Result.Error, TaskScheduler.Default)
            : dispatcher.SendAsync(new WriteProbeProjectNote(Rocket, "plain"), Webhook(Acme), Ct).ContinueWith(t => t.Result.Error, TaskScheduler.Default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var moving = MoveAsync(db, Rocket, Globex);
        var first = await Task.WhenAny(moving, Task.Delay(TimeSpan.FromMilliseconds(750), Ct));
        release.SetResult();

        Assert.NotSame(moving, first);
        Assert.Null(await writing);
        await moving.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(claims ? "e-1" : "plain", await TextsAsync(db, Rocket));
        Assert.Equal(claims ? "acme/dedup/event:e-1>rocket" : "", await ClaimsAsync(db));
        Assert.Equal(LeveeErrors.ParentElsewhere, (await dispatcher.SendAsync(new WriteProbeProjectNote(Rocket, "after"), Webhook(Acme), Ct)).Error?.Code);
    }

    /// <summary>
    /// A connection's read of a project, past its hold: the project moved to another organization and written there since is
    /// none of what its next statement sees.
    /// </summary>
    [Fact]
    public async Task A_read_held_to_its_parent_sees_nothing_written_after_a_move_since_its_hold()
    {
        var db = await DatabaseAsync();
        var (entered, release) = (new TaskCompletionSource(), new TaskCompletionSource());
        var hooks = new ParentWorkHooks { Reading = async () => { entered.SetResult(); await release.Task; } };
        using var host = Build(db, hooks);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        Assert.True((await dispatcher.SendAsync(new WriteProbeProjectNote(Rocket, "before"), Webhook(Acme), Ct)).IsSuccess);

        var reading = dispatcher.SendAsync(new ReadProbeProjectTexts(Rocket), Webhook(Acme), Ct);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await MoveAsync(db, Rocket, Globex);
        var written = await dispatcher.SendAsync(new WriteProbeProjectNote(Rocket, "after"), Webhook(Globex), Ct);
        release.SetResult();
        var read = await reading;

        Assert.True(written.IsSuccess, written.Error?.Message);
        Assert.Equal("after,before", await TextsAsync(db, Rocket));
        Assert.Equal(new ProbeTextsRead(1, 1), read.Value);
    }

    [Fact]
    public async Task A_read_at_the_parents_level_sees_its_parents_rows_and_what_every_scope_shares_and_nothing_of_a_partitions()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        Assert.True((await dispatcher.SendAsync(new ReceiveProbeText(Rocket, "e-1", "c-1", "hi"), Webhook(Acme), Ct)).IsSuccess);
        // A send recorded in no one's scope (an unscoped operation's) and one of Rocket's: a parent's level is neither.
        await OwnerAsync(db.Owner, $"""
            insert into levee_billed_send (id, at, scope, subject, operation, provider, action) values
              (gen_random_uuid(), now(), '', 'anyone', 'probe.meter_read_unscoped', 'meter', 'reading'),
              (gen_random_uuid(), now(), '{Rocket}', 'ada', 'probe.meter_read', 'meter', 'reading');
            """);

        var seen = await dispatcher.SendAsync(new ProbeParentSees(), Webhook(Acme), Ct);
        var routed = await dispatcher.SendAsync(new RouteProbeText("c-1", "comet"), Webhook(Acme), Ct);
        var keyword = await dispatcher.SendAsync(new RouteProbeText("c-2", "comet"), Webhook(Acme), Ct);
        var otherwise = await dispatcher.SendAsync(new RouteProbeText("c-1", "zephyr"), Webhook(Globex), Ct);
        var unheld = await dispatcher.SendAsync(new ProbeParentSees(), new SystemPrincipal("platform"), Ct);

        Assert.Equal(new ProbeSeen(Keywords: 2, Plans: 2, Texts: 0, BilledSends: 0, Projects: 2, Parent: $"={Acme}"), seen.Value);
        Assert.Equal(Rocket, routed.Value.Project);
        Assert.Equal(Comet, keyword.Value.Project);
        // Globex's read finds no route of Acme's, only its own keyword.
        Assert.Equal(Zephyr, otherwise.Value.Project);
        Assert.Equal(LeveeErrors.CallerUnscoped, unheld.Error?.Code);
        // The unscoped operation's own send is still its own.
        Assert.Equal(1L, await UnscopedBilledSendsAsync(db));
    }

    private static async Task<object?> UnscopedBilledSendsAsync(Database db)
    {
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand("select set_config('levee.scope', '', true); select count(*) from levee_billed_send", connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        await reader.NextResultAsync(Ct);
        await reader.ReadAsync(Ct);
        return reader.GetInt64(0);
    }

    [Fact]
    public async Task A_read_at_the_parents_level_writes_enqueues_signals_bills_and_claims_nothing()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        async Task<Error?> Tries(string what) => (await dispatcher.SendAsync(new ProbeParentTries(what), Webhook(Acme), Ct)).Error;

        var write = await Tries("write");
        var enqueue = await Tries("enqueue");
        var signal = await Tries("signal");
        var billed = await Tries("billed");
        var claim = await Tries("claim");

        Assert.Equal(LeveeErrors.UndeclaredWrite, write?.Code);
        Assert.Equal(LeveeErrors.ParentElsewhere, enqueue?.Code);
        Assert.Contains("declares no write", signal?.Message ?? "", StringComparison.Ordinal);
        Assert.Contains("runs at its caller's parent's level", billed?.Message ?? "", StringComparison.Ordinal);
        Assert.Contains("in no partition", claim?.Message ?? "", StringComparison.Ordinal);
        Assert.Empty(_wire.Sent);
        Assert.Equal(0L, await OwnerScalarAsync(db.Owner, "select count(*) from levee_billed_send"));
        Assert.Equal(2L, await AcrossScalarAsync(db.Owner, "select count(*) from plans"));
    }

    [Fact]
    public async Task A_connection_never_enqueues_starts_subscribes_or_runs_across_every_scope_and_no_one_else_claims()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        async Task<Error?> Tries(string what) => (await dispatcher.SendAsync(new ProbeProjectTries(Rocket, what), Webhook(Acme), Ct)).Error;

        var enqueue = await Tries("enqueue");
        var start = await Tries("start");
        var find = await Tries("find");
        var watched = await dispatcher.SendAsync(new ProbeParentSees(), Webhook(Acme), Ct);
        var subscribed = await dispatcher.SubscribeAsync(new WatchProbeTexts(Rocket), Webhook(Acme), Ct);
        var across = await dispatcher.SendAsync(new CountPlatform(), Webhook(Acme), Ct);
        var member = await dispatcher.SendAsync(new ProbeMemberClaims(Rocket), new SystemPrincipal("platform"), Ct);

        Assert.True(watched.IsSuccess);
        Assert.Equal(LeveeErrors.ParentElsewhere, enqueue?.Code);
        Assert.Contains("a caller held to a parent (IParentScopedPrincipal)", start?.Message ?? "", StringComparison.Ordinal);
        Assert.Contains("looked up route conversation:any in rocket", find?.Message ?? "", StringComparison.Ordinal);
        Assert.Equal(LeveeErrors.ParentElsewhere, subscribed.Error?.Code);
        Assert.Equal(LeveeErrors.ParentElsewhere, across.Error?.Code);
        Assert.Contains("which isn't held to a parent", member.Error?.Message ?? "", StringComparison.Ordinal);
        Assert.Equal(0L, await OwnerScalarAsync(db.Owner, "select count(*) from oxbow_job"));
        Assert.Equal("", await ClaimsAsync(db));
    }

    [Fact]
    public async Task A_client_staff_connected_queues_nothing_and_the_same_write_from_their_own_session_does()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var connected = new StaffConnection("kim", "https://client.example/oauth/client.json", new HashSet<string> { "webhook" });
        async Task<Error?> Tries(Principal caller, string what) => (await dispatcher.SendAsync(new ProbeProjectTries(Rocket, what), caller, Ct)).Error;

        var enqueue = await Tries(connected, "enqueue");
        var start = await Tries(connected, "start");
        var queuedBefore = await OwnerScalarAsync(db.Owner, "select count(*) from oxbow_job");
        var own = await Tries(new StaffMember("kim", "session"), "enqueue");

        Assert.Equal((LeveeErrors.StaffConnectionQueued, ErrorKind.Forbidden), (enqueue?.Code, enqueue?.Kind));
        Assert.Equal(LeveeErrors.StaffConnectionQueued, start?.Code);
        Assert.Contains("starts the process NoteProcessInput by a client staff connected", start?.Message ?? "", StringComparison.Ordinal);
        Assert.Equal(0L, queuedBefore);
        Assert.Null(own);
        Assert.Equal(1L, await OwnerScalarAsync(db.Owner, "select count(*) from oxbow_job"));
    }

    [Fact]
    public async Task A_client_staff_connected_whose_handler_makes_nothing_of_its_refused_enqueue_writes_nothing_and_is_refused()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var connected = new StaffConnection("kim", "https://client.example/oauth/client.json", new HashSet<string> { "webhook" });

        var enqueued = await dispatcher.SendAsync(new ProbeProjectTries(Rocket, "write, enqueue, swallow"), connected, Ct);
        var started = await dispatcher.SendAsync(new ProbeProjectTries(Rocket, "write, start, swallow"), connected, Ct);
        var own = await dispatcher.SendAsync(new ProbeProjectTries(Rocket, "write, enqueue, swallow"), new StaffMember("kim", "session"), Ct);

        Assert.Equal((LeveeErrors.StaffConnectionQueued, ErrorKind.Forbidden), (enqueued.Error?.Code, enqueued.Error?.Kind));
        Assert.Equal(LeveeErrors.StaffConnectionQueued, started.Error?.Code);
        Assert.True(own.IsSuccess);
        Assert.Equal(1L, await AcrossScalarAsync(db.Owner, "select count(*) from texts where body like 'swallowed %'"));
        Assert.Equal(1L, await OwnerScalarAsync(db.Owner, "select count(*) from oxbow_job"));
    }

    /// <summary>
    /// A client staff connected is refused its enqueue or its start before what it asks is looked at: a handler that writes, then
    /// catches the mistake the same ask would be refused for from staff's own session, commits nothing of its connection's call.
    /// </summary>
    [Fact]
    public async Task A_client_staff_connected_is_refused_its_enqueue_before_its_ask_is_judged_whatever_its_handler_catches()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var connected = new StaffConnection("kim", "https://client.example/oauth/client.json", new HashSet<string> { "webhook" });

        var destructive = await dispatcher.SendAsync(new ProbeProjectTries(Rocket, "write, enqueue destructive, catch"), connected, Ct);
        var late = await dispatcher.SendAsync(new ProbeProjectTries(Rocket, "write, start late, catch"), connected, Ct);
        var own = await dispatcher.SendAsync(new ProbeProjectTries(Rocket, "write, enqueue destructive, catch"), new StaffMember("kim", "session"), Ct);

        Assert.Equal(LeveeErrors.StaffConnectionQueued, destructive.Error?.Code);
        Assert.Equal(LeveeErrors.StaffConnectionQueued, late.Error?.Code);
        Assert.True(own.IsSuccess);
        Assert.Equal(1L, await AcrossScalarAsync(db.Owner, "select count(*) from texts where body like 'caught %'"));
    }

    [Fact]
    public async Task A_projects_operation_declaring_only_a_vendors_effect_claims_and_signals_nothing()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        async Task<Error?> Tries(string what) => (await dispatcher.SendAsync(new ProbeProjectOutside(Rocket, what), Webhook(Acme), Ct)).Error;

        var claim = await Tries("claim");
        var signal = await Tries("signal");

        Assert.Equal(PartitionClaimChecks.ClaimedOutsidePartition.Format("probe.project_outside", "conversation:outside", "without declaring a write"), claim?.Message);
        Assert.Equal(SignalChecks.FromRead.Format("texts.changed", "probe.project_outside"), signal?.Message);
        Assert.Equal("", await ClaimsAsync(db));
    }

    [Fact]
    public async Task A_redelivery_to_the_same_project_is_a_duplicate_answered_without_writing()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var first = await DeliverAsync(dispatcher, Webhook(Acme), "e-1", "c-1", "rocket");
        var again = await DeliverAsync(dispatcher, Webhook(Acme), "e-1", "c-1", "rocket");

        Assert.Equal((false, true), (first.Value.Duplicate, again.Value.Duplicate));
        Assert.Equal("e-1", await TextsAsync(db, Rocket));
    }

    /// <summary>
    /// Two first texts of one conversation, each routed before the other committed, one to each project: the second's write
    /// finds the route Rocket's, rolls back its claims, and is sent there once more; both are kept where it began, and a retry
    /// of the second after its answer was lost is a duplicate wherever it's routed.
    /// </summary>
    [Fact]
    public async Task Two_first_texts_of_one_conversation_routed_apart_are_both_kept_where_it_began_and_a_retry_is_a_duplicate()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var first = await DeliverAsync(dispatcher, Webhook(Acme), "e-1", "c-1", "rocket", to: Rocket);
        var second = await DeliverAsync(dispatcher, Webhook(Acme), "e-2", "c-1", "comet", to: Comet);
        var retried = await DeliverAsync(dispatcher, Webhook(Acme), "e-2", "c-1", "comet");
        var retriedElsewhere = await DeliverAsync(dispatcher, Webhook(Acme), "e-2", "c-1", "comet", to: Comet);

        Assert.Equal((false, false, true, true), (first.Value.Duplicate, second.Value.Duplicate, retried.Value.Duplicate, retriedElsewhere.Value.Duplicate));
        Assert.Equal("e-1,e-2", await TextsAsync(db, Rocket));
        Assert.Equal("", await TextsAsync(db, Comet));
        Assert.Equal("acme/dedup/event:e-1>rocket,acme/dedup/event:e-2>rocket,acme/route/conversation:c-1>rocket", await ClaimsAsync(db));
    }

    /// <summary>
    /// The cutover a webhook makes to claims: live writes keep both claims while routing is still by keyword, a Tool backfills
    /// what came before, then routing reads the claims. A text whose answer was lost across the switch is a duplicate, and a
    /// conversation that began during the backfill keeps the project it began in.
    /// </summary>
    [Fact]
    public async Task Across_the_cutover_a_lost_answer_is_a_duplicate_and_a_conversation_begun_during_the_backfill_keeps_its_project()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        // Before claims: written, claimed by nothing.
        await OwnerAsync(db.Owner, $"select set_config('levee.platform', 'on', true); insert into texts values (gen_random_uuid(), '{Rocket}', 'e-0', 'before');");
        // Dual-write: routed by keyword, and every write claims.
        Assert.False((await DeliverAsync(dispatcher, Webhook(Acme), "e-1", "c-1", "rocket", to: Rocket)).Value.Duplicate);

        await using (var tool = new NpgsqlConnection(db.Owner))
        {
            await tool.OpenAsync(Ct);
            await using var backfill = await tool.BeginTransactionAsync(Ct);
            await LeveeOwner.AcrossScopesAsync(backfill, Ct);
            Assert.True(await LeveeOwner.BackfillClaimAsync(backfill, ClaimKind.Dedup, "event:e-0", Rocket, Ct));
            Assert.True(await LeveeOwner.BackfillClaimAsync(backfill, ClaimKind.Route, "conversation:c-0", Rocket, Ct));
            // Claimed live already: kept as it is.
            Assert.False(await LeveeOwner.BackfillClaimAsync(backfill, ClaimKind.Dedup, "event:e-1", Rocket, Ct));
            Assert.False(await LeveeOwner.BackfillClaimAsync(backfill, ClaimKind.Route, "conversation:c-1", Comet, Ct));
            // Begun while the backfill runs, in Comet, and committed first: the backfill's stale read of it doesn't move it.
            Assert.False((await DeliverAsync(dispatcher, Webhook(Acme), "e-2", "c-2", "comet", to: Comet)).Value.Duplicate);
            Assert.False(await LeveeOwner.BackfillClaimAsync(backfill, ClaimKind.Route, "conversation:c-2", Rocket, Ct));
            Assert.False(await LeveeOwner.BackfillClaimAsync(backfill, ClaimKind.Route, "conversation:c-9", "nowhere", Ct));
            await backfill.CommitAsync(Ct);
        }

        // Routing switched on: the claims decide.
        var lost = await DeliverAsync(dispatcher, Webhook(Acme), "e-1", "c-1", "comet");
        var before = await DeliverAsync(dispatcher, Webhook(Acme), "e-0", "c-0", "comet");
        var continued = await DeliverAsync(dispatcher, Webhook(Acme), "e-3", "c-0", "comet");
        var begun = await DeliverAsync(dispatcher, Webhook(Acme), "e-4", "c-2", "rocket");

        Assert.Equal((true, true, false, false), (lost.Value.Duplicate, before.Value.Duplicate, continued.Value.Duplicate, begun.Value.Duplicate));
        Assert.Equal("e-0,e-1,e-3", await TextsAsync(db, Rocket));
        Assert.Equal("e-2,e-4", await TextsAsync(db, Comet));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var tool = new NpgsqlConnection(db.Owner);
            await tool.OpenAsync(Ct);
            await using var unheld = await tool.BeginTransactionAsync(Ct);
            await LeveeOwner.BackfillClaimAsync(unheld, ClaimKind.Route, "conversation:c-5", Rocket, Ct);
        });
        Assert.Contains("isn't held across scopes", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// From alpha.6.5: a Host whose catalog reads at a parent's level doesn't start until the owner upgrades and grants again;
    /// upgraded twice, the runtime role reaches the claims only through Levee's functions.
    /// </summary>
    [Fact]
    public async Task An_installation_from_alpha_6_5_holds_a_parents_caller_once_upgraded_and_a_host_reading_at_a_parents_level_waits_for_it()
    {
        var name = $"parent_work_up_{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"create database {name}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "alpha.6.5");
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct));
        await OwnerAsync(owner, Sample.Adapters.SampleDbContext.Sql + PostgresFixture.SampleHeld);
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        var db = new Database(name, owner, new NpgsqlConnectionStringBuilder(postgres.App) { Database = name }.ConnectionString,
            new NpgsqlConnectionStringBuilder(postgres.Jobs) { Database = name }.ConnectionString);
        async Task<Exception?> StartAsync()
        {
            using var host = Build(db, billed: false, sample: true);
            var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));
            if (failure is null)
            {
                await host.StopAsync(Ct);
            }
            return failure;
        }

        var before = await StartAsync();
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        var after = await StartAsync();

        Assert.Contains("probe.parent_sees, probe.parent_tries, probe.text_route, sign_in.admit_org_client, tenant_roles.my_org_access, tenant_roles.org_define, tenant_roles.org_delete, tenant_roles.org_edit, tenant_roles.org_grant, tenant_roles.org_list run at the caller's parent's level (Level = ScopeLevel.Parent), and public's Levee schema can't hold",
            before?.Message ?? "", StringComparison.Ordinal);
        Assert.Null(after);
        Assert.Equal(true, await OwnerScalarAsync(owner, "select has_function_privilege('app', 'public.levee_partition_claim(text, text)', 'execute')"));
        Assert.Equal(true, await OwnerScalarAsync(owner, "select has_function_privilege('app', 'public.levee_scope_parent_hold(text)', 'execute')"));
        Assert.Equal(false, await OwnerScalarAsync(owner, "select has_table_privilege('app', 'public.levee_partition_claim', 'select')"));
        Assert.Equal(false, await OwnerScalarAsync(owner, "select has_table_privilege('app', 'public.levee_partition_claim', 'insert')"));
    }

    /// <summary>In a schema of Levee's own, made by Create and upgraded again, each function is qualified by it.</summary>
    [Fact]
    public async Task Levees_schema_elsewhere_holds_a_parents_caller_too()
    {
        var name = $"parent_work_schema_{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"create database {name}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            create schema levee;
            {LeveeSchema.Create("levee")}
            {LeveeSchema.Upgrade("levee")}
            create table projects (id text primary key, organization_id text not null);
            {LeveeSchema.ParentIsolation("projects", "organization_id", schema: "levee")}
            {LeveeSchema.ScopeParents("projects", "id", "organization_id", schema: "levee")}
            {LeveeSchema.Grants("app", "levee")}
            select set_config('levee.platform', 'on', true);
            insert into projects values ('{Rocket}', '{Acme}');
            """);
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.App) { Database = name }.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        async Task<object?> Scalar(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            return await command.ExecuteScalarAsync(Ct);
        }

        await Scalar($"select set_config('levee.scope', '{Rocket}', true)");
        Assert.Equal(true, await Scalar($"select levee.levee_scope_parent_hold('{Acme}')"));
        Assert.Equal(true, await Scalar("select acquired from levee.levee_partition_claim('route', 'conversation:c-1')"));
        Assert.Equal(false, await Scalar($"select levee.levee_scope_parent_hold('{Globex}')"));
    }
}
