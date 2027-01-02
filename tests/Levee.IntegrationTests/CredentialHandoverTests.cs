using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;

namespace Levee.IntegrationTests;

/// <summary>
/// A sealed credential handed to an adapter marked for it, as the app's own role: in a long step, read as its caller in a
/// short transaction of its own that has ended before the adapter uses it; in an External operation's handler, as the
/// operation loaded it. Told as that adapter's, never kept in a step's result.
/// </summary>
public sealed class CredentialHandoverTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SystemPrincipal Platform = new("cron");

    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("levee-handover-keys");

    private readonly OpeningsHeard _heard = new();

    public void Dispose() => _keys.Delete(recursive: true);

    private sealed record Database(string Name, string Owner, string App, string Jobs);

    private sealed record Running(IHost Host, CountingRing Ring, Dispatcher Dispatcher, Database Db) : IAsyncDisposable
    {
        // The start's own check of the ring opens what it seals once.
        private readonly int _baseline = Ring.Opens;

        /// <summary>Sealed credentials the ring has opened since the host started.</summary>
        public int Opens => Ring.Opens - _baseline;

        public async ValueTask DisposeAsync()
        {
            await Host.StopAsync(CancellationToken.None);
            Host.Dispose();
        }
    }

    private async Task<Running> StartAsync()
    {
        var name = $"handover_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await ScalarAsync(owner, $"""
            {OxbowSql.Sql}
            {LeveeSchema.ProcessJobTable()}
            {HandoverDb.Sql}
            {PostgresFixture.Held<HandoverDb>()}
            {PostgresFixture.Grants}
            """);
        var db = new Database(name, owner, new NpgsqlConnectionStringBuilder(app) { ApplicationName = name }.ConnectionString,
            new NpgsqlConnectionStringBuilder(postgres.Jobs) { Database = name }.ConnectionString);
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddDbContext<HandoverDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddScoped<ICliConnections, EfCliConnections>();
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<HandoverDb>();
        // The probes' context maps none of the roots the shared catalog's versioned operations edit, and none is sent here.
        builder.Services.RemoveAll<Microsoft.Extensions.Options.IValidateOptions<VersionedOperations>>();
        builder.Services.AddDataProtection().PersistKeysToFileSystem(_keys).SetApplicationName("levee-handover-tests");
        // Registered last, so it's the ring Levee is handed: the same keys, behind a store a test can take down.
        builder.Services.AddSingleton(_ => new CountingRing(DataProtectionProvider.Create(_keys, ring => ring.SetApplicationName("levee-handover-tests"))));
        builder.Services.AddSingleton<IDataProtectionProvider>(sp => sp.GetRequiredService<CountingRing>());
        builder.Services.AddSingleton<ICredentialOpenings>(_heard);
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(db.Jobs), o => o.Queues["handover"] = new QueueOptions { MaxWorkers = 4 })
            .AddLeveeJobs().AddArgsEncryption(o => o.UniqueKeySecret = PostgresFixture.UniqueKeySecret);
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestoreMembers>();
        var host = builder.Build();
        await host.StartAsync(Ct);
        return new(host, host.Services.GetRequiredService<CountingRing>(), host.Services.GetRequiredService<Dispatcher>(), db);
    }

    private static async Task<object?> ScalarAsync(string connectionString, string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var p in parameters)
        {
            command.Parameters.AddWithValue(p);
        }
        return await command.ExecuteScalarAsync(Ct);
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private static async Task<Guid> ConnectAsync(Running running, string tenant, Member member, string secret, string? region = null, string? endpoint = null)
    {
        var id = Guid.CreateVersion7();
        var connected = await running.Dispatcher.SendAsync(new ConnectCli(id, tenant, $"acct-{secret}", secret, region, endpoint), member, Ct);
        Assert.True(connected.IsSuccess, connected.Error?.Message);
        return id;
    }

    private static async Task<(string Key, long Job)> RunAsync(Running running, string tenant, Member member, Guid connection, HandoverMode mode)
    {
        var key = $"{tenant}:{mode}:{Guid.CreateVersion7():N}";
        var started = await running.Dispatcher.SendAsync(new StartCliRun(tenant, key, connection, mode), member, Ct);
        Assert.True(started.IsSuccess, started.Error?.Message);
        return (key, started.Value);
    }

    private static async Task<string> SettledAsync(Running running, long job)
    {
        var state = "";
        await StepHosts.EventuallyAsync(async () => (state = (await ScalarAsync(running.Db.Owner,
            "select coalesce(max(state::text), '') from oxbow_job where id = $1 and state in ('completed', 'cancelled', 'discarded')", job))?.ToString() ?? "") != "");
        return state;
    }

    private static async Task<string> LastErrorAsync(Running running, long job) =>
        (await ScalarAsync(running.Db.Owner, "select coalesce(errors[array_upper(errors, 1)] ->> 'error', '') from oxbow_job where id = $1", job))?.ToString() ?? "";

    [Fact]
    public async Task A_long_steps_adapter_is_handed_its_callers_credential_after_the_read_that_found_it_has_ended()
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var id = await ConnectAsync(running, tenant, ada, "key-1");

        var (key, job) = await RunAsync(running, tenant, ada, id, HandoverMode.Blocks);
        var run = HandoverRun.For(key);
        await run.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // Blocked in its use: nothing of this host's holds a transaction open, the handover's read included.
        Assert.Equal(0L, await ScalarAsync(running.Db.Owner, "select count(*) from pg_stat_activity where application_name = $1 and xact_start is not null", running.Db.Name));
        Assert.Equal(("acct-key-1", "key-1", $"public.{HandoverDb.Table}/{id:D}"), (run.Account, run.Secret, run.Connection));
        run.Release.TrySetResult();
        Assert.Equal("completed", await SettledAsync(running, job));
        var told = Assert.Single(await _heard.AtLeastAsync(1));
        Assert.Equal((CredentialOpened.Opened, typeof(CliRuns), "run", ada.Subject, tenant), (told.Outcome, told.Adapter, told.Step, told.Caller?.Subject, told.Scope?.Key));
        Assert.Null(told.Operation);
        Assert.Equal((typeof(CliConnection), HandoverDb.Table, id, "key"), (told.Root, told.Table, told.Key, told.Column));
    }

    [Fact]
    public async Task A_long_steps_result_carrying_its_handed_key_is_refused_before_its_recorded()
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var id = await ConnectAsync(running, tenant, ada, "key-of-the-result");

        var (key, job) = await RunAsync(running, tenant, ada, id, HandoverMode.Returns);

        Assert.Equal("discarded", await SettledAsync(running, job));
        Assert.Contains("Long step run's result carries the Secret of a credential handed in it", await LastErrorAsync(running, job), StringComparison.Ordinal);
        Assert.Equal(1, HandoverRun.For(key).Used);
        Assert.Equal(0L, await ScalarAsync(running.Db.Owner, "select count(*) from oxbow_job where id = $1 and (args::text like '%key-of-the-result%' or metadata::text like '%key-of-the-result%')", job));
    }

    [Fact]
    public async Task An_adapter_not_marked_or_another_than_the_steps_is_refused_and_nothing_is_opened()
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var id = await ConnectAsync(running, tenant, ada, "key-2");

        var (unmarked, first) = await RunAsync(running, tenant, ada, id, HandoverMode.Unmarked);
        var (another, second) = await RunAsync(running, tenant, ada, id, HandoverMode.Another);
        await SettledAsync(running, first);
        await SettledAsync(running, second);

        Assert.StartsWith("UnmarkedCliRuns was handed a sealed CliKey, but isn't an adapter marked for it", HandoverRun.For(unmarked).Refused, StringComparison.Ordinal);
        Assert.StartsWith("CliRuns asked for a CliConnection's credential in long step run, whose adapter is another", HandoverRun.For(another).Refused, StringComparison.Ordinal);
        Assert.Equal((0, 0, 0), (HandoverRun.For(unmarked).Used, HandoverRun.For(another).Used, running.Opens));
    }

    [Fact]
    public async Task Another_tenants_connection_isnt_there_for_a_steps_caller()
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var (other, bea) = NewTenant();
        var theirs = await ConnectAsync(running, other, bea, "key-3");

        var (key, job) = await RunAsync(running, tenant, ada, theirs, HandoverMode.Opens);
        await SettledAsync(running, job);

        var run = HandoverRun.For(key);
        Assert.Equal((LeveeErrors.ProviderCredentialUnreadable, 0, 0), (run.Error?.Code, run.Used, running.Opens));
        var told = Assert.Single(await _heard.AtLeastAsync(1));
        Assert.Equal((CredentialOpened.Unreadable, theirs, ada.Subject), (told.Outcome, told.Key, told.Caller?.Subject));
    }

    [Fact]
    public async Task A_task_left_running_asks_once_its_step_has_ended_and_is_refused()
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var id = await ConnectAsync(running, tenant, ada, "key-4");

        var (key, job) = await RunAsync(running, tenant, ada, id, HandoverMode.Late);
        await SettledAsync(running, job);

        var refused = await HandoverRun.For(key).Late.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.StartsWith("CliRuns asked for a CliConnection's credential by its key outside a long step that's running", refused, StringComparison.Ordinal);
        Assert.Equal((0, 0), (HandoverRun.For(key).Used, running.Opens));
    }

    [Fact]
    public async Task A_selected_member_missing_is_unreadable_before_its_use_and_one_not_selected_isnt_asked_for()
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var plain = await ConnectAsync(running, tenant, ada, "key-5");
        var regional = await ConnectAsync(running, tenant, ada, "key-6", region: "eu");

        var (missing, first) = await RunAsync(running, tenant, ada, plain, HandoverMode.Region);
        var (unselected, second) = await RunAsync(running, tenant, ada, plain, HandoverMode.Opens);
        var (present, third) = await RunAsync(running, tenant, ada, regional, HandoverMode.Region);
        await Task.WhenAll(SettledAsync(running, first), SettledAsync(running, second), SettledAsync(running, third));

        Assert.Equal((LeveeErrors.ProviderCredentialUnreadable, 0), (HandoverRun.For(missing).Error?.Code, HandoverRun.For(missing).Used));
        Assert.Contains("it has no Region, which CliRuns is handed", HandoverRun.For(missing).Error?.Message, StringComparison.Ordinal);
        Assert.Equal((1, "key-5"), (HandoverRun.For(unselected).Used, HandoverRun.For(unselected).Secret));
        Assert.Equal((1, "key-6"), (HandoverRun.For(present).Used, HandoverRun.For(present).Secret));
        Assert.Equal([CredentialOpened.Opened, CredentialOpened.Opened, CredentialOpened.Unreadable], (await _heard.AtLeastAsync(3)).Select(o => o.Outcome).Order());
    }

    [Fact]
    public async Task An_adapter_that_throws_having_been_handed_its_credential_is_told_opened_once()
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var id = await ConnectAsync(running, tenant, ada, "key-7");

        var (key, job) = await RunAsync(running, tenant, ada, id, HandoverMode.Throws);
        await SettledAsync(running, job);

        Assert.IsType<IOException>(HandoverRun.For(key).Thrown);
        await Task.Delay(200, Ct);
        Assert.Equal(CredentialOpened.Opened, Assert.Single(await _heard.AtLeastAsync(1)).Outcome);
    }

    [Fact]
    public async Task A_handover_waiting_on_its_attempt_when_its_step_ends_never_reaches_the_key_ring()
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var id = await ConnectAsync(running, tenant, ada, "key-8");
        var (key, job) = await RunAsync(running, tenant, ada, id, HandoverMode.Abandons);
        var run = HandoverRun.For(key);
        await run.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // The job's row held before the handover asks, so it waits on its attempt's lock; the step then ends with the process kept alive.
        await using var owner = new NpgsqlConnection(running.Db.Owner);
        await owner.OpenAsync(Ct);
        await using (var transaction = await owner.BeginTransactionAsync(Ct))
        {
            await using (var hold = new NpgsqlCommand("select 1 from oxbow_job where id = $1 for update", owner, transaction))
            {
                hold.Parameters.AddWithValue(job);
                await hold.ExecuteScalarAsync(Ct);
            }
            run.Go.TrySetResult();
            await StepHosts.EventuallyAsync(async () => (long)(await ScalarAsync(running.Db.Owner,
                "select count(*) from pg_stat_activity where application_name = $1 and wait_event_type = 'Lock'", running.Db.Name))! > 0);
            run.Release.TrySetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.Abandoned!.WaitAsync(TimeSpan.FromSeconds(30), Ct));
            await transaction.CommitAsync(Ct);
        }
        await run.StepEnded.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        run.Proceed.TrySetResult();

        Assert.Equal("completed", await SettledAsync(running, job));
        Assert.Equal((0, 0), (run.Used, running.Opens));
    }

    /// <summary>
    /// A long step's credential read once its partition has ended: refused at its unit's open, nothing opened or handed, and the
    /// run ends there, though its process goes on after the refusal; it isn't run again.
    /// </summary>
    [Fact]
    public async Task A_long_steps_credential_read_after_its_partition_ended_is_refused_and_the_run_ends()
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var id = await ConnectAsync(running, tenant, ada, "key-ended");
        var (key, job) = await RunAsync(running, tenant, ada, id, HandoverMode.Gated);
        var run = HandoverRun.For(key);
        await run.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await ScalarAsync(running.Db.Owner, EndedPartitionJobTests.StandIns + LeveeSchema.RemoveAtEnding(HandoverDb.Table));
        var closed = await running.Dispatcher.SendAsync(new CloseEndedTenant(tenant), ada, Ct);
        Assert.True(closed.IsSuccess, closed.Error?.Message);

        run.Proceed.TrySetResult();

        Assert.Equal("cancelled", await SettledAsync(running, job));
        Assert.Equal($"JobCancelException: {LeveeErrors.PartitionEnded}", await LastErrorAsync(running, job));
        Assert.Equal((LeveeErrors.PartitionEnded, 0, 0), (run.Error?.Code, run.Used, running.Opens));
        Assert.Equal(1L, await ScalarAsync(running.Db.Owner, "select attempt::bigint from oxbow_job where id = $1", job));
    }

    [Fact]
    public async Task A_superseded_attempt_is_refused_its_credential()
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var id = await ConnectAsync(running, tenant, ada, "key-9");
        var (key, job) = await RunAsync(running, tenant, ada, id, HandoverMode.Gated);
        var run = HandoverRun.For(key);
        await run.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // A rescuer has taken the run: its attempt is no longer this one.
        await ScalarAsync(running.Db.Owner, "update oxbow_job set attempted_at = attempted_at + interval '1 second' where id = $1", job);
        run.Proceed.TrySetResult();

        await StepHosts.EventuallyAsync(() => Task.FromResult(run.Thrown is not null));
        Assert.Equal("AttemptSuperseded", run.Thrown!.GetType().Name);
        Assert.Equal((0, 0), (run.Used, running.Opens));
    }

    [Fact]
    public async Task A_platform_only_connection_is_handed_to_the_platforms_step_and_no_tenants()
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        Assert.True((await running.Dispatcher.SendAsync(new ConnectPlatformCli(id, "acct-p", "key-p"), Platform, Ct)).IsSuccess);

        var platformKey = $"platform:{Guid.CreateVersion7():N}";
        var started = await running.Dispatcher.SendAsync(new StartPlatformCliRun(platformKey, id, HandoverMode.Platform), Platform, Ct);
        var (tenantKey, tenantJob) = await RunAsync(running, tenant, ada, id, HandoverMode.Platform);
        await SettledAsync(running, started.Value);
        await SettledAsync(running, tenantJob);

        Assert.Equal("key-p", HandoverRun.For(platformKey).Secret);
        Assert.Equal((LeveeErrors.ProviderCredentialUnreadable, 0), (HandoverRun.For(tenantKey).Error?.Code, HandoverRun.For(tenantKey).Used));
        var told = await _heard.AtLeastAsync(2);
        Assert.Contains(told, o => o.Outcome == CredentialOpened.Opened && o.Scope is null && o.Caller?.Subject == Platform.Subject);
    }

    [Fact]
    public async Task A_step_in_no_ones_scope_finds_no_tenants_connection()
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var id = await ConnectAsync(running, tenant, ada, "key-10");

        var key = $"unscoped:{Guid.CreateVersion7():N}";
        var started = await running.Dispatcher.SendAsync(new StartUnscopedCliRun(key, id), Platform, Ct);
        Assert.True(started.IsSuccess, started.Error?.Message);
        await SettledAsync(running, started.Value);

        Assert.Equal((LeveeErrors.ProviderCredentialUnreadable, 0), (HandoverRun.For(key).Error?.Code, HandoverRun.For(key).Used));
    }

    [Fact]
    public async Task A_table_whose_isolation_changes_while_the_host_runs_is_refused_from_the_next_handover()
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        Assert.True((await running.Dispatcher.SendAsync(new ConnectMovingCli(id, tenant, "acct-m", "key-m"), ada, Ct)).IsSuccess);

        var (before, first) = await RunAsync(running, tenant, ada, id, HandoverMode.Moving);
        await SettledAsync(running, first);
        await ScalarAsync(running.Db.Owner, $"create policy rogue_reads on {HandoverDb.MovingTable} for select using (true)");
        var (after, second) = await RunAsync(running, tenant, ada, id, HandoverMode.Moving);
        await SettledAsync(running, second);

        Assert.Equal("key-m", HandoverRun.For(before).Secret);
        Assert.StartsWith("A MovingCliConnection's credential was asked for by its key, but its table", HandoverRun.For(after).Refused, StringComparison.Ordinal);
        Assert.Equal(0, HandoverRun.For(after).Used);
    }

    /// <summary>
    /// A table held by holder after the Host started, its policies each as Levee's installer writes it or as 0.17.2 wrote it:
    /// its row, held by no one, handed, the table proven at the handover; one whose holder's policy reads Levee's holder functions
    /// and its column alone but not as Levee's does is refused before the key ring opens anything.
    /// </summary>
    [Theory]
    [InlineData("today's")]
    [InlineData("as 0.17.2 wrote it")]
    [InlineData("case-blind")]
    public async Task A_held_tables_credential_is_handed_only_where_its_holders_policy_is_levees_whole(string holder)
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        Assert.True((await running.Dispatcher.SendAsync(new ConnectMovingCli(id, tenant, "acct-h", "key-h"), ada, Ct)).IsSuccess);
        var policies = holder switch
        {
            "as 0.17.2 wrote it" => Bare.Alter("levee_scope", HandoverDb.MovingTable, Bare.Owns("tenant", Bare.Scope))
                + Bare.Alter("levee_holder", HandoverDb.MovingTable, Bare.Holder("holder")),
            "case-blind" => ReadOnce.Alter("levee_holder", HandoverDb.MovingTable,
                "public.levee_holders_any() or holder is null or lower(holder) = lower(public.levee_holder())"),
            _ => "",
        };
        await ScalarAsync(running.Db.Owner, $"""
            alter table {HandoverDb.MovingTable} add column holder text;
            {LeveeSchema.HolderIsolation(HandoverDb.MovingTable, "holder")}
            {policies}
            """);

        var (key, job) = await RunAsync(running, tenant, ada, id, HandoverMode.Moving);
        await SettledAsync(running, job);

        if (holder == "case-blind")
        {
            Assert.StartsWith("A MovingCliConnection's credential was asked for by its key, but its table", HandoverRun.For(key).Refused, StringComparison.Ordinal);
            Assert.Contains("its levee_holder policy isn't the one EnableScopeHolderIsolation writes", HandoverRun.For(key).Refused, StringComparison.Ordinal);
            Assert.Equal((0, 0), (HandoverRun.For(key).Used, running.Opens));
        }
        else
        {
            Assert.Equal("key-h", HandoverRun.For(key).Secret);
        }
    }

    [Fact]
    public async Task A_credential_held_to_its_rows_endpoint_is_never_handed()
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var id = await ConnectAsync(running, tenant, ada, "key-11", endpoint: "https://hooks.tenant.test/acme");

        var (key, job) = await RunAsync(running, tenant, ada, id, HandoverMode.Opens);
        await SettledAsync(running, job);
        var now = await running.Dispatcher.SendAsync(new RunCliNow(tenant, id), ada, Ct);

        Assert.StartsWith("CliRuns was handed", HandoverRun.For(key).Refused, StringComparison.Ordinal);
        Assert.Contains("which is held to the tenant's endpoint on its row", HandoverRun.For(key).Refused, StringComparison.Ordinal);
        Assert.Contains("which is held to the tenant's endpoint on its row", now.Value, StringComparison.Ordinal);
        Assert.Equal(0, running.Opens);
    }

    [Fact]
    public async Task An_external_handler_hands_the_credential_its_operation_loaded_and_nothing_else()
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var id = await ConnectAsync(running, tenant, ada, "key-12");

        var loaded = await running.Dispatcher.SendAsync(new RunCliNow(tenant, id), ada, Ct);
        var untracked = await running.Dispatcher.SendAsync(new RunCliNow(tenant, id, CliNowMode.Untracked), ada, Ct);
        var projected = await running.Dispatcher.SendAsync(new RunCliNow(tenant, id, CliNowMode.Projected), ada, Ct);
        var kept = await running.Dispatcher.SendAsync(new RunCliNow(tenant, id, CliNowMode.Kept), ada, Ct);
        var read = await running.Dispatcher.SendAsync(new ReadCliNow(tenant, id), ada, Ct);
        var sealedHere = await running.Dispatcher.SendAsync(new ConnectAndRunCli(Guid.CreateVersion7(), tenant, "acct-h", "key-h"), ada, Ct);

        Assert.Equal(("acct-key-12:key-12", "acct-key-12:key-12"), (loaded.Value, untracked.Value));
        Assert.StartsWith("refused: CliNow was handed a CliKey read from no row", projected.Value, StringComparison.Ordinal);
        Assert.StartsWith($"refused: CliNow was handed public.{HandoverDb.Table}/{id:D}'s credential outside the operation that loaded it", kept.Value, StringComparison.Ordinal);
        Assert.StartsWith($"refused: CliNow was handed public.{HandoverDb.Table}/{id:D}'s credential in probe.cli_now_read, which isn't External", read.Value, StringComparison.Ordinal);
        Assert.Contains("'s credential in the operation that sealed it", sealedHere.Value, StringComparison.Ordinal);
        var told = await _heard.AtLeastAsync(2);
        Assert.Equal(2, told.Count);
        Assert.All(told, o => Assert.Equal((CredentialOpened.Opened, typeof(CliNow), "probe.cli_now", (string?)null), (o.Outcome, o.Adapter, o.Operation?.Name, o.Step)));
    }

    [Fact]
    public async Task An_external_handlers_credential_that_wont_open_or_whose_key_is_out_of_reach_is_never_handed()
    {
        await using var running = await StartAsync();
        var (tenant, ada) = NewTenant();
        var from = await ConnectAsync(running, tenant, ada, "key-13");
        var to = await ConnectAsync(running, tenant, ada, "key-14");
        await ScalarAsync(running.Db.Owner, $"update {HandoverDb.Table} t set key = f.key from {HandoverDb.Table} f where f.id = '{from}' and t.id = '{to}'");

        var copied = await running.Dispatcher.SendAsync(new RunCliNow(tenant, to), ada, Ct);
        running.Ring.Unreachable = true;
        var down = await running.Dispatcher.SendAsync(new RunCliNow(tenant, from), ada, Ct);
        var missing = await running.Dispatcher.SendAsync(new RunCliNow(tenant, from, CliNowMode.Region), ada, Ct);

        Assert.Equal((LeveeErrors.ProviderCredentialUnreadable, ErrorKind.Forbidden), (copied.Error?.Code, copied.Error?.Kind));
        Assert.Contains("or its database restored or renamed", copied.Error?.Message, StringComparison.Ordinal);
        Assert.Equal((LeveeErrors.ProviderCredentialUnavailable, ErrorKind.Unavailable, true), (down.Error?.Code, down.Error?.Kind, down.Error?.Transient));
        Assert.Equal(LeveeErrors.ProviderCredentialUnavailable, missing.Error?.Code);
        Assert.Equal([CredentialOpened.Unreadable, CredentialOpened.Unavailable, CredentialOpened.Unavailable], (await _heard.AtLeastAsync(3)).Select(o => o.Outcome).Order());
    }
}
