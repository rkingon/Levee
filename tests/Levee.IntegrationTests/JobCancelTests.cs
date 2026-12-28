using System.Collections.Concurrent;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// <see cref="IJobs.CancelAsync"/>: a job cancelled by the write that makes it pointless, committed with it, held to the jobs of
/// that write's scope as each was authorized, a running one's token signalled on whichever node runs it.
/// </summary>
public sealed class JobCancelTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SystemPrincipal Platform = new("ops");

    /// <summary>A node: one that works the queue, or (<paramref name="works"/> false) one that only enqueues and cancels.</summary>
    private IHost Build(bool works = true, bool pollOnly = false, ILoggerProvider? logs = null)
    {
        var builder = Host.CreateApplicationBuilder();
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(works ? postgres.JobsSource : null, o =>
            {
                o.JobTimeout = TimeSpan.FromHours(1);
                o.PollOnly = pollOnly;
                if (works)
                {
                    o.Queues["cancels"] = new QueueOptions { MaxWorkers = 4 };
                }
            })
            .AddLeveeJobs();
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestoreMembers>();
        builder.Services.AddScoped<IAdmission, CancelsAsItAdmits>();
        return builder.Build();
    }

    private static Member NewMember()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return new Member($"ada@{tenant}", tenant);
    }

    private static async Task<T> SendAsync<T>(IHost host, IOperation<T> operation, Principal principal)
    {
        var sent = await host.Services.GetRequiredService<Dispatcher>().SendAsync(operation, principal, Ct);
        Assert.True(sent.IsSuccess, sent.Error?.Message);
        return sent.Value;
    }

    private Task<string> StateAsync(long job) => postgres.TextAsync("select state::text from oxbow_job where id = $1", job);

    private Task<string> MarkAsync(long job) =>
        postgres.TextAsync("select coalesce(metadata ->> 'cancel_attempted_at', '') from oxbow_job where id = $1", job);

    private static DateTimeOffset Tomorrow => DateTimeOffset.UtcNow.AddDays(1);

    [Fact]
    public async Task Only_a_write_of_the_scope_a_job_was_authorized_in_cancels_it_whoever_enqueued_it()
    {
        using var node = Build(works: false);
        await node.StartAsync(Ct);
        var (ada, bea) = (NewMember(), NewMember());

        // One caller, the platform, enqueuing into two tenants: its own scope is the same for both, their targets aren't.
        var jobs = await SendAsync(node, new QueueCancellableEverywhere([ada.Tenant, bea.Tenant, ada.Tenant], Tomorrow), Platform);
        var byAda = await SendAsync(node, new CancelJobs(ada.Tenant, [jobs[0], jobs[1]]), ada);
        var byBea = await SendAsync(node, new CancelJobs(bea.Tenant, [jobs[1]]), bea);
        var byPlatform = await SendAsync(node, new CancelJobsAsPlatform([jobs[2]]), Platform);

        Assert.Equal(["Waiting", "None"], byAda);
        Assert.Equal(["Waiting"], byBea);
        Assert.Equal(["Waiting"], byPlatform);
        Assert.Equal(["cancelled", "cancelled", "cancelled"], [await StateAsync(jobs[0]), await StateAsync(jobs[1]), await StateAsync(jobs[2])]);
        await node.StopAsync(Ct);
    }

    [Fact]
    public async Task The_platforms_job_enqueued_from_a_tenants_write_is_that_tenants_to_cancel()
    {
        using var node = Build(works: false);
        await node.StartAsync(Ct);
        var (ada, bea) = (NewMember(), NewMember());

        // The platform enqueues it, from ada's write: its caller is the platform's, where it runs is ada's tenant.
        var job = await SendAsync(node, new QueueCancellableAsPlatform(ada.Tenant, Tomorrow), ada);
        var byBea = await SendAsync(node, new CancelJobs(bea.Tenant, [job]), bea);
        var byAda = await SendAsync(node, new CancelJobs(ada.Tenant, [job]), ada);

        Assert.Equal(["None"], byBea);
        Assert.Equal(["Waiting"], byAda);
        Assert.Equal("cancelled", await StateAsync(job));
        await node.StopAsync(Ct);
    }

    [Fact]
    public async Task A_running_job_on_another_node_is_signalled_once_the_write_commits_and_not_before()
    {
        using var worker = Build();
        using var writer = Build(works: false);
        await worker.StartAsync(Ct);
        await writer.StartAsync(Ct);
        var ada = NewMember();
        var id = Guid.CreateVersion7();
        var job = await SendAsync(writer, new QueueCancellable(ada.Tenant, id, null, CancellableWork.UntilCancelled), ada);
        await StepHosts.EventuallyAsync(() => Task.FromResult(Cancellable.Runs.ContainsKey(id)));

        var gate = Guid.CreateVersion7();
        var cancelling = writer.Services.GetRequiredService<Dispatcher>().SendAsync(new CancelThenWait(ada.Tenant, job, gate, Refuse: false), ada, Ct);
        await Cancellable.Answered(gate).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // Answered, and still open: nothing of it is seen yet, by the run or by anyone reading the row.
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        Assert.False(Cancellable.Cancelled.ContainsKey(id), "The run was signalled before the write committed.");
        Assert.Equal(("running", ""), (await StateAsync(job), await MarkAsync(job)));

        Cancellable.Release(gate);
        var cancelled = await cancelling;

        Assert.Equal("Running", cancelled.Value);
        // Well before Oxbow's minute-long poll for cancels: the notification the commit sent signalled it.
        await StepHosts.EventuallyAsync(() => Task.FromResult(Cancellable.Cancelled.ContainsKey(id)));
        await StepHosts.EventuallyAsync(async () => await StateAsync(job) == "cancelled");
        Assert.Equal(1, Cancellable.Runs[id]);
        await writer.StopAsync(Ct);
        await worker.StopAsync(Ct);
    }

    /// <summary>Oxbow's own log of a failed attempt: what a cancel the app asked for isn't.</summary>
    private const int OxbowJobFailed = 4;

    [Fact]
    public async Task A_running_job_or_process_cancelled_by_a_write_is_logged_as_cancelled_never_as_a_failed_attempt()
    {
        var logs = new EventLogs();
        using var worker = Build(logs: logs);
        await worker.StartAsync(Ct);
        var ada = NewMember();
        var (busy, running, process) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        // A failed attempt, so the test sees Oxbow's warning where there is one.
        var failed = await SendAsync(worker, new QueueCancellable(ada.Tenant, busy, null, CancellableWork.BusyOnce), ada);
        var job = await SendAsync(worker, new QueueCancellable(ada.Tenant, running, null, CancellableWork.UntilCancelled), ada);
        var started = await SendAsync(worker, new StartCancellableProcess(ada.Tenant, process), ada);
        await StepHosts.EventuallyAsync(() => Task.FromResult(Cancellable.Runs.ContainsKey(running) && Cancellable.Runs.ContainsKey(process)));
        Cancellable.Release(process);

        var cancelled = await SendAsync(worker, new CancelJobs(ada.Tenant, [job, started]), ada);

        Assert.Equal(["Running", "Running"], cancelled);
        await StepHosts.EventuallyAsync(async () => await StateAsync(job) == "cancelled" && await StateAsync(started) == "cancelled" && await StateAsync(failed) == "completed");
        Assert.Contains(logs.Entries, e => e.EventId == OxbowJobFailed && e.Level == LogLevel.Warning && e.Message.Contains($"Job {failed} ", StringComparison.Ordinal));
        foreach (var each in new[] { job, started })
        {
            Assert.DoesNotContain(logs.Entries, e => e.EventId == OxbowJobFailed && e.Message.Contains($"Job {each} ", StringComparison.Ordinal));
            Assert.Single(logs.Entries, e => e.Level == LogLevel.Information && e.Message == $"Job {each} was cancelled by IJobs.CancelAsync as it ran, and isn't run again.");
        }
        await worker.StopAsync(Ct);
    }

    [Fact]
    public async Task A_write_that_cancels_and_rolls_back_signals_nothing()
    {
        using var worker = Build();
        using var writer = Build(works: false);
        await worker.StartAsync(Ct);
        await writer.StartAsync(Ct);
        var ada = NewMember();
        var id = Guid.CreateVersion7();
        var job = await SendAsync(writer, new QueueCancellable(ada.Tenant, id, null, CancellableWork.UntilReleased), ada);
        await StepHosts.EventuallyAsync(() => Task.FromResult(Cancellable.Runs.ContainsKey(id)));

        var gate = Guid.CreateVersion7();
        Cancellable.Release(gate);
        var refused = await writer.Services.GetRequiredService<Dispatcher>().SendAsync(new CancelThenWait(ada.Tenant, job, gate, Refuse: true), ada, Ct);
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);

        Assert.Equal("probe.refused", refused.Error?.Code);
        Assert.False(Cancellable.Cancelled.ContainsKey(id));
        Assert.Equal(("running", ""), (await StateAsync(job), await MarkAsync(job)));
        Cancellable.Release(id);
        await StepHosts.EventuallyAsync(async () => await StateAsync(job) == "completed");
        await writer.StopAsync(Ct);
        await worker.StopAsync(Ct);
    }

    [Fact]
    public async Task A_write_that_cancels_a_waiting_job_and_rolls_back_leaves_it_waiting_and_one_that_commits_cancels_it()
    {
        using var writer = Build(works: false);
        var ada = NewMember();
        var job = await SendAsync(writer, new QueueCancellable(ada.Tenant, Guid.CreateVersion7(), Tomorrow, CancellableWork.UntilReleased), ada);
        var gate = Guid.CreateVersion7();
        Cancellable.Release(gate);

        var refused = await writer.Services.GetRequiredService<Dispatcher>().SendAsync(new CancelThenWait(ada.Tenant, job, gate, Refuse: true), ada, Ct);

        Assert.Equal("probe.refused", refused.Error?.Code);
        Assert.Equal(("scheduled", ""), (await StateAsync(job), await MarkAsync(job)));
        Assert.Equal("Waiting", await SendAsync(writer, new CancelThenWait(ada.Tenant, job, gate, Refuse: false), ada));
        Assert.Equal("cancelled", await StateAsync(job));
        Assert.NotEqual("", await MarkAsync(job));
    }

    [Fact]
    public async Task A_node_that_heard_no_notification_finds_the_cancel_on_the_row()
    {
        // Polling only: no node listens, so what reaches the run is the mark the write committed on its row.
        using var worker = Build(pollOnly: true);
        using var writer = Build(works: false, pollOnly: true);
        await worker.StartAsync(Ct);
        await writer.StartAsync(Ct);
        var ada = NewMember();
        var id = Guid.CreateVersion7();
        var job = await SendAsync(writer, new QueueCancellable(ada.Tenant, id, null, CancellableWork.UntilCancelled), ada);
        await StepHosts.EventuallyAsync(() => Task.FromResult(Cancellable.Runs.ContainsKey(id)));

        var cancelled = await SendAsync(writer, new CancelJobs(ada.Tenant, [job]), ada);

        Assert.Equal(["Running"], cancelled);
        await StepHosts.EventuallyAsync(async () => await StateAsync(job) == "cancelled");
        Assert.True(Cancellable.Cancelled.ContainsKey(id));
        await writer.StopAsync(Ct);
        await worker.StopAsync(Ct);
    }

    [Fact]
    public async Task A_cancel_notification_the_app_role_sends_by_hand_cancels_only_what_its_rows_say()
    {
        using var worker = Build();
        await worker.StartAsync(Ct);
        var ada = NewMember();
        var (forged, marked) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var forgedJob = await SendAsync(worker, new QueueCancellable(ada.Tenant, forged, null, CancellableWork.UntilCancelled), ada);
        var markedJob = await SendAsync(worker, new QueueCancellable(ada.Tenant, marked, null, CancellableWork.UntilCancelled), ada);
        await StepHosts.EventuallyAsync(() => Task.FromResult(Cancellable.Runs.ContainsKey(forged) && Cancellable.Runs.ContainsKey(marked)));
        // A cancel committed on one row whose own notification never came: the forged one below, naming both, is read.
        await postgres.ExecuteAsync(
            $"update oxbow_job set metadata = jsonb_set(metadata, '{{cancel_attempted_at}}', to_jsonb(now())) where id = {markedJob}");

        // Postgres checks no privilege on NOTIFY: the app's role can send Oxbow's cancel, but can't mark a job's row.
        await using (var app = new NpgsqlConnection(postgres.App))
        {
            await app.OpenAsync(Ct);
            await using var notify = new NpgsqlCommand(
                $"select pg_notify('public.oxbow_control', json_build_object('action', 'cancel', 'job_ids', array[{forgedJob}, {markedJob}], 'queue', 'cancels')::text)", app);
            await notify.ExecuteNonQueryAsync(Ct);
        }

        // Well before Oxbow's minute-long poll, so read for this notification: each job as its row says.
        await StepHosts.EventuallyAsync(async () => await StateAsync(markedJob) == "cancelled");
        Assert.True(Cancellable.Cancelled.ContainsKey(marked));
        Assert.False(Cancellable.Cancelled.ContainsKey(forged), "A notification the app's role sent cancelled a run no write cancelled.");
        Assert.Equal(("running", ""), (await StateAsync(forgedJob), await MarkAsync(forgedJob)));
        Assert.Equal(["Running"], await SendAsync(worker, new CancelJobs(ada.Tenant, [forgedJob]), ada));
        await StepHosts.EventuallyAsync(async () => await StateAsync(forgedJob) == "cancelled");
        await worker.StopAsync(Ct);
    }

    [Fact]
    public async Task A_run_that_finishes_before_its_cancel_commits_completes()
    {
        using var worker = Build();
        await worker.StartAsync(Ct);
        var ada = NewMember();
        var id = Guid.CreateVersion7();
        var job = await SendAsync(worker, new QueueCancellable(ada.Tenant, id, null, CancellableWork.UntilReleased), ada);
        await StepHosts.EventuallyAsync(() => Task.FromResult(Cancellable.Runs.ContainsKey(id)));

        var gate = Guid.CreateVersion7();
        var cancelling = worker.Services.GetRequiredService<Dispatcher>().SendAsync(new CancelThenWait(ada.Tenant, job, gate, Refuse: false), ada, Ct);
        await Cancellable.Answered(gate).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // The run's own write commits while the cancel's is open; its completion waits for that write, which can't undo it.
        Cancellable.Release(id);
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        Cancellable.Release(gate);

        Assert.Equal("Running", (await cancelling).Value);
        await StepHosts.EventuallyAsync(async () => await StateAsync(job) is "completed" or "cancelled" or "discarded");
        Assert.Equal("completed", await StateAsync(job));
        Assert.False(Cancellable.Cancelled.ContainsKey(id));
        await worker.StopAsync(Ct);
    }

    [Fact]
    public async Task A_running_process_is_cancelled_and_one_mid_write_once_that_write_commits()
    {
        using var worker = Build();
        await worker.StartAsync(Ct);
        var ada = NewMember();
        var id = Guid.CreateVersion7();
        var job = await SendAsync(worker, new StartCancellableProcess(ada.Tenant, id), ada);
        // Its step's write is open, holding the process's row: the cancel waits for that write and no longer.
        await StepHosts.EventuallyAsync(() => Task.FromResult(Cancellable.Runs.ContainsKey(id)));

        var cancelling = worker.Services.GetRequiredService<Dispatcher>().SendAsync(new CancelJobs(ada.Tenant, [job]), ada, Ct);
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        Assert.False(cancelling.IsCompleted, "The cancel didn't wait for the write the run has open.");
        Cancellable.Release(id);
        var cancelled = await cancelling.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(["Running"], cancelled.Value);
        // Signalled once that write commits, so it never sends its second.
        await StepHosts.EventuallyAsync(async () => await StateAsync(job) == "cancelled");
        Assert.True(Cancellable.Cancelled.ContainsKey(id));
        Assert.Equal(1, Cancellable.Runs[id]);
        // Heard after its first write committed, not by cancelling that write before it could.
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and operation = 'probe.cancellable_step'", ada.Tenant));
        await worker.StopAsync(Ct);
    }

    [Fact]
    public async Task A_run_let_run_again_before_its_cancel_committed_isnt_run()
    {
        using var worker = Build();
        await worker.StartAsync(Ct);
        var ada = NewMember();
        var id = Guid.CreateVersion7();
        var job = await SendAsync(worker, new QueueCancellable(ada.Tenant, id, Tomorrow, CancellableWork.UntilReleased, MaxAttempts: 1), ada);

        // As a rescue that decided "retry" before the cancel committed leaves it: due again, the cancel's mark kept.
        await postgres.ExecuteAsync($"update oxbow_job set state = 'available', scheduled_at = now(), "
            + $"metadata = metadata || jsonb_build_object('cancel_attempted_at', now()) where id = {job}");

        await StepHosts.EventuallyAsync(async () => await StateAsync(job) == "cancelled");
        Assert.False(Cancellable.Runs.ContainsKey(id));
        await worker.StopAsync(Ct);
    }

    [Fact]
    public async Task A_job_runs_only_where_its_row_says_it_was_authorized()
    {
        using var worker = Build();
        await worker.StartAsync(Ct);
        var (ada, bea) = (NewMember(), NewMember());
        var id = Guid.CreateVersion7();
        var job = await SendAsync(worker, new QueueCancellable(ada.Tenant, id, Tomorrow, CancellableWork.UntilReleased, MaxAttempts: 1), ada);

        // Its row names bea's tenant, its input ada's: whichever moved, the job isn't run where bea could cancel it and ada couldn't.
        await postgres.ExecuteAsync($"update oxbow_job set state = 'available', scheduled_at = now(), "
            + $"metadata = metadata || jsonb_build_object('levee:target', '{bea.Tenant}') where id = {job}");

        await StepHosts.EventuallyAsync(async () => await StateAsync(job) is "cancelled" or "discarded");
        Assert.False(Cancellable.Runs.ContainsKey(id));
        await worker.StopAsync(Ct);
    }

    [Fact]
    public async Task A_job_of_no_ones_scope_or_one_queued_before_targets_were_kept_is_the_platforms_to_cancel()
    {
        using var node = Build(works: false);
        await node.StartAsync(Ct);
        var ada = NewMember();
        var unscoped = await SendAsync(node, new QueueCancellableUnscoped(Tomorrow), Platform);
        var legacy = await SendAsync(node, new QueueCancellable(ada.Tenant, Guid.CreateVersion7(), Tomorrow, CancellableWork.UntilReleased), ada);
        var process = await SendAsync(node, new StartCancellableProcess(ada.Tenant, Guid.CreateVersion7(), Tomorrow), ada);
        // As a node before 0.11 queued them: no target on the row.
        await postgres.ExecuteAsync($"update oxbow_job set metadata = metadata - 'levee:target' where id in ({legacy}, {process})");

        var byItsCaller = await SendAsync(node, new CancelUnscoped([unscoped]), Platform);
        var byAda = await SendAsync(node, new CancelJobs(ada.Tenant, [legacy, process]), ada);
        var byPlatform = await SendAsync(node, new CancelJobsAsPlatform([unscoped, legacy]), Platform);

        Assert.Equal(["None"], byItsCaller);
        // A process runs where its row says it was started, so that's where it's cancelled from.
        Assert.Equal(["None", "Waiting"], byAda);
        Assert.Equal(["Waiting", "Waiting"], byPlatform);
        await node.StopAsync(Ct);
    }

    [Fact]
    public async Task An_operations_job_queued_before_targets_were_kept_is_cancelled_where_its_discard_was_authorized()
    {
        using var node = Build(works: false);
        await node.StartAsync(Ct);
        var ada = NewMember();
        // An older node's row, as its envelope reads: its discard keeps the scope it was authorized in.
        var job = long.Parse(await postgres.TextAsync($"""
            insert into oxbow_job (args, kind, max_attempts, metadata, priority, queue, scheduled_at, state)
            values (jsonb_build_object('Operation', 'probe.run_cancellable', 'Subject', '{ada.Subject}', 'System', false,
                      'Ending', jsonb_build_object('Discard', 'probe.none', 'Attempts', 1, 'Target', '{ada.Tenant}', 'TargetUnscoped', false)),
                    'levee_operation', 1, '{"{}"}', 1, 'cancels', now() + interval '1 day', 'scheduled')
            returning id::text
            """), System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(["Waiting"], await SendAsync(node, new CancelJobs(ada.Tenant, [job]), ada));
        await node.StopAsync(Ct);
    }

    [Fact]
    public async Task The_app_roles_own_transaction_cancels_nothing()
    {
        using var node = Build(works: false);
        await node.StartAsync(Ct);
        var ada = NewMember();
        var job = await SendAsync(node, new QueueCancellable(ada.Tenant, Guid.CreateVersion7(), Tomorrow, CancellableWork.UntilReleased), ada);

        // No unit of work: no scope, no platform, no caller set.
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var cancel = new NpgsqlCommand($"select coalesce(public.levee_oxbow_cancel_job({job}), 'none')", app);

        Assert.Equal("none", await cancel.ExecuteScalarAsync(Ct));
        Assert.Equal("scheduled", await StateAsync(job));
        await node.StopAsync(Ct);
    }

    [Fact]
    public async Task A_job_is_enqueued_started_and_cancelled_by_a_declared_write_alone_never_by_an_operation_declaring_only_a_vendors_effect()
    {
        var logs = new Logs();
        using var node = Build(works: false, logs: logs);
        await node.StartAsync(Ct);
        var ada = NewMember();
        var job = await SendAsync(node, new QueueCancellable(ada.Tenant, Guid.CreateVersion7(), Tomorrow, CancellableWork.UntilReleased), ada);
        var dispatcher = node.Services.GetRequiredService<Dispatcher>();
        const string Queued = "select count(*) from oxbow_job where args::text like '%' || $1 || '%'";

        var enqueued = await dispatcher.SendAsync(new QueueOutside(ada.Tenant, job), ada, Ct);
        var started = await dispatcher.SendAsync(new StartOutside(ada.Tenant), ada, Ct);
        var cancelled = await dispatcher.SendAsync(new CancelOutside(ada.Tenant, job), ada, Ct);
        var inRead = await dispatcher.SendAsync(new QueueInRead(ada.Tenant), ada, Ct);

        Assert.Equal((ErrorKind.Internal, ErrorKind.Internal, ErrorKind.Internal), (enqueued.Error?.Kind, started.Error?.Kind, cancelled.Error?.Kind));
        Assert.Contains(logs.Entries, e => e.Exception?.Message == JobChecks.EnqueuedWithoutWrite.Format("probe.queue_outside", "probe.run_cancellable"));
        Assert.Contains(logs.Entries, e => e.Exception?.Message == JobChecks.StartedFromRead.Format("probe.start_outside"));
        // A read's insert is refused by its read-only transaction, as it always was.
        Assert.Equal((ErrorKind.Forbidden, LeveeErrors.UndeclaredWrite), (inRead.Error?.Kind, inRead.Error?.Code));
        Assert.Contains(logs.Entries, e => e.Exception?.Message == JobChecks.CancelledWithoutWrite.Format("probe.cancel_outside", job));
        Assert.Equal(1, await postgres.CountAsync(Queued, ada.Tenant));
        Assert.Equal("scheduled", await StateAsync(job));
        await node.StopAsync(Ct);
    }

    [Fact]
    public async Task A_cancel_is_a_writes_and_its_handlers_alone()
    {
        var logs = new Logs();
        using var node = Build(works: false, logs: logs);
        await node.StartAsync(Ct);
        var ada = NewMember();
        var job = await SendAsync(node, new QueueCancellable(ada.Tenant, Guid.CreateVersion7(), Tomorrow, CancellableWork.UntilReleased), ada);
        var dispatcher = node.Services.GetRequiredService<Dispatcher>();

        var fromRead = await dispatcher.SendAsync(new CancelFromRead(ada.Tenant, job), ada, Ct);
        var fromCheck = await dispatcher.SendAsync(new CancelledByItsAdmission(ada.Tenant, job), ada, Ct);

        Assert.Equal((ErrorKind.Internal, ErrorKind.Internal), (fromRead.Error?.Kind, fromCheck.Error?.Kind));
        Assert.Contains(logs.Entries, e => e.Exception?.Message.StartsWith(
            $"probe.cancel_from_read cancels job {job} and declares no write", StringComparison.Ordinal) == true);
        Assert.Contains(logs.Entries, e => e.Exception?.Message.StartsWith(
            "A job is cancelled only from an operation's handler, as it runs, in its transaction: probe.cancelled_by_its_admission's handler isn't what's running",
            StringComparison.Ordinal) == true);
        Assert.Equal("scheduled", await StateAsync(job));
        await node.StopAsync(Ct);
    }

    [Fact]
    public async Task A_cancel_on_an_installation_granted_before_it_says_to_run_the_grants()
    {
        var logs = new Logs();
        using var node = Build(works: false, logs: logs);
        await node.StartAsync(Ct);
        var ada = NewMember();
        var job = await SendAsync(node, new QueueCancellable(ada.Tenant, Guid.CreateVersion7(), Tomorrow, CancellableWork.UntilReleased), ada);
        await postgres.ExecuteAsync("revoke execute on function public.levee_oxbow_cancel_job(bigint) from app");
        try
        {
            var refused = await node.Services.GetRequiredService<Dispatcher>().SendAsync(new CancelJobs(ada.Tenant, [job]), ada, Ct);

            Assert.Equal(ErrorKind.Internal, refused.Error?.Kind);
            Assert.Contains(logs.Entries, e => e.Exception?.Message.StartsWith(
                $"probe.cancel_jobs cancels job {job}, and the app's role can't call public.levee_oxbow_cancel_job", StringComparison.Ordinal) == true);
            Assert.Equal("scheduled", await StateAsync(job));
        }
        finally
        {
            await postgres.ExecuteAsync(PostgresFixture.Grants);
        }
        await node.StopAsync(Ct);
    }
}

