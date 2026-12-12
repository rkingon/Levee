using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>
/// What an operator watches moves as the platform fails and recovers: operations by outcome and how they came, a quota's
/// takes, a kept read's hits, fills and what the store took of them. Every tag is a name the catalog declares or one of a
/// fixed set, never the caller, scope, key or input.
/// </summary>
public sealed class MeasureTests
{
    private static readonly Key Ada = new("ada", "acme:live");
    private readonly Store _store = new();
    private readonly KeptReads _kept = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Build() =>
        DispatcherTests.Services(_store, new Outcomes(), more: s => s.AddSingleton<IReadCache>(_kept)).GetRequiredService<Dispatcher>();

    private static string Tag() => Guid.NewGuid().ToString("N");

    [Fact]
    public async Task An_operation_that_fails_and_recovers_moves_its_outcomes_from_the_bug_to_success_by_how_it_came()
    {
        using var traced = Traced.Start();
        var dispatcher = Build();
        var tag = Tag();

        Metered.Failing[tag] = true;
        var failed = await dispatcher.SendAsync(new Metered(tag), Ada, Ct);
        Metered.Failing[tag] = false;
        var recovered = await dispatcher.SendAsync(new Metered(tag), Ada, Ct);

        Assert.Equal((LeveeErrors.Internal, true), (failed.Error!.Code, recovered.IsSuccess));
        Assert.Equal([
            new Dictionary<string, object?>
            {
                ["levee.operation"] = "probe.metered", ["levee.call"] = "send", ["levee.entry"] = "app", ["levee.transaction.outcome"] = "rolled_back",
                ["levee.error.kind"] = "internal", ["levee.error.code"] = LeveeErrors.Internal, ["error.type"] = LeveeErrors.Internal,
            },
            new Dictionary<string, object?>
            {
                ["levee.operation"] = "probe.metered", ["levee.call"] = "send", ["levee.entry"] = "app", ["levee.transaction.outcome"] = "committed",
            },
        ], traced.Measurements.Select(m => m.Tags));
    }

    [Fact]
    public async Task A_quota_the_store_cant_count_then_spent_then_counted_again_is_measured_by_each_take()
    {
        using var traced = Traced.Start();
        var dispatcher = Build();
        var tag = Tag();

        _store.QuotaDown = true;
        var down = await dispatcher.SendAsync(new Metered(tag), Ada, Ct);
        (_store.QuotaDown, _store.QuotaSpent) = (false, TimeSpan.FromMinutes(1));
        var spent = await dispatcher.SendAsync(new Metered(tag), Ada, Ct);
        _store.QuotaSpent = null;
        var counted = await dispatcher.SendAsync(new Metered(tag), Ada, Ct);

        Assert.Equal((LeveeErrors.StoreUnavailable, LeveeErrors.QuotaExceeded, true), (down.Error!.Code, spent.Error!.Code, counted.IsSuccess));
        Assert.Equal(["failed", "exceeded", "counted"], traced.Counts("levee.quota.calls").Select(t => t["levee.quota.outcome"]));
        Assert.All(traced.Counts("levee.quota.calls"), t => Assert.Equal(["levee.operation", "levee.quota", "levee.quota.outcome"], t.Keys.Order(StringComparer.Ordinal)));
        Assert.All(traced.Counts("levee.quota.calls"), t => Assert.Equal(("probe.metered", "probe.metered"), (t["levee.quota"], t["levee.operation"])));
    }

    [Fact]
    public async Task A_read_that_declares_it_runs_uncounted_is_measured_uncounted_while_the_store_cant_count_it()
    {
        using var traced = Traced.Start();
        var dispatcher = Build();

        _store.QuotaDown = true;
        var allowed = await dispatcher.SendAsync(new MeteredAllowed(Tag()), Ada, Ct);
        _store.QuotaDown = false;
        await dispatcher.SendAsync(new MeteredAllowed(Tag()), Ada, Ct);

        Assert.True(allowed.IsSuccess);
        Assert.Equal(["uncounted", "counted"], traced.Counts("levee.quota.calls").Select(t => t["levee.quota.outcome"]));
    }

