using System.Collections.Concurrent;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Application;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>
/// A step whose write committed, run again before the step was recorded (its run died, failed, snoozed or was rescued), is
/// answered what it committed: its handler runs once, under a key made of the process, the step and what the write is.
/// </summary>
public sealed class ProcessStepKeyTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build(bool seal = false, TimeSpan? keyLifetime = null) => StepHosts.Build(postgres, seal, keyLifetime);

    private Task<long> KeysAsync(string tenant) => StepHosts.KeysAsync(postgres, tenant);

    [Theory]
    [InlineData(StepWork.FailAfterCommit)]
    [InlineData(StepWork.SnoozeAfterCommit)]
    public async Task A_step_whose_write_committed_before_its_run_ended_is_answered_what_it_committed(StepWork work)
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = StepHosts.NewTenant();

        var run = await StepHosts.RunAsync(host, ada, work);

        // Run twice; the handler once, one note; the rerun answered the note the first run made.
        Assert.Equal((2, 1), (run.Runs, run.Handled));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        Assert.Single(run.Answers.Distinct());
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_rescuer_that_reruns_a_step_whose_write_committed_is_answered_what_it_committed()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = StepHosts.NewTenant();
        var run = StepRun.For(tenant);
        run.Expect(1);

        await StepHosts.StartAsync(host, ada, StepWork.RescuedAfterCommit);
        await run.Committed.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        // What the rescuer does to a run that went quiet inside its step: the job is another attempt's now, run elsewhere.
        await StepHosts.RescueAsync(postgres, tenant);
        await run.Done.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        run.Release.SetResult();

        Assert.Equal((2, 1), (run.Runs, run.Handled));
        Assert.Single(run.Answers.Distinct());
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_step_that_sends_in_a_loop_reruns_matching_each_send_to_its_first()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = StepHosts.NewTenant();

        var run = await StepHosts.RunAsync(host, ada, StepWork.LoopFailsAfterTwo);

        // The first run sent two of three, then died; the rerun was answered those two, and sent the third.
        Assert.Equal(3, run.Handled);
        Assert.Equal(3, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_rerun_that_skips_a_send_that_failed_is_answered_each_write_that_committed()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = StepHosts.NewTenant();

        // The first run's first write was refused, its second committed; the rerun sends only the second.
        var run = await StepHosts.RunAsync(host, ada, StepWork.SkipsWhatFailed);

        Assert.Equal(1, run.HandledOf("kept"));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        Assert.Single(run.Answers.Distinct());
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_rerun_that_sends_in_another_order_is_answered_each_write_its_own_first_answer()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = StepHosts.NewTenant();

        // Sent together on the first run, which died; one after another, the other way round, on the rerun.
        var run = await StepHosts.RunAsync(host, ada, StepWork.ParallelThenReversed);

        Assert.Equal(2, run.Handled);
        Assert.Equal(2, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        Assert.All(run.AnswersByText, a => Assert.Single(a.Value.Distinct()));
        Assert.NotEqual(run.AnswersByText["x"].First(), run.AnswersByText["y"].First());
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task The_same_write_sent_twice_in_one_run_of_a_step_is_refused_before_its_handler_runs()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = StepHosts.NewTenant();

        var run = await StepHosts.RunAsync(host, ada, StepWork.SameWriteTwice);

        Assert.Equal(1, run.Handled);
        Assert.Equal([ErrorKind.Internal], run.Refused);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_write_that_failed_is_sent_again_in_the_same_run_of_its_step()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = StepHosts.NewTenant();

        var run = await StepHosts.RunAsync(host, ada, StepWork.RetriesWhatFailed);

        Assert.Empty(run.Refused);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task Two_processes_and_two_steps_never_share_a_key()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = StepHosts.NewTenant();

        // Two processes started together, each sending the same write in two steps, each step's run dying once after its
        // write committed: four writes, each its own, none twice.
        var run = await StepHosts.RunAsync(host, ada, StepWork.SameWriteInTwoSteps, processes: 2);

        Assert.Equal(4, run.Handled);
        Assert.Equal(4, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_platform_processs_step_writing_in_two_tenants_reruns_each_in_its_own()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var run = $"p{Guid.CreateVersion7():N}";
        var steps = StepRun.For(run);
        steps.Expect(1);

        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartPlatformStepWork(run), new SystemPrincipal("platform"), Ct)).IsSuccess);
        await steps.Done.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // Into a, then b, and died; on the rerun into b, then a: each answered its own first.
        Assert.Equal((1, 1), (StepRun.For($"{run}a").Handled, StepRun.For($"{run}b").Handled));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", $"{run}a"));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", $"{run}b"));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_helper_sending_with_its_own_key_in_a_step_is_held_to_the_steps_key_too()
    {
        // The helper's own key lapses before the rerun; the step's doesn't.
        using var host = Build(keyLifetime: TimeSpan.Zero);
        await host.StartAsync(Ct);
        var (_, ada) = StepHosts.NewTenant();

        var run = await StepHosts.RunAsync(host, ada, StepWork.HelperWithItsOwnKey);

        Assert.Equal((2, 1), (run.Runs, run.Handled));
        Assert.Single(run.Answers.Distinct());
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_steps_key_outlives_the_lifetime_a_callers_key_has()
    {
        // A caller's key would have lapsed before the rerun: a process's step's holds until the process's job completes.
        using var host = Build(keyLifetime: TimeSpan.Zero);
        await host.StartAsync(Ct);
        var (tenant, ada) = StepHosts.NewTenant();

        var run = await StepHosts.RunAsync(host, ada, StepWork.FailAfterCommit);

        Assert.Equal((2, 1), (run.Runs, run.Handled));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_sealed_process_replays_a_steps_secret_answer_that_it_keeps_only_sealed()
    {
        using var host = Build(seal: true);
        await host.StartAsync(Ct);
        var (tenant, ada) = StepHosts.NewTenant();

        var run = await StepHosts.RunAsync(host, ada, StepWork.IssueSecret);

        // Issued once; the rerun got the same token, which the key, still kept, holds only as ciphertext.
        Assert.Equal((2, 1), (run.Runs, run.Handled));
        var token = Assert.Single(run.Answers.Distinct());
        Assert.Equal(1, await postgres.CountAsync(
            "select count(*) from levee_idempotency where scope = $1 and starts_with(key, 'process' || chr(31)) and result is not null", tenant));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_idempotency where position($1 in coalesce(result, '')) > 0", token));
        await host.StopAsync(Ct);
    }

    [Theory]
    [InlineData(StepWork.SecretsThenReversed)]
    [InlineData(StepWork.SecretSkipped)]
    public async Task Writes_that_differ_only_in_a_secret_are_two_writes_keyed_by_the_runs_keyed_hash(StepWork work)
    {
        using var host = Build(seal: true);
        await host.StartAsync(Ct);
        var (tenant, ada) = StepHosts.NewTenant();

        // Both sent, then the run died; the rerun sends them the other way round, or the first run sent one and the rerun the other.
        var run = await StepHosts.RunAsync(host, ada, work);

        Assert.Equal((1, 1), (run.HandledOf("1111"), run.HandledOf("2222")));
        Assert.All(run.AnswersByText, a => Assert.Single(a.Value.Distinct()));
        Assert.NotEqual(run.AnswersByText["1111"].First(), run.AnswersByText["2222"].First());
        // No key holds an unkeyed digest of the write, which trying each pin would find.
        var scope = new WorkScope(tenant, false);
        foreach (var pin in (string[])["1111", "2222"])
        {
            Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_idempotency where input_hash = $1",
                Dispatcher.StepHash(scope, new NoteSecret(tenant, "same", pin), typeof(NoteSecret))));
        }
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task An_unsealed_process_cant_send_a_write_carrying_a_secret_from_a_step()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = StepHosts.NewTenant();

        var run = await StepHosts.RunAsync(host, ada, StepWork.SecretUnsealed);

        // Refused before its handler runs: its key would hold the secret's digest.
        Assert.Equal(0, run.Handled);
        Assert.Equal([ErrorKind.Internal], run.Refused);
        await host.StopAsync(Ct);
    }

    [Theory]
    [InlineData(StepWork.IssueSecretUnsealed)]
    [InlineData(StepWork.IssueSecretUnsealedWithItsOwnKey)]
    public async Task An_unsealed_process_cant_send_a_write_answering_a_secret_from_a_step(StepWork work)
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = StepHosts.NewTenant();

        var run = await StepHosts.RunAsync(host, ada, work);

        // Refused before its handler runs: a key that couldn't keep the answer would answer the rerun with nothing.
        Assert.Equal(0, run.Handled);
        Assert.Equal([ErrorKind.Internal], run.Refused);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_process_keeps_its_keys_until_oxbow_has_written_that_its_job_completed()
    {
        using var host = StepHosts.Build(postgres, holdAfterRun: true);
        await host.StartAsync(Ct);
        var (tenant, ada) = StepHosts.NewTenant();
        var run = StepRun.For(tenant);
        run.Expect(1);

        // Its step's write committed and the step failed, unrecorded; the run returned, and Oxbow hasn't written it done.
        await StepHosts.StartAsync(host, ada, StepWork.StepFailsAfterCommit);
        await run.Returned.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(1, await KeysAsync(tenant));
        // Rescued in that window: the step, unrecorded, runs again.
        await StepHosts.RescueAsync(postgres, tenant);
        await run.Done.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        HoldAfterRun.Release(tenant);

        Assert.Equal((2, 1), (run.Runs, run.Handled));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task The_sweep_takes_a_processs_keys_once_its_jobs_row_is_gone_and_no_sooner()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (done, ada) = StepHosts.NewTenant();
        var (failed, bea) = StepHosts.NewTenant();

        await StepHosts.RunAsync(host, ada, StepWork.FailAfterCommit);
        // One attempt, which commits a step's write and dies: discarded.
        await StepHosts.RunAsync(host, bea, StepWork.FailAfterCommit, maxAttempts: 1);
        await StepHosts.EventuallyAsync(async () => await StepHosts.StateAsync(postgres, done) == "completed" && await StepHosts.StateAsync(postgres, failed) == "discarded");
        Assert.Equal((1, 1), (await KeysAsync(done), await KeysAsync(failed)));

        await host.StopAsync(Ct);
        // The app's role reads none of Oxbow's table: the schema's owner does, in the sweep.
        await postgres.ExecuteAsync("revoke all on oxbow_job from app");
        try
        {
            // Completed or discarded, Oxbow may run either again: both keep their keys while their rows are there.
            await dispatcher.SweepProcessKeysAsync("public.oxbow_job", Ct);
            Assert.Equal((1, 1), (await KeysAsync(done), await KeysAsync(failed)));

            await postgres.ExecuteAsync($"delete from oxbow_job where args::text like '%{done}%'");
            await dispatcher.SweepProcessKeysAsync("public.oxbow_job", Ct);
            Assert.Equal((0, 1), (await KeysAsync(done), await KeysAsync(failed)));

            await postgres.ExecuteAsync($"delete from oxbow_job where args::text like '%{failed}%'");
            await dispatcher.SweepProcessKeysAsync("public.oxbow_job", Ct);
            Assert.Equal(0, await KeysAsync(failed));
        }
        finally
        {
            await postgres.ExecuteAsync(PostgresFixture.Grants);
        }
    }

    [Fact]
    public async Task The_sweep_refuses_a_table_the_owner_didnt_name_for_processes_keys()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = StepHosts.NewTenant();
        await StepHosts.RunAsync(host, ada, StepWork.FailAfterCommit, maxAttempts: 1);

        var swept = await Assert.ThrowsAnyAsync<Exception>(() => host.Services.GetRequiredService<Dispatcher>().SweepProcessKeysAsync("public.notes", Ct));

        Assert.Contains("isn't a job table the schema's owner named", swept.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await KeysAsync(tenant));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_completed_process_that_oxbow_runs_again_is_answered_what_its_unrecorded_step_committed()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = StepHosts.NewTenant();
        var run = StepRun.For(tenant);
        run.Expect(1);

        // Its step's write committed and the step failed, unrecorded; the process returned, completed, and was swept.
        await StepHosts.StartAsync(host, ada, StepWork.StepFailsAfterCommit);
        await StepHosts.EventuallyAsync(async () => await StepHosts.StateAsync(postgres, tenant) == "completed");
        await host.Services.GetRequiredService<Dispatcher>().SweepProcessKeysAsync("public.oxbow_job", Ct);
        // An operator runs it again.
        var id = await postgres.CountAsync("select id from oxbow_job where args::text like '%' || $1 || '%'", tenant);
        using (var scope = host.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IOxbowClient>().RetryAsync(id, Ct);
        }
        await run.Done.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal((2, 1), (run.Runs, run.Handled));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_rerun_that_writes_the_same_value_another_way_is_the_same_write()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = StepHosts.NewTenant();

        // 1.0 on the first run, which died; 1.00 on the rerun.
        var run = await StepHosts.RunAsync(host, ada, StepWork.AmountRewritten);

        Assert.Equal((2, 1), (run.Runs, run.Handled));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task The_sweep_is_a_periodic_job_of_a_process_that_works_a_queue()
    {
        using var host = Build();
        await host.StartAsync(Ct);

        await StepHosts.EventuallyAsync(async () =>
            await postgres.CountAsync("select count(*) from oxbow_periodic_job where name = 'levee_process_keys'") == 1);
        await host.StopAsync(Ct);
    }
}

