using System.Text.Json;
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
/// Staff's reach into the queue as the app's own role, through the admin functions its grants give it: every tenant's jobs read
/// by what they are, never their arguments or what an error said; a retry of the very execution staff saw, run as whoever
/// enqueued it; a cancel committed with staff's write or not at all; and nothing of it for any other transaction.
/// </summary>
public sealed class StaffAdminJobsTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    public void Dispose() => _logs.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SystemPrincipal Staff = new("ops");

    private readonly Logs _logs = new();

    /// <summary>What the Host logged of a refusal it answered as its own failure: a bug's message, with its fix.</summary>
    private string Logged() => string.Join("\n", _logs.Entries.Select(e => e.Exception?.Message).OfType<string>());

    private IHost Build(bool works)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.AddProvider(_logs);
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(works ? postgres.JobsSource : null, o =>
            {
                o.JobTimeout = TimeSpan.FromHours(1);
                if (works)
                {
                    o.Queues["cancels"] = new QueueOptions { MaxWorkers = 4 };
                }
            })
            .AddLeveeJobs();
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestoreMembers>();
        return builder.Build();
    }

    private static Member NewMember()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return new Member($"ada@{tenant}", tenant);
    }

    private async Task<T> SendAsync<T>(IHost host, IOperation<T> operation, Principal principal)
    {
        var sent = await host.Services.GetRequiredService<Dispatcher>().SendAsync(operation, principal, Ct);
        Assert.True(sent.IsSuccess, $"{sent.Error?.Message}\n{Logged()}");
        return sent.Value;
    }

    private Task<string> StateAsync(long job) => postgres.TextAsync("select state::text from oxbow_job where id = $1", job);

    private async Task<(long Job, Guid Id)> QueuedAsync(IHost node, Member member)
    {
        var id = Guid.CreateVersion7();
        Cancellable.Release(id);
        return (await SendAsync(node, new QueueCancellable(member.Tenant, id, DateTimeOffset.UtcNow.AddDays(1), CancellableWork.UntilReleased), member), id);
    }

    /// <summary>The job as a run that failed for good leaves it: cancelled after its first attempt, an error a handler wrote kept.</summary>
    private async Task<DateTimeOffset> EndedAsync(long job, string error = "InvalidOperationException: the token sk_live_LEAKED was refused")
    {
        await postgres.ExecuteAsync($"""
            update oxbow_job set state = 'cancelled', attempt = 1, attempted_at = '2026-12-01T10:00:00Z', finalized_at = now(),
              errors = array[jsonb_build_object('attempt', 1, 'at', '2026-12-01T10:00:01Z', 'error', '{error.Replace("'", "''")}')]
            where id = {job}
            """);
        return DateTimeOffset.Parse("2026-12-01T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static JsonElement Find(string json, long job) =>
        JsonDocument.Parse(json).RootElement.EnumerateArray().Single(j => j.GetProperty("Id").GetInt64() == job);

    [Fact]
    public async Task Staff_read_every_tenants_jobs_by_what_they_are_and_never_their_arguments_or_an_errors_text()
    {
        using var node = Build(works: false);
        var ada = NewMember();
        var (job, id) = await QueuedAsync(node, ada);
        await EndedAsync(job);

        var listed = await SendAsync(node, new ProbeAdminJobs(ada.Tenant), Staff);
        var inspected = await SendAsync(node, new ProbeAdminJob(job), Staff);

        var row = Find(listed, job);
        Assert.Equal("probe.run_cancellable", row.GetProperty("Name").GetString());
        Assert.Equal(ada.Tenant, row.GetProperty("Scope").GetString());
        Assert.Equal(ada.Subject, row.GetProperty("EnqueuedBy").GetString());
        Assert.Equal("InvalidOperationException", row.GetProperty("LastError").GetProperty("Exception").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("LastError").GetProperty("Code").ValueKind);
        foreach (var answer in new[] { listed, inspected })
        {
            Assert.DoesNotContain("sk_live_LEAKED", answer, StringComparison.Ordinal);
            Assert.DoesNotContain(id.ToString(), answer, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Single(JsonDocument.Parse(inspected).RootElement.GetProperty("Errors").EnumerateArray());
    }

    [Fact]
    public async Task A_retried_job_runs_once_more_as_whoever_enqueued_it_and_only_the_execution_staff_saw()
    {
        using var writer = Build(works: false);
        var ada = NewMember();
        var (job, id) = await QueuedAsync(writer, ada);
        var attempted = await EndedAsync(job);

        Assert.Equal("Moved", await SendAsync(writer, new ProbeAdminRetry(job, attempted.AddSeconds(1), null), Staff));
        Assert.Equal("Moved", await SendAsync(writer, new ProbeAdminRetry(job, null, null), Staff));
        Assert.Equal("Retried", await SendAsync(writer, new ProbeAdminRetry(job, attempted, null), Staff));
        Assert.Equal("available", await StateAsync(job));
        Assert.Equal(("1", "", ada.Subject), (await postgres.TextAsync("select attempt::text from oxbow_job where id = $1", job),
            await postgres.TextAsync("select coalesce(metadata ->> 'cancel_attempted_at', '') from oxbow_job where id = $1", job),
            await postgres.TextAsync("select metadata -> 'levee:by' ->> 'subject' from oxbow_job where id = $1", job)));

        using var worker = Build(works: true);
        await worker.StartAsync(Ct);
        await StepHosts.EventuallyAsync(async () => await StateAsync(job) == "completed");
        await worker.StopAsync(Ct);

        Assert.Equal(1, Cancellable.Runs[id]);
        Assert.Equal(ada.Subject, await postgres.TextAsync("select subject from levee_audit where operation = 'probe.run_cancellable' and scope = $1", ada.Tenant));
        Assert.Equal("Completed", await SendAsync(writer, new ProbeAdminRetry(job, await AttemptedAsync(job), null), Staff));
    }

    private async Task<DateTimeOffset?> AttemptedAsync(long job) =>
        DateTimeOffset.Parse(await postgres.TextAsync("select to_char(attempted_at at time zone 'utc', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"') from oxbow_job where id = $1", job),
            System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task A_retry_racing_the_queues_own_promotion_runs_the_job_once()
    {
        using var worker = Build(works: true);
        await worker.StartAsync(Ct);
        var ada = NewMember();
        var (job, id) = await QueuedAsync(worker, ada);
        var attempted = await EndedAsync(job);
        // Due for its next attempt now: the queue's scheduler and staff's retry both make it available, whichever is first.
        await postgres.ExecuteAsync($"update oxbow_job set state = 'retryable', finalized_at = null, scheduled_at = now() where id = {job}");

        var retried = await SendAsync(worker, new ProbeAdminRetry(job, attempted, null), Staff);
        await StepHosts.EventuallyAsync(async () => await StateAsync(job) == "completed");
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        await worker.StopAsync(Ct);

        Assert.Contains(retried, new[] { "Retried", "Waiting", "Running", "Moved" });
        Assert.Equal(1, Cancellable.Runs[id]);
        Assert.Equal("completed", await StateAsync(job));
    }

    [Fact]
    public async Task A_cancel_whose_staff_write_rolls_back_cancels_nothing()
    {
        using var node = Build(works: false);
        var ada = NewMember();
        var (job, _) = await QueuedAsync(node, ada);

        var failed = await node.Services.GetRequiredService<Dispatcher>().SendAsync(new ProbeAdminCancel(job, null, Fail: true), Staff, Ct);

        Assert.False(failed.IsSuccess);
        Assert.Equal(("scheduled", ""), (await StateAsync(job),
            await postgres.TextAsync("select coalesce(metadata ->> 'cancel_attempted_at', '') from oxbow_job where id = $1", job)));
        Assert.Equal("Waiting", await SendAsync(node, new ProbeAdminCancel(job, null, Fail: false), Staff));
        Assert.Equal("cancelled", await StateAsync(job));
        Assert.Equal("Finished", await SendAsync(node, new ProbeAdminCancel(job, null, Fail: false), Staff));
    }

    [Fact]
    public async Task A_job_whose_end_is_decided_spent_or_unfinished_is_never_retried()
    {
        using var node = Build(works: false);
        var ada = NewMember();
        var (waiting, _) = await QueuedAsync(node, ada);
        var (ended, _) = await QueuedAsync(node, ada);
        var (spent, _) = await QueuedAsync(node, ada);
        var (ceiling, _) = await QueuedAsync(node, ada);
        var endedAt = await EndedAsync(ended);
        var spentAt = await EndedAsync(spent);
        var ceilingAt = await EndedAsync(ceiling);
        // A success committed with its write before Oxbow knew: the ledger's end is the job's.
        await postgres.ExecuteAsync($"""
            insert into levee_job_end (job_table, job_id, state, scope, platform, subject, system, settled_at)
              values ('public.oxbow_job'::regclass, {ended}, 'succeeded', '{ada.Tenant}', false, '{ada.Subject}', false, now())
            """);
        await postgres.ExecuteAsync($"update oxbow_job set metadata = metadata || '{{\"levee:attempts\": 1}}' where id = {spent}");
        await postgres.ExecuteAsync($"update oxbow_job set attempt = 32767, max_attempts = 32767 where id = {ceiling}");

        Assert.Equal("Waiting", await SendAsync(node, new ProbeAdminRetry(waiting, null, null), Staff));
        Assert.Equal("Ended", await SendAsync(node, new ProbeAdminRetry(ended, endedAt, null), Staff));
        Assert.Equal("Spent", await SendAsync(node, new ProbeAdminRetry(spent, spentAt, null), Staff));
        Assert.Equal("Spent", await SendAsync(node, new ProbeAdminRetry(ceiling, ceilingAt, null), Staff));
        Assert.Equal(["scheduled", "cancelled", "cancelled", "cancelled"], [await StateAsync(waiting), await StateAsync(ended), await StateAsync(spent), await StateAsync(ceiling)]);
    }

    [Fact]
    public async Task What_a_job_runs_and_the_attempts_its_discard_waits_for_are_kept_beside_it_so_a_sealed_one_is_judged_too()
    {
        using var node = Build(works: false);
        var ada = NewMember();
        var message = await SendAsync(node, new EnqueueMessage(Guid.CreateVersion7(), ada.Tenant, EndWork.Succeeds, 2, null), ada);
        var reminder = await SendAsync(node, new EnqueueMessage(Guid.CreateVersion7(), ada.Tenant, EndWork.Succeeds, 2, null, Reminder: true), ada);
        Task<string> Stamp(long job) => postgres.TextAsync(
            "select coalesce(metadata ->> 'levee:operation', '') || '|' || coalesce(metadata ->> 'levee:attempts', '') from oxbow_job where id = $1", job);

        Assert.Equal(("probe.send_message|2", "probe.send_reminder|"), (await Stamp(message), await Stamp(reminder)));

        // Sealed, Postgres reads neither envelope: their stamps alone say which a retry would only discard.
        await postgres.ExecuteAsync($"update oxbow_job set kind = kind || '_sealed', args = '{{}}' where id in ({message}, {reminder})");
        var (messageAt, reminderAt) = (await EndedAsync(message), await EndedAsync(reminder));
        await postgres.ExecuteAsync($"update oxbow_job set attempt = 2 where id in ({message}, {reminder})");

        Assert.Equal("Spent", await SendAsync(node, new ProbeAdminRetry(message, messageAt, null), Staff));
        Assert.Equal("Retried", await SendAsync(node, new ProbeAdminRetry(reminder, reminderAt, null), Staff));
        Assert.Equal("probe.send_message", Find(await SendAsync(node, new ProbeAdminJobs(ada.Tenant), Staff), message).GetProperty("Name").GetString());
    }

    [Fact]
    public async Task A_running_job_is_retried_only_once_the_rescuer_has_given_the_execution_staff_saw_back()
    {
        using var node = Build(works: false);
        var ada = NewMember();
        var (job, _) = await QueuedAsync(node, ada);
        var attempted = await EndedAsync(job);
        await postgres.ExecuteAsync($"update oxbow_job set state = 'running', finalized_at = null where id = {job}");

        Assert.Equal("Running", await SendAsync(node, new ProbeAdminRetry(job, attempted, null), Staff));
        // The rescuer gives the stuck execution back as retryable, its attempt and start kept.
        await postgres.ExecuteAsync($"""
            update oxbow_job set state = 'retryable', scheduled_at = now() + interval '1 hour',
              errors = errors || jsonb_build_object('attempt', 1, 'at', now(), 'error', 'Stuck job rescued by Oxbow''s rescuer.')
            where id = {job}
            """);

        Assert.Equal("Retried", await SendAsync(node, new ProbeAdminRetry(job, attempted, null), Staff));
        Assert.Equal((int)AdminJobEnded.Rescued,
            JsonDocument.Parse(await SendAsync(node, new ProbeAdminJob(job), Staff)).RootElement.GetProperty("Errors")[1].GetProperty("Ended").GetInt32());
    }

    [Fact]
    public async Task An_end_decided_as_staff_retry_holds_the_row_waits_and_then_records_nothing()
    {
        using var node = Build(works: false);
        var ada = NewMember();
        var (job, _) = await QueuedAsync(node, ada);
        var attempted = await EndedAsync(job);
        var gate = Guid.CreateVersion7();

        var retrying = node.Services.GetRequiredService<Dispatcher>().SendAsync(new ProbeAdminRetry(job, attempted, gate), Staff, Ct);
        await Cancellable.Answered(gate).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // Oxbow's abandonment decided as the retry's write is still open: it waits on the row, then finds a job no longer ended.
        var refusing = RefuseAsync(job, ada);
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        Assert.False(refusing.IsCompleted, "The end was decided while staff's retry held the job.");
        Cancellable.Release(gate);

        Assert.Equal("Retried", (await retrying).Value);
        await refusing;
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_job_end where job_id = $1", job));
    }

    [Fact]
    public async Task A_retry_as_an_end_is_decided_waits_for_it_and_finds_it_decided()
    {
        using var node = Build(works: false);
        var ada = NewMember();
        var (job, _) = await QueuedAsync(node, ada);
        var attempted = await EndedAsync(job);

        await using var deciding = new NpgsqlConnection(postgres.Owner);
        await deciding.OpenAsync(Ct);
        await using var transaction = await deciding.BeginTransactionAsync(Ct);
        await RefuseAsync(deciding, job, ada);
        var retrying = node.Services.GetRequiredService<Dispatcher>().SendAsync(new ProbeAdminRetry(job, attempted, null), Staff, Ct);
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        Assert.False(retrying.IsCompleted, "Staff's retry didn't wait for the end being decided.");
        await transaction.CommitAsync(Ct);

        Assert.Equal("Ended", (await retrying).Value);
        Assert.Equal("cancelled", await StateAsync(job));
    }

    private async Task RefuseAsync(long job, Member member)
    {
        await using var connection = new NpgsqlConnection(postgres.Owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await RefuseAsync(connection, job, member);
        await transaction.CommitAsync(Ct);
    }

    /// <summary>The abandonment hook's refusal of a discard (its caller no longer restored), as Levee's bookkeeping marks its transaction.</summary>
    private static async Task RefuseAsync(NpgsqlConnection connection, long job, Member member)
    {
        await using var command = new NpgsqlCommand($"""
            select set_config('levee.job_end', 'levee', true), set_config('levee.platform', 'on', true), set_config('levee.membered', 'off', true);
            select levee_job_end_refuse('public.oxbow_job'::regclass, {job}, null, 'probe', '{member.Tenant}', false, '{member.Subject}', false, null, null,
              'abandoned', 'cancelled', 'Unavailable', 1);
            """, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task Only_Levees_admin_operations_reach_the_queues_admin_functions()
    {
        using var node = Build(works: false);
        var ada = NewMember();
        await QueuedAsync(node, ada);

        var sneaked = await node.Services.GetRequiredService<Dispatcher>().SendAsync(new ProbeSneakAdminJobs(), Staff, Ct);
        Assert.False(sneaked.IsSuccess);
        Assert.Contains("only Levee's own admin operations reach it", Logged(), StringComparison.Ordinal);

        // The app's role, at the platform, unmarked: refused by the database too.
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using (var unmarked = new NpgsqlCommand("""
            begin; select set_config('levee.platform', 'on', true), set_config('levee.membered', 'off', true);
            select * from public.levee_oxbow_admin_jobs(null, null, null, null, 10);
            """, app))
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => unmarked.ExecuteNonQueryAsync(Ct));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
        await new NpgsqlCommand("rollback", app).ExecuteNonQueryAsync(Ct);
        // Marked, and in a tenant's scope: refused.
        await using (var scoped = new NpgsqlCommand($"""
            begin; select set_config('levee.admin', 'levee', true), set_config('levee.scope', '{ada.Tenant}', true);
            select * from public.levee_oxbow_admin_jobs(null, null, null, null, 10);
            """, app))
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => scoped.ExecuteNonQueryAsync(Ct));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
        await new NpgsqlCommand("rollback", app).ExecuteNonQueryAsync(Ct);
        Assert.Equal("0,0,0", await postgres.TextAsync("""
            select concat_ws(',', has_function_privilege('jobs', 'public.levee_oxbow_admin_retry(bigint, timestamptz)', 'execute')::int,
              has_function_privilege('drain', 'public.levee_oxbow_admin_jobs(text[], text, text, bigint, integer)', 'execute')::int,
              has_function_privilege('app', 'public.levee_oxbow_admin_view(public.oxbow_job, boolean)', 'execute')::int)
            """));
    }
}

[Operation("levee.probe.admin_jobs", "system", Platform = true, Internal = true)]
public sealed record ProbeAdminJobs(string? Target) : IOperation<string>;

[Operation("levee.probe.admin_job", "system", Platform = true, Internal = true)]
public sealed record ProbeAdminJob(long Job) : IOperation<string>;

[Operation("levee.probe.admin_retry", "system", Platform = true, Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ProbeAdminRetry(long Job, DateTimeOffset? AttemptedAt, Guid? Gate) : IOperation<string>;

[Operation("levee.probe.admin_cancel", "system", Platform = true, Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent,
    Errors = ["probe.refused"])]
public sealed record ProbeAdminCancel(long Job, DateTimeOffset? AttemptedAt, bool Fail) : IOperation<string>;

[Operation("probe.sneak_admin_jobs", "system", Platform = true, Internal = true)]
public sealed record ProbeSneakAdminJobs : IOperation<string>;

internal sealed class ProbeAdminJobsHandler(JobsAdmin admin) : IOperationHandler<ProbeAdminJobs, string>
{
    public async Task<Result<string>> HandleAsync(ProbeAdminJobs operation, OperationContext context, CancellationToken ct) =>
        JsonSerializer.Serialize(await admin.ListAsync(null, null, operation.Target, null, 100, "levee.jobs.list", ct));
}

internal sealed class ProbeAdminJobHandler(JobsAdmin admin) : IOperationHandler<ProbeAdminJob, string>
{
    public async Task<Result<string>> HandleAsync(ProbeAdminJob operation, OperationContext context, CancellationToken ct) =>
        JsonSerializer.Serialize(await admin.InspectAsync(operation.Job, "levee.jobs.inspect", ct));
}

internal sealed class ProbeAdminRetryHandler(JobsAdmin admin) : IOperationHandler<ProbeAdminRetry, string>
{
    public async Task<Result<string>> HandleAsync(ProbeAdminRetry operation, OperationContext context, CancellationToken ct)
    {
        var retried = await admin.RetryAsync(operation.Job, operation.AttemptedAt, "levee.jobs.retry", ct);
        if (operation.Gate is { } gate)
        {
            Cancellable.Answer(gate);
            await Cancellable.Gate(gate).WaitAsync(ct);
        }
        return retried.ToString();
    }
}

internal sealed class ProbeAdminCancelHandler(JobsAdmin admin) : IOperationHandler<ProbeAdminCancel, string>
{
    public async Task<Result<string>> HandleAsync(ProbeAdminCancel operation, OperationContext context, CancellationToken ct)
    {
        var cancelled = await admin.CancelAsync(operation.Job, operation.AttemptedAt, "levee.jobs.cancel", ct);
        return operation.Fail ? Error.Conflict("probe.refused", "Refused after cancelling.") : cancelled.ToString();
    }
}

internal sealed class ProbeSneakAdminJobsHandler(JobsAdmin admin) : IOperationHandler<ProbeSneakAdminJobs, string>
{
    public async Task<Result<string>> HandleAsync(ProbeSneakAdminJobs operation, OperationContext context, CancellationToken ct) =>
        JsonSerializer.Serialize(await admin.ListAsync(null, null, null, null, 10, "levee.jobs.list", ct));
}
