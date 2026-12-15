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

    /// <param name="declares">False for a Host whose catalog declares no discard now: one deployed after the last was removed.</param>
    /// <param name="sink">Where a Host under dev would send its traces: the test's, so each attempt's record is read back.</param>
    private IHost Build(bool seal = false, bool works = true, bool declares = true, DevSink? sink = null)
    {
        var builder = Host.CreateApplicationBuilder();
        if (sink is not null)
        {
            builder.Services.AddSingleton(sink);
        }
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
        if (!declares)
        {
            builder.Services.AddSingleton(new JobEndsUsed(new OperationCatalog([])));
        }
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

    /// <summary>The job queued again, its envelope's discard renamed: what a run sees once its operation declares another, or none.</summary>
    private Task RequeueUndeclaredAsync(long job) => postgres.ExecuteAsync($"""
        update oxbow_job set state = 'available', scheduled_at = now(), finalized_at = null,
          args = (select jsonb_object_agg(k, case when lower(k) = 'ending'
                    then (select jsonb_object_agg(d, case when lower(d) = 'discard' then to_jsonb('probe.retired_discard'::text) else w end) from jsonb_each(v) i(d, w))
                    else v end)
                  from jsonb_each(args) o(k, v))
        where id = {job}
        """);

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
    public async Task Each_attempt_of_a_refused_job_whose_discard_waits_once_is_traced_as_its_worker_ended_it_as_its_caller()
    {
        using var sink = new TraceSink();
        using var host = Build(sink: sink);
        await host.StartAsync(Ct);
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();

        var job = await EnqueueAsync(host, ada, id, EndWork.DiscardWaitsOnce);

        Assert.Equal("completed", await EndedAsync(job));
        // The tenant's own, by who ran it: a job another test left queued may run here too.
        var attempts = sink.Traces.Where(t => t.Operation == "probe.send_message" && t.Principal.Subject == ada.Subject).OrderBy(t => t.StartedAt).ToList();
        Assert.Equal(2, attempts.Count);
        // Refused, then put back as its discard waited: a snooze, not the refusal, as the queue was told.
        Assert.Contains(attempts[0].Steps, s => s.Name == DevStepName.Handler);
        Assert.Equal(new DevOutcome(DevStatus.Ok, null, null, null, null), attempts[0].Outcome);
        // Resumed to deliver its pending discard, a call of its own: the attempt is its caller's from where it was restored.
        Assert.DoesNotContain(attempts[1].Steps, s => s.Name == DevStepName.Handler);
        Assert.Equal((ada.Subject, DevPrincipalKind.Member), (attempts[1].Principal.Subject, attempts[1].Principal.Kind));
        Assert.Contains(sink.Traces, t => t.Operation == "probe.mark_message_failed" && t.ParentCallId == attempts[1].CallId && t.Outcome.Status == DevStatus.Ok);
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

    /// <summary>
    /// An unbilled keyed send the run handed over and never heard back from may have reached the meter, and the end says so; a
    /// run that only read it reached nothing that matters to its end.
    /// </summary>
    [Theory]
    [InlineData(EndWork.PinsThenRefuses, true)]
    [InlineData(EndWork.EchoesThenRefuses, false)]
    public async Task A_discard_says_whether_an_unbilled_send_its_run_handed_over_may_have_reached_its_vendor(EndWork work, bool reached)
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        for (var i = 0; i < 5; i++)
        {
            _wire.Then(_ => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.ConnectionError, "The answer was lost.")));
        }

        var job = await EnqueueAsync(host, ada, id, work, maxAttempts: 1);

        Assert.Equal("completed", await EndedAsync(job));
        Assert.Equal([(JobEnd.Refused, "probe.refused", reached)], Ends.Of(id));
        Assert.NotEmpty(_wire.Sent);
        await host.StopAsync(Ct);
    }

    /// <summary>A mark that can't be kept sends nothing: the send answers the store unavailable, and the end says nothing reached the meter.</summary>
    [Fact]
    public async Task An_unbilled_keyed_send_whose_mark_cant_be_kept_is_never_handed_over()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        const string Reach = "function public.levee_job_end_reach(regclass, bigint, timestamptz)";
        Ends.InHandler[id] = _ => postgres.ExecuteAsync($"revoke execute on {Reach} from app");
        try
        {
            var job = await EnqueueAsync(host, ada, id, EndWork.PinsThenRefuses, maxAttempts: 1);

            Assert.Equal("completed", await EndedAsync(job));
        }
        finally
        {
            await postgres.ExecuteAsync($"grant execute on {Reach} to app");
        }
        Assert.Equal(LeveeErrors.StoreUnavailable, Ends.Pinned[id]);
        Assert.Empty(_wire.Sent);
        Assert.Equal([(JobEnd.Refused, "probe.refused", false)], Ends.Of(id));
        await host.StopAsync(Ct);
    }

    /// <summary>The mark is Levee's bookkeeping, held to the running attempt and the caller it runs as: nothing else marks a job.</summary>
    [Fact]
    public async Task Only_the_running_attempt_as_its_caller_marks_its_job_as_having_reached_a_vendor()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        var said = new List<string>();
        Ends.InHandler[id] = async job =>
        {
            var attempted = DateTimeOffset.Parse(await postgres.TextAsync(
                "select to_char(attempted_at at time zone 'utc', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"') from oxbow_job where id = $1", job), System.Globalization.CultureInfo.InvariantCulture);
            async Task<string> Mark(bool own, string subject, DateTimeOffset at)
            {
                await using var app = new NpgsqlConnection(postgres.App);
                await app.OpenAsync(Ct);
                await using var tx = await app.BeginTransactionAsync(Ct);
                await using var mark = new NpgsqlCommand($"""
                    select levee_job_end_reach('public.oxbow_job'::regclass, $4, $5)
                    from (select set_config('levee.scope', $1, true), set_config('levee.platform', 'off', true), set_config('levee.subject', $2, true),
                      set_config('levee.system', 'off', true), set_config('levee.caller_scope', '', true), set_config('levee.job_end', $3, true)) as caller
                    """, app, tx)
                {
                    Parameters = { new() { Value = tenant }, new() { Value = subject }, new() { Value = own ? "levee" : "" }, new() { Value = job }, new() { Value = at } },
                };
                try
                {
                    await mark.ExecuteNonQueryAsync(Ct);
                    await tx.CommitAsync(Ct);
                    return "marked";
                }
                catch (PostgresException e)
                {
                    return e.SqlState;
                }
            }
            said.Add(await Mark(own: false, ada.Subject, attempted));
            said.Add(await Mark(own: true, $"mallory@{tenant}", attempted));
            said.Add(await Mark(own: true, ada.Subject, attempted.AddSeconds(-1)));
            said.Add(await Mark(own: true, ada.Subject, attempted));
        };

        var queued = await EnqueueAsync(host, ada, id, EndWork.Refused, maxAttempts: 1);

        Assert.Equal("completed", await EndedAsync(queued));
        Assert.Equal(["42501", "LVJ01", "LVJ01", "marked"], said);
        Assert.Equal([(JobEnd.Refused, "probe.refused", true)], Ends.Of(id));
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// D3: whether an effect the job did once may have acted, as its marker says: pending once handed over, or landed before an
    /// unrelated failure, it may; unsent, or claimed and never handed over, it didn't.
    /// </summary>
    [Theory]
    [InlineData("'pending', now()", true)]
    [InlineData("'landed', now()", true)]
    [InlineData("'unsent', now()", false)]
    [InlineData("'pending', null", false)]
    public async Task A_discard_says_whether_an_effect_the_job_did_once_may_have_acted(string marker, bool reached)
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        Ends.InHandler[id] = job => postgres.ExecuteAsync($"""
            insert into levee_once (id, scope, effect, key, state, handed_at, at, job_table, job_id)
            values (gen_random_uuid(), '{tenant}', 'probe.remind', '{id}', {marker}, now(), 'public.oxbow_job', {job})
            """);

        var job = await EnqueueAsync(host, ada, id, EndWork.Refused);

        Assert.Equal("completed", await EndedAsync(job));
        Assert.Equal([(JobEnd.Refused, "probe.refused", reached)], Ends.Of(id));
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// D5: a landed marker past its keeping, swept before its job's discard is decided, is kept until the job's end is
    /// recorded, so the discard says the effect may have acted; swept after, it goes.
    /// </summary>
    [Fact]
    public async Task A_marker_past_its_keeping_outlives_the_sweep_until_its_jobs_end_is_recorded()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        const string Sweep = "do $$ begin perform set_config('levee.platform', 'on', true); perform levee_idempotency_sweep_processes('public.oxbow_job'::regclass); end $$";
        Ends.InHandler[id] = async job =>
        {
            await postgres.ExecuteAsync($"""
                insert into levee_once (id, scope, effect, key, state, handed_at, at, ended_at, expires_at, job_table, job_id)
                values (gen_random_uuid(), '{tenant}', 'probe.remind', '{id}', 'landed', now() - interval '31 days', now() - interval '31 days',
                  now() - interval '31 days', now() - interval '1 day', 'public.oxbow_job', {job})
                """);
            await postgres.ExecuteAsync(Sweep);
        };

        var job = await EnqueueAsync(host, ada, id, EndWork.Refused);

        Assert.Equal("completed", await EndedAsync(job));
        Assert.Equal([(JobEnd.Refused, "probe.refused", true)], Ends.Of(id));
        await postgres.ExecuteAsync(Sweep);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_once where key = $1", id.ToString()));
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

    /// <summary>The app's role reaches a job's end only through Levee's functions, and decides none outside Levee's own transaction.</summary>
    [Fact]
    public async Task The_apps_role_reads_no_end_and_decides_none_outside_levees_own_transaction()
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
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, held.SqlState);
    }

    /// <summary>
    /// A platform operation's SQL, in its own transaction, can neither end a job before it runs nor read or settle another's
    /// end: the job then runs and its success is what's recorded.
    /// </summary>
    [Fact]
    public async Task A_platform_operations_sql_writes_and_reads_no_jobs_end()
    {
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        var ops = new SystemPrincipal($"ops-{Guid.NewGuid():N}");
        long job;
        string[] tried;
        using (var queuer = Build(works: false))
        {
            job = await EnqueueAsync(queuer, ada, id, EndWork.Succeeds);
            var dispatcher = queuer.Services.GetRequiredService<Dispatcher>();
            tried = [.. await Task.WhenAll(((string[])[
                $"select levee_job_end_refuse('public.oxbow_job'::regclass, {job}, null, 'forged', '', true, 'ops', true, null, null, 'refused', 'x', 'Conflict', 1)",
                $"select levee_job_end_decide('public.oxbow_job'::regclass, {job}, null, 'refused', 'x', 'Conflict', 1, false, 'probe.mark_message_failed', '{{}}', false, null, null)",
                $"select levee_job_end_find('public.oxbow_job'::regclass, {job})",
                "select count(*) from levee_job_end_stranded('public.oxbow_job'::regclass)",
                $"select levee_job_end_delivered('public.oxbow_job'::regclass, {job})",
            ]).Select(async sql => (await dispatcher.SendAsync(new RunPlatformSql(sql), ops, Ct)).Value))];
        }
        using var host = Build();
        await host.StartAsync(Ct);

        Assert.All(tried, t => Assert.Equal("refused: 42501", t));
        Assert.Equal("completed", await EndedAsync(job));
        Assert.Equal("succeeded", await EndAsync(job));
        Assert.Equal(1, await NotesAsync(id));
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// An attempt whose restorer answers late, after its rescuer took the job, and refuses the caller: the refusal is a
    /// superseded attempt's, so the rescuer's success is the job's end.
    /// </summary>
    [Fact]
    public async Task An_old_attempts_refused_caller_loses_to_its_rescuers_end()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, late) = NewTenant("late");
        var id = Guid.CreateVersion7();
        var restoring = RestoreOrRefuse.Held.GetOrAdd(late.Subject, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
        var (rescuing, release) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        Ends.InHandler[id] = async _ =>
        {
            rescuing.TrySetResult();
            await release.Task;
        };

        var job = await EnqueueAsync(host, late, id, EndWork.Succeeds);
        await StepHosts.EventuallyAsync(async () => await postgres.TextAsync("select state::text from oxbow_job where id = $1", job) == "running");
        await postgres.ExecuteAsync($"update oxbow_job set state = 'available', scheduled_at = now() where id = {job}");
        await rescuing.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        restoring.SetResult();
        await RestoreOrRefuse.Refused.GetOrAdd(late.Subject, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await Task.Delay(500, Ct);
        release.SetResult();

        Assert.Equal("completed", await EndedAsync(job));
        Assert.Equal("succeeded", await EndAsync(job));
        Assert.Equal(1, await NotesAsync(id));
        await host.StopAsync(Ct);
    }

    /// <summary>Its end recorded, the job is run again once its operation declares another discard: it completes, running nothing.</summary>
    [Fact]
    public async Task A_jobs_recorded_end_stands_once_its_discard_is_no_longer_declared()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        var job = await EnqueueAsync(host, ada, id, EndWork.Refused);
        Assert.Equal("completed", await EndedAsync(job));

        await RequeueUndeclaredAsync(job);
        await StepHosts.EventuallyAsync(async () => await postgres.TextAsync("select state::text || attempt::text from oxbow_job where id = $1", job) == "completed2");

        Assert.Equal(1, Ends.Ran[id]);
        Assert.Single(Ends.Of(id));
        Assert.Equal("discarded", await EndAsync(job));
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// A pending discard whose job's operation no longer declares it: refused with Levee's code, nothing sent, the operation
    /// not run again, whether a run of the job or the settling finds it, in a Host whose catalog declares no discard at all.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_pending_discard_no_longer_declared_is_refused_and_its_operation_never_runs_again(bool byRun)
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
        Ends.Gate(id).SetResult();

        if (byRun)
        {
            await RequeueUndeclaredAsync(job);
            using var host = Build();
            await host.StartAsync(Ct);
            Assert.Equal("completed", await EndedAsync(job));
            await host.StopAsync(Ct);
        }
        else
        {
            await postgres.ExecuteAsync($"update oxbow_job set state = 'cancelled', finalized_at = now() where id = {job}");
            using var settling = Build(works: false, declares: false);
            await settling.Services.GetRequiredService<JobEndings>().SettleAsync(Ct);
        }

        Assert.Equal($"discard_refused|{JobEndings.Undeclared}", await EndAsync(job));
        Assert.Equal(1, Ends.Ran[id]);
        Assert.Empty(Ends.Of(id));
    }
}