public enum CancellableWork
{
    UntilCancelled,
    UntilReleased,
    BusyOnce,
}

/// <summary>What each cancellable run saw, by its input's id, and the gates a test opens.</summary>
internal static class Cancellable
{
    public static readonly ConcurrentDictionary<Guid, int> Runs = new();

    public static readonly ConcurrentDictionary<Guid, bool> Cancelled = new();

    private static readonly ConcurrentDictionary<Guid, TaskCompletionSource> Gates = new();

    private static readonly ConcurrentDictionary<Guid, TaskCompletionSource> Answers = new();

    private static TaskCompletionSource Of(ConcurrentDictionary<Guid, TaskCompletionSource> all, Guid id) =>
        all.GetOrAdd(id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

    public static Task Gate(Guid id) => Of(Gates, id).Task;

    public static void Release(Guid id) => Of(Gates, id).TrySetResult();

    public static Task Answered(Guid id) => Of(Answers, id).Task;

    public static void Answer(Guid id) => Of(Answers, id).TrySetResult();

    public static async Task WaitAsync(Guid id, Task until, CancellationToken ct)
    {
        try
        {
            await until.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            Cancelled[id] = true;
            throw;
        }
    }
}

[Operation("probe.queue_cancellable", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record QueueCancellable(string Tenant, Guid Id, DateTimeOffset? RunAt, CancellableWork Work, int MaxAttempts = 3)
    : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.queue_cancellable_everywhere", "system", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Platform = true)]
public sealed record QueueCancellableEverywhere(string[] Tenants, DateTimeOffset RunAt) : IOperation<long[]>;

[Operation("probe.queue_cancellable_as_platform", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record QueueCancellableAsPlatform(string Tenant, DateTimeOffset RunAt) : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.queue_cancellable_unscoped", "system", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Unscoped = true)]
public sealed record QueueCancellableUnscoped(DateTimeOffset RunAt) : IOperation<long>;

[Operation("probe.run_cancellable", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Errors = ["probe.busy"])]
public sealed record RunCancellable(string Tenant, Guid Id, CancellableWork Work) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.run_cancellable_unscoped", "system", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Unscoped = true)]
public sealed record RunCancellableUnscoped(Guid Id) : IOperation<Unit>;

[Operation("probe.cancel_jobs", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record CancelJobs(string Tenant, long[] Jobs) : IOperation<string[]>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.cancel_jobs_as_platform", "system", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Platform = true)]
public sealed record CancelJobsAsPlatform(long[] Jobs) : IOperation<string[]>;

[Operation("probe.cancel_unscoped", "system", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Unscoped = true)]
public sealed record CancelUnscoped(long[] Jobs) : IOperation<string[]>;

[Operation("probe.cancel_then_wait", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Errors = ["probe.refused"])]
public sealed record CancelThenWait(string Tenant, long Job, Guid Gate, bool Refuse) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.cancel_from_read", "member", Internal = true)]
public sealed record CancelFromRead(string Tenant, long Job) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>An operation declaring only a vendor's effect that enqueues, or cancels: writable, and declaring no write.</summary>
[Operation("probe.queue_outside", "member", Effects = Effects.External, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record QueueOutside(string Tenant, long Job) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.start_outside", "member", Effects = Effects.External, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record StartOutside(string Tenant) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A read that enqueues: its read-only transaction refuses the insert, answered as the undeclared write it is.</summary>
[Operation("probe.queue_in_read", "member", Internal = true)]
public sealed record QueueInRead(string Tenant) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.cancel_outside", "member", Effects = Effects.External, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record CancelOutside(string Tenant, long Job) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A write whose admission tries to cancel a job as it checks it.</summary>
[Operation("probe.cancelled_by_its_admission", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record CancelledByItsAdmission(string Tenant, long Job) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.start_cancellable_process", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record StartCancellableProcess(string Tenant, Guid Id, DateTimeOffset? RunAt = null) : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A process's step's write, which waits, with its transaction open, until the test releases it.</summary>
[Operation("probe.cancellable_step", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record CancellableStep(string Tenant, Guid Id) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record CancellableProcessInput(string Tenant, Guid Id);

internal static class CancelAnswers
{
    public static async Task<string[]> OfAsync(IJobs jobs, long[] ids, CancellationToken ct)
    {
        var answers = new string[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            answers[i] = (await jobs.CancelAsync(ids[i], ct)).ToString();
        }
        return answers;
    }
}

internal sealed class QueueCancellableHandler(IJobs jobs) : IOperationHandler<QueueCancellable, long>
{
    public async Task<Result<long>> HandleAsync(QueueCancellable operation, OperationContext context, CancellationToken ct)
    {
        var queued = await jobs.EnqueueAsync(new RunCancellable(operation.Tenant, operation.Id, operation.Work),
            new JobOptions(RunAt: operation.RunAt, Queue: "cancels", MaxAttempts: operation.MaxAttempts), ct);
        return queued.IsSuccess ? queued.Value.JobId : queued.Error;
    }
}

internal sealed class QueueCancellableEverywhereHandler(IJobs jobs) : IOperationHandler<QueueCancellableEverywhere, long[]>
{
    public async Task<Result<long[]>> HandleAsync(QueueCancellableEverywhere operation, OperationContext context, CancellationToken ct)
    {
        var ids = new List<long>();
        foreach (var tenant in operation.Tenants)
        {
            var queued = await jobs.EnqueueAsync(new RunCancellable(tenant, Guid.CreateVersion7(), CancellableWork.UntilReleased),
                new JobOptions(RunAt: operation.RunAt, Queue: "cancels"), ct);
            if (!queued.IsSuccess)
            {
                return queued.Error;
            }
            ids.Add(queued.Value.JobId);
        }
        return ids.ToArray();
    }
}

internal sealed class QueueCancellableAsPlatformHandler(IPlatformJobs platform) : IOperationHandler<QueueCancellableAsPlatform, long>
{
    public async Task<Result<long>> HandleAsync(QueueCancellableAsPlatform operation, OperationContext context, CancellationToken ct)
    {
        var queued = await platform.EnqueueAsAsync(new SystemPrincipal("levee.platform-work"), new RunCancellable(operation.Tenant, Guid.CreateVersion7(),
            CancellableWork.UntilReleased), new JobOptions(RunAt: operation.RunAt, Queue: "cancels"), ct);
        return queued.IsSuccess ? queued.Value.JobId : queued.Error;
    }
}

internal sealed class QueueCancellableUnscopedHandler(IJobs jobs) : IOperationHandler<QueueCancellableUnscoped, long>
{
    public async Task<Result<long>> HandleAsync(QueueCancellableUnscoped operation, OperationContext context, CancellationToken ct)
    {
        var queued = await jobs.EnqueueAsync(new RunCancellableUnscoped(Guid.CreateVersion7()), new JobOptions(RunAt: operation.RunAt, Queue: "cancels"), ct);
        return queued.IsSuccess ? queued.Value.JobId : queued.Error;
    }
}

internal sealed class RunCancellableHandler : IOperationHandler<RunCancellable, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RunCancellable operation, OperationContext context, CancellationToken ct)
    {
        Cancellable.Runs.AddOrUpdate(operation.Id, 1, (_, n) => n + 1);
        switch (operation.Work)
        {
            case CancellableWork.UntilCancelled:
                await Cancellable.WaitAsync(operation.Id, Task.Delay(Timeout.Infinite, ct), ct);
                break;
            case CancellableWork.UntilReleased:
                await Cancellable.WaitAsync(operation.Id, Cancellable.Gate(operation.Id), ct);
                break;
            case CancellableWork.BusyOnce when Cancellable.Runs[operation.Id] == 1:
                return Error.Unavailable("probe.busy", "Busy, once.", TimeSpan.FromMilliseconds(10));
        }
        return Unit.Value;
    }
}

internal sealed class RunCancellableUnscopedHandler : IOperationHandler<RunCancellableUnscoped, Unit>
{
    public Task<Result<Unit>> HandleAsync(RunCancellableUnscoped operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed class CancelJobsHandler(IJobs jobs) : IOperationHandler<CancelJobs, string[]>
{
    public async Task<Result<string[]>> HandleAsync(CancelJobs operation, OperationContext context, CancellationToken ct) =>
        await CancelAnswers.OfAsync(jobs, operation.Jobs, ct);
}

internal sealed class CancelJobsAsPlatformHandler(IJobs jobs) : IOperationHandler<CancelJobsAsPlatform, string[]>
{
    public async Task<Result<string[]>> HandleAsync(CancelJobsAsPlatform operation, OperationContext context, CancellationToken ct) =>
        await CancelAnswers.OfAsync(jobs, operation.Jobs, ct);
}

internal sealed class CancelUnscopedHandler(IJobs jobs) : IOperationHandler<CancelUnscoped, string[]>
{
    public async Task<Result<string[]>> HandleAsync(CancelUnscoped operation, OperationContext context, CancellationToken ct) =>
        await CancelAnswers.OfAsync(jobs, operation.Jobs, ct);
}

internal sealed class CancelThenWaitHandler(IJobs jobs) : IOperationHandler<CancelThenWait, string>
{
    public async Task<Result<string>> HandleAsync(CancelThenWait operation, OperationContext context, CancellationToken ct)
    {
        var cancelled = await jobs.CancelAsync(operation.Job, ct);
        Cancellable.Answer(operation.Gate);
        await Cancellable.Gate(operation.Gate).WaitAsync(ct);
        return operation.Refuse ? Error.Conflict("probe.refused", "Refused after cancelling, so the cancel rolls back.") : cancelled.ToString();
    }
}

internal sealed class CancelFromReadHandler(IJobs jobs) : IOperationHandler<CancelFromRead, string>
{
    public async Task<Result<string>> HandleAsync(CancelFromRead operation, OperationContext context, CancellationToken ct) =>
        (await jobs.CancelAsync(operation.Job, ct)).ToString();
}

internal sealed class QueueOutsideHandler(IJobs jobs) : IOperationHandler<QueueOutside, string>
{
    public async Task<Result<string>> HandleAsync(QueueOutside operation, OperationContext context, CancellationToken ct)
    {
        var queued = await jobs.EnqueueAsync(new RunCancellable(operation.Tenant, Guid.CreateVersion7(), CancellableWork.UntilReleased), new JobOptions(Queue: "cancels"), ct);
        return queued.IsSuccess ? queued.Value.JobId.ToString(System.Globalization.CultureInfo.InvariantCulture) : queued.Error;
    }
}

internal sealed class StartOutsideHandler(IJobs jobs) : IOperationHandler<StartOutside, string>
{
    public async Task<Result<string>> HandleAsync(StartOutside operation, OperationContext context, CancellationToken ct) =>
        (await jobs.StartAsync(new CancellableProcessInput(operation.Tenant, Guid.CreateVersion7()), new JobOptions(Queue: "cancels"), ct)).JobId.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

internal sealed class QueueInReadHandler(IJobs jobs) : IOperationHandler<QueueInRead, string>
{
    public async Task<Result<string>> HandleAsync(QueueInRead operation, OperationContext context, CancellationToken ct)
    {
        var queued = await jobs.EnqueueAsync(new RunCancellable(operation.Tenant, Guid.CreateVersion7(), CancellableWork.UntilReleased), new JobOptions(Queue: "cancels"), ct);
        return queued.IsSuccess ? queued.Value.JobId.ToString(System.Globalization.CultureInfo.InvariantCulture) : queued.Error;
    }
}

internal sealed class CancelOutsideHandler(IJobs jobs) : IOperationHandler<CancelOutside, string>
{
    public async Task<Result<string>> HandleAsync(CancelOutside operation, OperationContext context, CancellationToken ct) =>
        (await jobs.CancelAsync(operation.Job, ct)).ToString();
}

internal sealed class CancelledByItsAdmissionHandler : IOperationHandler<CancelledByItsAdmission, Unit>
{
    public Task<Result<Unit>> HandleAsync(CancelledByItsAdmission operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>Cancels a job as it admits a <see cref="CancelledByItsAdmission"/>: what a check never does.</summary>
internal sealed class CancelsAsItAdmits(IServiceProvider services) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is CancelledByItsAdmission { Job: var job })
        {
            await services.GetRequiredService<IJobs>().CancelAsync(job, ct);
        }
        return null;
    }
}

internal sealed class StartCancellableProcessHandler(IJobs jobs) : IOperationHandler<StartCancellableProcess, long>
{
    public async Task<Result<long>> HandleAsync(StartCancellableProcess operation, OperationContext context, CancellationToken ct) =>
        (await jobs.StartAsync(new CancellableProcessInput(operation.Tenant, operation.Id), new JobOptions(RunAt: operation.RunAt, Queue: "cancels"), ct)).JobId;
}

internal sealed class CancellableStepHandler : IOperationHandler<CancellableStep, Unit>
{
    public async Task<Result<Unit>> HandleAsync(CancellableStep operation, OperationContext context, CancellationToken ct)
    {
        Cancellable.Runs.AddOrUpdate(operation.Id, 1, (_, n) => n + 1);
        await Cancellable.Gate(operation.Id);
        return Unit.Value;
    }
}

internal sealed class CancellableProcess : IProcess<CancellableProcessInput>
{
    public async Task RunAsync(CancellableProcessInput input, ProcessContext context, CancellationToken ct)
    {
        try
        {
            var first = await context.StepAsync("first", t => context.SendAsync(new CancellableStep(input.Tenant, input.Id), t), ct);
            if (!first.IsSuccess)
            {
                throw new InvalidOperationException(first.Error.Code);
            }
            await Task.Delay(Timeout.Infinite, ct);
            await context.StepAsync("second", t => context.SendAsync(new CancellableStep(input.Tenant, input.Id), t), ct);
        }
        // The cancel commits once the first step's write does, so the token may be heard while that step's result is still
        // being recorded, not only in the wait between writes.
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Cancellable.Cancelled[input.Id] = true;
            throw;
        }
    }
}

/// <summary>Every log entry by its category, level and event id, as Oxbow's and Levee's own events name them.</summary>
internal sealed class EventLogs : ILoggerProvider
{
    public ConcurrentQueue<(string Category, LogLevel Level, int EventId, string Message)> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(EventLogs logs, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            logs.Entries.Enqueue((category, logLevel, eventId.Id, formatter(state, exception)));
    }
}
