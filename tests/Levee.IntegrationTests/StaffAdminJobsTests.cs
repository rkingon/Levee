using System.Text.Json;
using Levee.Admin;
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

    private static readonly StaffMember Staff = new("ops@platform.test", "session-1");

    private readonly Logs _logs = new();

    /// <summary>What the Host logged of a refusal it answered as its own failure: a bug's message, with its fix.</summary>
    private string Logged() => string.Join("\n", _logs.Entries.Select(e => e.Exception?.Message).OfType<string>());

    /// <param name="poll">How seldom Oxbow polls the queue, so a job reaches its worker sooner only by its queue's wake.</param>
    private IHost Build(bool works, bool approvals = true, TimeSpan? poll = null)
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
                o.FetchPollInterval = poll ?? o.FetchPollInterval;
            })
            .AddLeveeJobs();
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, StaffAdminAccess>();
        if (approvals)
        {
            builder.Services.AddScoped<IApprovals, ApproveAll>();
        }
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

    private async Task<string> ListedAsync(IHost host, string? scope) =>
        JsonSerializer.Serialize((await SendAsync(host, new ListJobs(Scope: scope, Take: 100), Staff)).Jobs);

    private async Task<string> InspectedAsync(IHost host, long job) => JsonSerializer.Serialize((await SendAsync(host, new InspectJob(job), Staff)).Job);

    private async Task<string> RetriedAsync(IHost host, long job, DateTimeOffset? attempted) =>
        (await SendAsync(host, new RetryJob(job, attempted), Staff)).ToString();

    private async Task<string> CancelledAsync(IHost host, long job, DateTimeOffset? attempted) =>
        (await SendAsync(host, new CancelJob(job, attempted), Staff)).ToString();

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

        var listed = await ListedAsync(node, ada.Tenant);
        var inspected = await InspectedAsync(node, job);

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
        // Nor does the app's role read it through staff's functions: what's said is cut where the owner's function reads it, a
        // code no end of Levee's has, and a timeout's own words, included.
        await postgres.ExecuteAsync($"""
            update oxbow_job set errors = errors
              || jsonb_build_object('attempt', 2, 'at', now(), 'error', 'JobRetryException: sk_live_code')
              || jsonb_build_object('attempt', 3, 'at', now(), 'error', 'TimeoutException: Job timed out after sk_live_words')
            where id = {job}
            """);
        var raw = await AdminCallAsync($"select public.levee_oxbow_admin_job({job})::text", commit: false);
        Assert.DoesNotContain("sk_live_", raw, StringComparison.Ordinal);
        Assert.Contains("TimeoutException: Job timed out after ", raw, StringComparison.Ordinal);
        // A job that never failed has no last error, and no history.
        var (fresh, _) = await QueuedAsync(node, ada);
        var never = JsonDocument.Parse(await InspectedAsync(node, fresh)).RootElement;
        Assert.Equal((JsonValueKind.Null, 0), (Find(await ListedAsync(node, ada.Tenant), fresh).GetProperty("LastError").ValueKind, never.GetProperty("Errors").GetArrayLength()));
    }

    [Fact]
    public async Task A_retried_job_runs_once_more_as_whoever_enqueued_it_and_only_the_execution_staff_saw()
    {
        using var writer = Build(works: false);
        var ada = NewMember();
        var (job, id) = await QueuedAsync(writer, ada);
        var attempted = await EndedAsync(job);

        Assert.Equal("Moved", await RetriedAsync(writer, job, attempted.AddSeconds(1)));
        Assert.Equal("Moved", await RetriedAsync(writer, job, null));
        Assert.Equal("Retried", await RetriedAsync(writer, job, attempted));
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
        Assert.Equal("Completed", await RetriedAsync(writer, job, await AttemptedAsync(job)));
    }

    /// <summary>
    /// The queue polled once a minute, its worker started and idle before staff retry: the job runs again within moments only
    /// because the retry wakes its queue. How long it took is written out, never asserted.
    /// </summary>
    [Fact]
    public async Task A_retried_job_starts_as_staffs_retry_commits_not_at_the_queues_next_poll()
    {
        using var worker = Build(works: true, poll: TimeSpan.FromMinutes(1));
        var ada = NewMember();
        var (job, id) = await QueuedAsync(worker, ada);
        var attempted = await EndedAsync(job);
        await worker.StartAsync(Ct);
        // Past the producer's first fetch as it starts, which would find the job by itself.
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);

        Assert.Equal("Retried", await RetriedAsync(worker, job, attempted));
        var retried = DateTime.UtcNow;
        var deadline = retried.AddSeconds(20);
        while (await StateAsync(job) != "completed" && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, Ct);
        }
        await worker.StopAsync(Ct);

        Assert.Equal("completed", await StateAsync(job));
        Assert.Equal(1, Cancellable.Runs[id]);
        TestContext.Current.TestOutputHelper?.WriteLine($"retried to completed: {(DateTime.UtcNow - retried).TotalMilliseconds:F0} ms");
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

        var retried = await RetriedAsync(worker, job, attempted);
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

        // Staff's cancel in a write that then fails: its mark and its notification go with the rollback.
        await using (var listening = new NpgsqlConnection(postgres.Owner))
        {
            await listening.OpenAsync(Ct);
            var heard = 0;
            listening.Notification += (_, _) => heard++;
            await new NpgsqlCommand("listen \"public.oxbow_control\"", listening).ExecuteNonQueryAsync(Ct);
            Assert.Equal("waiting", await AdminCallAsync($"select public.levee_oxbow_admin_cancel({job}, null)", commit: false));
            await listening.WaitAsync(TimeSpan.FromSeconds(1), Ct);
            Assert.Equal(0, heard);
        }

        Assert.Equal(("scheduled", ""), (await StateAsync(job),
            await postgres.TextAsync("select coalesce(metadata ->> 'cancel_attempted_at', '') from oxbow_job where id = $1", job)));
        Assert.Equal("Waiting", await CancelledAsync(node, job, null));
        Assert.Equal("cancelled", await StateAsync(job));
        Assert.Equal("Finished", await CancelledAsync(node, job, null));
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
        // Waiting to be tried again, its discard decided after the one attempt it has had: a retry would only decide it.
        await postgres.ExecuteAsync($"update oxbow_job set state = 'retryable', finalized_at = null, metadata = metadata || '{{\"levee:attempts\": 1}}' where id = {spent}");
        await postgres.ExecuteAsync($"update oxbow_job set attempt = 32767, max_attempts = 32767 where id = {ceiling}");

        Assert.Equal("Waiting", await RetriedAsync(node, waiting, null));
        Assert.Equal("Ended", await RetriedAsync(node, ended, endedAt));
        Assert.Equal("Spent", await RetriedAsync(node, spent, spentAt));
        Assert.Equal("Spent", await RetriedAsync(node, ceiling, ceilingAt));
        Assert.Equal(["scheduled", "cancelled", "retryable", "cancelled"], [await StateAsync(waiting), await StateAsync(ended), await StateAsync(spent), await StateAsync(ceiling)]);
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
        await postgres.ExecuteAsync($"update oxbow_job set attempt = 2, state = 'retryable', finalized_at = null where id in ({message}, {reminder})");

        Assert.Equal("Spent", await RetriedAsync(node, message, messageAt));
        Assert.Equal("Retried", await RetriedAsync(node, reminder, reminderAt));
        Assert.Equal("probe.send_message", Find(await ListedAsync(node, ada.Tenant), message).GetProperty("Name").GetString());
    }

    [Fact]
    public async Task A_sealed_job_queued_before_its_stamps_is_retried_only_while_oxbow_hasnt_ended_it()
    {
        using var node = Build(works: false);
        var ada = NewMember();
        var (ended, _) = await QueuedAsync(node, ada);
        var (waiting, _) = await QueuedAsync(node, ada);
        // As a sealed job's row was kept before 0.18.0: its envelope unreadable, nothing beside it saying what it runs.
        await postgres.ExecuteAsync($"update oxbow_job set kind = kind || '_sealed', args = '{{}}', metadata = metadata - 'levee:operation' - 'levee:attempts' where id in ({ended}, {waiting})");
        var (endedAt, waitingAt) = (await EndedAsync(ended), await EndedAsync(waiting));
        await postgres.ExecuteAsync($"update oxbow_job set state = 'retryable', finalized_at = null where id = {waiting}");

        Assert.Equal("Ended", await RetriedAsync(node, ended, endedAt));
        Assert.Equal("Retried", await RetriedAsync(node, waiting, waitingAt));
    }

    [Fact]
    public async Task A_running_job_is_retried_only_once_the_rescuer_has_given_the_execution_staff_saw_back()
    {
        using var node = Build(works: false);
        var ada = NewMember();
        var (job, _) = await QueuedAsync(node, ada);
        var attempted = await EndedAsync(job);
        await postgres.ExecuteAsync($"update oxbow_job set state = 'running', finalized_at = null where id = {job}");

        Assert.Equal("Running", await RetriedAsync(node, job, attempted));
        // The rescuer gives the stuck execution back as retryable, its attempt and start kept.
        await postgres.ExecuteAsync($"""
            update oxbow_job set state = 'retryable', scheduled_at = now() + interval '1 hour',
              errors = errors || jsonb_build_object('attempt', 1, 'at', now(), 'error', 'Stuck job rescued by Oxbow''s rescuer.')
            where id = {job}
            """);

        Assert.Equal("Retried", await RetriedAsync(node, job, attempted));
        Assert.Equal((int)Levee.Admin.AdminJobEnded.Rescued,
            JsonDocument.Parse(await InspectedAsync(node, job)).RootElement.GetProperty("Errors")[1].GetProperty("Ended").GetInt32());
    }

    [Fact]
    public async Task An_end_decided_as_staff_retry_holds_the_row_waits_and_then_records_nothing()
    {
        using var node = Build(works: false);
        var ada = NewMember();
        var (job, _) = await QueuedAsync(node, ada);
        var attempted = await EndedAsync(job);
        // Staff's retry, its write still open: Oxbow's abandonment decided meanwhile waits on the job's end lock, then finds a job no
        // longer ended.
        await using var app = await AdminConnectionAsync();
        await using var retrying = await app.BeginTransactionAsync(Ct);
        await MarkAsync(app, retrying);
        Assert.Equal("retried", (await new NpgsqlCommand($"select public.levee_oxbow_admin_retry({job}, '{attempted:O}')", app, retrying).ExecuteScalarAsync(Ct))?.ToString());
        var refusing = RefuseAsync(job, ada);
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        Assert.False(refusing.IsCompleted, "The end was decided while staff's retry held the job.");
        await retrying.CommitAsync(Ct);

        await refusing;
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_job_end where job_id = $1", job));
    }

    [Fact]
    public async Task A_late_end_for_an_execution_staff_ran_again_records_nothing_and_the_new_runs_end_is_kept()
    {
        using var node = Build(works: false);
        var ada = NewMember();
        var (job, _) = await QueuedAsync(node, ada);
        var first = await EndedAsync(job);
        Assert.Equal("Retried", await RetriedAsync(node, job, first));
        // The retried run ended too, before the first execution's hook was told of its own end.
        var second = first.AddMinutes(5);
        await postgres.ExecuteAsync($"update oxbow_job set state = 'cancelled', attempt = 2, attempted_at = '{second:O}', finalized_at = now() where id = {job}");

        await RefuseAsync(job, ada, ended: first);
        var late = await postgres.CountAsync("select count(*) from levee_job_end where job_id = $1", job);
        await RefuseAsync(job, ada, ended: second);

        Assert.Equal(0, late);
        Assert.Equal("discard_refused", await postgres.TextAsync("select state from levee_job_end where job_id = $1", job));
    }

    [Fact]
    public async Task A_discarding_job_oxbow_ended_is_never_staffs_to_retry_and_a_late_word_for_an_earlier_execution_ends_nothing()
    {
        using var host = Build(works: false);
        var ada = NewMember();
        var id = Guid.CreateVersion7();
        var job = await SendAsync(host, new EnqueueMessage(id, ada.Tenant, EndWork.Refused, 2, null), ada);
        await postgres.ExecuteAsync($"update oxbow_job set state = 'discarded', attempt = 1, attempted_at = '2026-12-01T10:00:00Z', finalized_at = now() where id = {job}");
        var first = await OxbowRowAsync(job);
        // Staff don't run it again: its end is its hook's to record. Run again some other way, its late word still ends nothing.
        Assert.Equal("Ended", await RetriedAsync(host, job, first.AttemptedAt));
        await postgres.ExecuteAsync($"update oxbow_job set state = 'discarded', attempt = 2, attempted_at = '2026-12-01T10:05:00Z', finalized_at = now() where id = {job}");
        var second = await OxbowRowAsync(job);
        var endings = host.Services.GetRequiredService<JobEndings>();

        await endings.AbandonedAsync(new JobDiscardContext(first, JobState.Discarded, JobDiscardReason.AttemptsExhausted, null), Ct);
        var late = await postgres.CountAsync("select count(*) from levee_job_end where job_id = $1", job);
        await endings.AbandonedAsync(new JobDiscardContext(second, JobState.Discarded, JobDiscardReason.AttemptsExhausted, null), Ct);

        Assert.Equal(0, late);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_job_end where job_id = $1 and attempts = 2", job));
    }

    /// <summary>The job's row as Oxbow's own client reads it, the jobs role's: what its discard hook is handed.</summary>
    private async Task<JobRow> OxbowRowAsync(long job)
    {
        var reader = Host.CreateApplicationBuilder();
        reader.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.Jobs));
        reader.Services.AddOxbow();
        using var built = reader.Build();
        return (await built.Services.GetRequiredService<IOxbowClient>().GetAsync(job, Ct))!;
    }

    [Fact]
    public void Each_port_answers_its_own_operation_alone_not_another_admin_write()
    {
        using var host = Build(works: false);
        var catalog = host.Services.GetRequiredService<OperationCatalog>();
        var current = new CurrentOperation();
        var context = new OperationContext(Staff, catalog.Find(typeof(RetryJob))!, new WorkScope(null, ReadOnly: false), DateTimeOffset.UtcNow);
        current.Context = context;

        using (AmbientOperation.Enter(context))
        {
            Assert.Same(context, StaffAdmin.Running(current, "the queue", "levee.jobs.retry", write: true));
            var refused = Assert.Throws<InvalidOperationException>(() => StaffAdmin.Running(current, "the queue", "levee.jobs.cancel", write: true));
            Assert.Contains("it isn't levee.jobs.cancel", refused.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_retry_as_an_end_is_decided_waits_for_it_and_finds_it_decided()
    {
        using var node = Build(works: false);
        var ada = NewMember();
        var (job, _) = await QueuedAsync(node, ada);
        var attempted = await EndedAsync(job);

        await using var deciding = new NpgsqlConnection(postgres.App);
        await deciding.OpenAsync(Ct);
        await using var transaction = await deciding.BeginTransactionAsync(Ct);
        await RefuseAsync(deciding, job, ada);
        var retrying = RetriedAsync(node, job, attempted);
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        Assert.False(retrying.IsCompleted, "Staff's retry didn't wait for the end being decided.");
        await transaction.CommitAsync(Ct);

        Assert.Equal("Ended", await retrying);
        Assert.Equal("cancelled", await StateAsync(job));
    }

    /// <summary>The app's role at the platform, in a transaction Levee's admin port marks, as an admin operation's unit of work is.</summary>
    private async Task<NpgsqlConnection> AdminConnectionAsync()
    {
        var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        return connection;
    }

    private static async Task MarkAsync(NpgsqlConnection connection, NpgsqlTransaction transaction) =>
        await new NpgsqlCommand($"select set_config('levee.platform', 'on', true), set_config('levee.membered', 'off', true), set_config('{StaffAdmin.Setting}', '{StaffAdmin.Mark}', true)",
            connection, transaction).ExecuteNonQueryAsync(Ct);

    private async Task<string?> AdminCallAsync(string sql, bool commit)
    {
        await using var connection = await AdminConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await MarkAsync(connection, transaction);
        var answer = (await new NpgsqlCommand(sql, connection, transaction).ExecuteScalarAsync(Ct))?.ToString();
        if (commit)
        {
            await transaction.CommitAsync(Ct);
        }
        else
        {
            await transaction.RollbackAsync(Ct);
        }
        return answer;
    }

    private async Task RefuseAsync(long job, Member member, DateTimeOffset? ended = null)
    {
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await RefuseAsync(connection, job, member, ended);
        await transaction.CommitAsync(Ct);
    }

    /// <summary>
    /// The abandonment hook's refusal of a discard (its caller no longer restored), as Levee's bookkeeping marks its transaction,
    /// naming the execution Oxbow ended where the hook was told it.
    /// </summary>
    private static async Task RefuseAsync(NpgsqlConnection connection, long job, Member member, DateTimeOffset? ended = null)
    {
        await using var command = new NpgsqlCommand($"""
            select set_config('levee.job_end', '{LeveeSchema.OwnJobEnds}', true), set_config('levee.platform', 'on', true), set_config('levee.membered', 'off', true),
              set_config('levee.job_end_ended', '{ended?.ToString("O", System.Globalization.CultureInfo.InvariantCulture)}', true);
            select levee_job_end_refuse('public.oxbow_job'::regclass, {job}, null, 'probe', '{member.Tenant}', false, '{member.Subject}', false, null, null,
              'abandoned', 'cancelled', 'Unavailable', 1);
            """, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task Staff_alone_run_them_and_each_change_is_the_very_call_a_person_approved()
    {
        using var node = Build(works: false);
        using var unapproved = Build(works: false, approvals: false);
        var dispatcher = node.Services.GetRequiredService<Dispatcher>();
        var ada = NewMember();
        var (job, _) = await QueuedAsync(node, ada);

        var byMember = await dispatcher.SendAsync(new ListJobs(), ada, Ct);
        var bySystem = await dispatcher.SendAsync(new CancelJob(job, null), new SystemPrincipal("ops"), Ct);
        var unasked = await unapproved.Services.GetRequiredService<Dispatcher>().SendAsync(new CancelJob(job, null), Staff, Ct);

        Assert.Equal((LeveeErrors.StaffOnly, LeveeErrors.StaffOnly, LeveeErrors.ApprovalRequired), (byMember.Error?.Code, bySystem.Error?.Code, unasked.Error?.Code));
        Assert.Equal("scheduled", await StateAsync(job));
        Assert.Equal("Waiting", await CancelledAsync(node, job, null));
        Assert.Contains(ApproveAll.Asked, a => a.Operation.Name == "levee.jobs.cancel" && a.Principal == Staff && a.Input.Contains($"{job}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_admin_operation_is_in_the_catalog_listed_to_staff_and_to_no_one_else()
    {
        using var node = Build(works: false);
        var dispatcher = node.Services.GetRequiredService<Dispatcher>();
        string[] admin = ["levee.jobs.list", "levee.jobs.inspect", "levee.jobs.retry", "levee.jobs.cancel", "levee.audit.query", "levee.inbound.list",
            "levee.inbound.replay", "levee.webhooks.list", "levee.webhooks.replay", "levee.events.drains", "levee.events.rejected", "levee.events.replay"];
        var ours = dispatcher.Catalog.All.Where(o => admin.Contains(o.Name)).ToList();

        var toStaff = await dispatcher.ListedAsync(Staff, ours, Ct);
        var toMember = await dispatcher.ListedAsync(NewMember(), ours, Ct);

        Assert.Equal(admin.Order(StringComparer.Ordinal), ours.Select(o => o.Name).Order(StringComparer.Ordinal));
        Assert.All(ours, o => Assert.True(o.StaffOnly && (o.Effects.HasFlag(Effects.Write) == o.Destructive), o.Name));
        Assert.Equal(admin.Order(StringComparer.Ordinal), toStaff.Value!.Select(o => o.Name).Order(StringComparer.Ordinal));
        Assert.Empty(toMember.Value!);
    }

    [Fact]
    public async Task Only_Levees_admin_operations_reach_the_queues_admin_functions()
    {
        using var node = Build(works: false);
        var ada = NewMember();
        await QueuedAsync(node, ada);

        var sneaked = await node.Services.GetRequiredService<Dispatcher>().SendAsync(new ProbeSneakAdminJobs(), new SystemPrincipal("ops"), Ct);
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

[Operation("probe.sneak_admin_jobs", "system", Platform = true, Internal = true)]
public sealed record ProbeSneakAdminJobs : IOperation<string>;

internal sealed class ProbeSneakAdminJobsHandler(JobsAdmin admin) : IOperationHandler<ProbeSneakAdminJobs, string>
{
    public async Task<Result<string>> HandleAsync(ProbeSneakAdminJobs operation, OperationContext context, CancellationToken ct) =>
        JsonSerializer.Serialize(await admin.ListAsync(null, null, null, null, 10, ct));
}
