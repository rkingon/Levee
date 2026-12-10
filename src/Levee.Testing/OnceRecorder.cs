using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee.Testing;

/// <summary>
/// The once markers a test made, kept in memory where the app keeps them in its database: what a test of an adapter alone,
/// inside <see cref="AdapterOperation.Enter"/>, sends an <c>Acts.Once</c> action against, and asserts. Claimed, handed over,
/// reconciled and ended as the database's are, by the composition's <see cref="TimeProvider"/>.
/// </summary>
public sealed class OnceRecorder : IOnceLedger
{
    private readonly Lock _lock = new();
    private readonly List<Mark> _marks = [];
    private TimeProvider _time = TimeProvider.System;

    internal OnceRecorder()
    {
    }

    /// <summary>Bound to the clock of the container that resolves it, so a test's fake clock moves its leases and waits too.</summary>
    internal OnceRecorder On(TimeProvider time)
    {
        _time = time;
        return this;
    }

    /// <summary>Every marker, oldest first, as it stands.</summary>
    public IReadOnlyList<OnceMark> Marks
    {
        get
        {
            lock (_lock)
            {
                return [.. _marks.Select(m => new OnceMark(m.Id, m.Effect, m.Key, m.State switch
                {
                    OnceState.Landed => "landed",
                    OnceState.Unsent => "unsent",
                    _ => "pending",
                }, m.Connection, m.Origin))];
            }
        }
    }

    Task<OnceClaim> IOnceLedger.ClaimAsync(OnceStart start, OperationContext call, CancellationToken ct)
    {
        var scope = call.Scope.LedgerKey;
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            var mark = _marks.Find(m => m.Scope == scope && m.Effect == start.Effect && m.Key == start.Key);
            if (mark is null)
            {
                mark = new Mark(Guid.CreateVersion7(), scope, start.Effect, start.Key, now) { Connection = start.Connection, Origin = start.Origin };
                _marks.Add(mark);
                return Task.FromResult(Claim(mark, start, now));
            }
            return Task.FromResult(mark switch
            {
                { State: OnceState.Landed } => Found(mark, OnceFound.Landed),
                { State: OnceState.Pending } when mark.ClaimedUntil > now => Found(mark, OnceFound.InFlight),
                { State: OnceState.Unsent } or { HandedAt: null } => Claim(mark, start, now),
                _ => Found(mark, OnceFound.Reconcile),
            });
        }
    }

    Task<bool> IOnceLedger.HandAsync(OnceHeld held, TimeSpan lease, TimeSpan wait, OperationContext call, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            if (Held(held) is not { } mark || mark.ClaimedUntil <= now)
            {
                return Task.FromResult(false);
            }
            mark.HandedAt = now;
            mark.ClaimedUntil = now + lease > mark.ClaimedUntil ? now + lease : mark.ClaimedUntil;
            mark.ResendAfter = mark.ResendAfter > now + wait ? mark.ResendAfter : now + wait;
            mark.Turn++;
            return Task.FromResult(true);
        }
    }

    Task<OnceHeld?> IOnceLedger.ReclaimAsync(OnceClaim found, TimeSpan lease, OperationContext call, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            if (_marks.Find(m => m.Id == found.Id) is not { State: OnceState.Pending } mark || mark.Turn != found.Turn || mark.ClaimedUntil > now
                || mark.ResendAfter > now)
            {
                return Task.FromResult<OnceHeld?>(null);
            }
            mark.Claim = Guid.NewGuid();
            mark.ClaimedUntil = now + lease;
            mark.HandedAt = null;
            mark.Turn++;
            return Task.FromResult<OnceHeld?>(new OnceHeld(mark.Id, mark.Claim.Value));
        }
    }

    Task IOnceLedger.EndAsync(Guid marker, Guid? claim, OnceState state, OperationContext call)
    {
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            if (_marks.Find(m => m.Id == marker) is { State: OnceState.Pending } mark
                && (claim is { } held ? mark.Claim == held : state == OnceState.Landed && !(mark.ClaimedUntil > now)))
            {
                mark.State = state;
                mark.Claim = null;
                mark.ClaimedUntil = null;
                mark.Turn++;
            }
        }
        return Task.CompletedTask;
    }

    Task<IReadOnlyList<PendingEffect>> IOnceLedger.PendingAsync(OperationContext call, CancellationToken ct)
    {
        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<PendingEffect>>([.. _marks.Where(m => m.State == OnceState.Pending).Select(m => new PendingEffect(m.Id, m.Scope, m.Effect, m.Key, m.At))]);
        }
    }

    Task<bool> IOnceLedger.SettleAsync(Guid marker, bool landed, OperationContext call, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            if (_marks.Find(m => m.Id == marker) is not { State: OnceState.Pending } mark || mark.ClaimedUntil > now)
            {
                return Task.FromResult(false);
            }
            mark.State = landed ? OnceState.Landed : OnceState.Unsent;
            mark.Claim = null;
            mark.ClaimedUntil = null;
            mark.Turn++;
            return Task.FromResult(true);
        }
    }

    private Mark? Held(OnceHeld held) => _marks.Find(m => m.Id == held.Id && m.Claim == held.Claim && m.State == OnceState.Pending);

    private static OnceClaim Claim(Mark mark, OnceStart start, DateTimeOffset now)
    {
        mark.State = OnceState.Pending;
        mark.Claim = Guid.NewGuid();
        mark.ClaimedUntil = now + start.Lease;
        mark.HandedAt = null;
        mark.Connection = start.Connection;
        mark.Origin = start.Origin;
        mark.Turn++;
        return new OnceClaim(OnceFound.Claimed, mark.Id, mark.Claim, mark.Turn, mark.Connection, mark.Origin);
    }

    private static OnceClaim Found(Mark mark, OnceFound found) => new(found, mark.Id, mark.Claim, mark.Turn, mark.Connection, mark.Origin);

    private sealed class Mark(Guid id, string? scope, string effect, string key, DateTimeOffset at)
    {
        public Guid Id { get; } = id;
        public string? Scope { get; } = scope;
        public string Effect { get; } = effect;
        public string Key { get; } = key;
        public DateTimeOffset At { get; } = at;
        public OnceState State { get; set; } = OnceState.Pending;
        public Guid? Claim { get; set; }
        public DateTimeOffset? ClaimedUntil { get; set; }
        public DateTimeOffset? HandedAt { get; set; }
        public DateTimeOffset? ResendAfter { get; set; }
        public long Turn { get; set; }
        public string? Connection { get; set; }
        public string? Origin { get; set; }
    }
}

/// <summary>A once marker as the recorder holds it: its effect, its key, and its state (<c>pending</c>, <c>landed</c> or <c>unsent</c>).</summary>
public sealed record OnceMark(Guid Id, string Effect, string Key, string State, string? Connection, string? Origin);

public static class OnceRecorderServiceCollectionExtensions
{
    /// <summary>
    /// Keeps the once markers of what <paramref name="services"/> composes in memory, in place of the database's, and returns
    /// the recorder to assert: for a test of an adapter alone, whose <c>Acts.Once</c> actions are sent inside
    /// <see cref="AdapterOperation.Enter"/>.
    /// </summary>
    public static OnceRecorder AddLeveeOnceRecorder(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var recorder = new OnceRecorder();
        services.Replace(ServiceDescriptor.Singleton<IOnceLedger>(provider => recorder.On(provider.GetService<TimeProvider>() ?? TimeProvider.System)));
        return recorder;
    }
}
