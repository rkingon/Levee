using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// The background work of a partition once it has ended, as the runtime and jobs roles: a job, a scheduled job, a process and
/// a pending discard each end once with <c>scope.ended</c> recorded, never attempted again; one running across the ending
/// finishes what's outside the store, and nothing of it follows its next unit. What may pass keeps its retries, and the
/// platform's work and another partition's run.
/// </summary>
public sealed class EndedPartitionJobTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string Told = $": {LeveeErrors.PartitionEnded}";

    /// <param name="works">False for a Host that only enqueues, so work waits for the ending before any runs.</param>
    /// <param name="members">People's memberships held by Levee: a member's process runs as them, held to their membership.</param>
    private IHost Build(bool works = true, bool members = false)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, members ? o => o.Membership(m => m.Role("writer", "member")) : null);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddDataProtection();
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o =>
            {
                if (works)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 4 };
                }
            })
            .AddLeveeJobs();
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, PeopleAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestorePeople>();
        return builder.Build();
    }

    /// <summary>
    /// Each module keeping a partition's rows ends them through a function of its own; one installed from before its release
    /// refuses every ending, so a stand-in is made where it's missing, never over the module's own.
    /// </summary>
    internal static string StandIns { get; } = string.Concat(LeveeSchema.EndingModules.Select(m => $$"""
        do $stand_in$ begin
          if to_regprocedure('public.levee_partition_end_{{m.Module}}(text)') is null then
            execute 'create function public.levee_partition_end_{{m.Module}}(p_partition text) returns void language plpgsql security definer set search_path = public, pg_temp as $f$ begin perform 1; end $f$';
            execute 'revoke all on function public.levee_partition_end_{{m.Module}}(text) from public';
          end if;
        end $stand_in$;

        """));

    private Task StandInsAsync() => postgres.ExecuteAsync(StandIns);

    private static (string Tenant, Member Member) NewTenant(string who = "ada")
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"{who}@{tenant}", tenant));
    }

    private static async Task<long> EnqueueAsync(IHost host, Principal by, string tenant, Guid id, EndedKind kind, EndedWork work = EndedWork.Returns,
        int maxAttempts = 3, DateTimeOffset? runAt = null, string? gate = null)
    {
        var queued = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new EnqueueEnded(id, tenant, kind, work, maxAttempts, runAt, gate), by, Ct);
        Assert.True(queued.IsSuccess, queued.Error?.Code);
        return queued.Value;
    }

    private async Task CloseAsync(IHost host, string tenant, Principal by)
    {
        await StandInsAsync();
        var closed = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CloseEndedTenant(tenant), by, Ct);
        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal(1L, await postgres.CountAsync("select count(*) from levee_partition_ended where partition = $1", tenant));
    }

    private Task<string> StateAsync(long job) => postgres.TextAsync("select state::text from oxbow_job where id = $1", job);

    /// <summary>Once the job is final: its state, its attempt, and what its last attempt told Oxbow.</summary>
    private async Task<string> FinalAsync(long job)
    {
        await StepHosts.EventuallyAsync(async () => await StateAsync(job) is "completed" or "cancelled" or "discarded");
        return await postgres.TextAsync("select state::text || '|' || attempt::text || '|' || coalesce(errors[array_upper(errors, 1)] ->> 'error', '') from oxbow_job where id = $1", job);
    }

    /// <summary>A job's end as Levee recorded it: its state, why, the code, the kind, the attempts and what it was refused with.</summary>
    private Task<string> EndAsync(long job) => postgres.TextAsync("""
        select coalesce(max(concat_ws('|', state, ended, error_code, error_kind, attempts::text, refused)), '')
        from levee_job_end where job_id = $1 and job_table = 'public.oxbow_job'::regclass
        """, job);

    private async Task<string> RecordedAsync(long job)
    {
        await StepHosts.EventuallyAsync(async () => (await EndAsync(job)).Split('|')[0] is "succeeded" or "discarded" or "discard_refused");
        return await EndAsync(job);
    }

    private static string Cancelled(int attempt) => $"cancelled|{attempt}|JobCancelException{Told}";

    /// <summary>Each job run again through Oxbow's own client, as <c>dotnet levee dev jobs</c> retries one.</summary>
    private async Task RetryByHandAsync(params long[] jobs)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.Jobs));
        builder.Services.AddOxbow();
        using var oxbow = builder.Build();
        foreach (var job in jobs)
        {
            await oxbow.Services.GetRequiredService<IOxbowClient>().RetryAsync(job, Ct);
        }
    }

    [Fact]
    public async Task Work_enqueued_before_the_ending_and_claimed_after_ends_once_with_scope_ended()
    {
        var (tenant, ada) = NewTenant();
        var (job, scheduled, discarding, process, discardingProcess) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7());
        long[] queued;
        using (var enqueuer = Build(works: false))
        {
            queued =
            [
                await EnqueueAsync(enqueuer, ada, tenant, job, EndedKind.Job),
                await EnqueueAsync(enqueuer, ada, tenant, scheduled, EndedKind.Job, runAt: DateTimeOffset.UtcNow.AddSeconds(2)),
                await EnqueueAsync(enqueuer, ada, tenant, discarding, EndedKind.JobWithDiscard),
                await EnqueueAsync(enqueuer, ada, tenant, process, EndedKind.Process),
                await EnqueueAsync(enqueuer, ada, tenant, discardingProcess, EndedKind.ProcessWithDiscard, maxAttempts: 1),
            ];
            await CloseAsync(enqueuer, tenant, ada);
        }
        using var host = Build();
        await host.StartAsync(Ct);

        Assert.Equal(Cancelled(1), await FinalAsync(queued[0]));
        Assert.Equal(Cancelled(1), await FinalAsync(queued[1]));
        Assert.Equal($"discard_refused|refused|{LeveeErrors.PartitionEnded}|Forbidden|1|{LeveeErrors.PartitionEnded}", await RecordedAsync(queued[2]));
        Assert.Equal(Cancelled(1), await FinalAsync(queued[3]));
        // Checked before its body: nothing of it ran, so no attempt of it did.
        Assert.Equal($"discard_refused|refused|{LeveeErrors.PartitionEnded}|Forbidden|0|{LeveeErrors.PartitionEnded}", await RecordedAsync(queued[4]));
        Assert.StartsWith("completed|1|", await FinalAsync(queued[2]), StringComparison.Ordinal);
        Assert.StartsWith("completed|1|", await FinalAsync(queued[4]), StringComparison.Ordinal);
        Assert.All(new[] { job, scheduled, discarding }, id => Assert.Equal(0, EndedRuns.Of(id, "job")));
        Assert.All(new[] { process, discardingProcess }, id => Assert.Equal(0, EndedRuns.Of(id, "body") + EndedRuns.Of(id, "outside")));
        Assert.All(new[] { discarding, discardingProcess }, id => Assert.Equal(0, EndedRuns.Of(id, "discard-tried")));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task Work_retried_by_hand_after_its_partition_ended_is_refused_the_same_once_more()
    {
        var (tenant, ada) = NewTenant();
        var (job, discarding, process) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        long[] queued;
        using (var enqueuer = Build(works: false))
        {
            queued =
            [
                await EnqueueAsync(enqueuer, ada, tenant, job, EndedKind.Job),
                await EnqueueAsync(enqueuer, ada, tenant, discarding, EndedKind.JobWithDiscard),
                await EnqueueAsync(enqueuer, ada, tenant, process, EndedKind.Process),
            ];
            await CloseAsync(enqueuer, tenant, ada);
        }
        using var host = Build();
        await host.StartAsync(Ct);
        foreach (var each in queued)
        {
            await FinalAsync(each);
        }
        var end = await EndAsync(queued[1]);
        var before = await Task.WhenAll(queued.Select(AttemptedAsync));

        await RetryByHandAsync(queued);

        Assert.Matches($"^cancelled\\|\\d+\\|JobCancelException{Told}$", await RanAgainAsync(queued[0], before[0]));
        Assert.Matches($"^cancelled\\|\\d+\\|JobCancelException{Told}$", await RanAgainAsync(queued[2], before[2]));
        // Its end is recorded: the run finds it and decides nothing again.
        Assert.StartsWith("completed|", await RanAgainAsync(queued[1], before[1]), StringComparison.Ordinal);
        Assert.Equal(end, await EndAsync(queued[1]));
        Assert.Equal((0, 0, 0, 0), (EndedRuns.Of(job, "job"), EndedRuns.Of(discarding, "job"), EndedRuns.Of(discarding, "discard-tried"), EndedRuns.Of(process, "body")));
        await host.StopAsync(Ct);
    }

    private Task<string> AttemptedAsync(long job) => postgres.TextAsync("select coalesce(attempted_at::text, '') from oxbow_job where id = $1", job);

    /// <summary>Once it has run again since <paramref name="attempted"/> and is final again: as <see cref="FinalAsync"/> says.</summary>
    private async Task<string> RanAgainAsync(long job, string attempted)
    {
        await StepHosts.EventuallyAsync(async () => await AttemptedAsync(job) != attempted && await StateAsync(job) is "completed" or "cancelled" or "discarded");
        return await FinalAsync(job);
    }

    /// <summary>Rows from before targets were kept: the ending holds them by what their envelopes say.</summary>
    [Fact]
    public async Task Older_rows_with_no_target_end_once_with_scope_ended()
    {
        var (tenant, ada) = NewTenant();
        var (job, process) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        long[] queued;
        using (var enqueuer = Build(works: false))
        {
            queued = [await EnqueueAsync(enqueuer, ada, tenant, job, EndedKind.Job), await EnqueueAsync(enqueuer, ada, tenant, process, EndedKind.Process)];
            await postgres.ExecuteAsync($"update oxbow_job set metadata = metadata - 'levee:target' - 'levee:holder' - 'levee:holders' where id in ({queued[0]}, {queued[1]})");
            await CloseAsync(enqueuer, tenant, ada);
        }
        Assert.Equal(0L, await postgres.CountAsync($"select count(*) from oxbow_job where id in ({queued[0]}, {queued[1]}) and metadata ? 'levee:target'"));
        using var host = Build();
        await host.StartAsync(Ct);

        Assert.Equal(Cancelled(1), await FinalAsync(queued[0]));
        Assert.Equal(Cancelled(1), await FinalAsync(queued[1]));
        Assert.Equal((0, 0), (EndedRuns.Of(job, "job"), EndedRuns.Of(process, "body")));
        await host.StopAsync(Ct);
    }

    /// <summary>A member's process: the ending took their membership, and it's the ending its run is refused with.</summary>
    [Fact]
    public async Task A_members_process_claimed_after_the_ending_is_refused_as_ended_not_as_no_member()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        var ada = new Person($"ada-{Guid.NewGuid():N}");
        await using (var owner = new NpgsqlConnection(postgres.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var tx = await owner.BeginTransactionAsync(Ct);
            await LeveeOwner.GrantMembershipAsync(tx, tenant, ada.Subject, ["writer"], Ct);
            await tx.CommitAsync(Ct);
        }
        var id = Guid.CreateVersion7();
        long queued;
        using (var enqueuer = Build(works: false, members: true))
        {
            queued = await EnqueueAsync(enqueuer, ada, tenant, id, EndedKind.Process);
            await CloseAsync(enqueuer, tenant, ada);
        }
        using var host = Build(members: true);
        await host.StartAsync(Ct);

        Assert.Equal(Cancelled(1), await FinalAsync(queued));
        Assert.Equal(0, EndedRuns.Of(id, "body"));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_pending_discard_delivered_after_the_ending_is_refused_once_with_scope_ended()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        var job = await EnqueueAsync(host, ada, tenant, id, EndedKind.JobWithDiscard, EndedWork.Refused);
        await StepHosts.EventuallyAsync(async () => (await EndAsync(job)).StartsWith("pending_discard", StringComparison.Ordinal) && EndedRuns.Of(id, "discard-tried") > 0);

        await CloseAsync(host, tenant, ada);
        var tried = EndedRuns.Of(id, "discard-tried");
        EndedRuns.Gate($"discard:{id}").Go.TrySetResult();

        Assert.Equal($"discard_refused|refused|probe.refused|Conflict|1|{LeveeErrors.PartitionEnded}", await RecordedAsync(job));
        Assert.Equal(0, EndedRuns.Of(id, "discarded"));
        Assert.InRange(EndedRuns.Of(id, "discard-tried") - tried, 0, 1);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_stranded_discard_settled_after_the_ending_is_refused_once()
    {
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        long job;
        using (var host = Build())
        {
            await host.StartAsync(Ct);
            job = await EnqueueAsync(host, ada, tenant, id, EndedKind.JobWithDiscard, EndedWork.Refused);
            await StepHosts.EventuallyAsync(async () => (await EndAsync(job)).StartsWith("pending_discard", StringComparison.Ordinal) && EndedRuns.Of(id, "discard-tried") > 0);
            await host.StopAsync(Ct);
        }
        await postgres.ExecuteAsync($"update oxbow_job set state = 'cancelled', finalized_at = now() where id = {job}");
        using var settling = Build(works: false);
        await CloseAsync(settling, tenant, ada);
        EndedRuns.Gate($"discard:{id}").Go.TrySetResult();

        await settling.Services.GetRequiredService<JobEndings>().SettleAsync(Ct);
        var settled = await EndAsync(job);
        await settling.Services.GetRequiredService<JobEndings>().SettleAsync(Ct);

        Assert.Equal($"discard_refused|refused|probe.refused|Conflict|1|{LeveeErrors.PartitionEnded}", settled);
        Assert.Equal(settled, await EndAsync(job));
        Assert.Equal(0, EndedRuns.Of(id, "discarded"));
    }

    /// <summary>
    /// A job whose unit is open as the ending comes: the ending waits for it, then commits once it has failed for now; its retry
    /// is refused at its unit, once, and nothing runs again.
    /// </summary>
    [Fact]
    public async Task A_job_running_across_the_ending_is_refused_at_its_next_unit_and_ends()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        var gate = $"job:{id}";
        var job = await EnqueueAsync(host, ada, tenant, id, EndedKind.Job, EndedWork.TransientOnce, gate: gate);
        await EndedRuns.Gate(gate).Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var closing = CloseAsync(host, tenant, ada);
        await Task.Delay(300, Ct);
        Assert.False(closing.IsCompleted);
        EndedRuns.Gate(gate).Go.TrySetResult();
        await closing;

        Assert.Equal(Cancelled(2), await FinalAsync(job));
        Assert.Equal(1, EndedRuns.Of(id, "job"));
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// A process mid-way as its partition ends: the long step it's in finishes, the next unit it opens is refused, and none of
    /// what it does after runs, though it ignores the refusal and goes on; it isn't run again.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_process_running_across_the_ending_finishes_its_step_and_nothing_follows(bool discards)
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        var gate = $"outside:{id}";
        var job = await EnqueueAsync(host, ada, tenant, id, discards ? EndedKind.ProcessWithDiscard : EndedKind.Process, gate: gate);
        await EndedRuns.Gate(gate).Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        await CloseAsync(host, tenant, ada);
        EndedRuns.Gate(gate).Go.TrySetResult();

        if (discards)
        {
            Assert.Equal($"discard_refused|refused|{LeveeErrors.PartitionEnded}|Forbidden|1|{LeveeErrors.PartitionEnded}", await RecordedAsync(job));
            Assert.StartsWith("completed|1|", await FinalAsync(job), StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(Cancelled(1), await FinalAsync(job));
        }
        Assert.Equal((1, 1, 1), (EndedRuns.Of(id, "body"), EndedRuns.Of(id, "write:first"), EndedRuns.Of(id, "outside")));
        Assert.Equal((0, 0, 0, 0), (EndedRuns.Of(id, "write:second"), EndedRuns.Of(id, "write:helper"), EndedRuns.Of(id, "step-after"), EndedRuns.Of(id, "long-after")));
        Assert.Equal(0, EndedRuns.Of(id, "discard-tried"));
        await host.StopAsync(Ct);
    }

    /// <summary>A process whose last act is a send refused as the partition ended, returning at once: it ends with the partition all the same.</summary>
    [Fact]
    public async Task A_process_whose_last_send_meets_the_ending_ends_with_it()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        var gate = $"outside:{id}";
        var job = await EnqueueAsync(host, ada, tenant, id, EndedKind.Process, EndedWork.SendsThenReturns, gate: gate);
        await EndedRuns.Gate(gate).Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        await CloseAsync(host, tenant, ada);
        EndedRuns.Gate(gate).Go.TrySetResult();

        Assert.Equal(Cancelled(1), await FinalAsync(job));
        Assert.Equal((1, 0), (EndedRuns.Of(id, "outside"), EndedRuns.Of(id, "write:second")));
        await host.StopAsync(Ct);
    }

    /// <summary>Two long steps with no unit between them: the second doesn't follow the first across the ending.</summary>
    [Fact]
    public async Task A_long_step_doesnt_follow_another_across_the_ending()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        var gate = $"outside:{id}";
        var job = await EnqueueAsync(host, ada, tenant, id, EndedKind.Process, EndedWork.Straddles, gate: gate);
        await EndedRuns.Gate(gate).Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        await CloseAsync(host, tenant, ada);
        EndedRuns.Gate(gate).Go.TrySetResult();

        Assert.Equal(Cancelled(1), await FinalAsync(job));
        Assert.Equal((1, 0), (EndedRuns.Of(id, "outside"), EndedRuns.Of(id, "long-after")));
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// Another partition's work, a subscope's of another partition, and the platform's work enqueued from the ended partition's
    /// write all run; a subscope's of the ended one ends with it.
    /// </summary>
    [Fact]
    public async Task The_platforms_work_and_another_partitions_run_and_a_subscopes_ends_with_its_partition()
    {
        var (tenant, ada) = NewTenant();
        var (other, bo) = NewTenant("bo");
        var sub = $"{tenant}:sub";
        var otherSub = $"{other}:sub";
        var ids = Enumerable.Range(0, 6).Select(_ => Guid.CreateVersion7()).ToArray();
        long[] queued;
        using (var enqueuer = Build(works: false))
        {
            queued =
            [
                await EnqueueAsync(enqueuer, bo, other, ids[0], EndedKind.Job),
                await EnqueueAsync(enqueuer, bo, other, ids[1], EndedKind.Process),
                await EnqueueAsync(enqueuer, new Member($"bo@{otherSub}", otherSub), otherSub, ids[2], EndedKind.Process),
                await EnqueueAsync(enqueuer, ada, tenant, ids[3], EndedKind.PlatformJob),
                await EnqueueAsync(enqueuer, ada, tenant, ids[4], EndedKind.PlatformProcess),
                await EnqueueAsync(enqueuer, new Member($"ada@{sub}", sub), sub, ids[5], EndedKind.Process),
            ];
            await CloseAsync(enqueuer, tenant, ada);
        }
        using var host = Build();
        await host.StartAsync(Ct);

        foreach (var job in queued[..5])
        {
            Assert.StartsWith("completed|1|", await FinalAsync(job), StringComparison.Ordinal);
        }
        Assert.Equal(Cancelled(1), await FinalAsync(queued[5]));
        Assert.Equal((1, 1, 1), (EndedRuns.Of(ids[0], "job"), EndedRuns.Of(ids[1], "long-after"), EndedRuns.Of(ids[2], "long-after")));
        await StepHosts.EventuallyAsync(() => Task.FromResult(EndedRuns.Of(ids[4], "platform-process") == 1));
        Assert.Equal((1, 0), (EndedRuns.Of(ids[3], "platform-job"), EndedRuns.Of(ids[5], "body")));
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// What may pass keeps its retries: a run that fails for now, a handler's own answer of the code in a partition that's live,
    /// and an ending that waits on the work and then rolls back.
    /// </summary>
    [Fact]
    public async Task Only_a_committed_ending_ends_work_and_what_may_pass_is_retried()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        var (transient, answered) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        var retried = await EnqueueAsync(host, ada, tenant, transient, EndedKind.ProcessWithDiscard, EndedWork.TransientOnce);
        var carriedOn = await EnqueueAsync(host, ada, tenant, answered, EndedKind.Process, EndedWork.AnswersEnded);

        Assert.Equal("succeeded", await RecordedAsync(retried));
        Assert.Equal(2, EndedRuns.Of(transient, "body"));
        Assert.StartsWith("completed|1|", await FinalAsync(carriedOn), StringComparison.Ordinal);
        Assert.Equal((1, 1, 1), (EndedRuns.Of(answered, "write:second"), EndedRuns.Of(answered, "step-after"), EndedRuns.Of(answered, "long-after")));
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// An ending holding the partition, not yet committed: work that meets it waits, and runs once it rolls back. The process's
    /// check reads before the ending commits, so it's its first write that waits.
    /// </summary>
    [Fact]
    public async Task Work_meeting_an_ending_that_rolls_back_runs()
    {
        var (tenant, ada) = NewTenant();
        var (job, process) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var gate = $"close:{tenant}";
        using var host = Build();
        long[] queued;
        using (var enqueuer = Build(works: false))
        {
            queued = [await EnqueueAsync(enqueuer, ada, tenant, job, EndedKind.Job), await EnqueueAsync(enqueuer, ada, tenant, process, EndedKind.Process)];
        }
        await StandInsAsync();
        var closing = host.Services.GetRequiredService<Dispatcher>().SendAsync(new CloseEndedTenant(tenant, gate, Fails: true), ada, Ct);
        await EndedRuns.Gate(gate).Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        await host.StartAsync(Ct);
        await StepHosts.EventuallyAsync(async () => await postgres.CountAsync("""
            select count(*) from pg_locks where locktype = 'advisory' and not granted and database = (select oid from pg_database where datname = current_database())
            """) >= 2);
        EndedRuns.Gate(gate).Go.TrySetResult();
        var closed = await closing;

        Assert.Equal("probe.refused", closed.Error?.Code);
        Assert.Equal(0L, await postgres.CountAsync("select count(*) from levee_partition_ended where partition = $1", tenant));
        Assert.StartsWith("completed|1|", await FinalAsync(queued[0]), StringComparison.Ordinal);
        Assert.StartsWith("completed|1|", await FinalAsync(queued[1]), StringComparison.Ordinal);
        Assert.Equal((1, 1), (EndedRuns.Of(job, "job"), EndedRuns.Of(process, "long-after")));
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// A step whose partition can't be read, in a process that swallows the step's failure and returns: the run snoozes all the
    /// same, spending no attempt, and the step runs once the partition can be read.
    /// </summary>
    [Fact]
    public async Task A_step_whose_partition_cant_be_read_snoozes_the_run_whatever_its_body_makes_of_it()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        var gate = $"outside:{id}";
        var job = await EnqueueAsync(host, ada, tenant, id, EndedKind.ProcessWithDiscard, EndedWork.SwallowsFailures, maxAttempts: 1, gate: gate);
        await EndedRuns.Gate(gate).Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await postgres.ExecuteAsync("revoke execute on function public.levee_partition_fence(text, text) from app");
        try
        {
            EndedRuns.Gate(gate).Go.TrySetResult();
            await StepHosts.EventuallyAsync(async () => await StateAsync(job) == "scheduled");
            Assert.Equal((0, 0, ""), (EndedRuns.Of(id, "step-after"), EndedRuns.Of(id, "long-after"), await EndAsync(job)));
        }
        finally
        {
            await postgres.ExecuteAsync("grant execute on function public.levee_partition_fence(text, text) to app");
        }
        await postgres.ExecuteAsync($"update oxbow_job set scheduled_at = now() where id = {job}");

        Assert.Equal("succeeded", await RecordedAsync(job));
        Assert.Equal((2, 1, 1), (EndedRuns.Of(id, "body"), EndedRuns.Of(id, "step-after"), EndedRuns.Of(id, "long-after")));
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// A partition that can't be read (its fence's execute revoked): never taken for ended, and no attempt spent on it, so a
    /// one-attempt process runs its body once it can be read again.
    /// </summary>
    [Fact]
    public async Task A_process_whose_partition_cant_be_read_waits_and_runs_once_it_can()
    {
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        long job;
        using (var enqueuer = Build(works: false))
        {
            job = await EnqueueAsync(enqueuer, ada, tenant, id, EndedKind.ProcessWithDiscard, maxAttempts: 1);
        }
        await postgres.ExecuteAsync("revoke execute on function public.levee_partition_fence(text, text) from app");
        try
        {
            using var host = Build();
            await host.StartAsync(Ct);
            await StepHosts.EventuallyAsync(async () => await postgres.TextAsync("select state::text || '|' || (attempted_at is not null)::text from oxbow_job where id = $1", job)
                == "scheduled|true");
            Assert.Equal((0, ""), (EndedRuns.Of(id, "body"), await EndAsync(job)));
            await host.StopAsync(Ct);
        }
        finally
        {
            await postgres.ExecuteAsync("grant execute on function public.levee_partition_fence(text, text) to app");
        }
        await postgres.ExecuteAsync($"update oxbow_job set scheduled_at = now() where id = {job}");
        using var again = Build();
        await again.StartAsync(Ct);

        Assert.Equal("succeeded", await RecordedAsync(job));
        Assert.Equal(1, EndedRuns.Of(id, "body"));
        await again.StopAsync(Ct);
    }
}