/// <summary>
/// The sweep as an owner other than a superuser has it: refused, deleting nothing, wherever row-level security would hide a
/// job from the owner of Levee's functions, which would otherwise read as gone.
/// </summary>
public sealed class ProcessStepKeySweepOwnerTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("alter table oxbow_job force row level security")]
    [InlineData("alter table oxbow_job owner to jobs_owner; grant select on oxbow_job to schema_owner")]
    public async Task The_sweep_deletes_nothing_where_row_security_would_hide_a_job_from_it(string hiding)
    {
        using var host = StepHosts.Build(postgres);
        await host.StartAsync(Ct);
        var (tenant, ada) = StepHosts.NewTenant();
        await StepHosts.RunAsync(host, ada, StepWork.FailAfterCommit);
        await host.StopAsync(Ct);
        await postgres.ExecuteAsync($"""
            do $$ begin
              if not exists (select 1 from pg_roles where rolname = 'schema_owner') then
                create role schema_owner nosuperuser nobypassrls;
                create role jobs_owner nosuperuser nobypassrls;
              end if;
            end $$;
            grant usage on schema public to schema_owner, jobs_owner;
            alter table oxbow_job owner to schema_owner;
            alter table oxbow_job no force row level security;
            alter table levee_idempotency owner to schema_owner;
            alter table levee_process_job_table owner to schema_owner;
            alter function levee_idempotency_sweep_processes(regclass) owner to schema_owner;
            grant execute on function levee_platform(), levee_scope() to schema_owner;
            alter table oxbow_job enable row level security;
            {hiding};
            """);

        try
        {
            var swept = await Assert.ThrowsAnyAsync<Exception>(() => host.Services.GetRequiredService<Dispatcher>().SweepProcessKeysAsync("public.oxbow_job", Ct));

            Assert.Contains("Row-level security hides rows of public.oxbow_job", swept.ToString(), StringComparison.Ordinal);
            Assert.Equal(1, await StepHosts.KeysAsync(postgres, tenant));
        }
        finally
        {
            await postgres.ExecuteAsync("alter table oxbow_job owner to current_user; alter table oxbow_job no force row level security; alter table oxbow_job enable row level security");
        }
    }
}

