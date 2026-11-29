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
/// A step whose write committed, run again before the step was recorded (its run died, failed or was snoozed), is answered
/// what it committed: its handler runs once, under a key derived from the process and the step.
/// </summary>
public sealed class ProcessStepKeyTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build(bool seal = false, TimeSpan? keyLifetime = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddDataProtection();
        builder.Services.AddLeveeOxbow(o => o.Queues["default"] = new QueueOptions { MaxWorkers = 4 }).AddLeveeJobs(sealSecrets: seal).AddArgsEncryption();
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

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private async Task<StepRun> RunAsync(IHost host, Member ada, StepWork work, int processes = 1, int maxAttempts = 25)
    {
        var run = StepRun.For(ada.Tenant);
        run.Expect(processes);
        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartStepWork(ada.Tenant, work, processes, maxAttempts), ada, Ct)).IsSuccess);
        await run.Done.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        return run;
    }

    private Task<long> KeysAsync(string tenant) =>
        postgres.CountAsync("select count(*) from levee_idempotency where scope = $1 and starts_with(key, 'process' || chr(31))", tenant);

    [Theory]
    [InlineData(StepWork.FailAfterCommit)]
    [InlineData(StepWork.SnoozeAfterCommit)]
    public async Task A_step_whose_write_committed_before_its_run_ended_is_answered_what_it_committed(StepWork work)
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();

        var run = await RunAsync(host, ada, work);

        // Run twice; the handler once, one note; the rerun answered the note the first run made.
        Assert.Equal(2, run.Runs);
        Assert.Equal(1, run.Handled);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        Assert.Single(run.Answers.Distinct());
        // Released as the process completed: every step that sent one is recorded.
        await Eventually(async () => await KeysAsync(tenant) == 0);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_rescuer_that_reruns_a_step_whose_write_committed_is_answered_what_it_committed()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        var run = StepRun.For(tenant);
        run.Expect(1);

        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartStepWork(tenant, StepWork.RescuedAfterCommit, 1, 25), ada, Ct)).IsSuccess);
        await run.Committed.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        // What the rescuer does to a run that went quiet inside its step: the job is another attempt's now, run elsewhere.
        await postgres.ExecuteAsync($"update oxbow_job set state = 'available', scheduled_at = now() where kind = 'levee_process' and args::text like '%{tenant}%'");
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
        var (tenant, ada) = NewTenant();

        var run = await RunAsync(host, ada, StepWork.LoopFailsAfterTwo);

        // The first run sent two of three, then died; the rerun was answered those two, and sent the third.
        Assert.Equal(3, run.Handled);
        Assert.Equal(3, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        Assert.Equal(["one", "two", "three"], run.Texts.OrderBy(t => t.Order).Select(t => t.Text).Distinct());
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task Two_processes_and_two_steps_never_share_a_key()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();

        // Two processes started together, each sending the same write in two steps, each step's run dying once after its
        // write committed: four writes, each its own, none twice.
        var run = await RunAsync(host, ada, StepWork.SameWriteInTwoSteps, processes: 2);

        Assert.Equal(4, run.Handled);
        Assert.Equal(4, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_steps_key_outlives_the_lifetime_a_callers_key_has()
    {
        // A caller's key would have lapsed before the rerun: a process's step's holds until the process completes.
        using var host = Build(keyLifetime: TimeSpan.Zero);
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();

        var run = await RunAsync(host, ada, StepWork.FailAfterCommit);

        Assert.Equal((2, 1), (run.Runs, run.Handled));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_step_that_sends_other_input_on_its_rerun_is_refused_before_its_handler_runs()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();

        var run = await RunAsync(host, ada, StepWork.OtherInputOnRerun);

        Assert.Equal(1, run.Handled);
        Assert.Equal([ErrorKind.Internal], run.Refused);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_sealed_process_replays_a_steps_secret_answer_that_it_keeps_only_sealed()
    {
        using var host = Build(seal: true);
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();

        var run = await RunAsync(host, ada, StepWork.IssueSecret);

        // Issued once; the rerun got the same token, which the key keeps only as ciphertext.
        Assert.Equal((2, 1), (run.Runs, run.Handled));
        var token = Assert.Single(run.Answers.Distinct());
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_idempotency where position($1 in coalesce(result, '')) > 0", token));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task An_unsealed_process_cant_send_a_write_answering_a_secret_from_a_step()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();

        var run = await RunAsync(host, ada, StepWork.IssueSecretUnsealed);

        // Refused before its handler runs: a key that couldn't keep the answer would answer the rerun with nothing.
        Assert.Equal(0, run.Handled);
        Assert.Equal([ErrorKind.Internal], run.Refused);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task What_a_process_that_never_completed_kept_is_swept_once_its_job_is_gone()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();

        // One attempt, which commits a step's write and dies: discarded, and its key kept, since it may be retried.
        await RunAsync(host, ada, StepWork.FailAfterCommit, maxAttempts: 1);
        await Eventually(async () => await postgres.CountAsync(
            "select count(*) from oxbow_job where kind = 'levee_process' and args::text like '%' || $1 || '%' and state = 'discarded'", tenant) == 1);

        await postgres.ExecuteAsync(LeveeSchema.SweepEndedProcessKeys());
        Assert.Equal(1, await KeysAsync(tenant));

        await postgres.ExecuteAsync($"delete from oxbow_job where args::text like '%{tenant}%'");
        await postgres.ExecuteAsync(LeveeSchema.SweepEndedProcessKeys());
        Assert.Equal(0, await KeysAsync(tenant));
        await host.StopAsync(Ct);
    }

    private static async Task Eventually(Func<Task<bool>> holds)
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

public enum StepWork
{
    FailAfterCommit,
    RescuedAfterCommit,
    SnoozeAfterCommit,
    LoopFailsAfterTwo,
    SameWriteInTwoSteps,
    OtherInputOnRerun,
    IssueSecret,
    IssueSecretUnsealed,
}

/// <summary>A write that makes what it writes fresh each time its handler runs: what a rerun's second run would duplicate.</summary>
[Operation("probe.note_fresh", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record NoteFresh(string Tenant, string Text) : IOperation<Guid>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class NoteFreshHandler(INotes notes) : IOperationHandler<NoteFresh, Guid>
{
    public Task<Result<Guid>> HandleAsync(NoteFresh operation, OperationContext context, CancellationToken ct)
    {
        var id = context.NewId();
        notes.Add(Note.Create(id, operation.Tenant, NoteText.From(operation.Text).Value, context.Now));
        StepRun.For(operation.Tenant).Handle();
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
        StepRun.For(operation.Tenant).Handle();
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
internal sealed class StepWorkProcess : IProcess<StepWorkInput>
{
    public async Task RunAsync(StepWorkInput input, ProcessContext context, CancellationToken ct)
    {
        var run = StepRun.For(input.Tenant);
        var first = run.Ran(input.Copy) == 1;
        switch (input.Work)
        {
            case StepWork.FailAfterCommit or StepWork.SnoozeAfterCommit:
                await context.StepAsync("note it", async token =>
                {
                    var noted = await context.SendAsync(new NoteFresh(input.Tenant, "once"), token);
                    run.Answer(noted.Value.ToString());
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
                        throw new InvalidOperationException("The run died after its step's write committed.");
                    }
                    return noted;
                }, ct);
                break;
            case StepWork.RescuedAfterCommit:
                await context.StepAsync("note it", async token =>
                {
                    var noted = await context.SendAsync(new NoteFresh(input.Tenant, "once"), token);
                    run.Answer(noted.Value.ToString());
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
                        var noted = await context.SendAsync(new NoteFresh(input.Tenant, texts[i]), token);
                        run.Text(i, texts[i]);
                        if (first && i == 1)
                        {
                            throw new InvalidOperationException("The run died two writes into its step.");
                        }
                        _ = noted.Value;
                    }
                    return Result<Unit>.Success(Unit.Value);
                }, ct);
                break;
            case StepWork.SameWriteInTwoSteps:
                foreach (var step in (string[])["note it", "note it again"])
                {
                    await context.StepAsync(step, async token =>
                    {
                        var noted = await context.SendAsync(new NoteFresh(input.Tenant, "same"), token);
                        if (run.Stepped(input.Copy, step) == 1)
                        {
                            throw new InvalidOperationException("The run died after its step's write committed.");
                        }
                        return noted;
                    }, ct);
                }
                break;
            case StepWork.OtherInputOnRerun:
                var other = await context.StepAsync("note the run", async token =>
                {
                    var noted = await context.SendAsync(new NoteFresh(input.Tenant, $"run {run.Runs}"), token);
                    if (first)
                    {
                        throw new InvalidOperationException("The run died after its step's write committed.");
                    }
                    return noted;
                }, ct);
                if (!other.IsSuccess)
                {
                    run.Refuse(other.Error.Kind);
                }
                break;
            case StepWork.IssueSecret or StepWork.IssueSecretUnsealed:
                var issued = await context.StepAsync("issue a key", async token =>
                {
                    var key = await context.SendAsync(new IssueFreshKey(input.Tenant), token);
                    if (!key.IsSuccess)
                    {
                        return key.Error;
                    }
                    run.Answer(key.Value.Token);
                    if (first)
                    {
                        throw new InvalidOperationException("The run died after its step's write committed.");
                    }
                    return Result<bool>.Success(true);
                }, ct);
                if (!issued.IsSuccess)
                {
                    run.Refuse(issued.Error.Kind);
                }
                break;
        }
        run.Finished(input.Copy);
    }
}

/// <summary>What a tenant's processes did: their runs, their handlers' runs, what each step was answered.</summary>
internal sealed class StepRun
{
    private static readonly ConcurrentDictionary<string, StepRun> All = new();

    private readonly ConcurrentDictionary<int, int> _runs = new();
    private readonly ConcurrentDictionary<(int, string), int> _steps = new();
    private readonly ConcurrentDictionary<int, bool> _finished = new();
    private int _handled;
    private int _expected;

    public static StepRun For(string tenant) => All.GetOrAdd(tenant, _ => new StepRun());

    public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Committed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Runs => _runs.Values.Sum();

    public int Handled => _handled;

    public ConcurrentBag<string> Answers { get; } = [];

    public ConcurrentBag<(int Order, string Text)> Texts { get; } = [];

    public ConcurrentBag<ErrorKind> Refused { get; } = [];

    public void Expect(int processes) => _expected = processes;

    public int Ran(int copy) => _runs.AddOrUpdate(copy, 1, (_, n) => n + 1);

    public int Stepped(int copy, string step) => _steps.AddOrUpdate((copy, step), 1, (_, n) => n + 1);

    public void Handle() => Interlocked.Increment(ref _handled);

    public void Answer(string answer) => Answers.Add(answer);

    public void Text(int order, string text) => Texts.Add((order, text));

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
