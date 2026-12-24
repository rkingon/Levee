using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee.Testing;

/// <summary>
/// The Host's clock for a test that moves it ahead: it runs at the system's pace, so a Worker's drains and queues, which wait on
/// the same clock, keep running, and <see cref="Advance"/> or <see cref="AdvanceTo"/> moves it ahead, firing every timer and
/// delay made through it that the skip passes, in the order they're due (those due together in the order they were set). A timer fires when real time or a skip reaches its due
/// time, never before. <see cref="GetUtcNow"/> and <see cref="GetTimestamp"/> move together and never back.
/// </summary>
/// <remarks>
/// <para>
/// What waits through the Host's <see cref="TimeProvider"/> is moved: a process's <c>await Task.Delay(wait, time, ct)</c>, and
/// Oxbow's own waits besides, a queue's polls and a job's timeout among them, so a skip past a job's timeout cancels it as
/// real time would.
/// </para>
/// <para>
/// What Postgres's <c>now()</c> decides isn't moved: a <c>context.Snooze</c>, whose due time is written from this clock but
/// taken again by the queue's schedule (<c>scheduled_at &lt;= now()</c>), a periodic job's next run, and every time a store
/// stamps. After a skip those run on the database's time, behind this clock's.
/// </para>
/// <para>
/// Callbacks run one at a time, in due order, so a timer's callback that blocks until another of this clock's timers fires waits
/// forever; one that completes a task or cancels a token, as a delay's and a timeout's do, doesn't block. A callback doesn't
/// move the clock: that's the test's, once the callback has returned.
/// </para>
/// <para>
/// One clock moves every test's on the Host that reads it: compose it on a pipeline of its own for the tests that skip, not on
/// one parallel tests share.
/// </para>
/// </remarks>
public sealed class RunningClock : TimeProvider
{
    // System.Threading.Timer's longest due time; a wait past it is armed in parts.
    private static readonly TimeSpan LongestWait = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    // A system timer's queue roots it while it's armed; this roots a clock while a timer of its is pending, or a delay
    // nothing else holds would never end.
    private static readonly HashSet<RunningClock> Armed = [];

    // What a timer made with flow suppressed runs in, as a system timer's would, not the context of whoever advanced.
    private static readonly ExecutionContext Empty = EmptyContext();

    private readonly Lock _lock = new();
    // Held across a pass's callbacks so a wake and an Advance fire in due order between them.
    private readonly Lock _firing = new();
    private readonly SortedSet<Timer> _pending = new(Comparer<Timer>.Create((a, b) => a.Due != b.Due ? a.Due.CompareTo(b.Due) : a.Order.CompareTo(b.Order)));
    private readonly DateTimeOffset _start;
    private readonly long _startTimestamp;
    private readonly ITimer _wake;
    private long _offset;
    private long _order;