/// <summary>Two Oxbow job tables in one database, whose ids are each their own.</summary>
public sealed class ProcessStepKeyTableTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_process_is_named_by_its_job_table_as_well_as_its_job()
    {
        var (tenant, ada) = StepHosts.NewTenant();

        // Two installations of Oxbow, each the role's only one while its app runs: the first process in each is its job 1,
        // and both send the same write, as the same caller, in a step of the same name.
        foreach (var (prefix, before) in ((string, string)[])[("k1_", "oxbow_"), ("k2_", "k1_")])
        {
            var sql = new System.Text.StringBuilder($$"""
                do $$ declare t text; begin
                  for t in select tablename from pg_tables where schemaname = 'public' and starts_with(tablename, '{{before}}') loop
                    execute format('revoke all on public.%I from app, jobs', t);
                  end loop;
                end $$;
                """);
            foreach (var migration in OxbowSchema.GetMigrations(0, OxbowSchema.LatestVersion, "public", prefix))
            {
                sql.AppendLine(migration.Sql);
            }
            sql.AppendLine(OxbowSql.Guard(prefix));
            sql.AppendLine(OxbowSql.Grants("app", "jobs", "public", prefix));
            sql.AppendLine(LeveeSchema.ProcessJobTable($"public.{prefix}job"));
            await postgres.ExecuteAsync(sql.ToString());
            using var host = StepHosts.Build(postgres, prefix: prefix);
            await host.StartAsync(Ct);
            StepRun.Reset(tenant);
            await StepHosts.RunAsync(host, ada, StepWork.Once);
            await host.StopAsync(Ct);
        }

        Assert.Equal("1 1", await postgres.TextAsync("select (select min(id) from k1_job where kind = 'levee_process') || ' ' || (select min(id) from k2_job where kind = 'levee_process')"));
        Assert.Equal(2, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        Assert.Equal(2, await StepHosts.KeysAsync(postgres, tenant));
    }
}

