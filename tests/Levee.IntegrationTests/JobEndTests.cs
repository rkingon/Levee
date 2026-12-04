using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// A job whose operation declares a discard ends once, as Levee records it, as the app's own role: its success in its own
/// unit under its attempt's lock, or its end decided once and its discard delivered once, whatever runs it again.
/// </summary>
public sealed class JobEndTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly MeterWire _wire = new();

    public void Dispose() => _wire.Dispose();

    private IHost Build(bool seal = false, bool works = true)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddDataProtection();
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o =>
            {
                if (works)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 4 };
                }
            })
            .AddLeveeJobs(sealSecrets: seal).AddArgsEncryption(o => o.UniqueKeySecret = PostgresFixture.UniqueKeySecret)
            .AddWorkMiddleware<HoldOperationAfterRun>();
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestoreOrRefuse>();
        builder.Services.AddLeveeProvider<MeterApi>(http => http.BaseAddress = new Uri("https://meter.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _wire);
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant(string who = "ada")
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"{who}@{tenant}", tenant));
    }

    private static async Task<long> EnqueueAsync(IHost host, Member member, Guid id, EndWork work, int maxAttempts = 3, DateTimeOffset? deadline = null,
        bool reminder = false)
    {
        var queued = await host.Services.GetRequiredService<Dispatcher>()
            .SendAsync(new EnqueueMessage(id, member.Subject[(member.Subject.IndexOf('@', StringComparison.Ordinal) + 1)..], work, maxAttempts, deadline, reminder), member, Ct);
        Assert.True(queued.IsSuccess, queued.Error?.Code);
        return queued.Value;
    }

    private async Task<string> EndedAsync(long job)
    {
        var state = "";
        await StepHosts.EventuallyAsync(async () =>
            (state = await postgres.TextAsync("select coalesce(max(state::text), '') from oxbow_job where id = $1 and state in ('completed', 'cancelled', 'discarded')", job)) != "");
        Assert.True(state != "discarded", await postgres.TextAsync("select errors[array_upper(errors, 1)] ->> 'error' from oxbow_job where id = $1", job));
        return state;
    }

    private Task<string> EndAsync(long job) =>
        postgres.TextAsync("select coalesce(max(state || coalesce('|' || refused, '')), '') from levee_job_end where job_id = $1 and job_table = 'public.oxbow_job'::regclass", job);

    private Task<long> NotesAsync(Guid id) => postgres.CountAsync("select count(*) from notes where id = $1", id);

    [Fact]
    public async Task A_job_whose_attempts_are_spent_is_discarded_once_with_its_last_code()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();

        var job = await EnqueueAsync(host, ada, id, EndWork.Transient, maxAttempts: 2);

        Assert.Equal("completed", await EndedAsync(job));
        Assert.Equal("discarded", await EndAsync(job));
        Assert.Equal(2, Ends.Ran[id]);
        Assert.Equal([(JobEnd.AttemptsSpent, LeveeErrors.StoreUnavailable, false)], Ends.Of(id));
        Assert.Equal(0, await NotesAsync(id));
        // Oxbow keeps a few attempts past the app's, for runs that crash before deciding.
        Assert.Equal("5", await postgres.TextAsync("select max_attempts::text from oxbow_job where id = $1", job));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_sealed_jobs_discard_is_kept_sealed_until_its_sent()
    {
        using var host = Build(seal: true);
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();

        var job = await EnqueueAsync(host, ada, id, EndWork.Refused);

        Assert.Equal("completed", await EndedAsync(job));
        Assert.Equal("discarded", await EndAsync(job));
        Assert.Equal("true|false", await postgres.TextAsync("select sealed::text || '|' || (discard_input like '%' || $2 || '%')::text from levee_job_end where job_id = $1",
            job, tenant));
        Assert.Equal([(JobEnd.Refused, "probe.refused", false)], Ends.Of(id));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_job_past_its_deadline_is_discarded_and_its_handler_never_runs()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();

        var job = await EnqueueAsync(host, ada, id, EndWork.Succeeds, deadline: DateTimeOffset.UtcNow.AddSeconds(-1));

        Assert.Equal("completed", await EndedAsync(job));
        Assert.False(Ends.Ran.ContainsKey(id));
        Assert.Equal([(JobEnd.DeadlinePassed, LeveeErrors.JobDeadlinePassed, false)], Ends.Of(id));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_job_without_a_discard_past_its_deadline_is_cancelled_before_it_runs()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();

        var job = await EnqueueAsync(host, ada, id, EndWork.Succeeds, deadline: DateTimeOffset.UtcNow.AddSeconds(-1), reminder: true);

        Assert.Equal("cancelled", await EndedAsync(job));
        Assert.False(Ends.Ran.ContainsKey(id));
        Assert.Equal("", await EndAsync(job));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_process_started_with_a_deadline_is_refused_before_its_queued()
    {
        using var host = Build(works: false);
        var (tenant, ada) = NewTenant();

        var started = await host.Services.GetRequiredService<Dispatcher>()
            .SendAsync(new EnqueueMessage(Guid.CreateVersion7(), tenant, EndWork.Succeeds, 3, DateTimeOffset.UtcNow.AddHours(1), Process: true), ada, Ct);

        Assert.Equal(ErrorKind.Internal, started.Error?.Kind);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where kind = 'levee_process' and args::text like '%' || $1 || '%'", tenant));
    }

    /// <summary>Its success committed, the run stops before Oxbow writes it: the rerun finds it and runs nothing, discards nothing.</summary>
    [Fact]
    public async Task A_success_committed_before_its_run_ended_is_found_by_the_rerun()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        var held = HoldOperationAfterRun.Held.GetOrAdd(id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

        var job = await EnqueueAsync(host, ada, id, EndWork.Succeeds);
        await HoldOperationAfterRun.Returned.GetOrAdd(id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await postgres.ExecuteAsync($"update oxbow_job set state = 'available', scheduled_at = now() where id = {job}");
        await StepHosts.EventuallyAsync(async () => await postgres.TextAsync("select state::text from oxbow_job where id = $1", job) == "completed");
        held.SetResult();

        Assert.Equal(1, Ends.Ran[id]);
        Assert.Empty(Ends.Of(id));
        Assert.Equal("succeeded", await EndAsync(job));
        Assert.Equal(1, await NotesAsync(id));
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// An attempt held up before its unit opened, rescued, its rescuer past the job's attempts: the rescuer decides the end and
    /// discards it; the old attempt then can't hold the job, so its write never commits.
    /// </summary>
    [Fact]
    public async Task An_attempt_superseded_by_its_rescuers_end_commits_nothing()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, slow) = NewTenant("slow");
        var id = Guid.CreateVersion7();
        var restoring = RestoreOrRefuse.Held.GetOrAdd(slow.Subject, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

        var job = await EnqueueAsync(host, slow, id, EndWork.Succeeds, maxAttempts: 1);
        await StepHosts.EventuallyAsync(async () => await postgres.TextAsync("select state::text from oxbow_job where id = $1", job) == "running");
        await postgres.ExecuteAsync($"update oxbow_job set state = 'available', scheduled_at = now() where id = {job}");
        await StepHosts.EventuallyAsync(async () => await EndAsync(job) == "discarded");
        restoring.SetResult();
        await Task.Delay(500, Ct);

        Assert.False(Ends.Ran.ContainsKey(id));
        Assert.Equal(0, await NotesAsync(id));
        Assert.Equal([(JobEnd.AttemptsSpent, LeveeErrors.Cancelled, false)], Ends.Of(id));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_discard_that_failed_for_now_is_delivered_once_by_the_next_run()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();

        var job = await EnqueueAsync(host, ada, id, EndWork.DiscardWaitsOnce);

        Assert.Equal("completed", await EndedAsync(job));
        Assert.Equal("discarded", await EndAsync(job));
        Assert.Equal(2, Ends.DiscardTried[id]);
        Assert.Equal(1, Ends.Ran[id]);
        Assert.Single(Ends.Of(id));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_job_run_again_after_its_discard_was_delivered_does_nothing()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        var job = await EnqueueAsync(host, ada, id, EndWork.Refused);
        Assert.Equal("completed", await EndedAsync(job));

        await postgres.ExecuteAsync($"update oxbow_job set state = 'available', scheduled_at = now(), finalized_at = null where id = {job}");
        await StepHosts.EventuallyAsync(async () => await postgres.TextAsync("select state::text from oxbow_job where id = $1", job) == "completed"
            && await postgres.TextAsync("select attempt::text from oxbow_job where id = $1", job) == "2");

        Assert.Equal(1, Ends.Ran[id]);
        Assert.Single(Ends.Of(id));
        Assert.Equal("discarded", await EndAsync(job));
        await host.StopAsync(Ct);
    }

    [Theory]
    [InlineData(EndWork.DiscardRefused, "discard_refused|probe.refused")]
    [InlineData(EndWork.DiscardElsewhere, "discard_refused|scope.violation")]
    [InlineData(EndWork.DiscardSendsBilled, "discard_refused|internal")]
    public async Task A_discard_refused_for_good_is_recorded_refused_and_its_job_completes(EndWork work, string end)
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();

        var job = await EnqueueAsync(host, ada, id, work);

        Assert.Equal("completed", await EndedAsync(job));
        Assert.Equal(end, await EndAsync(job));
        Assert.Empty(Ends.Of(id));
        // A discard sends nothing billed: refused before anything is recorded or sent.
        Assert.Empty(_wire.Sent);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_job_whose_caller_is_restored_as_someone_else_is_refused_with_no_app_code_run()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, gone) = NewTenant("gone");
        var id = Guid.CreateVersion7();

        var job = await EnqueueAsync(host, gone, id, EndWork.Refused);

        Assert.Equal("completed", await EndedAsync(job));
        Assert.Equal("discard_refused|unauthenticated", await EndAsync(job));
        Assert.False(Ends.Ran.ContainsKey(id));
        Assert.False(Ends.DiscardTried.ContainsKey(id));
        await host.StopAsync(Ct);
    }

    /// <summary>Whether a billed send of the job's may have reached its vendor, as the rows its runs left say.</summary>
    [Theory]
    [InlineData("null, null, null, null", true)]
    [InlineData("'answered', 401, 'provider.credential_refused', true", false)]
    [InlineData("'answered', 401, 'provider.credential_refused', true|'answered', 200, null, true", true)]
    [InlineData("'unsent', 200, null, false", false)]
    [InlineData("'failed', null, 'job.deadline_passed', false", false)]
    public async Task A_discard_says_whether_a_billed_send_of_its_job_may_have_reached_its_vendor(string rows, bool reached)
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        Ends.InHandler[id] = async job =>
        {
            foreach (var row in rows.Split('|'))
            {
                await postgres.ExecuteAsync($"""
                    insert into levee_billed_send (id, at, scope, subject, operation, provider, action, outcome, status, failure, may_have_reached, job_table, job_id)
                    values (gen_random_uuid(), now(), '{tenant}', '{ada.Subject}', 'probe.send_message', 'meter', 'reading', {row}, 'public.oxbow_job', {job})
                    """);
            }
        };

        var job = await EnqueueAsync(host, ada, id, EndWork.Refused);

        Assert.Equal("completed", await EndedAsync(job));
        Assert.Equal([(JobEnd.Refused, "probe.refused", reached)], Ends.Of(id));
        await host.StopAsync(Ct);
    }

    /// <summary>The meter answered, then the operation refused and rolled back: the send's record stays, linked to the job, and may have reached.</summary>
    [Fact]
    public async Task A_billed_send_answered_before_its_operation_rolled_back_may_have_reached()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        _wire.Answers("p-1", 1m);

        var job = await EnqueueAsync(host, ada, id, EndWork.ReadsMeterThenRefuses);

        Assert.Equal("completed", await EndedAsync(job));
        Assert.Equal([(JobEnd.Refused, "probe.refused", true)], Ends.Of(id));
        Assert.Equal($"{job}", await postgres.TextAsync("select job_id::text from levee_billed_send where scope = $1", tenant));
        await host.StopAsync(Ct);
    }

    /// <summary>A pending discard whose job is cancelled or pruned before it's delivered is delivered by Levee's settling, once.</summary>
    [Theory]
    [InlineData("update oxbow_job set state = 'cancelled', finalized_at = now() where id = {0}")]
    [InlineData("delete from oxbow_job where id = {0}")]
    public async Task A_pending_discard_whose_job_is_gone_or_cancelled_is_settled(string gone)
    {
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        long job;
        using (var host = Build())
        {
            await host.StartAsync(Ct);
            job = await EnqueueAsync(host, ada, id, EndWork.DiscardWaitsUntilReleased);
            await StepHosts.EventuallyAsync(async () => await EndAsync(job) == "pending_discard" && Ends.DiscardTried.ContainsKey(id));
            await host.StopAsync(Ct);
        }
        await postgres.ExecuteAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, gone, job));
        Ends.Gate(id).SetResult();
        using var settling = Build(works: false);

        await settling.Services.GetRequiredService<JobEndings>().SettleAsync(Ct);
        var delivered = await EndAsync(job);
        await settling.Services.GetRequiredService<JobEndings>().SettleAsync(Ct);

        Assert.Equal("discarded", delivered);
        Assert.Single(Ends.Of(id));
        // Settled, it's swept once its job's row is gone; a pending one never is.
        Assert.Equal(gone.StartsWith("delete", StringComparison.Ordinal) ? "" : "discarded", await EndAsync(job));
    }

    /// <summary>
    /// An end Oxbow decided with no run of Levee's (its crash margin spent), told through its hook: recorded under the same
    /// end and its discard sent; and told again, nothing more.
    /// </summary>
    [Fact]
    public async Task An_end_oxbow_decided_is_recorded_and_discarded_through_its_hook()
    {
        using var host = Build(works: false);
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        var job = await EnqueueAsync(host, ada, id, EndWork.Refused);
        await postgres.ExecuteAsync($"update oxbow_job set state = 'discarded', attempt = max_attempts, finalized_at = now() where id = {job}");
        var queuer = Host.CreateApplicationBuilder();
        queuer.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.Jobs));
        queuer.Services.AddOxbow();
        JobRow row;
        using (var reader = queuer.Build())
        {
            row = (await reader.Services.GetRequiredService<IOxbowClient>().GetAsync(job, Ct))!;
        }
        var endings = host.Services.GetRequiredService<JobEndings>();

        await endings.AbandonedAsync(new JobDiscardContext(row, JobState.Discarded, JobDiscardReason.AttemptsExhausted, null), Ct);
        await endings.AbandonedAsync(new JobDiscardContext(row, JobState.Discarded, JobDiscardReason.AttemptsExhausted, null), Ct);

        Assert.False(Ends.Ran.ContainsKey(id));
        Assert.Equal([(JobEnd.Abandoned, LeveeErrors.Cancelled, false)], Ends.Of(id));
        Assert.Equal("discarded", await EndAsync(job));
    }

    /// <summary>A job queued before its end was kept with it: no discard, its refusal cancels it as before.</summary>
    [Fact]
    public async Task A_job_queued_without_its_end_gets_no_discard()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var input = ContractWire.Snapshot(dispatcher.Catalog.Find(typeof(SendMessage))!, new SendMessage(id, tenant, EndWork.Refused)).Value.Wire;
        var queuer = Host.CreateApplicationBuilder();
        queuer.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.Jobs));
        queuer.Services.AddOxbow();
        long job;
        using (var earlier = queuer.Build())
        {
            job = (await earlier.Services.GetRequiredService<IOxbowClient>().InsertAsync(new OperationJob("probe.send_message", input, ada.Subject, false, tenant),
                cancellationToken: Ct)).Job.Id;
        }
        await host.StartAsync(Ct);

        Assert.Equal("cancelled", await EndedAsync(job));
        Assert.Equal(1, Ends.Ran[id]);
        Assert.Empty(Ends.Of(id));
        Assert.Equal("", await EndAsync(job));
        await host.StopAsync(Ct);
    }

    /// <summary>The app's role reaches a job's end only through Levee's functions, and decides none it doesn't hold.</summary>
    [Fact]
    public async Task The_apps_role_reads_no_end_and_decides_none_without_its_attempts_lock()
    {
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using (var read = new NpgsqlCommand("select count(*) from levee_job_end", app))
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => read.ExecuteScalarAsync(Ct));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
        await using var tx = await app.BeginTransactionAsync(Ct);
        await using var decide = new NpgsqlCommand(
            "select levee_job_end_decide('public.oxbow_job'::regclass, 999999, now(), 'refused', 'x', 'Conflict', 1, false, 'probe.mark_message_failed', '{}', false, null, null)",
            app, tx);
        var held = await Assert.ThrowsAsync<PostgresException>(() => decide.ExecuteScalarAsync(Ct));
        Assert.Equal("LVJ01", held.SqlState);
    }
}
