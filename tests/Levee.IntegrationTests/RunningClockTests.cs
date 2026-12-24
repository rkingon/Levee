using Levee.EntityFrameworkCore;
using Levee.Events;
using Levee.Generated;
using Levee.Oxbow;
using Levee.Testing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// Levee.Testing's running clock: at the system's pace until a test moves it ahead, every timer it passes fired in due order,
/// none before its due time, and its two readings together, never back.
/// </summary>
public sealed class RunningClockTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly AsyncLocal<string?> Flowed = new();

    private static RunningClock NewClock() => new ServiceCollection().AddLeveeRunningClock();

    [Fact]
    public void Timers_a_skip_passes_fire_in_due_order()
    {
        var clock = NewClock();
        var fired = new List<string>();
        using var thirty = clock.CreateTimer(_ => fired.Add("30"), null, TimeSpan.FromMinutes(30), Timeout.InfiniteTimeSpan);
        using var ten = clock.CreateTimer(_ => fired.Add("10"), null, TimeSpan.FromMinutes(10), Timeout.InfiniteTimeSpan);
        using var first = clock.CreateTimer(_ => fired.Add("15a"), null, TimeSpan.FromMinutes(15), Timeout.InfiniteTimeSpan);
        using var second = clock.CreateTimer(_ => fired.Add("15b"), null, TimeSpan.FromMinutes(15), Timeout.InfiniteTimeSpan);
        using var later = clock.CreateTimer(_ => fired.Add("2h"), null, TimeSpan.FromHours(2), Timeout.InfiniteTimeSpan);

        clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(["10", "15a", "15b", "30"], fired);
    }

    [Fact]
    public async Task No_timer_fires_before_its_due_time_by_a_skip_or_by_real_time()
    {
        var clock = NewClock();
        var due = clock.GetUtcNow() + TimeSpan.FromMinutes(10);
        DateTimeOffset? skipped = null;
        using var timer = clock.CreateTimer(_ => skipped = clock.GetUtcNow(), null, TimeSpan.FromMinutes(10), Timeout.InfiniteTimeSpan);

        clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1));
        Assert.Null(skipped);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(skipped >= due, $"Fired at {skipped:O}, due at {due:O}.");

        var real = clock.GetUtcNow() + TimeSpan.FromMilliseconds(200);
        var ran = new TaskCompletionSource<DateTimeOffset>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var running = clock.CreateTimer(_ => ran.TrySetResult(clock.GetUtcNow()), null, TimeSpan.FromMilliseconds(200), Timeout.InfiniteTimeSpan);
        var at = await ran.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.True(at >= real, $"Fired at {at:O}, due at {real:O}.");
    }

    [Fact]
    public async Task A_delay_through_it_ends_at_the_systems_pace_with_no_skip()
    {
        var clock = NewClock();

        await Task.Delay(TimeSpan.FromMilliseconds(100), clock, Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    [Fact]
    public void Its_time_and_its_timestamps_move_ahead_together()
    {
        var clock = NewClock();
        var (now, stamp) = (clock.GetUtcNow(), clock.GetTimestamp());

        clock.Advance(TimeSpan.FromHours(1));
        var (skipped, skippedStamp) = (clock.GetUtcNow(), clock.GetTimestamp());
        var to = skipped + TimeSpan.FromDays(1);
        clock.AdvanceTo(to);

        Assert.InRange(skipped - now, TimeSpan.FromHours(1), TimeSpan.FromHours(1) + TimeSpan.FromSeconds(5));
        Assert.InRange(clock.GetElapsedTime(stamp, skippedStamp), TimeSpan.FromHours(1), TimeSpan.FromHours(1) + TimeSpan.FromSeconds(5));
        Assert.True(clock.GetUtcNow() >= to);
        Assert.True(clock.GetElapsedTime(skippedStamp) >= TimeSpan.FromDays(1));
    }

    [Fact]
    public void Moving_it_back_is_refused_and_moves_nothing()
    {
        var clock = NewClock();
        var fired = 0;
        using var timer = clock.CreateTimer(_ => fired++, null, TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan);
        var before = clock.GetUtcNow();

        var back = Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(TimeSpan.FromSeconds(-1)));
        var past = Assert.Throws<ArgumentOutOfRangeException>(() => clock.AdvanceTo(before - TimeSpan.FromMinutes(1)));

        Assert.StartsWith("RunningClock.Advance would move the clock back", back.Message, StringComparison.Ordinal);
        Assert.StartsWith("RunningClock.AdvanceTo would move the clock back", past.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: move it ahead", back.Message, StringComparison.Ordinal);
        Assert.InRange(clock.GetUtcNow() - before, TimeSpan.Zero, TimeSpan.FromSeconds(5));
        Assert.Equal(0, fired);
    }

    [Fact]
    public void A_move_past_what_its_timestamps_hold_is_refused_and_moves_nothing()
    {
        var clock = NewClock();
        var fired = 0;
        using var timer = clock.CreateTimer(_ => fired++, null, TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan);
        var before = clock.GetUtcNow();

        var once = Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(TimeSpan.FromDays(365 * 9000)));
        clock.Advance(TimeSpan.FromHours(1));
        var again = Assert.Throws<ArgumentOutOfRangeException>(() => clock.AdvanceTo(DateTimeOffset.MaxValue));

        Assert.StartsWith("RunningClock.Advance would move the clock", once.Message, StringComparison.Ordinal);
        Assert.StartsWith("RunningClock.AdvanceTo would move the clock", again.Message, StringComparison.Ordinal);
        Assert.InRange(clock.GetUtcNow() - before, TimeSpan.FromHours(1), TimeSpan.FromHours(1) + TimeSpan.FromSeconds(5));
        Assert.Equal(1, fired);
    }

    [Fact]
    public void A_callback_that_moves_the_clock_is_refused()
    {
        var clock = NewClock();
        Exception? refused = null;
        var nested = 0;
        using var inner = clock.CreateTimer(_ => nested++, null, TimeSpan.FromMinutes(2), Timeout.InfiniteTimeSpan);
        using var timer = clock.CreateTimer(_ => refused = Record.Exception(() => clock.Advance(TimeSpan.FromMinutes(5))), null, TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan);

        clock.Advance(TimeSpan.FromMinutes(1));

        var e = Assert.IsType<InvalidOperationException>(refused);
        Assert.StartsWith("RunningClock.Advance was called from a timer's callback", e.Message, StringComparison.Ordinal);
        Assert.Equal(0, nested);
    }

    [Fact]
    public async Task A_delay_nothing_else_holds_its_clock_by_still_ends()
    {
        var delay = Unheld();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await delay.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static Task Unheld() => Task.Delay(TimeSpan.FromMilliseconds(300), NewClock(), CancellationToken.None);
    }

    [Fact]
    public void A_timer_keeps_the_contract_of_a_systems()
    {
        var clock = NewClock();
        var (once, never, periodic) = (0, 0, 0);
        using var zero = clock.CreateTimer(_ => once++, null, TimeSpan.FromMinutes(1), TimeSpan.Zero);
        using var infinite = clock.CreateTimer(_ => once++, null, TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan);
        using var disabled = clock.CreateTimer(_ => never++, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        using var every = clock.CreateTimer(_ => periodic++, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));

        // A skip past several periods fires a periodic timer once, as a system timer that couldn't keep up would.
        clock.Advance(TimeSpan.FromMinutes(10));
        clock.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal((2, 0, 2), (once, never, periodic));
        Assert.True(every.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan));
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(2, periodic);
        Assert.True(disabled.Change(TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, never);
        zero.Dispose();
        Assert.False(zero.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan));
        Assert.Throws<ArgumentOutOfRangeException>(() => every.Change(TimeSpan.FromMilliseconds(-2), Timeout.InfiniteTimeSpan));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.CreateTimer(_ => { }, null, TimeSpan.FromDays(60), Timeout.InfiniteTimeSpan));
    }

    [Fact]
    public async Task A_callback_runs_in_its_makers_context_never_the_advancers()
    {
        var clock = NewClock();
        var seen = new List<string?>();
        Flowed.Value = "maker";
        using var flowing = clock.CreateTimer(_ => seen.Add(Flowed.Value), null, TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan);
        ITimer suppressed;
        using (ExecutionContext.SuppressFlow())
        {
            suppressed = clock.CreateTimer(_ => seen.Add(Flowed.Value), null, TimeSpan.FromMinutes(2), Timeout.InfiniteTimeSpan);
        }
        Flowed.Value = null;

        await Task.Run(() =>
        {
            Flowed.Value = "advancer";
            clock.Advance(TimeSpan.FromMinutes(5));
        }, Ct);

        suppressed.Dispose();
        Assert.Equal(["maker", null], seen);
    }

    [Fact]
    public async Task A_timer_disposed_from_its_own_callback_is_disposed_once_the_callback_returns()
    {
        var clock = NewClock();
        ITimer? timer = null;
        Task? disposed = null;
        var completedInside = true;
        timer = clock.CreateTimer(_ =>
        {
            disposed = timer!.DisposeAsync().AsTask();
            completedInside = disposed.IsCompleted;
        }, null, TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan);

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.False(completedInside);
        await disposed!.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    [Fact]
    public async Task Another_thread_changes_and_disposes_timers_while_a_callback_runs()
    {
        var clock = NewClock();
        var (reached, release) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new ManualResetEventSlim());
        using var blocking = clock.CreateTimer(_ =>
        {
            reached.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(30));
        }, null, TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan);
        var other = clock.CreateTimer(_ => { }, null, TimeSpan.FromMinutes(10), Timeout.InfiniteTimeSpan);
        var advancing = Task.Run(() => clock.Advance(TimeSpan.FromMinutes(1)), Ct);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var changed = Task.Run(() => other.Change(TimeSpan.FromMinutes(20), Timeout.InfiniteTimeSpan), Ct);
        Assert.True(await changed.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        await Task.Run(other.Dispose, Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        release.Set();
        await advancing.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }
}

