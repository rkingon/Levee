using System.Collections.Concurrent;
using System.Reflection;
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
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>
/// A process's long step (<see cref="ProcessContext.LongStepAsync{TPort, T}"/>): its adapter the step's own, outside any
/// transaction, kept alive as it runs, cancelled with the run, rescued from a dead node, replayed once recorded, and its
/// identity (caller, scope, port, adapter) present only while it runs.
/// </summary>
public sealed class LongStepTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build(string name, TimeSpan? rescueAfter = null, bool works = true, bool seal = false)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Configuration["Probe:LongNamed"] = "ecs";
        // Named, so what this host's connections hold open is told from every other test's.
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { ApplicationName = name }.ConnectionString;
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddDataProtection();
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o =>
            {
                if (rescueAfter is { } rescue)
                {
                    o.RescueStuckJobsAfter = rescue;
                    // Oxbow passes over stuck jobs every 30 seconds and keeps the interval its own: shortened so a test sees a few passes.
                    typeof(OxbowOptions).GetProperty("RescuerInterval", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(o, TimeSpan.FromMilliseconds(250));
                }
                if (works)
                {
                    o.Queues["long"] = new QueueOptions { MaxWorkers = 4 };
                }
            })
            .AddLeveeJobs(sealSecrets: seal).AddArgsEncryption(o => o.UniqueKeySecret = PostgresFixture.UniqueKeySecret);
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestoreMembers>();
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private static async Task<long> StartAsync(IHost host, Member member, LongMode mode, TimeSpan timeout, int maxAttempts = 1)
    {
        var started = await host.Services.GetRequiredService<Dispatcher>()
            .SendAsync(new StartLong(member.Tenant, mode, timeout, maxAttempts), member, Ct);
        Assert.True(started.IsSuccess, started.Error?.Message);
        return started.Value;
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

    [Fact]
    public async Task A_long_step_runs_outside_any_transaction_as_its_process_and_is_answered_from_its_record_after()
    {
        var (tenant, ada) = NewTenant();
        using var host = Build($"long-{tenant}");
        await host.StartAsync(Ct);
        var run = LongRun.For(tenant);
        var made = LongWork.Made;

        var job = await StartAsync(host, ada, LongMode.Records, TimeSpan.FromSeconds(30), maxAttempts: 3);

        await run.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // Blocked in its adapter: nothing of this host's holds a transaction open.
        Assert.Equal(0, await postgres.CountAsync("select count(*) from pg_stat_activity where application_name = $1 and xact_start is not null", $"long-{tenant}"));
        run.Release.TrySetResult();

        Assert.Equal("completed", await SettledAsync(job));
        // Two runs, the process snoozing after the step on its first: the second is answered from the record, its port never made.
        Assert.Equal((2, 1, 1), (run.Runs, LongWork.Made - made, run.Calls));
        Assert.True(run.Disposed);
        var seen = run.Seen!;
        // The very principal the run sends as, its credential's limits and confinement on it.
        Assert.Same(run.Principal, seen.Caller);
        Assert.Equal(ada.Subject, seen.Caller.Subject);
        Assert.False(seen.Scope!.Unscoped);
        Assert.Equal(tenant, seen.Scope?.Key);
        Assert.Equal(typeof(ILongWork), seen.Port);
        Assert.IsType<LongWork>(seen.Adapter);
        Assert.Null(seen.AdapterName);
        Assert.Equal("work", seen.Step);
        Assert.True(run.SameAdapter);
        // A task the adapter left running holds the identity no longer once the step has ended.
        Assert.False(await run.Lingering.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_long_step_started_by_the_platform_runs_in_no_scope()
    {
        var (tenant, _) = NewTenant();
        using var host = Build($"long-{tenant}");
        await host.StartAsync(Ct);
        var run = LongRun.For(tenant);

        var started = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartLongPlatform(tenant), new SystemPrincipal("cron"), Ct);
        Assert.True(started.IsSuccess, started.Error?.Message);
        run.Release.TrySetResult();

        Assert.Equal("completed", await SettledAsync(started.Value));
        Assert.Null(run.Seen!.Scope);
        Assert.Equal("cron", run.Seen.Caller.Subject);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_long_step_started_in_no_ones_scope_is_held_there()
    {
        var (tenant, _) = NewTenant();
        using var host = Build($"long-{tenant}");
        await host.StartAsync(Ct);
        var run = LongRun.For(tenant);
        run.Release.TrySetResult();

        var started = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartLongUnscoped(tenant), new SystemPrincipal("cron"), Ct);
        Assert.True(started.IsSuccess, started.Error?.Message);

        Assert.Equal("completed", await SettledAsync(started.Value));
        // No one's scope, told from the platform's (null): what a credential is acquired for differs.
        Assert.Equal(new WorkScope(null, ReadOnly: false) { Unscoped = true }, run.Seen!.Scope);
        Assert.Same(run.Principal, run.Seen.Caller);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_long_step_names_the_adapter_its_ports_setting_chose()
    {
        var (tenant, ada) = NewTenant();
        using var host = Build($"long-{tenant}");
        await host.StartAsync(Ct);
        var run = LongRun.For(tenant);
        run.Release.TrySetResult();

        var job = await StartAsync(host, ada, LongMode.Named, TimeSpan.FromSeconds(30));

        Assert.Equal("completed", await SettledAsync(job));
        var seen = run.Seen!;
        Assert.Equal(typeof(ILongNamed), seen.Port);
        Assert.IsType<EcsLongNamed>(seen.Adapter);
        Assert.Equal("ecs", seen.AdapterName);
        Assert.True(run.SameAdapter);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_long_step_that_runs_past_the_rescue_horizon_is_kept_alive_by_its_own_heartbeat()
    {
        var (tenant, ada) = NewTenant();
        using var host = Build($"long-{tenant}", rescueAfter: TimeSpan.FromSeconds(1));
        await host.StartAsync(Ct);
        var run = LongRun.For(tenant);

        var job = await StartAsync(host, ada, LongMode.Blocks, TimeSpan.FromSeconds(30), maxAttempts: 3);
        await run.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // Three rescue horizons with the adapter blocked, saying nothing itself.
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        run.Release.TrySetResult();

        Assert.Equal("completed", await SettledAsync(job));
        Assert.Equal((1, 1), (run.Runs, run.Calls));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_long_step_whose_node_died_is_rescued_and_run_again_though_its_timeout_is_far_off()
    {
        var (tenant, ada) = NewTenant();
        long job;
        using (var queuer = Build($"long-{tenant}", works: false))
        {
            job = await StartAsync(queuer, ada, LongMode.Records, TimeSpan.FromHours(1), maxAttempts: 3);
        }
        // As a node that died mid long step left it: running, its last heartbeat (from this attempt) long past the horizon.
        await postgres.ExecuteAsync($"""
            update oxbow_job set state = 'running', attempt = 1, attempted_at = now() - interval '30 seconds',
              attempted_by = array['gone'], scheduled_at = now() - interval '30 seconds',
              metadata = metadata || jsonb_build_object('oxbow:heartbeat_at', now() - interval '20 seconds')
            where id = {job}
            """);
        var run = LongRun.For(tenant);
        run.Release.TrySetResult();

        using var host = Build($"long-{tenant}", rescueAfter: TimeSpan.FromSeconds(1));
        await host.StartAsync(Ct);

        Assert.Equal("completed", await SettledAsync(job));
        Assert.Equal(1, run.Calls);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_write_on_another_node_cancels_a_process_blocked_in_its_long_step()
    {
        var (tenant, ada) = NewTenant();
        using var worker = Build($"long-{tenant}");
        using var writer = Build($"long-writer-{tenant}", works: false);
        await worker.StartAsync(Ct);
        await writer.StartAsync(Ct);
        var run = LongRun.For(tenant);
        var job = await StartAsync(writer, ada, LongMode.Blocks, TimeSpan.FromMinutes(5), maxAttempts: 3);
        await run.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var cancelled = await writer.Services.GetRequiredService<Dispatcher>().SendAsync(new CancelJobs(tenant, [job]), ada, Ct);

        // Outside any transaction, the step holds no row: the write commits at once, and its port's token is signalled.
        Assert.Equal(["Running"], cancelled.Value);
        Assert.Equal("cancelled", await SettledAsync(job));
        Assert.True(run.Cancelled, "The port's token was never signalled.");
        Assert.Equal(1, run.Runs);
        await writer.StopAsync(Ct);
        await worker.StopAsync(Ct);
    }

    [Fact]
    public async Task The_runs_timeout_cancels_the_port_whatever_token_the_process_passes()
    {
        var (tenant, ada) = NewTenant();
        using var host = Build($"long-{tenant}");
        await host.StartAsync(Ct);
        var run = LongRun.For(tenant);

        var job = await StartAsync(host, ada, LongMode.Unbound, TimeSpan.FromMilliseconds(500));

        Assert.Equal("discarded", await SettledAsync(job));
        Assert.True(run.Cancelled, "The port's token was never signalled.");
        // Cancelled, the step presents no identity, though its adapter hasn't returned yet.
        Assert.False(run.PresentAfterCancel);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_write_a_long_step_sends_is_answered_on_its_rerun_not_done_again()
    {
        var (tenant, ada) = NewTenant();
        using var host = Build($"long-{tenant}");
        await host.StartAsync(Ct);
        var run = LongRun.For(tenant);

        var job = await StartAsync(host, ada, LongMode.SendsThenFails, TimeSpan.FromSeconds(30), maxAttempts: 3);

        Assert.Equal("completed", await SettledAsync(job));
        // The step ran twice, its first answering a failure after its write committed; the note was written once.
        Assert.Equal(2, run.Calls);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_long_step_answering_a_secret_is_refused_before_its_adapter_is_made_though_the_process_is_sealed()
    {
        var (tenant, ada) = NewTenant();
        using var host = Build($"long-{tenant}", seal: true);
        await host.StartAsync(Ct);
        var made = LongWork.Made;

        var job = await StartAsync(host, ada, LongMode.Secret, TimeSpan.FromSeconds(30));

        Assert.Equal("discarded", await SettledAsync(job));
        Assert.Contains("is a secret", await LastErrorAsync(job), StringComparison.Ordinal);
        Assert.Equal(made, LongWork.Made);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_long_step_started_from_a_handler_is_refused_before_it_acts()
    {
        var (tenant, ada) = NewTenant();
        using var host = Build($"long-{tenant}");
        await host.StartAsync(Ct);
        var run = LongRun.For(tenant);
        var made = LongWork.Made;

        var job = await StartAsync(host, ada, LongMode.Hands, TimeSpan.FromSeconds(30));
        await run.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var tried = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new TryLongStep(tenant), ada, Ct);
        run.Release.TrySetResult();

        Assert.True(tried.IsSuccess, tried.Error?.Message);
        Assert.StartsWith("Long step from a handler, calling ILongWork, was started where an operation's call runs", tried.Value, StringComparison.Ordinal);
        Assert.Equal(made, LongWork.Made);
        Assert.Equal("completed", await SettledAsync(job));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task Work_Levee_detaches_from_a_long_step_acts_for_no_step()
    {
        var step = LongStep.Enter(new LongStep(new SystemPrincipal("cron"), null, typeof(ILongWork), new object(), "work",
            new ProcessRun("jobs", 1, (_, _) => Task.CompletedTask, null), CancellationToken.None) { Process = nameof(LongInput) });
        try
        {
            Assert.Same(step, LongStep.Current);
            Assert.Null(await DetachedAsync());
            Assert.Same(step, LongStep.Current);
        }
        finally
        {
            step.End();
        }
        Assert.Null(LongStep.Current);

        static async Task<LongStep?> DetachedAsync()
        {
            LongStep? seen = null;
            await AmbientOperation.Detached(() =>
            {
                seen = LongStep.Current;
                return Task.CompletedTask;
            });
            return seen;
        }
    }
}

public enum LongMode
{
    /// <summary>Blocks until released, then the process snoozes once after the step.</summary>
    Records,

    /// <summary>Blocks until released.</summary>
    Blocks,

    /// <summary>Never released, the process passing CancellationToken.None.</summary>
    Unbound,

    /// <summary>Sends a write, then answers a failure on its first call.</summary>
    SendsThenFails,

    /// <summary>A long step whose result declares a secret.</summary>
    Secret,

    /// <summary>Hands its context out, for a handler to try a long step with, and waits.</summary>
    Hands,

    /// <summary>A long step through a port whose setting names its adapter.</summary>
    Named,
}

[Port(RunsLong = true)]
public interface ILongWork
{
    Task<Result<string>> RunAsync(string tenant, CancellationToken ct);
}

/// <summary>A long port whose adapter a setting names, unset in every other test's host.</summary>
[Port(RunsLong = true, SelectedBy = "Probe:LongNamed", Default = "cli")]
public interface ILongNamed
{
    Task<Result<string>> RunAsync(string tenant, CancellationToken ct);
}

[Adapter("cli")]
internal sealed class CliLongNamed : ILongNamed
{
    public Task<Result<string>> RunAsync(string tenant, CancellationToken ct) => Seen(this, tenant);

    internal static Task<Result<string>> Seen(ILongNamed adapter, string tenant)
    {
        var run = LongRun.For(tenant);
        run.Seen = LongStep.Current;
        run.SameAdapter = ReferenceEquals(run.Seen?.Adapter, adapter);
        return Task.FromResult(Result<string>.Success("named"));
    }
}

[Adapter("ecs")]
internal sealed class EcsLongNamed : ILongNamed
{
    public Task<Result<string>> RunAsync(string tenant, CancellationToken ct) => CliLongNamed.Seen(this, tenant);
}

/// <summary>What the long step's adapter does for one tenant, and what it saw.</summary>
internal sealed class LongRun
{
    private static readonly ConcurrentDictionary<string, LongRun> All = new();

    public static LongRun For(string tenant) => All.GetOrAdd(tenant, _ => new LongRun());

    private int _runs;
    private int _calls;

    public int Runs => _runs;

    public int Calls => _calls;

    public void Ran() => Interlocked.Increment(ref _runs);

    public int Call() => Interlocked.Increment(ref _calls);

    public bool Disposed { get; set; }

    public LongStep? Seen { get; set; }

    public Principal? Principal { get; set; }

    public bool SameAdapter { get; set; }

    public bool Cancelled { get; set; }

    public bool PresentAfterCancel { get; set; } = true;

    public ProcessContext? Handed { get; set; }

    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource StepEnded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Whether a task the adapter left running still saw a long step once the step had ended.</summary>
    public TaskCompletionSource<bool> Lingering { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

[Adapter]
internal sealed class LongWork : ILongWork, IAsyncDisposable
{
    private static int _made;

    private string? _tenant;

    public LongWork() => Interlocked.Increment(ref _made);

    /// <summary>How many have been made, by any test: this class's run one at a time.</summary>
    public static int Made => Volatile.Read(ref _made);

    public async Task<Result<string>> RunAsync(string tenant, CancellationToken ct)
    {
        _tenant = tenant;
        var run = LongRun.For(tenant);
        run.Call();
        run.Seen = LongStep.Current;
        run.SameAdapter = ReferenceEquals(run.Seen?.Adapter, this);
        run.Started.TrySetResult();
        _ = Task.Run(async () =>
        {
            await run.StepEnded.Task;
            run.Lingering.TrySetResult(LongStep.Current is not null);
        }, CancellationToken.None);
        try
        {
            await run.Release.Task.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            run.Cancelled = true;
            run.PresentAfterCancel = LongStep.Current is not null;
            throw;
        }
        return "built";
    }

    public ValueTask DisposeAsync()
    {
        if (_tenant is not null)
        {
            LongRun.For(_tenant).Disposed = true;
        }
        return ValueTask.CompletedTask;
    }
}

public sealed record LongInput(string Tenant, LongMode Mode, Guid Note);

public sealed record Kept(string Value, [property: Secret] string Token);

internal sealed class LongProcess : IProcess<LongInput>
{
    public async Task RunAsync(LongInput input, ProcessContext context, CancellationToken ct)
    {
        var run = LongRun.For(input.Tenant);
        run.Ran();
        // The first run's, which made the step; a rerun restores another.
        run.Principal ??= context.Principal;
        switch (input.Mode)
        {
            case LongMode.Records or LongMode.Blocks:
                var built = await context.LongStepAsync<ILongWork, string>("work", (work, t) => work.RunAsync(input.Tenant, t), ct);
                run.StepEnded.TrySetResult();
                Assert.True(built.IsSuccess);
                if (input.Mode == LongMode.Records && run.Runs == 1)
                {
                    context.Snooze(TimeSpan.FromMilliseconds(50));
                }
                break;
            case LongMode.Unbound:
                // Never released: only the run's timeout, reaching the adapter through the step's token, ends it.
                await context.LongStepAsync<ILongWork, string>("work", (work, t) => work.RunAsync(input.Tenant, t), CancellationToken.None);
                break;
            case LongMode.SendsThenFails:
                var sent = await context.LongStepAsync<ILongWork, string>("work", async (work, t) =>
                {
                    var note = await context.SendAsync(new CreateNote(input.Note, input.Tenant, "built"), t);
                    if (!note.IsSuccess)
                    {
                        return note.Error;
                    }
                    return run.Call() == 1 ? Error.Unavailable("probe.build_flaky", "Not yet.") : Result<string>.Success("built");
                }, ct);
                if (!sent.IsSuccess)
                {
                    context.Snooze(TimeSpan.FromMilliseconds(50));
                }
                break;
            case LongMode.Secret:
                await context.LongStepAsync<ILongWork, Kept>("work", async (work, t) =>
                {
                    var done = await work.RunAsync(input.Tenant, t);
                    return done.IsSuccess ? new Kept(done.Value, "token") : done.Error;
                }, ct);
                break;
            case LongMode.Named:
                await context.LongStepAsync<ILongNamed, string>("named", (named, t) => named.RunAsync(input.Tenant, t), ct);
                break;
            case LongMode.Hands:
                run.Handed = context;
                run.Started.TrySetResult();
                await run.Release.Task.WaitAsync(ct);
                break;
        }
    }
}

[Operation("probe.start_long", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record StartLong(string Tenant, LongMode Mode, TimeSpan Timeout, int MaxAttempts) : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class StartLongHandler(IJobs jobs) : IOperationHandler<StartLong, long>
{
    public async Task<Result<long>> HandleAsync(StartLong operation, OperationContext context, CancellationToken ct) =>
        (await jobs.StartAsync(new LongInput(operation.Tenant, operation.Mode, Guid.CreateVersion7()),
            new JobOptions(Queue: "long", MaxAttempts: operation.MaxAttempts) { Timeout = operation.Timeout }, ct)).JobId;
}

[Operation("probe.start_long_platform", "platform", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true)]
public sealed record StartLongPlatform(string Tenant) : IOperation<long>;

internal sealed class StartLongPlatformHandler(IJobs jobs) : IOperationHandler<StartLongPlatform, long>
{
    public async Task<Result<long>> HandleAsync(StartLongPlatform operation, OperationContext context, CancellationToken ct) =>
        (await jobs.StartAsync(new LongInput(operation.Tenant, LongMode.Blocks, Guid.CreateVersion7()),
            new JobOptions(Queue: "long", MaxAttempts: 1) { Timeout = TimeSpan.FromSeconds(30) }, ct)).JobId;
}

[Operation("probe.start_long_unscoped", "system", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Unscoped = true)]
public sealed record StartLongUnscoped(string Tenant) : IOperation<long>;

internal sealed class StartLongUnscopedHandler(IJobs jobs) : IOperationHandler<StartLongUnscoped, long>
{
    public async Task<Result<long>> HandleAsync(StartLongUnscoped operation, OperationContext context, CancellationToken ct) =>
        (await jobs.StartAsync(new LongInput(operation.Tenant, LongMode.Blocks, Guid.CreateVersion7()),
            new JobOptions(Queue: "long", MaxAttempts: 1) { Timeout = TimeSpan.FromSeconds(30) }, ct)).JobId;
}

/// <summary>A handler handed a process's context, trying a long step while its own call runs.</summary>
[Operation("probe.try_long_step", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record TryLongStep(string Tenant) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class TryLongStepHandler : IOperationHandler<TryLongStep, string>
{
    public async Task<Result<string>> HandleAsync(TryLongStep operation, OperationContext context, CancellationToken ct)
    {
        var run = LongRun.For(operation.Tenant);
        try
        {
            await run.Handed!.LongStepAsync<ILongWork, string>("from a handler", (work, t) => work.RunAsync(operation.Tenant, t), ct);
            return "ran";
        }
        catch (InvalidOperationException refused)
        {
            return refused.Message;
        }
    }
}