    internal RunningClock()
    {
        (_start, _startTimestamp) = (System.GetUtcNow(), System.GetTimestamp());
        using (ExecutionContext.SuppressFlow())
        {
            _wake = System.CreateTimer(_ => Fire(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    public override long TimestampFrequency => System.TimestampFrequency;

    // Both read off the monotonic timestamp, so a wall clock the system adjusts moves neither back.
    public override long GetTimestamp() => System.GetTimestamp() + Volatile.Read(ref _offset);

    public override DateTimeOffset GetUtcNow() => _start + TimeSpan.FromTicks(Ticks(GetTimestamp() - _startTimestamp, roundUp: false));

    /// <summary>Moves the clock ahead <paramref name="by"/>, firing every timer it passes, in due order, before it returns.</summary>
    public void Advance(TimeSpan by)
    {
        lock (_lock)
        {
            Move(nameof(Advance), by, nameof(by));
        }
        Fire();
    }

    /// <summary>Moves the clock ahead to <paramref name="at"/>, firing every timer it passes, in due order, before it returns.</summary>
    public void AdvanceTo(DateTimeOffset at)
    {
        lock (_lock)
        {
            Move(nameof(AdvanceTo), at - GetUtcNow(), nameof(at));
        }
        Fire();
    }

    // Under _lock, so a check and the move it allows are one step; a move refused leaves the clock as it was.
    private void Move(string how, TimeSpan by, string name)
    {
        if (_firing.IsHeldByCurrentThread)
        {
            throw new InvalidOperationException(TestingChecks.ClockMovedInCallback.Format(how));
        }
        if (by < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(name, TestingChecks.ClockBackward.Format(how, by));
        }
        try
        {
            var offset = checked(_offset + Timestamps(by));
            _ = checked(System.GetTimestamp() + offset + Timestamps(LongestWait));
            _ = GetUtcNow() + by + LongestWait;
            Volatile.Write(ref _offset, offset);
        }
        catch (Exception e) when (e is OverflowException or ArgumentOutOfRangeException)
        {
            throw new ArgumentOutOfRangeException(name, TestingChecks.ClockPastRange.Format(how, by));
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = new Timer(this, callback, state, ExecutionContext.Capture() ?? Empty);
        timer.Change(dueTime, period);
        return timer;
    }

    private void Fire()
    {
        lock (_firing)
        {
            // One cutoff per pass: a periodic timer slower than its period can't keep itself due and hold an Advance.
            var cutoff = GetTimestamp();
            try
            {
                while (Claim(cutoff) is { } timer)
                {
                    timer.Run();
                }
            }
            finally
            {
                lock (_lock)
                {
                    Arm();
                }
            }
        }
    }

    private Timer? Claim(long cutoff)
    {
        lock (_lock)
        {
            if (_pending.Min is not { } next || next.Due > cutoff)
            {
                return null;
            }
            _pending.Remove(next);
            // Rescheduled before its callback runs, so a Change or Dispose it makes is what stands.
            if (next.Period > 0)
            {
                Schedule(next, GetTimestamp() + next.Period);
            }
            next.Running++;
            return next;
        }
    }

    private bool Change(Timer timer, TimeSpan dueTime, TimeSpan period)
    {
        var due = Span(dueTime, nameof(dueTime));
        var every = Span(period, nameof(period));
        lock (_lock)
        {
            if (timer.Disposed)
            {
                return false;
            }
            _pending.Remove(timer);
            timer.Period = every is { } p && p > TimeSpan.Zero ? Timestamps(p) : 0;
            if (due is { } d)
            {
                Schedule(timer, GetTimestamp() + Timestamps(d));
            }
            Arm();
            return true;
        }
    }

    private Task Dispose(Timer timer)
    {
        lock (_lock)
        {
            if (!timer.Disposed)
            {
                timer.Disposed = true;
                _pending.Remove(timer);
                Arm();
            }
            if (timer.Running == 0)
            {
                return Task.CompletedTask;
            }
            timer.Idle ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            return timer.Idle.Task;
        }
    }

    private void Ran(Timer timer)
    {
        lock (_lock)
        {
            if (--timer.Running == 0 && timer.Idle is { } idle)
            {
                timer.Idle = null;
                idle.TrySetResult();
            }
        }
    }

    private void Schedule(Timer timer, long due)
    {
        (timer.Due, timer.Order) = (due, ++_order);
        _pending.Add(timer);
    }

    // Under _lock: the real timer woken when the earliest due time is reached, at the system's pace this clock runs at.
    private void Arm()
    {
        if (_pending.Min is not { } next)
        {
            _wake.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            lock (Armed)
            {
                Armed.Remove(this);
            }
            return;
        }
        lock (Armed)
        {
            Armed.Add(this);
        }
        var wait = next.Due - GetTimestamp();
        // Whole milliseconds, up: a system timer truncates to them, and a wait it cut to zero would wake again and again until due.
        var milliseconds = wait <= 0 ? 0 : Math.Min((Ticks(wait, roundUp: true) + TimeSpan.TicksPerMillisecond - 1) / TimeSpan.TicksPerMillisecond, (long)LongestWait.TotalMilliseconds);
        _wake.Change(TimeSpan.FromMilliseconds(milliseconds), Timeout.InfiniteTimeSpan);
    }

    // A thread started with nothing flowed captures the default context.
    private static ExecutionContext EmptyContext()
    {
        ExecutionContext? empty = null;
        var thread = new Thread(() => empty = ExecutionContext.Capture());
        thread.UnsafeStart();
        thread.Join();
        return empty!;
    }

    private static TimeSpan? Span(TimeSpan span, string name)
    {
        if (span == Timeout.InfiniteTimeSpan)
        {
            return null;
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(span, TimeSpan.Zero, name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(span, LongestWait, name);
        return span;
    }

    // Rounded up, so a due time is never earlier than asked.
    private long Timestamps(TimeSpan span)
    {
        var frequency = TimestampFrequency;
        return checked((Math.DivRem(span.Ticks, TimeSpan.TicksPerSecond, out var rest) * frequency)
            + (((rest * frequency) + TimeSpan.TicksPerSecond - 1) / TimeSpan.TicksPerSecond));
    }

    private long Ticks(long timestamps, bool roundUp)
    {
        var frequency = TimestampFrequency;
        return Math.DivRem(timestamps, frequency, out var rest) * TimeSpan.TicksPerSecond
            + ((rest * TimeSpan.TicksPerSecond) + (roundUp ? frequency - 1 : 0)) / frequency;
    }

    private sealed class Timer(RunningClock clock, TimerCallback callback, object? state, ExecutionContext context) : ITimer
    {
        private readonly TimerCallback _callback = callback;
        private readonly object? _state = state;

        // Guarded by the clock's lock.
        internal long Due;
        internal long Order;
        internal long Period;
        internal bool Disposed;
        internal int Running;
        internal TaskCompletionSource? Idle;

        public bool Change(TimeSpan dueTime, TimeSpan period) => clock.Change(this, dueTime, period);

        public void Dispose() => clock.Dispose(this);

        public ValueTask DisposeAsync() => new(clock.Dispose(this));

        internal void Run()
        {
            try
            {
                ExecutionContext.Run(context, static timer => ((Timer)timer!)._callback(((Timer)timer!)._state), this);
            }
            finally
            {
                clock.Ran(this);
            }
        }
    }
}

public static class RunningClockServiceCollectionExtensions
{
    /// <summary>
    /// The Host's <see cref="TimeProvider"/>, made a <see cref="RunningClock"/> a test moves ahead: composed where the fixture
    /// composes its test services, on the pipeline whose tests skip.
    /// </summary>
    public static RunningClock AddLeveeRunningClock(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.FirstOrDefault(d => d.ServiceType == typeof(RunningClock))?.ImplementationInstance is RunningClock added)
        {
            return added;
        }
        var clock = new RunningClock();
        services.AddSingleton(clock);
        services.RemoveAll<TimeProvider>();
        services.AddSingleton<TimeProvider>(clock);
        return clock;
    }
}