/// <summary>An installation not yet upgraded keeps no step's key: refused before the step's handler runs.</summary>
public sealed class ProcessStepKeyUpgradeTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_step_write_on_an_installation_without_its_keys_is_refused_before_its_handler_runs()
    {
        await postgres.ExecuteAsync("drop function levee_idempotency_complete(text, text, text, text)");
        using var host = StepHosts.Build(postgres);
        await host.StartAsync(Ct);
        var (_, ada) = StepHosts.NewTenant();

        var run = await StepHosts.RunAsync(host, ada, StepWork.Once);

        Assert.Equal(0, run.Handled);
        Assert.Equal([ErrorKind.Internal], run.Refused);
        await host.StopAsync(Ct);
    }
}

internal static class StepHosts
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static IHost Build(PostgresFixture postgres, bool seal = false, TimeSpan? keyLifetime = null, string? prefix = null, bool holdAfterRun = false)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddDataProtection();
        var oxbow = builder.Services.AddLeveeOxbow(postgres.JobsSource, o =>
        {
            o.Queues["default"] = new QueueOptions { MaxWorkers = 4 };
            if (prefix is not null)
            {
                o.TablePrefix = prefix;
            }
        }).AddLeveeJobs(sealSecrets: seal).AddArgsEncryption(o => o.UniqueKeySecret = PostgresFixture.UniqueKeySecret);
        if (holdAfterRun)
        {
            oxbow.AddWorkMiddleware<HoldAfterRun>();
        }
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestoreMembers>();
        var host = builder.Build();
        if (keyLifetime is { } lifetime)
        {
            host.Services.GetRequiredService<LeveeOptions>().IdempotencyKeyLifetime = lifetime;
        }
        return host;
    }

    public static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    public static async Task StartAsync(IHost host, Member ada, StepWork work, int processes = 1, int maxAttempts = 25)
    {
        var started = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartStepWork(ada.Tenant, work, processes, maxAttempts), ada, Ct);
        Assert.True(started.IsSuccess, started.Error?.Message);
    }

    public static async Task<StepRun> RunAsync(IHost host, Member ada, StepWork work, int processes = 1, int maxAttempts = 25)
    {
        var run = StepRun.For(ada.Tenant);
        run.Expect(processes);
        await StartAsync(host, ada, work, processes, maxAttempts);
        await run.Done.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        return run;
    }

    public static Task<long> KeysAsync(PostgresFixture postgres, string tenant) =>
        postgres.CountAsync("select count(*) from levee_idempotency where scope = $1 and starts_with(key, 'process' || chr(31))", tenant);

    public static Task<string> StateAsync(PostgresFixture postgres, string tenant) =>
        postgres.TextAsync($"select coalesce(max(state::text), '') from oxbow_job where kind = 'levee_process' and args::text like '%{tenant}%'");

    /// <summary>What the rescuer does: the job is another attempt's now, fetched and run again.</summary>
    public static Task RescueAsync(PostgresFixture postgres, string tenant) =>
        postgres.ExecuteAsync($"update oxbow_job set state = 'available', scheduled_at = now() where kind = 'levee_process' and args::text like '%{tenant}%'");

    public static async Task EventuallyAsync(Func<Task<bool>> holds)
    {
        for (var waited = 0; !await holds(); waited++)
        {
            Assert.True(waited < 200, "it never held");
            await Task.Delay(50, Ct);
        }
    }
}