/// <summary>
/// The running clock on a pipeline whose Worker drains events and works the queue: a process's step waiting on the Host's clock
/// ends on a skip, and the drain and the queue keep running while it waits, as they'd stall on a frozen fake.
/// </summary>
public sealed class RunningClockPipelineTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build(string drain, RecordingDrain into, out RunningClock clock)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Events(e => e.Drain(drain, EventsFrom.Beginning, _ => into, d =>
        {
            d.ConnectionString = postgres.Drain;
            d.Interval = TimeSpan.FromSeconds(1);
        })));
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddDataProtection();
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o => o.Queues["default"] = new QueueOptions { MaxWorkers = 4 })
            .AddLeveeJobs().AddArgsEncryption(o => o.UniqueKeySecret = PostgresFixture.UniqueKeySecret);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestoreMembers>();
        clock = builder.Services.AddLeveeRunningClock();
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private Task<long> NotesAsync(string tenant, string text) =>
        postgres.CountAsync("select count(*) from notes where tenant = $1 and text = $2", tenant, text);

    private static async Task Until(Func<Task<bool>> done, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await done())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Waited 30s for {what}.");
            await Task.Delay(100, Ct);
        }
    }

    [Fact]
    public async Task A_process_step_waiting_on_the_clock_ends_on_a_skip_while_the_drain_and_the_queue_keep_running()
    {
        var (drain, name) = (new RecordingDrain(), $"d{Guid.CreateVersion7():N}");
        using var host = Build(name, drain, out var clock);
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var (globex, bob) = NewTenant();
        var waiting = TimedReplyProcess.Waiting.GetOrAdd(acme, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

        Assert.True((await dispatcher.SendAsync(new StartTimedReply(acme, 10), ada, Ct)).IsSuccess);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // While the reply waits: another job is worked, and the drain delivers what it committed.
        Assert.True((await dispatcher.SendAsync(new StartStrayProcess(globex, globex), bob, Ct)).IsSuccess);
        await Until(async () => await NotesAsync(globex, "stray") == 1, "the other job to run");
        await Until(() => Task.FromResult(drain.Events.Any(e => e.Scope == globex && e.Event == "notes.create")), "the drain to deliver the other job's write");
        Assert.Equal(1, await NotesAsync(acme, "drafted"));
        Assert.Equal(0, await NotesAsync(acme, "sent"));

        clock.Advance(TimeSpan.FromMinutes(10));

        await Until(async () => await NotesAsync(acme, "sent") == 1, "the reply to be sent after the skip");
        await host.StopAsync(Ct);
    }
}
