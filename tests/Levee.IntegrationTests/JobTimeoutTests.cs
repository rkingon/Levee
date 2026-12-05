using System.Reflection;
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
/// A job's own timeout, in place of the node's <c>JobTimeout</c>: the run's token is signalled at it, and the rescuer leaves a
/// run alone until it passes.
/// </summary>
public sealed class JobTimeoutTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build(TimeSpan jobTimeout, TimeSpan? rescueAfter = null, bool works = true, Logs? logs = null)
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
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o =>
            {
                o.JobTimeout = jobTimeout;
                if (rescueAfter is { } rescue)
                {
                    o.RescueStuckJobsAfter = rescue;
                    // Oxbow passes over stuck jobs every 30 seconds and keeps the interval its own: shortened so a test sees a few passes.
                    typeof(OxbowOptions).GetProperty("RescuerInterval", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(o, TimeSpan.FromMilliseconds(250));
                }
                if (works)
                {
                    o.Queues["timeouts"] = new QueueOptions { MaxWorkers = 4 };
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

    private static async Task<long> QueueAsync(IHost host, Member member, Guid id, TimedWork work, TimeSpan? timeout, int maxAttempts = 1)
    {
        var queued = await host.Services.GetRequiredService<Dispatcher>()
            .SendAsync(new QueueTimed(id, member.Tenant, work, timeout, maxAttempts), member, Ct);
        Assert.True(queued.IsSuccess, queued.Error?.Message);
        return queued.Value;
    }

    private async Task<string> SettledAsync(long job)
    {
        var state = "";
        await StepHosts.EventuallyAsync(async () =>
            (state = await postgres.TextAsync("select coalesce(max(state::text), '') from oxbow_job where id = $1 and state in ('completed', 'cancelled', 'discarded')", job)) != "");
        return state;
    }

    private Task<string> LastErrorAsync(long job) =>
        postgres.TextAsync("select coalesce(errors[array_upper(errors, 1)] ->> 'error', '') from oxbow_job where id = $1", job);

    [Theory]
    [InlineData(TimedWork.Operation)]
    [InlineData(TimedWork.Process)]
    public async Task A_run_is_cancelled_at_its_own_timeout_however_long_the_nodes_is(TimedWork work)
    {
        using var host = Build(jobTimeout: TimeSpan.FromHours(1));
        await host.StartAsync(Ct);
        var member = NewMember();
        var id = Guid.CreateVersion7();

        var job = await QueueAsync(host, member, id, work, TimeSpan.FromMilliseconds(500));

        Assert.Equal("discarded", await SettledAsync(job));
        Assert.Contains("timed out", await LastErrorAsync(job), StringComparison.OrdinalIgnoreCase);
        Assert.True(Timed.Cancelled.ContainsKey(id), "The run's token was never signalled.");
        await host.StopAsync(Ct);
    }

    [Theory]
    [InlineData(TimedWork.Operation)]
    [InlineData(TimedWork.Process)]
    public async Task A_run_given_longer_outlives_the_nodes_timeout(TimedWork work)
    {
        using var host = Build(jobTimeout: TimeSpan.FromMilliseconds(300));
        await host.StartAsync(Ct);
        var member = NewMember();
        var id = Guid.CreateVersion7();

        var job = await QueueAsync(host, member, id, work == TimedWork.Operation ? TimedWork.OperationFinishes : TimedWork.ProcessFinishes,
            TimeSpan.FromSeconds(30));

        Assert.Equal("completed", await SettledAsync(job));
        Assert.False(Timed.Cancelled.ContainsKey(id));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_process_that_heartbeats_through_a_long_step_isnt_rescued()
    {
        using var host = Build(jobTimeout: TimeSpan.FromHours(1), rescueAfter: TimeSpan.FromSeconds(1));
        await host.StartAsync(Ct);
        var member = NewMember();
        var id = Guid.CreateVersion7();

        var job = await QueueAsync(host, member, id, TimedWork.ProcessHeartbeats, TimeSpan.FromSeconds(30), maxAttempts: 3);

        Assert.Equal("completed", await SettledAsync(job));
        Assert.Equal(1, Timed.Runs.GetValueOrDefault(id));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_process_silent_after_its_heartbeat_is_rescued_and_run_again()
    {
        using var host = Build(jobTimeout: TimeSpan.FromHours(1), rescueAfter: TimeSpan.FromSeconds(1));
        await host.StartAsync(Ct);
        var member = NewMember();
        var id = Guid.CreateVersion7();

        var job = await QueueAsync(host, member, id, TimedWork.ProcessFallsSilent, TimeSpan.FromSeconds(30), maxAttempts: 3);

        await StepHosts.EventuallyAsync(() => Task.FromResult(Timed.Runs.GetValueOrDefault(id) >= 2));
        Timed.Release(id);
        Assert.Equal("completed", await SettledAsync(job));
        await host.StopAsync(Ct);
    }

    [Theory]
    [InlineData(3600, false)]
    [InlineData(1, true)]
    public async Task The_rescuer_leaves_a_dead_run_alone_until_its_own_timeout_passes(int timeoutSeconds, bool rescued)
    {
        var member = NewMember();
        var id = Guid.CreateVersion7();
        long job;
        using (var queuer = Build(jobTimeout: TimeSpan.FromHours(1), works: false))
        {
            job = await QueueAsync(queuer, member, id, TimedWork.ProcessFinishes, TimeSpan.FromSeconds(timeoutSeconds), maxAttempts: 3);
        }
        // As a node that died mid-run left it: running since a while ago, never heartbeating.
        await postgres.ExecuteAsync($"""
            update oxbow_job set state = 'running', attempt = 1, attempted_at = now() - interval '30 seconds',
              attempted_by = array['gone'], scheduled_at = now() - interval '30 seconds'
            where id = {job}
            """);

        // Maintenance runs on the elected leader of a node that works queues; the rescuer passes every quarter second here.
        using var host = Build(jobTimeout: TimeSpan.FromHours(1), rescueAfter: TimeSpan.FromSeconds(1));
        await host.StartAsync(Ct);
        if (rescued)
        {
            // Rescued, it's run again, and finishes.
            await StepHosts.EventuallyAsync(() => Task.FromResult(Timed.Runs.ContainsKey(id)));
        }
        else
        {
            // Left alone past many passes: still the dead node's.
            await Task.Delay(TimeSpan.FromSeconds(6), Ct);
            Assert.Equal("running", await postgres.TextAsync("select state::text from oxbow_job where id = $1", job));
            Assert.False(Timed.Runs.ContainsKey(id));
        }
        await host.StopAsync(Ct);
    }

    [Theory]
    [InlineData(TimedWork.Operation, "-00:00:00.001")]
    [InlineData(TimedWork.Process, "-00:00:00.001")]
    [InlineData(TimedWork.Operation, "00:00:00")]
    [InlineData(TimedWork.Process, "10675199.02:48:05.4775807")]
    public async Task A_stored_timeout_no_job_could_be_given_is_read_as_none_and_warned_of_once(TimedWork work, string stored)
    {
        var member = NewMember();
        var id = Guid.CreateVersion7();
        long job;
        using (var queuer = Build(jobTimeout: TimeSpan.FromHours(1), works: false))
        {
            job = await QueueAsync(queuer, member, id, work, TimeSpan.FromHours(1));
        }
        // As a row another writer stored: an infinite run, one cancelled at once, one past what a timer takes.
        await postgres.ExecuteAsync($"update oxbow_job set args = jsonb_set(args, '{{timeout}}', to_jsonb('{stored}'::text)) where id = {job}");
        var logs = new Logs();

        using var host = Build(jobTimeout: TimeSpan.FromMilliseconds(500), logs: logs);
        await host.StartAsync(Ct);

        // Held to the node's timeout instead: signalled, never left to run forever.
        Assert.Equal("discarded", await SettledAsync(job));
        Assert.True(Timed.Cancelled.ContainsKey(id), "The run's token was never signalled.");
        Assert.Single(logs.Entries, e => e.Message.StartsWith($"Job {job} stores a timeout of", StringComparison.Ordinal));
        await host.StopAsync(Ct);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(5_000_000_000)]
    public async Task A_timeout_that_isnt_finite_and_positive_is_refused_as_its_asked(long milliseconds)
    {
        using var host = Build(jobTimeout: TimeSpan.FromHours(1), works: false);
        var member = NewMember();

        foreach (var work in new[] { TimedWork.Operation, TimedWork.Process })
        {
            var queued = await host.Services.GetRequiredService<Dispatcher>()
                .SendAsync(new QueueTimed(Guid.CreateVersion7(), member.Tenant, work, TimeSpan.FromMilliseconds(milliseconds), 1), member, Ct);

            Assert.Equal(ErrorKind.Internal, queued.Error?.Kind);
        }
    }
}

public enum TimedWork
{
    Operation,
    OperationFinishes,
    Process,
    ProcessFinishes,
    ProcessHeartbeats,
    ProcessFallsSilent,
}

/// <summary>What each timed run saw, by its input's id.</summary>
internal static class Timed
{
    public static readonly ConcurrentDictionary<Guid, int> Runs = new();

    public static readonly ConcurrentDictionary<Guid, bool> Cancelled = new();

    private static readonly ConcurrentDictionary<Guid, TaskCompletionSource> Gates = new();

    public static Task Gate(Guid id) => Gates.GetOrAdd(id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    public static void Release(Guid id) => Gates.GetOrAdd(id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    public static async Task WaitAsync(Guid id, TimeSpan forHowLong, CancellationToken ct)
    {
        try
        {
            await Task.Delay(forHowLong, ct);
        }
        catch (OperationCanceledException)
        {
            Cancelled[id] = true;
            throw;
        }
    }
}

[Operation("probe.queue_timed", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record QueueTimed(Guid Id, string Tenant, TimedWork Work, TimeSpan? Timeout, int MaxAttempts) : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.run_timed", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record RunTimed(Guid Id, string Tenant, TimedWork Work) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record TimedProcessInput(Guid Id, TimedWork Work);

internal sealed class QueueTimedHandler(IJobs jobs) : IOperationHandler<QueueTimed, long>
{
    public async Task<Result<long>> HandleAsync(QueueTimed operation, OperationContext context, CancellationToken ct)
    {
        var options = new JobOptions(Queue: "timeouts", MaxAttempts: operation.MaxAttempts) { Timeout = operation.Timeout };
        if (operation.Work is TimedWork.Operation or TimedWork.OperationFinishes)
        {
            var queued = await jobs.EnqueueAsync(new RunTimed(operation.Id, operation.Tenant, operation.Work), options, ct);
            return queued.IsSuccess ? queued.Value.JobId : queued.Error;
        }
        return (await jobs.StartAsync(new TimedProcessInput(operation.Id, operation.Work), options, ct)).JobId;
    }
}

internal sealed class RunTimedHandler : IOperationHandler<RunTimed, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RunTimed operation, OperationContext context, CancellationToken ct)
    {
        Timed.Runs.AddOrUpdate(operation.Id, 1, (_, n) => n + 1);
        await Timed.WaitAsync(operation.Id, operation.Work == TimedWork.Operation ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(1), ct);
        return Unit.Value;
    }
}

internal sealed class TimedProcess : IProcess<TimedProcessInput>
{
    public async Task RunAsync(TimedProcessInput input, ProcessContext context, CancellationToken ct)
    {
        Timed.Runs.AddOrUpdate(input.Id, 1, (_, n) => n + 1);
        switch (input.Work)
        {
            case TimedWork.Process:
                await Timed.WaitAsync(input.Id, Timeout.InfiniteTimeSpan, ct);
                break;
            case TimedWork.ProcessFinishes:
                await Timed.WaitAsync(input.Id, TimeSpan.FromSeconds(1), ct);
                break;
            case TimedWork.ProcessHeartbeats:
                // Three seconds of work, past a rescue horizon of one, told alive throughout.
                for (var i = 0; i < 15; i++)
                {
                    await context.HeartbeatAsync(ct);
                    await Timed.WaitAsync(input.Id, TimeSpan.FromMilliseconds(200), ct);
                }
                break;
            case TimedWork.ProcessFallsSilent:
                // Its first run heartbeats once and then says nothing; it's rescued and run again, which finishes once released.
                await context.HeartbeatAsync(ct);
                if (Timed.Runs[input.Id] == 1)
                {
                    await Timed.Gate(input.Id).WaitAsync(ct);
                }
                break;
        }
    }
}