/// <summary>Retries a failed attempt at once, so a run that dies is rerun within the test.</summary>
internal sealed class RetrySoon : IRetryPolicy
{
    public DateTimeOffset NextRetry(JobRow job) => DateTimeOffset.UtcNow.AddMilliseconds(50);
}

/// <summary>Holds a process's first attempt after its run returned, before Oxbow writes how it ended: the window a rescue can fall in.</summary>
internal sealed class HoldAfterRun : IJobWorkMiddleware
{
    private static readonly ConcurrentDictionary<string, TaskCompletionSource> Held = new();

    public static void Release(string tenant) => Held.GetOrAdd(tenant, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    public async Task InvokeAsync(JobContext context, JobWorkDelegate next)
    {
        await next(context);
        if (context.Args is ProcessJob { Input: var input } && input.TryGetProperty("tenant", out var named) && named.GetString() is { } tenant
            && context.Job.Attempt == 1)
        {
            StepRun.For(tenant).Returned.TrySetResult();
            await Held.GetOrAdd(tenant, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
    }
}

public enum StepWork
{
    Once,
    FailAfterCommit,
    SnoozeAfterCommit,
    RescuedAfterCommit,
    LoopFailsAfterTwo,
    SkipsWhatFailed,
    ParallelThenReversed,
    SameWriteTwice,
    RetriesWhatFailed,
    SameWriteInTwoSteps,
    HelperWithItsOwnKey,
    IssueSecret,
    IssueSecretUnsealed,
    IssueSecretUnsealedWithItsOwnKey,
    StepFailsAfterCommit,
    AmountRewritten,
    SecretsThenReversed,
    SecretSkipped,
    SecretUnsealed,
}

/// <summary>A write carrying a secret in its input: two that differ only in it are two writes.</summary>
[Operation("probe.note_secret", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record NoteSecret(string Tenant, string Text, [property: Secret] string Pin) : IOperation<Guid>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class NoteSecretHandler : IOperationHandler<NoteSecret, Guid>
{
    public Task<Result<Guid>> HandleAsync(NoteSecret operation, OperationContext context, CancellationToken ct)
    {
        StepRun.For(operation.Tenant).Handle(operation.Pin);
        return Task.FromResult<Result<Guid>>(context.NewId());
    }
}

/// <summary>A write of an amount, which a handler run again would charge again.</summary>
[Operation("probe.charge_amount", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ChargeAmount(string Tenant, decimal Amount) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ChargeAmountHandler : IOperationHandler<ChargeAmount, Unit>
{
    public Task<Result<Unit>> HandleAsync(ChargeAmount operation, OperationContext context, CancellationToken ct)
    {
        StepRun.For(operation.Tenant).Handle("charge");
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>A write that makes what it writes fresh each time its handler runs: what a rerun's second run would duplicate.</summary>
[Operation("probe.note_fresh", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["probe.refused"])]
public sealed record NoteFresh(string Tenant, string Text) : IOperation<Guid>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class NoteFreshHandler(INotes notes) : IOperationHandler<NoteFresh, Guid>
{
    public Task<Result<Guid>> HandleAsync(NoteFresh operation, OperationContext context, CancellationToken ct)
    {
        // "refuse" always is; "flaky" is the first time each tenant sends it.
        if (operation.Text == "refuse" || (operation.Text == "flaky" && StepRun.For(operation.Tenant).FirstFlake()))
        {
            return Task.FromResult<Result<Guid>>(Error.Conflict("probe.refused", "Refused."));
        }
        var id = context.NewId();
        notes.Add(Note.Create(id, operation.Tenant, NoteText.From(operation.Text).Value, context.Now));
        StepRun.For(operation.Tenant).Handle(operation.Text);
        return Task.FromResult<Result<Guid>>(id);
    }
}

[Operation("probe.issue_fresh_key", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record IssueFreshKey(string Tenant) : IOperation<IssuedKey>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class IssueFreshKeyHandler : IOperationHandler<IssueFreshKey, IssuedKey>
{
    public Task<Result<IssuedKey>> HandleAsync(IssueFreshKey operation, OperationContext context, CancellationToken ct)
    {
        StepRun.For(operation.Tenant).Handle("key");
        return Task.FromResult<Result<IssuedKey>>(new IssuedKey($"key-{context.NewId():N}"));
    }
}

[Operation("probe.start_step_work", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record StartStepWork(string Tenant, StepWork Work, int Processes, int MaxAttempts) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record StepWorkInput(string Tenant, StepWork Work, int Copy, int MaxAttempts);

internal sealed class StartStepWorkHandler(IJobs jobs) : IOperationHandler<StartStepWork, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartStepWork operation, OperationContext context, CancellationToken ct)
    {
        for (var copy = 0; copy < operation.Processes; copy++)
        {
            await jobs.StartAsync(new StepWorkInput(operation.Tenant, operation.Work, copy, operation.MaxAttempts), new JobOptions(MaxAttempts: operation.MaxAttempts), ct);
        }
        return Unit.Value;
    }
}

/// <summary>Each run of a process: a step that writes, and on its first run ends before the step is recorded.</summary>
internal sealed class StepWorkProcess(Dispatcher dispatcher) : IProcess<StepWorkInput>
{
    private static InvalidOperationException Died() => new("The run died after its step's write committed.");

    public async Task RunAsync(StepWorkInput input, ProcessContext context, CancellationToken ct)
    {
        var run = StepRun.For(input.Tenant);
        var first = run.Ran(input.Copy) == 1;
        Task<Result<Guid>> Note(string text, CancellationToken token) => context.SendAsync(new NoteFresh(input.Tenant, text), token);
        switch (input.Work)
        {
            case StepWork.Once:
                var once = await context.StepAsync("note it", token => Note("once", token), ct);
                if (!once.IsSuccess)
                {
                    run.Refuse(once.Error.Kind);
                }
                break;
            case StepWork.FailAfterCommit or StepWork.SnoozeAfterCommit:
                await context.StepAsync("note it", async token =>
                {
                    var noted = await Note("once", token);
                    run.Answer("once", noted.Value.ToString());
                    if (first)
                    {
                        if (input.MaxAttempts == 1)
                        {
                            run.Finished(input.Copy);
                        }
                        if (input.Work == StepWork.SnoozeAfterCommit)
                        {
                            context.Snooze(TimeSpan.FromMilliseconds(50));
                        }
                        throw Died();
                    }
                    return noted;
                }, ct);
                break;
            case StepWork.RescuedAfterCommit:
                await context.StepAsync("note it", async token =>
                {
                    var noted = await Note("once", token);
                    run.Answer("once", noted.Value.ToString());
                    if (first)
                    {
                        run.Committed.TrySetResult();
                        await run.Release.Task.WaitAsync(token);
                    }
                    return noted;
                }, ct);
                if (!first)
                {
                    run.Finished(input.Copy);
                }
                return;
            case StepWork.LoopFailsAfterTwo:
                await context.StepAsync("note each", async token =>
                {
                    string[] texts = ["one", "two", "three"];
                    for (var i = 0; i < texts.Length; i++)
                    {
                        _ = (await Note(texts[i], token)).Value;
                        if (first && i == 1)
                        {
                            throw Died();
                        }
                    }
                    return Result<Unit>.Success(Unit.Value);
                }, ct);
                break;
            case StepWork.SkipsWhatFailed:
                await context.StepAsync("note what holds", async token =>
                {
                    if (first && (await Note("refuse", token)).IsSuccess)
                    {
                        throw new InvalidOperationException("A refused write succeeded.");
                    }
                    var kept = await Note("kept", token);
                    run.Answer("kept", kept.Value.ToString());
                    return first ? throw Died() : kept;
                }, ct);
                break;
            case StepWork.ParallelThenReversed:
                await context.StepAsync("note both", async token =>
                {
                    string[] texts = first ? ["x", "y"] : ["y", "x"];
                    var noted = first
                        ? await Task.WhenAll(texts.Select(t => Note(t, token)))
                        : [await Note(texts[0], token), await Note(texts[1], token)];
                    for (var i = 0; i < texts.Length; i++)
                    {
                        run.Answer(texts[i], noted[i].Value.ToString());
                    }
                    return first ? throw Died() : Result<Unit>.Success(Unit.Value);
                }, ct);
                break;
            case StepWork.SameWriteTwice:
                await context.StepAsync("note it twice", async token =>
                {
                    _ = (await Note("same", token)).Value;
                    var again = await Note("same", token);
                    if (!again.IsSuccess)
                    {
                        run.Refuse(again.Error.Kind);
                    }
                    return Result<Unit>.Success(Unit.Value);
                }, ct);
                break;
            case StepWork.RetriesWhatFailed:
                await context.StepAsync("note it, trying again", async token =>
                {
                    var noted = await Note("flaky", token);
                    if (!noted.IsSuccess)
                    {
                        noted = await Note("flaky", token);
                    }
                    if (!noted.IsSuccess)
                    {
                        run.Refuse(noted.Error.Kind);
                    }
                    return Result<Unit>.Success(Unit.Value);
                }, ct);
                break;
            case StepWork.SameWriteInTwoSteps:
                foreach (var step in (string[])["note it", "note it again"])
                {
                    await context.StepAsync(step, async token =>
                    {
                        var noted = await Note("same", token);
                        return run.Stepped(input.Copy, step) == 1 ? throw Died() : noted;
                    }, ct);
                }
                break;
            case StepWork.HelperWithItsOwnKey:
                await context.StepAsync("note it by a helper", async token =>
                {
                    // A helper handed the principal, which sends with a key of its own.
                    var noted = await dispatcher.SendAsync(new NoteFresh(input.Tenant, "once"), context.Principal, "the helper's own key", token);
                    run.Answer("once", noted.Value.ToString());
                    return first ? throw Died() : noted;
                }, ct);
                break;
            case StepWork.IssueSecret or StepWork.IssueSecretUnsealed or StepWork.IssueSecretUnsealedWithItsOwnKey:
                var issued = await context.StepAsync("issue a key", async token =>
                {
                    var key = input.Work == StepWork.IssueSecretUnsealedWithItsOwnKey
                        ? await dispatcher.SendAsync(new IssueFreshKey(input.Tenant), context.Principal, "the helper's own key", token)
                        : await context.SendAsync(new IssueFreshKey(input.Tenant), token);
                    if (!key.IsSuccess)
                    {
                        return key.Error;
                    }
                    run.Answer("key", key.Value.Token);
                    return first ? throw Died() : Result<bool>.Success(true);
                }, ct);
                if (!issued.IsSuccess)
                {
                    run.Refuse(issued.Error.Kind);
                }
                break;
            case StepWork.AmountRewritten:
                await context.StepAsync("charge it", async token =>
                {
                    var charged = await context.SendAsync(new ChargeAmount(input.Tenant, first ? 1.0m : 1.00m), token);
                    return first ? throw Died() : charged;
                }, ct);
                break;
            case StepWork.SecretsThenReversed or StepWork.SecretSkipped or StepWork.SecretUnsealed:
                var noted = await context.StepAsync("note each pin", async token =>
                {
                    string[] pins = input.Work switch
                    {
                        StepWork.SecretsThenReversed => first ? ["1111", "2222"] : ["2222", "1111"],
                        StepWork.SecretSkipped => first ? ["1111"] : ["2222"],
                        _ => ["1111"],
                    };
                    foreach (var pin in pins)
                    {
                        var sent = await context.SendAsync(new NoteSecret(input.Tenant, "same", pin), token);
                        if (!sent.IsSuccess)
                        {
                            return sent.Error;
                        }
                        run.Answer(pin, sent.Value.ToString());
                    }
                    return first && input.Work != StepWork.SecretUnsealed ? throw Died() : Result<Unit>.Success(Unit.Value);
                }, ct);
                if (!noted.IsSuccess)
                {
                    run.Refuse(noted.Error.Kind);
                }
                break;
            case StepWork.StepFailsAfterCommit:
                // The step's failure is left unrecorded, and the process returns: completed, once Oxbow writes it so.
                await context.StepAsync("note it, then fail", async token =>
                {
                    _ = (await Note("once", token)).Value;
                    return Result<Unit>.Failure(Error.Unavailable("probe.later", "Not now."));
                }, ct);
                if (!first)
                {
                    run.Finished(input.Copy);
                }
                return;
        }
        run.Finished(input.Copy);
    }
}

/// <summary>Starts, as the platform, a process whose step writes into two tenants.</summary>
[Operation("probe.start_platform_step_work", "platform", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true)]
public sealed record StartPlatformStepWork(string Run) : IOperation<Unit>;

public sealed record PlatformStepInput(string Run);

internal sealed class StartPlatformStepWorkHandler(IJobs jobs) : IOperationHandler<StartPlatformStepWork, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartPlatformStepWork operation, OperationContext context, CancellationToken ct)
    {
        await jobs.StartAsync(new PlatformStepInput(operation.Run), null, ct);
        return Unit.Value;
    }
}

/// <summary>Into a, then b, dying after; on the rerun into b, then a.</summary>
internal sealed class PlatformStepProcess : IProcess<PlatformStepInput>
{
    public async Task RunAsync(PlatformStepInput input, ProcessContext context, CancellationToken ct)
    {
        var run = StepRun.For(input.Run);
        var first = run.Ran(0) == 1;
        await context.StepAsync("note in both", async token =>
        {
            foreach (var tenant in first ? [$"{input.Run}a", $"{input.Run}b"] : (string[])[$"{input.Run}b", $"{input.Run}a"])
            {
                _ = (await context.SendAsync(new NoteFresh(tenant, "same"), token)).Value;
            }
            return first ? throw new InvalidOperationException("The run died after its step's writes committed.") : Result<Unit>.Success(Unit.Value);
        }, ct);
        run.Finished(0);
    }
}

/// <summary>What a tenant's processes did: their runs, their handlers' runs, what each step was answered.</summary>
internal sealed class StepRun
{
    private static readonly ConcurrentDictionary<string, StepRun> All = new();

    private readonly ConcurrentDictionary<int, int> _runs = new();
    private readonly ConcurrentDictionary<(int, string), int> _steps = new();
    private readonly ConcurrentDictionary<int, bool> _finished = new();
    private readonly ConcurrentDictionary<string, int> _handled = new();
    private int _flakes;
    private int _expected;

    public static StepRun For(string tenant) => All.GetOrAdd(tenant, _ => new StepRun());

    public static void Reset(string tenant) => All.TryRemove(tenant, out _);

    public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Committed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Returned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Runs => _runs.Values.Sum();

    public int Handled => _handled.Values.Sum();

    public int HandledOf(string text) => _handled.GetValueOrDefault(text);

    public ConcurrentDictionary<string, ConcurrentBag<string>> AnswersByText { get; } = new();

    public IEnumerable<string> Answers => AnswersByText.Values.SelectMany(a => a);

    public ConcurrentBag<ErrorKind> Refused { get; } = [];

    public void Expect(int processes) => _expected = processes;

    public int Ran(int copy) => _runs.AddOrUpdate(copy, 1, (_, n) => n + 1);

    public int Stepped(int copy, string step) => _steps.AddOrUpdate((copy, step), 1, (_, n) => n + 1);

    public bool FirstFlake() => Interlocked.Increment(ref _flakes) == 1;

    public void Handle(string text) => _handled.AddOrUpdate(text, 1, (_, n) => n + 1);

    public void Answer(string text, string answer) => AnswersByText.GetOrAdd(text, _ => []).Add(answer);

    public void Refuse(ErrorKind kind) => Refused.Add(kind);

    /// <summary>A process's copy is done: it returned, or its one attempt ended.</summary>
    public void Finished(int copy)
    {
        if (_finished.TryAdd(copy, true) && _finished.Count == _expected)
        {
            Done.TrySetResult();
        }
    }
}

/// <summary>
/// An installation from alpha.4.2 with jobs, as its own <c>dotnet levee db schema --jobs</c> and grants made it, brought up
/// to date as the changelog says (<c>LeveeSchema.Upgrade</c>, then the grants): its job table is named for processes' keys.
/// </summary>
public sealed class ProcessStepKeyUpgradeFromAlpha42Tests
{
    [Fact]
    public async Task The_upgrade_names_oxbows_job_table_so_its_processes_keys_are_swept()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var container = new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine").Build();
        await container.StartAsync(ct);
        async Task AsOwner(string sql)
        {
            await using var connection = new NpgsqlConnection(container.GetConnectionString());
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(ct);
        }
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "alpha.4.2");
        await AsOwner("create role app login password 'app' nosuperuser nobypassrls nocreatedb nocreaterole; create role jobs login password 'jobs' nosuperuser nobypassrls nocreatedb nocreaterole; revoke create on schema public from public;");
        await AsOwner(await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), ct));
        await AsOwner(await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), ct));

        await AsOwner(LeveeSchema.Upgrade());
        await AsOwner(OxbowSql.Guard());
        await AsOwner(PostgresFixture.Grants);

        // A key a process whose job is gone kept, swept by the app's role through Levee's function.
        await AsOwner("""
            insert into levee_idempotency (scope, subject, operation, key, input_hash, result, expires_at)
            values ('', 'ada', 'notes.create', 'process' || chr(31) || 'public.oxbow_job' || chr(31) || '999' || chr(31) || 'x', '\x00', '{}', 'infinity');
            """);
        await using var app = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Username = "app", Password = "app" }.ConnectionString);
        await app.OpenAsync(ct);
        await using (var sweep = new NpgsqlCommand(
            "begin; select set_config('levee.platform', 'on', true); select levee_idempotency_sweep_processes('public.oxbow_job'); commit;", app))
        {
            await sweep.ExecuteNonQueryAsync(ct);
        }
        await using var owner = new NpgsqlConnection(container.GetConnectionString());
        await owner.OpenAsync(ct);
        await using var left = new NpgsqlCommand("select count(*) from levee_idempotency", owner);
        Assert.Equal(0L, await left.ExecuteScalarAsync(ct));
    }
}