    [Fact]
    public async Task A_read_cache_that_refuses_what_a_fill_kept_and_then_takes_it_is_measured_by_its_misses_fills_writes_and_hits()
    {
        using var traced = Traced.Start();
        var dispatcher = Build();
        var tag = Tag();

        _kept.Refusing = true;
        var unkept = await dispatcher.SendAsync(new Board(tag), Ada, Ct);
        _kept.Refusing = false;
        await dispatcher.SendAsync(new Board(tag), Ada, Ct);
        var hit = await dispatcher.SendAsync(new Board(tag), Ada, Ct);

        Assert.Equal((1, 2), (unkept.Value.Run, hit.Value.Run));
        Assert.Equal([("miss", true), ("miss", true), ("hit", null)],
            traced.Measurements.Select(m => (m.Tags["levee.read_cache"], m.Tags.GetValueOrDefault("levee.handler.ran"))));
        Assert.Equal([
            new Dictionary<string, object?> { ["levee.operation"] = "probe.board", ["levee.read_cache.write"] = "failed" },
            new Dictionary<string, object?> { ["levee.operation"] = "probe.board", ["levee.read_cache.write"] = "stored" },
        ], traced.Counts("levee.read_cache.writes"));
    }

    [Fact]
    public async Task A_read_nothing_keeps_carries_no_read_cache_tag()
    {
        using var traced = Traced.Start();

        await Build().SendAsync(new Metered(Tag()), Ada, Ct);

        Assert.DoesNotContain("levee.read_cache", Assert.Single(traced.Measurements).Tags.Keys);
        Assert.Empty(traced.Counts("levee.read_cache.writes"));
    }

    [Fact]
    public async Task A_listener_that_throws_as_its_told_a_count_changes_no_quotas_decision_and_no_kept_read()
    {
        using var root = new Activity("test").SetIdFormat(ActivityIdFormat.W3C).Start();
        using var throwing = new ThrowingCounts(root.TraceId);
        var dispatcher = Build();
        var tag = Tag();

        _store.QuotaSpent = TimeSpan.FromMinutes(1);
        var spent = await dispatcher.SendAsync(new Metered(tag), Ada, Ct);
        _store.QuotaSpent = null;
        await dispatcher.SendAsync(new Board(tag), Ada, Ct);
        var hit = await dispatcher.SendAsync(new Board(tag), Ada, Ct);

        Assert.Equal((LeveeErrors.QuotaExceeded, TimeSpan.FromMinutes(1)), (spent.Error!.Code, spent.Error.RetryAfter));
        Assert.Equal(1, hit.Value.Run);
        Assert.Single(_kept.Sets);
        Assert.True(throwing.Threw);
    }
}

/// <summary>A listener of Levee's counters that throws as it's told each count, for the test's own trace alone.</summary>
internal sealed class ThrowingCounts : IDisposable
{
    private readonly MeterListener _metrics = new();
    private int _threw;

    public ThrowingCounts(ActivityTraceId trace)
    {
        _metrics.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == LeveeTelemetry.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _metrics.SetMeasurementEventCallback<long>((_, _, _, _) =>
        {
            if (Activity.Current?.TraceId == trace)
            {
                Interlocked.Exchange(ref _threw, 1);
                throw new InvalidOperationException("a listener, failing");
            }
        });
        _metrics.Start();
    }

    public bool Threw => Volatile.Read(ref _threw) == 1;

    public void Dispose() => _metrics.Dispose();
}

[Operation("probe.metered", "member", CallerScoped = true)]
[Quota("probe.metered", Limit = 1000, WindowSeconds = 60)]
public sealed record Metered(string Tag) : IOperation<int>
{
    internal static readonly ConcurrentDictionary<string, bool> Failing = new(StringComparer.Ordinal);
}

[Operation("probe.metered_allowed", "member", CallerScoped = true)]
[Quota("probe.metered_allowed", Limit = 1000, WindowSeconds = 60, WhenUncounted = Uncounted.Allow)]
public sealed record MeteredAllowed(string Tag) : IOperation<int>;

internal sealed class MeteredHandler : IOperationHandler<Metered, int>
{
    public Task<Result<int>> HandleAsync(Metered operation, OperationContext context, CancellationToken ct) =>
        Metered.Failing.GetValueOrDefault(operation.Tag) ? throw new InvalidOperationException("the handler's own bug") : Task.FromResult<Result<int>>(1);
}

internal sealed class MeteredAllowedHandler : IOperationHandler<MeteredAllowed, int>
{
    public Task<Result<int>> HandleAsync(MeteredAllowed operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
}
