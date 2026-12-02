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
