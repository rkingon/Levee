using System.Text.Json;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>
/// The queue's two roles: the app's, which enqueues and sees only what its own transaction enqueued, each job naming the
/// caller its unit of work runs as; and the jobs role, which works the queue and reaches nothing of the app's.
/// </summary>
public sealed class JobsRoleTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build(bool work = false, Func<IServiceProvider, NpgsqlDataSource>? jobs = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(jobs ?? postgres.JobsSource, o =>
            {
                if (work)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 2 };
                }
            })
            .AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestoreMembers>();
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private static async Task<string> RunAsync(IHost host, string tenant, Principal caller, string sql, bool verbose = false) =>
        (await host.Services.GetRequiredService<Dispatcher>().SendAsync(new RunSql(tenant, sql, verbose), caller, Ct)).Value;

    [Fact]
    public async Task Inside_a_tenants_operation_the_apps_role_reads_no_queued_job_and_none_of_oxbows_other_tables()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (globex, eve) = NewTenant();
        var (acme, ada) = NewTenant();
        Assert.True((await dispatcher.SendAsync(new CreateNoteLater(globex, "theirs"), eve, Ct)).IsSuccess);
        Assert.True(await postgres.CountAsync("select count(*) from oxbow_job where args->>'subject' = $1", eve.Subject) > 0);

        Assert.Equal("0", await RunAsync(host, acme, ada, "select count(*) from oxbow_job"));
        Assert.Equal("0", await RunAsync(host, acme, ada, "with changed as (update oxbow_job set kind = kind returning 1) select count(*) from changed"));
        Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, "delete from oxbow_job"));
        Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, "update oxbow_job set state = 'cancelled'"));
        // Oxbow's schema version alone is read, as Oxbow starts in a process that only enqueues.
        foreach (var table in new[] { "oxbow_job_step", "oxbow_queue", "oxbow_periodic_job", "oxbow_batch", "oxbow_leader", "oxbow_rate_limit" })
        {
            Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, $"select count(*) from {table}"));
        }
    }

    [Fact]
    public async Task A_job_enqueued_as_the_apps_role_runs_end_to_end_on_the_jobs_roles_worker()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, ada) = NewTenant();

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNoteLater(acme, "milk"), ada, Ct);

        Assert.True(result.IsSuccess);
        const string Completed = "select count(*) from oxbow_job where state = 'completed' and args->>'subject' = $1";
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await postgres.CountAsync(Completed, ada.Subject) == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.Equal(1, await postgres.CountAsync(Completed, ada.Subject));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1 and text = 'milk'", acme));
        await host.StopAsync(Ct);
    }

    /// <summary>An envelope as raw SQL would write it, naming whoever it likes.</summary>
    private static string Forge(string kind, string subject, bool system, string? scope, string? by = null, bool? bySystem = null, string? byScope = null,
        string columns = "", string values = "")
    {
        var args = JsonSerializer.Serialize(new { operation = "notes.create", input = new { }, subject, system, scope });
        var stamp = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["levee:by"] = new { subject = by ?? subject, system = bySystem ?? system, scope = byScope ?? scope, unscoped = false },
        });
        return $"insert into oxbow_job (args, kind, metadata{columns}) values ('{args}'::jsonb, '{kind}', '{stamp}'::jsonb{values})";
    }

    [Fact]
    public async Task A_job_raw_SQL_forges_for_another_tenant_or_subject_or_as_the_system_is_refused_by_Postgres()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();
        var (globex, eve) = NewTenant();

        // As ada, in acme: what the unit of work set is who it runs as, and where.
        Assert.Equal("ok", await RunAsync(host, acme, ada, Forge("levee_operation", ada.Subject, false, null) + " returning 'ok'"));
        Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, Forge("levee_operation", eve.Subject, false, null)));
        Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, Forge("levee_operation", ada.Subject, false, globex)));
        Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, Forge("levee_operation", ada.Subject, true, null)));
        // Stamped as the caller, the envelope naming someone else: Postgres reads both.
        Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, Forge("levee_operation", eve.Subject, false, null, by: ada.Subject)));
        // No stamp at all, or a kind the worker can't hold to its caller.
        Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, "insert into oxbow_job (args, kind) values ('{}', 'levee_operation')"));
        Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, Forge("probe_ping", ada.Subject, false, null)));
        // A process held to another scope than the transaction's.
        Assert.Equal("refused: 42501", await RunAsync(host, acme, ada,
            Forge("levee_process", ada.Subject, false, globex).Replace("\"operation\"", "\"process\"", StringComparison.Ordinal)));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where args->>'subject' = $1", eve.Subject));
    }

    [Fact]
    public async Task An_enqueue_writes_only_the_columns_Oxbows_insert_names_and_a_job_waiting_to_run_in_nothing_shared()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();
        string Mine(string columns, string values) => Forge("levee_operation", ada.Subject, false, null, columns: columns, values: values);

        Assert.Equal("ok", await RunAsync(host, acme, ada, Mine(", state, queue, priority", ", 'scheduled', 'default', 2") + " returning 'ok'"));
        // The queue's own columns: never the app's to write.
        foreach (var (column, value) in new[] { ("id", "424242"), ("attempt", "3"), ("finalized_at", "now()"), ("levee_enqueued_in", "'5'"), ("errors", "'{}'") })
        {
            Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, Mine($", {column}", $", {value}")));
        }
        // What Oxbow shares across tenants: a batch's completion, a sequence's promotion, a partition's concurrency, a run.
        foreach (var (column, value) in new[] { ("batch_id", "1"), ("sequence_key", "'s'"), ("partition_key", "'p'"), ("state", "'running'"),
            ("state", "'completed'") })
        {
            Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, Mine($", {column}", $", {value}")));
        }
    }

    [Fact]
    public async Task The_owners_live_job_lookup_is_no_one_elses_to_call()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();

        Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, "select public.levee_oxbow_live_job('\\x01', '\\x01', '[]')"));
        Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, "select count(*) from (select public.levee_oxbow_enqueue()) t"));
    }

    [Fact]
    public async Task A_unique_key_one_tenant_writes_never_meets_anothers_job()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();
        var (globex, eve) = NewTenant();
        const string Key = ", unique_key, unique_states";
        var raw = $"'\\x{Guid.NewGuid():N}'::bytea";

        Assert.Equal("ok", await RunAsync(host, globex, eve, Forge("levee_operation", eve.Subject, false, null, columns: Key, values: $", {raw}, B'11111111'") + " returning 'ok'"));
        // The same key, written in another tenant's operation: a job of its own, never globex's.
        Assert.Equal("ok", await RunAsync(host, acme, ada, Forge("levee_operation", ada.Subject, false, null, columns: Key, values: $", {raw}, B'11111111'") + " returning 'ok'"));

        Assert.Equal(2, await postgres.CountAsync("select count(distinct unique_key) from oxbow_job where args->>'subject' in ($1, $2)", ada.Subject, eve.Subject));
    }

    [Fact]
    public async Task A_refused_enqueue_reads_the_same_whether_or_not_a_job_with_its_key_is_queued()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();
        var (globex, eve) = NewTenant();
        var raw = $"'\\x{Guid.NewGuid():N}'::bytea";
        // As ada, in acme, a job stamped as eve's in globex, keyed as one of hers.
        var forged = Forge("levee_operation", eve.Subject, false, null, columns: ", unique_key, unique_states", values: $", {raw}, B'11111111'");

        var before = await RunAsync(host, acme, ada, forged, verbose: true);
        Assert.Equal("ok", await RunAsync(host, globex, eve, Forge("levee_operation", eve.Subject, false, null, columns: ", unique_key, unique_states",
            values: $", {raw}, B'11111111'") + " returning 'ok'"));
        var after = await RunAsync(host, acme, ada, forged, verbose: true);

        Assert.StartsWith("refused: 42501", before, StringComparison.Ordinal);
        Assert.Equal(before, after);
        Assert.Equal("", await RunAsync(host, acme, ada, "select coalesce(current_setting('levee.oxbow_skipped', true), '')"));
    }

    [Fact]
    public async Task A_process_write_stays_held_to_its_attempt_when_the_jobs_roles_connections_are_lost()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, ada) = NewTenant();
        var gate = acme;
        try
        {
            Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartFenced(acme, gate), ada, Ct)).IsSuccess);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!FencedWriteHandler.Entered.ContainsKey(gate) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50, Ct);
            }
            Assert.True(FencedWriteHandler.Entered.ContainsKey(gate), "The process's write never began.");
            var job = await postgres.TextAsync("select id::text from oxbow_job where kind = 'levee_process' and state = 'running' and args->>'scope' = $1", acme);

            // Every backend of the jobs role gone, as a worker's connections are when its node or pooler fails.
            await postgres.ExecuteAsync("select pg_terminate_backend(pid) from pg_stat_activity where usename = 'jobs'");

            // The rescuer, taking the attempt over, still waits on the write's own transaction.
            var rescued = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(
                $"set lock_timeout = '1s'; update oxbow_job set attempted_at = now() where id = {job};"));
            Assert.Equal(PostgresErrorCodes.LockNotAvailable, rescued.SqlState);
        }
        finally
        {
            FencedWriteHandler.Gates.GetOrAdd(gate, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task An_enqueue_the_policy_refuses_meets_no_duplicate_first()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();
        var raw = $"'\\x{Guid.NewGuid():N}'::bytea";
        string Keyed(string columns = "", string values = "") =>
            Forge("levee_operation", ada.Subject, false, null, columns: ", unique_key, unique_states" + columns, values: $", {raw}, B'11111111'" + values);
        Assert.Equal("ok", await RunAsync(host, acme, ada, Keyed() + " returning 'ok'"));

        // Its own live job keyed the same, and a row the policy refuses: refused as the policy refuses it, nothing looked up.
        Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, Keyed(", state", ", 'running'")));
        Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, Keyed(", batch_id", ", 1")));
        // Admitted whole, its duplicate is found: inserted by hand, with no mark to name it by, it's refused as a duplicate.
        Assert.Equal("refused: 23505", await RunAsync(host, acme, ada, Keyed()));
    }

    [Fact]
    public async Task An_attempt_is_held_only_by_its_own_processs_writes()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, ada) = NewTenant();
        var (globex, eve) = NewTenant();
        try
        {
            Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartFenced(globex, globex), eve, Ct)).IsSuccess);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!FencedWriteHandler.Entered.ContainsKey(globex) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50, Ct);
            }
            var running = await postgres.TextAsync(
                "select id::text || '|' || to_char(attempted_at at time zone 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"') from oxbow_job where kind = 'levee_process' and state = 'running' and args->>'scope' = $1",
                globex);
            var (job, attempted) = (running.Split('|')[0], running.Split('|')[1]);

            // As ada, in acme: eve's running attempt, and one that doesn't exist, refused alike.
            Assert.Equal("refused: LVJ01", await RunAsync(host, acme, ada, $"select public.levee_oxbow_hold_attempt({job}, '{attempted}')"));
            Assert.Equal("refused: LVJ01", await RunAsync(host, acme, ada, $"select public.levee_oxbow_hold_attempt(-{job}, '{attempted}')"));
        }
        finally
        {
            FencedWriteHandler.Gates.GetOrAdd(globex, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task An_envelope_naming_its_caller_twice_under_two_namings_is_refused()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();
        var (_, eve) = NewTenant();
        var stamp = JsonSerializer.Serialize(new Dictionary<string, object?> { ["levee:by"] = new { subject = ada.Subject, system = false, scope = (string?)null, unscoped = false } });
        string Envelope(string first, string second) =>
            $$"""insert into oxbow_job (args, kind, metadata) values ('{"operation": "notes.create", "input": {}, {{first}}, {{second}}, "system": false, "scope": null}'::jsonb, 'levee_operation', '{{stamp}}'::jsonb)""";

        Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, Envelope($"\"Subject\": \"{eve.Subject}\"", $"\"subject\": \"{ada.Subject}\"")));
        Assert.Equal("refused: 42501", await RunAsync(host, acme, ada, Envelope($"\"subject\": \"{ada.Subject}\"", $"\"SUBJECT\": \"{ada.Subject}\"")));
        Assert.Equal("ok", await RunAsync(host, acme, ada, Envelope($"\"subject\": \"{ada.Subject}\"", "\"note\": 1") + " returning 'ok'"));
    }

    /// <summary>The running attempt of the process gated at <paramref name="gate"/>, as <c>id|attempted_at</c>.</summary>
    private async Task<(string Job, string Attempted)> RunningAsync(string gate)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!FencedWriteHandler.Entered.ContainsKey(gate) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50, Ct);
        }
        var running = await postgres.TextAsync(
            "select id::text || '|' || to_char(attempted_at at time zone 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"') from oxbow_job where kind = 'levee_process' and state = 'running' and args->'input'->>'gate' = $1",
            gate);
        return (running.Split('|')[0], running.Split('|')[1]);
    }

    [Fact]
    public async Task A_tenants_process_is_held_only_in_its_scope_and_a_platform_process_in_any()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, _) = NewTenant();
        var ops = new SystemPrincipal($"ops-{Guid.NewGuid():N}");
        var (confined, platform) = ($"c{Guid.NewGuid():N}", $"p{Guid.NewGuid():N}");
        try
        {
            // Started in acme: its attempt is held in acme, never from a platform transaction, its own caller's included.
            Assert.True((await dispatcher.SendAsync(new StartFenced(acme, confined), ops, Ct)).IsSuccess);
            var (job, attempted) = await RunningAsync(confined);
            var hold = $"select public.levee_oxbow_hold_attempt({job}, '{attempted}')";
            Assert.Equal("refused: LVJ01", (await dispatcher.SendAsync(new RunPlatformSql(hold), ops, Ct)).Value);
            Assert.Equal("", (await dispatcher.SendAsync(new RunSql(acme, hold), ops, Ct)).Value);

            // Started by the platform: its writes into a tenant hold it.
            Assert.True((await dispatcher.SendAsync(new StartFencedFromPlatform(acme, platform), ops, Ct)).IsSuccess);
            (job, attempted) = await RunningAsync(platform);
            Assert.Equal("", (await dispatcher.SendAsync(new RunSql(acme, $"select public.levee_oxbow_hold_attempt({job}, '{attempted}')"), ops, Ct)).Value);
        }
        finally
        {
            foreach (var gate in new[] { confined, platform })
            {
                FencedWriteHandler.Gates.GetOrAdd(gate, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
            }
        }
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await postgres.CountAsync("select count(*) from oxbow_job where kind = 'levee_process' and state = 'completed' and args->'input'->>'gate' = $1", platform) == 0
            && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.Equal(1, await postgres.CountAsync("select count(*) from oxbow_job where kind = 'levee_process' and state = 'completed' and args->'input'->>'gate' = $1", platform));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_job_whose_envelope_names_someone_its_row_doesnt_is_cancelled_by_the_worker_not_run()
    {
        using var host = Build(work: true);
        var (acme, ada) = NewTenant();
        var (globex, eve) = NewTenant();
        var input = JsonSerializer.Serialize(new CreateNote(Guid.CreateVersion7(), globex, "forged"), LeveeJson.Options);
        // Written past the insert policy (a sealed envelope it can't read is held the same way): the row says ada enqueued it.
        await using (var jobs = NpgsqlDataSource.Create(postgres.Jobs))
        {
            await using var insert = jobs.CreateCommand("insert into oxbow_job (args, kind, metadata) values ($1::jsonb, 'levee_operation', $2::jsonb)");
            insert.Parameters.AddWithValue(JsonSerializer.Serialize(new { operation = "notes.create", input = JsonDocument.Parse(input).RootElement, subject = eve.Subject, system = false, scope = (string?)null }));
            insert.Parameters.AddWithValue(JsonSerializer.Serialize(new Dictionary<string, object?> { ["levee:by"] = new { subject = ada.Subject, system = false, scope = (string?)null, unscoped = false } }));
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await host.StartAsync(Ct);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        string state;
        while ((state = await postgres.TextAsync("select coalesce(max(state::text), '') from oxbow_job where args->>'subject' = $1", eve.Subject)) is not ("cancelled" or "completed" or "discarded")
            && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        await host.StopAsync(Ct);

        Assert.Equal("cancelled", state);
        Assert.Contains("but was enqueued by " + ada.Subject, await postgres.TextAsync("select errors::text from oxbow_job where args->>'subject' = $1", eve.Subject),
            StringComparison.Ordinal);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where tenant = $1", globex));
        _ = acme;
    }

    [Fact]
    public async Task The_jobs_role_reads_the_queue_and_none_of_the_apps_tables()
    {
        await using var jobs = NpgsqlDataSource.Create(postgres.Jobs);
        await using var queue = jobs.CreateCommand("select count(*) from oxbow_job");
        await queue.ExecuteScalarAsync(Ct);

        foreach (var table in new[] { "notes", "levee_audit", "levee_idempotency" })
        {
            await using var read = jobs.CreateCommand($"select count(*) from {table}");
            var refused = await Assert.ThrowsAsync<PostgresException>(() => read.ExecuteScalarAsync(Ct));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
    }

    [Fact]
    public async Task Oxbow_working_the_queue_as_the_apps_role_is_refused_at_start()
    {
        using var host = Build(work: true, jobs: _ => NpgsqlDataSource.Create(postgres.App));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.StartsWith(JobsRoleChecks.WorkerIsApp.Format("app")[..60], refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Oxbow_working_the_queue_as_a_role_not_granted_as_the_jobs_role_is_refused_at_start()
    {
        await postgres.ExecuteAsync("do $$ begin if not exists (select from pg_roles where rolname = 'stranger') then "
            + "create role stranger login password 'stranger' nosuperuser nobypassrls; end if; end $$; grant usage on schema public to stranger;");
        var stranger = new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = "stranger", Password = "stranger" }.ConnectionString;
        using var host = Build(work: true, jobs: _ => NpgsqlDataSource.Create(stranger));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("Oxbow's data source connects as stranger, which isn't the jobs role: no levee_oxbow_worker policy names it;", refused.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("revoke update on oxbow_job from jobs", "grant update on oxbow_job to jobs", "it lacks UPDATE on public.oxbow_job")]
    [InlineData("revoke insert on oxbow_job_step from jobs", "grant insert on oxbow_job_step to jobs", "it lacks INSERT on public.oxbow_job_step")]
    [InlineData("revoke usage on sequence oxbow_job_id_seq from jobs", "grant usage on sequence oxbow_job_id_seq to jobs", "it lacks USAGE on public.oxbow_job_id_seq")]
    public async Task A_jobs_role_without_what_Oxbows_worker_needs_is_refused_at_start(string revoke, string grant, string lacks)
    {
        await postgres.ExecuteAsync(revoke);
        try
        {
            using var host = Build(work: true);

            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

            Assert.Contains("Oxbow's data source connects as jobs, which isn't the jobs role: " + lacks, refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync(grant);
        }
    }

    [Fact]
    public async Task Row_level_security_forced_on_the_queue_is_refused_at_start()
    {
        await postgres.ExecuteAsync("alter table oxbow_job force row level security;");
        try
        {
            using var host = Build(work: true);

            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

            Assert.Contains("row-level security on it is forced, so its owner, and the functions it owns, see no job", refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("alter table oxbow_job no force row level security;");
        }
    }

    [Fact]
    public async Task A_process_that_only_enqueues_needs_no_jobs_role_and_one_that_works_without_it_is_refused()
    {
        using (var enqueues = BuildEnqueueOnly(works: false))
        {
            await enqueues.StartAsync(Ct);
            var (acme, ada) = NewTenant();
            Assert.True((await enqueues.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNoteLater(acme, "later"), ada, Ct)).IsSuccess);
            Assert.Equal(1, await postgres.CountAsync("select count(*) from oxbow_job where args->>'subject' = $1", ada.Subject));
            await enqueues.StopAsync(Ct);
        }

        using var works = BuildEnqueueOnly(works: true);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => works.StartAsync(Ct));
        Assert.StartsWith("This process works Oxbow's queue or periodic jobs (default, levee_job_ends, levee_process_keys) but was given no jobs role's data source", refused.Message, StringComparison.Ordinal);
    }

    private IHost BuildEnqueueOnly(bool works)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(jobs: null, o =>
            {
                if (works)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 1 };
                }
            })
            .AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    [Fact]
    public async Task A_jobs_role_that_reaches_the_apps_tables_is_refused_at_start()
    {
        await postgres.ExecuteAsync("grant select on notes to jobs;");
        try
        {
            using var host = Build(work: true);

            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

            Assert.Contains("The jobs role jobs reaches the app's tables (notes)", refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("revoke select on notes from jobs;");
        }
    }

    [Fact]
    public async Task The_right_roles_start_and_the_apps_role_passes_its_check()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        await host.StopAsync(Ct);

        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        Assert.Empty(await JobsRoleChecks.AppAsync(app, null, new OxbowOptions(), Oxbows, Ct));
    }

    private static readonly string[] Oxbows = [.. new[] { "job", "queue", "leader", "migration", "periodic_job", "batch", "rate_limit", "job_step" }.Select(t => $"public.oxbow_{t}")];

    [Theory]
    [InlineData("grant delete on oxbow_job to app", "revoke delete on oxbow_job from app", "DELETE on oxbow_job")]
    [InlineData("grant select on oxbow_job_step to app", "revoke select on oxbow_job_step from app", "SELECT on oxbow_job_step")]
    [InlineData("grant update (state) on oxbow_job to app", "revoke update (state) on oxbow_job from app", "UPDATE on public.oxbow_job.state")]
    [InlineData("alter policy levee_oxbow_worker on oxbow_job to jobs, app", "alter policy levee_oxbow_worker on oxbow_job to jobs",
        "the policy levee_oxbow_worker on oxbow_job applies to it")]
    [InlineData("create policy app_reads_all on oxbow_job for select to app using (true)", "drop policy app_reads_all on oxbow_job",
        "the policy app_reads_all on oxbow_job applies to it")]
    [InlineData("create policy everyone on oxbow_job for select using (true)", "drop policy everyone on oxbow_job",
        "the policy everyone on oxbow_job applies to it")]
    [InlineData("grant insert (attempt) on oxbow_job to app", "revoke insert (attempt) on oxbow_job from app", "INSERT on public.oxbow_job.attempt")]
    public async Task The_apps_role_holding_more_than_enqueuing_is_refused_before_its_first_operation(string grant, string revoke, string named)
    {
        await postgres.ExecuteAsync(grant);
        try
        {
            await using var app = new NpgsqlConnection(postgres.App);
            await app.OpenAsync(Ct);
            var refused = Assert.Single(await JobsRoleChecks.AppAsync(app, null, new OxbowOptions(), Oxbows, Ct));

            Assert.StartsWith("The app's role app isn't held to enqueuing on Oxbow's queue:", refused, StringComparison.Ordinal);
            Assert.Contains(named, refused, StringComparison.Ordinal);
            Assert.Contains("Fix: as the owner, run what dotnet levee db grants <app_role> --jobs-role <jobs_role> prints.", refused, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync(revoke);
        }
    }

    [Fact]
    public async Task The_apps_role_beyond_enqueuing_fails_the_pipelines_first_operation()
    {
        await postgres.ExecuteAsync("grant delete on oxbow_job to app;");
        try
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddDbContext<BeyondDb>(o => o.UseNpgsql(postgres.App));
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddLeveePostgres<BeyondDb>();
            builder.Services.AddLeveeOxbow(postgres.JobsSource);
            using var host = builder.Build();
            await using var scope = host.Services.CreateAsyncScope();

            var refused = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
                    .BeginAsync(new WorkScope("acme", ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
            });

            Assert.Contains("The app's role app isn't held to enqueuing on Oxbow's queue: DELETE on oxbow_job", refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("revoke delete on oxbow_job from app;");
        }
    }

    private sealed class BeyondDb(DbContextOptions<BeyondDb> options) : DbContext(options);

    [Fact]
    public async Task The_apps_role_beyond_enqueuing_is_refused_at_start_when_the_app_registers_its_data_source()
    {
        await postgres.ExecuteAsync("grant select on oxbow_job_step to app;");
        try
        {
            using var host = Build(work: true);

            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

            Assert.StartsWith("The app's role app isn't held to enqueuing on Oxbow's queue: SELECT on oxbow_job_step", refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("revoke select on oxbow_job_step from app;");
        }
    }

    [Fact]
    public async Task Oxbows_tables_without_the_guard_are_refused_at_start_with_running_it_as_the_fix()
    {
        await postgres.ExecuteAsync("drop trigger levee_oxbow_enqueue on oxbow_job;");
        try
        {
            using var host = Build(work: true);

            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

            Assert.StartsWith("Oxbow's queue isn't held to who enqueues: no levee_oxbow_enqueue trigger. Fix: as the owner, run what dotnet levee db jobs-guard prints",
                refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync(OxbowSql.Guard());
        }
    }
}

/// <summary>Raw SQL in an operation, as the app's role, in its transaction: what it answers, or the code Postgres refused it with.</summary>
[Operation("probe.run_sql", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record RunSql(string Tenant, string Sql, bool Verbose = false) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>The same, across every scope: a platform operation's transaction.</summary>
[Operation("probe.run_platform_sql", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record RunPlatformSql(string Sql) : IOperation<string>;

internal sealed class RunPlatformSqlHandler(SampleDbContext db) : IOperationHandler<RunPlatformSql, string>
{
    public Task<Result<string>> HandleAsync(RunPlatformSql operation, OperationContext context, CancellationToken ct) =>
        RunSqlHandler.RunAsync(db, operation.Sql, verbose: false, ct);
}

internal sealed class RunSqlHandler(SampleDbContext db) : IOperationHandler<RunSql, string>
{
    public Task<Result<string>> HandleAsync(RunSql operation, OperationContext context, CancellationToken ct) =>
        RunAsync(db, operation.Sql, operation.Verbose, ct);

    public static async Task<Result<string>> RunAsync(SampleDbContext db, string sql, bool verbose, CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        var transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        await using (var save = connection.CreateCommand())
        {
            save.Transaction = transaction;
            save.CommandText = "savepoint probe";
            await save.ExecuteNonQueryAsync(ct);
        }
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        try
        {
            return (await command.ExecuteScalarAsync(ct))?.ToString() ?? "";
        }
        catch (PostgresException refused)
        {
            await using var back = connection.CreateCommand();
            back.Transaction = transaction;
            back.CommandText = "rollback to savepoint probe";
            await back.ExecuteNonQueryAsync(ct);
            return verbose ? $"refused: {refused.SqlState}: {refused.MessageText}" : $"refused: {refused.SqlState}";
        }
    }
}

/// <summary>Starts a <see cref="FencedProcess"/>, whose one write waits inside its transaction until a test lets it go.</summary>
[Operation("probe.start_fenced", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record StartFenced(string Tenant, string Gate) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class StartFencedHandler(IJobs jobs) : IOperationHandler<StartFenced, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartFenced operation, OperationContext context, CancellationToken ct)
    {
        await jobs.StartAsync(new FencedInput(operation.Tenant, operation.Gate), new JobOptions(MaxAttempts: 1), ct);
        return Unit.Value;
    }
}

/// <summary>The same, started by the platform: across every scope, its writes into a tenant's.</summary>
[Operation("probe.start_fenced_from_platform", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record StartFencedFromPlatform(string Tenant, string Gate) : IOperation<Unit>;

internal sealed class StartFencedFromPlatformHandler(IJobs jobs) : IOperationHandler<StartFencedFromPlatform, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartFencedFromPlatform operation, OperationContext context, CancellationToken ct)
    {
        await jobs.StartAsync(new FencedInput(operation.Tenant, operation.Gate), new JobOptions(MaxAttempts: 1), ct);
        return Unit.Value;
    }
}

public sealed record FencedInput(string Tenant, string Gate);

internal sealed class FencedProcess(Dispatcher dispatcher) : IProcess<FencedInput>
{
    public async Task RunAsync(FencedInput input, ProcessContext context, CancellationToken ct)
    {
        var written = await dispatcher.SendAsync(new FencedWrite(input.Tenant, input.Gate), context.Principal, ct);
        if (!written.IsSuccess)
        {
            throw new InvalidOperationException($"{written.Error.Code}: {written.Error.Message}");
        }
    }
}

/// <summary>A process's write that waits, its attempt already held in its transaction, until its gate opens.</summary>
[Operation("probe.fenced_write", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record FencedWrite(string Tenant, string Gate) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class FencedWriteHandler : IOperationHandler<FencedWrite, Unit>
{
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource> Gates = new();

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Entered = new();

    public async Task<Result<Unit>> HandleAsync(FencedWrite operation, OperationContext context, CancellationToken ct)
    {
        Entered[operation.Gate] = true;
        await Gates.GetOrAdd(operation.Gate, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task.WaitAsync(ct);
        return Unit.Value;
    }
}

/// <summary>Oxbow's queue at a table prefix of its own, the only one its roles reach while its app runs.</summary>
public sealed class JobsRolePrefixTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Prefix = "k9_";

    [Fact]
    public async Task A_process_queued_before_stamps_on_a_queue_of_its_own_prefix_is_stamped_there_and_runs()
    {
        var sql = new System.Text.StringBuilder("""
            do $$ declare t text; begin
              for t in select tablename from pg_tables where schemaname = 'public' and starts_with(tablename, 'oxbow_') loop
                execute format('revoke all on public.%I from app, jobs', t);
              end loop;
            end $$;
            """);
        foreach (var migration in OxbowSchema.GetMigrations(0, OxbowSchema.LatestVersion, "public", Prefix))
        {
            sql.AppendLine(migration.Sql);
        }
        sql.AppendLine(OxbowSql.Guard(Prefix)).AppendLine(OxbowSql.Grants("app", "jobs", "public", Prefix)).AppendLine(LeveeSchema.ProcessJobTable($"public.{Prefix}job"));
        await postgres.ExecuteAsync(sql.ToString());
        var tenant = $"t{Guid.CreateVersion7():N}";
        var ada = $"ada@{tenant}";

        // As a process an earlier Levee started: no stamp, on this prefix's queue.
        var queuer = Host.CreateApplicationBuilder();
        queuer.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.Jobs));
        queuer.Services.AddOxbow(o => o.TablePrefix = Prefix);
        using (var earlier = queuer.Build())
        {
            await earlier.Services.GetRequiredService<IOxbowClient>().InsertAsync(new ProcessJob(ProcessInputs.NameOf(typeof(HandedInput)),
                JsonSerializer.SerializeToElement(new HandedInput(tenant), LeveeJson.Options), ada, false, tenant), cancellationToken: Ct);
        }

        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o =>
            {
                o.TablePrefix = Prefix;
                o.Queues["default"] = new QueueOptions { MaxWorkers = 2 };
            })
            .AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestoreMembers>();
        using var host = builder.Build();
        await host.StartAsync(Ct);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await postgres.CountAsync("select count(*) from notes where tenant = $1 and text = 'handed'", tenant) == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        await host.StopAsync(Ct);

        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1 and text = 'handed'", tenant));
        Assert.Equal(1, await postgres.CountAsync($"select count(*) from {Prefix}job where kind = 'levee_process' and metadata->'levee:by'->>'subject' = $1", ada));
    }
}
