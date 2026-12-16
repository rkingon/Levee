using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>
/// Concurrent misses of a [Cached] read under one key in one process wait on one run of its handler, holding nothing while
/// they wait, and are answered what it kept as a hit would be; a fill that kept nothing leaves each to run the read itself,
/// checked again and counted once. A caller inside another call never waits.
/// </summary>
public sealed class KeptReadFillTests
{
    private readonly Store _store = new();
    private readonly KeptReads _kept = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Build(Action<IServiceCollection>? more = null) =>
        DispatcherTests.Services(_store, new Outcomes(), more: s =>
        {
            s.AddSingleton<IReadCache>(_kept);
            more?.Invoke(s);
        }).GetRequiredService<Dispatcher>();

    private static Key In(string subject) => new(subject, "acme:live");

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(5, timeout.Token);
        }
    }

    /// <summary>The leader in its handler, held there, and <paramref name="waiters"/> more callers of the same read waiting on it.</summary>
    private static async Task<(Task<Result<BoardView>> Leader, Task<Result<BoardView>>[] Waiters)> FillingAsync(Dispatcher dispatcher, Gate gate, string tag,
        params string[] waiters)
    {
        var leader = dispatcher.SendAsync(new GatedBoard(tag), In("ada"), Ct);
        await Until(() => gate.Entered == 1);
        var waiting = waiters.Select(w => dispatcher.SendAsync(new GatedBoard(tag), In(w), Ct)).ToArray();
        await Until(() => dispatcher.Waiting == waiters.Length);
        return (leader, waiting);
    }

    [Fact]
    public async Task Concurrent_misses_wait_on_one_run_and_each_caller_is_counted_once_holding_nothing_meanwhile()
    {
        using var traced = Traced.Metrics();
        var dispatcher = Build();
        var (tag, gate) = Gate.New();

        var (leader, waiters) = await FillingAsync(dispatcher, gate, tag, "grace", "alan", "linus");
        var open = _store.Open;
        gate.Open();
        var answered = await Task.WhenAll([leader, .. waiters]);

        Assert.Equal(1, open);
        Assert.All(answered, a => Assert.Equal((1, "ada"), (a.Value.Run, a.Value.Subject)));
        Assert.Equal((1, 4), (gate.Entered, _store.Counted));
        Assert.Single(_kept.Sets);
        // One fill, its waiters answered what it kept, the store handed it once: as an operator reads it.
        Assert.Equal(["hit", "hit", "hit", "miss"], traced.Measurements.Select(m => (string)m.Tags["levee.read_cache"]!).Order(StringComparer.Ordinal));
        Assert.Equal("stored", Assert.Single(traced.Counts("levee.read_cache.writes"))["levee.read_cache.write"]);
        Assert.Equal(["counted", "counted", "counted", "counted"], traced.Counts("levee.quota.calls").Select(t => t["levee.quota.outcome"]));
    }

    [Fact]
    public async Task A_store_whose_lookups_fail_still_has_overlapping_misses_wait_on_one_run()
    {
        _kept.Unreachable = true;
        var dispatcher = Build();
        var (tag, gate) = Gate.New();

        var (leader, waiters) = await FillingAsync(dispatcher, gate, tag, "grace", "alan");
        gate.Open();
        var answered = await Task.WhenAll([leader, .. waiters]);

        Assert.All(answered, a => Assert.Equal(1, a.Value.Run));
        Assert.Equal(1, gate.Entered);
    }

    [Fact]
    public async Task A_typed_caller_and_a_wire_caller_are_each_answered_their_own_shape_from_one_fill()
    {
        var dispatcher = Build();
        var (tag, gate) = Gate.New();
        var leader = dispatcher.SendAsync(new GatedBoard(tag), In("ada"), Ct);
        await Until(() => gate.Entered == 1);

        var overHttp = dispatcher.SendFromClientAsync(Entry.Http, "probe.gated_board", JsonSerializer.SerializeToElement(new { tag }), In("grace"),
            idempotencyKey: null, new HttpArrival("/probe/gated", "GET"), Ct);
        await Until(() => dispatcher.Waiting == 1);
        gate.Open();

        Assert.Equal(1, (await leader).Value.Run);
        Assert.Equal(1, (await overHttp).Value.GetProperty("run").GetInt32());
        Assert.Equal(1, gate.Entered);
    }

    [Fact]
    public async Task A_fill_that_isnt_kept_leaves_each_waiter_to_run_the_read_itself_counted_once()
    {
        var dispatcher = Build();
        var (tag, gate) = Gate.New();
        gate.Beyond = "globex";

        var (leader, waiters) = await FillingAsync(dispatcher, gate, tag, "grace", "alan");
        gate.Open();
        var answered = await Task.WhenAll([leader, .. waiters]);

        Assert.Equal([1, 2, 3], answered.Select(a => a.Value.Run).Order());
        Assert.Equal((3, 3), (gate.Entered, _store.Counted));
        Assert.Empty(_kept.Sets);
    }

    [Fact]
    public async Task A_waiter_that_runs_the_read_itself_is_held_to_the_limit_read_once_with_its_count()
    {
        var limits = new RecordedLimits(7);
        var dispatcher = Build(s => s.AddScoped<IQuotaLimits>(_ => limits));
        var (tag, gate) = Gate.New();
        gate.Beyond = "globex";

        var (leader, waiters) = await FillingAsync(dispatcher, gate, tag, "grace", "alan");
        gate.Open();
        await Task.WhenAll([leader, .. waiters]);

        Assert.Equal((3, 3), (limits.Asked, _store.Counted));
        Assert.Equal([7, 7, 7], _store.Limits);
    }

    /// <summary>A module's limit for every quota, counting how often it's asked.</summary>
    private sealed class RecordedLimits(int limit) : IQuotaLimits
    {
        private int _asked;

        public int Asked => _asked;

        public ValueTask<int?> LimitAsync(QuotaAttribute quota, OperationContext context, CancellationToken ct)
        {
            Interlocked.Increment(ref _asked);
            return ValueTask.FromResult<int?>(limit);
        }
    }

    [Fact]
    public async Task A_leaders_refusal_is_its_own_and_its_waiters_run_the_read_themselves()
    {
        var dispatcher = Build();
        var (tag, gate) = Gate.New();
        gate.RefuseFirst = true;

        var (leader, waiters) = await FillingAsync(dispatcher, gate, tag, "grace");
        gate.Open();

        Assert.Equal("probe.refused", (await leader).Error!.Code);
        Assert.Equal((1, "grace"), ((await waiters[0]).Value.Run, (await waiters[0]).Value.Subject));
        Assert.Equal(2, _store.Counted);
    }

    [Fact]
    public async Task A_leaders_cancellation_is_its_own_and_its_waiters_run_the_read_themselves()
    {
        var dispatcher = Build();
        var (tag, gate) = Gate.New();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var leader = dispatcher.SendAsync(new GatedBoard(tag), In("ada"), cancel.Token);
        await Until(() => gate.Entered == 1);
        var waiter = dispatcher.SendAsync(new GatedBoard(tag), In("grace"), Ct);
        await Until(() => dispatcher.Waiting == 1);

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leader);
        await Until(() => gate.Entered == 2);
        gate.Open();

        Assert.Equal((1, "grace"), ((await waiter).Value.Run, (await waiter).Value.Subject));
    }

    [Fact]
    public async Task A_waiters_cancellation_ends_its_wait_alone()
    {
        var dispatcher = Build();
        var (tag, gate) = Gate.New();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var leader = dispatcher.SendAsync(new GatedBoard(tag), In("ada"), Ct);
        await Until(() => gate.Entered == 1);
        var cancelled = dispatcher.SendAsync(new GatedBoard(tag), In("grace"), cancel.Token);
        var waiter = dispatcher.SendAsync(new GatedBoard(tag), In("alan"), Ct);
        await Until(() => dispatcher.Waiting == 2);

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        gate.Open();

        Assert.Equal((1, 1), ((await leader).Value.Run, (await waiter).Value.Run));
        Assert.Equal(1, gate.Entered);
    }

    [Fact]
    public async Task A_waiter_that_runs_the_read_itself_is_admitted_again_and_not_counted_again()
    {
        var admission = new RefusesGraceSecondTime();
        var dispatcher = Build(s => s.AddSingleton<IAdmission>(admission));
        var (tag, gate) = Gate.New();
        gate.RefuseFirst = true;

        var (leader, waiters) = await FillingAsync(dispatcher, gate, tag, "grace");
        gate.Open();

        Assert.Equal("probe.refused", (await leader).Error!.Code);
        Assert.Equal("admission.closed", (await waiters[0]).Error!.Code);
        Assert.Equal((2, 1), (admission.Graces, gate.Entered));
        Assert.Equal(2, _store.Counted);
    }

    [Fact]
    public async Task A_read_sent_from_a_handler_runs_itself_rather_than_wait_while_its_parent_holds_a_unit()
    {
        var dispatcher = Build();
        var (tag, gate) = Gate.New();
        var leader = dispatcher.SendAsync(new GatedBoard(tag), In("ada"), Ct);
        await Until(() => gate.Entered == 1);

        var nested = dispatcher.SendAsync(new SendsGated(tag), In("grace"), Ct);
        await Until(() => gate.Entered == 2);
        var waiting = dispatcher.Waiting;
        gate.Open();

        Assert.Equal(0, waiting);
        Assert.Equal([1, 2], new[] { (await leader).Value.Run, (await nested).Value.Run }.Order());
    }

    [Fact]
    public async Task A_read_sent_from_an_admission_runs_itself_rather_than_wait()
    {
        var (tag, gate) = Gate.New();
        var dispatcher = Build(s => s.AddScoped<IAdmission>(sp => new SendsGatedAsItAdmits(sp.GetRequiredService<Dispatcher>(), tag)));
        var leader = dispatcher.SendAsync(new GatedBoard(tag), In("ada"), Ct);
        await Until(() => gate.Entered == 1);

        var admitted = dispatcher.SendAsync(new Board(tag), In("grace"), Ct);
        await Until(() => gate.Entered == 2);
        var waiting = dispatcher.Waiting;
        gate.Open();

        Assert.Equal(0, waiting);
        Assert.True((await admitted).IsSuccess);
        Assert.True((await leader).IsSuccess);
    }

    [Fact]
    public async Task A_read_counted_under_its_parent_runs_itself_rather_than_wait()
    {
        var dispatcher = Build();
        var (tag, gate) = Gate.New();
        var leader = dispatcher.SendAsync(new ParentGatedBoard(tag), In("ada"), Ct);
        await Until(() => gate.Entered == 1);

        var second = dispatcher.SendAsync(new ParentGatedBoard(tag), In("grace"), Ct);
        await Until(() => gate.Entered == 2);
        var waiting = dispatcher.Waiting;
        gate.Open();

        Assert.Equal(0, waiting);
        Assert.Equal([1, 2], new[] { (await leader).Value.Run, (await second).Value.Run }.Order());
    }

    [Fact]
    public async Task A_read_two_sends_below_that_reads_another_partition_keeps_nothing_above_it()
    {
        var dispatcher = Build();
        var root = new Member("root", null, Admin: true);
        var tag = Guid.NewGuid().ToString("N");

        await dispatcher.SendAsync(new KeptRelay(tag, "acme", "globex"), root, Ct);
        var again = await dispatcher.SendAsync(new KeptRelay(tag, "acme", "globex"), root, Ct);

        Assert.Equal(2, again.Value);
    }

    [Fact]
    public async Task A_waiter_whose_caller_moved_while_it_waited_is_refused_rather_than_run_where_it_was()
    {
        var dispatcher = Build();
        var (tag, gate) = Gate.New();
        gate.RefuseFirst = true;
        var moving = new Moving("grace");
        var leader = dispatcher.SendAsync(new GatedBoard(tag), In("ada"), Ct);
        await Until(() => gate.Entered == 1);
        var waiter = dispatcher.SendAsync(new GatedBoard(tag), moving, Ct);
        await Until(() => dispatcher.Waiting == 1);

        moving.Tenant = "globex";
        gate.Open();

        Assert.Equal("probe.refused", (await leader).Error!.Code);
        Assert.Equal(LeveeErrors.ScopeViolation, (await waiter).Error!.Code);
        Assert.Equal(1, gate.Entered);
    }

    [Fact]
    public async Task A_waiter_counted_in_one_database_doesnt_run_in_another()
    {
        var dispatcher = Build();
        var (tag, gate) = Gate.New();
        gate.RefuseFirst = true;

        var (leader, waiters) = await FillingAsync(dispatcher, gate, tag, "grace");
        _store.Target = "replica";
        gate.Open();

        Assert.Equal("probe.refused", (await leader).Error!.Code);
        Assert.Equal(LeveeErrors.StoreUnavailable, (await waiters[0]).Error!.Code);
        Assert.Equal((1, 2), (gate.Entered, _store.Counted));
    }

    [Fact]
    public async Task What_a_fills_outcome_recorders_send_never_waits_on_that_fill()
    {
        var (tag, gate) = Gate.New();
        var recorder = new SendsGatedOnOutcome(tag);
        var dispatcher = Build(s => s.AddSingleton<IOperationOutcome>(sp =>
        {
            recorder.Dispatcher = sp.GetRequiredService<Dispatcher>();
            return recorder;
        }));
        gate.Then = (dispatcher, context, ct) => dispatcher.SendAsync(new Board(tag), context.Principal, ct);
        gate.Open();

        var leader = await dispatcher.SendAsync(new GatedBoard(tag), In("ada"), Ct);

        Assert.True(leader.IsSuccess);
        Assert.Equal((2, 1), (gate.Entered, (await recorder.Sent.Task).Value.Run));
    }

    [Fact]
    public async Task A_read_an_admission_sends_beyond_the_partition_keeps_nothing_of_the_call_it_admits()
    {
        var tag = Guid.NewGuid().ToString("N");
        var dispatcher = Build(s => s.AddScoped<IAdmission>(sp => new ReadsElsewhereAsItAdmits(sp.GetRequiredService<Dispatcher>(), tag)));

        await dispatcher.SendAsync(new Board(tag), In("ada"), Ct);
        var again = await dispatcher.SendAsync(new Board(tag), In("ada"), Ct);

        Assert.Equal(2, again.Value.Run);
    }
    [Fact]
    public async Task A_miss_while_a_fills_result_is_still_being_kept_is_answered_it_rather_than_running_again()
    {
        _kept.Keeping = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatcher = Build();
        var (tag, gate) = Gate.New();
        var leader = dispatcher.SendAsync(new GatedBoard(tag), In("ada"), Ct);
        await Until(() => gate.Entered == 1);
        gate.Open();
        await Until(() => leader.IsCompleted || _store.Commits > 0);

        var late = await dispatcher.SendAsync(new GatedBoard(tag), In("grace"), Ct);
        _kept.Keeping.SetResult();

        Assert.Equal((1, 1), ((await leader).Value.Run, late.Value.Run));
        Assert.Equal(1, gate.Entered);
    }

    [Fact]
    public async Task A_caller_whose_admission_reads_beyond_its_partition_runs_the_read_itself_and_keeps_nothing()
    {
        var (tag, gate) = Gate.New();
        var dispatcher = Build(s => s.AddScoped<IAdmission>(sp => new ReadsElsewhereForGrace(sp.GetRequiredService<Dispatcher>(), tag)));
        var leader = dispatcher.SendAsync(new GatedBoard(tag), In("ada"), Ct);
        await Until(() => gate.Entered == 1);

        var dependent = dispatcher.SendAsync(new GatedBoard(tag), In("grace"), Ct);
        await Until(() => gate.Entered == 2);
        var waiting = dispatcher.Waiting;
        gate.Open();

        Assert.Equal(0, waiting);
        Assert.Equal([1, 2], new[] { (await leader).Value.Run, (await dependent).Value.Run }.Order());
        Assert.Single(_kept.Sets, s => s.Key.Contains("probe.gated_board", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_waiter_whose_own_run_reads_beyond_its_partition_runs_where_it_was_counted_and_keeps_nothing()
    {
        var (tag, gate) = Gate.New();
        gate.RefuseFirst = true;
        var dispatcher = Build(s => s.AddScoped<IAdmission>(sp => new ReadsElsewhereForGraceSecondTime(sp.GetRequiredService<Dispatcher>(), tag)));

        var (leader, waiters) = await FillingAsync(dispatcher, gate, tag, "grace");
        gate.Open();
        var grace = await waiters[0];

        Assert.Equal("probe.refused", (await leader).Error!.Code);
        Assert.Equal((1, "grace"), (grace.Value.Run, grace.Value.Subject));
        Assert.Equal((2, 2), (gate.Entered, _store.Counted));
        Assert.DoesNotContain(_kept.Sets, s => s.Key.Contains("probe.gated_board", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_waiter_whose_database_cant_be_told_doesnt_run_uncounted()
    {
        var dispatcher = Build();
        var (tag, gate) = Gate.New();
        gate.RefuseFirst = true;

        var (leader, waiters) = await FillingAsync(dispatcher, gate, tag, "grace");
        _store.Generationless = true;
        gate.Open();

        Assert.Equal("probe.refused", (await leader).Error!.Code);
        Assert.Equal(LeveeErrors.StoreUnavailable, (await waiters[0]).Error!.Code);
        Assert.Equal(1, gate.Entered);
    }
}

/// <summary>A test's hold on a gated read's handler: how many runs entered it, and what each does once it's opened.</summary>
internal sealed class Gate
{
    private static readonly ConcurrentDictionary<string, Gate> Gates = new(StringComparer.Ordinal);
    private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _entered;

    public static (string Tag, Gate Gate) New()
    {
        var tag = Guid.NewGuid().ToString("N");
        return (tag, Gates.GetOrAdd(tag, _ => new Gate()));
    }

    public static Gate Of(string tag) => Gates.GetOrAdd(tag, _ => new Gate());

    public int Entered => Volatile.Read(ref _entered);

    /// <summary>The first run answers a refusal.</summary>
    public bool RefuseFirst { get; set; }

    /// <summary>Each run reads this partition too, beyond its own.</summary>
    public string? Beyond { get; set; }

    /// <summary>What each run sends once it's opened.</summary>
    public Func<Dispatcher, OperationContext, CancellationToken, Task>? Then { get; set; }

    public void Open() => _open.TrySetResult();

    public async Task<Result<BoardView>> RunAsync(string tag, string runs, Dispatcher dispatcher, OperationContext context, CancellationToken ct)
    {
        var entered = Interlocked.Increment(ref _entered);
        await _open.Task.WaitAsync(ct);
        if (RefuseFirst && entered == 1)
        {
            return Error.Validation("probe.refused", "No.");
        }
        if (Beyond is { } other)
        {
            await dispatcher.SendAsync(new KeptTally(tag, other), context.Principal, ct);
        }
        if (Then is { } then)
        {
            await then(dispatcher, context, ct);
        }
        return new BoardView(tag, Runs.Next($"{runs}:{tag}"), context.Principal.Subject);
    }
}

[Operation("probe.gated_board", "member", CallerScoped = true, Errors = ["probe.refused"])]
[Cached(Seconds = 60, Shared = true)]
[Quota("probe.gated", Limit = 1000, WindowSeconds = 60)]
public sealed record GatedBoard(string Tag) : IOperation<BoardView>;

[Operation("probe.parent_gated_board", "member", CallerScoped = true)]
[Cached(Seconds = 60, Shared = true)]
[Quota("probe.parent_gated", By = QuotaBy.Parent, Limit = 1000, WindowSeconds = 60)]
public sealed record ParentGatedBoard(string Tag) : IOperation<BoardView>;

[Operation("probe.sends_gated", "member", CallerScoped = true)]
public sealed record SendsGated(string Tag) : IOperation<BoardView>;

[Operation("probe.kept_relay", "member")]
[Cached(Seconds = 60)]
public sealed record KeptRelay(string Tag, string Tenant, string Other) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class GatedBoardHandler(Dispatcher dispatcher) : IOperationHandler<GatedBoard, BoardView>
{
    public Task<Result<BoardView>> HandleAsync(GatedBoard operation, OperationContext context, CancellationToken ct) =>
        Gate.Of(operation.Tag).RunAsync(operation.Tag, "gated", dispatcher, context, ct);
}

internal sealed class ParentGatedBoardHandler(Dispatcher dispatcher) : IOperationHandler<ParentGatedBoard, BoardView>
{
    public Task<Result<BoardView>> HandleAsync(ParentGatedBoard operation, OperationContext context, CancellationToken ct) =>
        Gate.Of(operation.Tag).RunAsync(operation.Tag, "parent_gated", dispatcher, context, ct);
}

internal sealed class SendsGatedHandler(Dispatcher dispatcher) : IOperationHandler<SendsGated, BoardView>
{
    public Task<Result<BoardView>> HandleAsync(SendsGated operation, OperationContext context, CancellationToken ct) =>
        dispatcher.SendAsync(new GatedBoard(operation.Tag), context.Principal, ct);
}

internal sealed class KeptRelayHandler(Dispatcher dispatcher) : IOperationHandler<KeptRelay, int>
{
    public async Task<Result<int>> HandleAsync(KeptRelay operation, OperationContext context, CancellationToken ct)
    {
        await dispatcher.SendAsync(new KeptOverview(operation.Tag, operation.Tenant, operation.Other), context.Principal, ct);
        return Runs.Next($"relay:{operation.Tag}");
    }
}

/// <summary>Refuses grace's call the second time it's asked: a waiter's own run, checked again.</summary>
[Refuses("admission.closed")]
internal sealed class RefusesGraceSecondTime : IAdmission
{
    private int _graces;

    public int Graces => Volatile.Read(ref _graces);

    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(context.Principal.Subject == "grace" && Interlocked.Increment(ref _graces) == 2
            ? Error.Forbidden("admission.closed", "Closed.")
            : (Error?)null);
}

/// <summary>Sends a kept read of <paramref name="tag"/> as it admits a <see cref="Board"/>: a read sent from a check.</summary>
internal sealed class SendsGatedAsItAdmits(Dispatcher dispatcher, string tag) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is Board)
        {
            await dispatcher.SendAsync(new GatedBoard(tag), context.Principal, ct);
        }
        return null;
    }
}

/// <summary>As a <see cref="Board"/>'s outcome is told, sends a kept read of <paramref name="tag"/>, once: work detached from the call that told it.</summary>
internal sealed class SendsGatedOnOutcome(string tag) : IOperationOutcome
{
    public Dispatcher? Dispatcher { get; set; }

    public TaskCompletionSource<Result<BoardView>> Sent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private int _sent;

    public async Task RecordAsync(OperationOutcome outcome, CancellationToken ct)
    {
        if (outcome.Operation.Name == "probe.board" && Interlocked.Exchange(ref _sent, 1) == 0)
        {
            Sent.TrySetResult(await Dispatcher!.SendAsync(new GatedBoard(tag), new Key("ada", "acme:live"), ct));
        }
    }
}

/// <summary>Reads another partition's tally as it admits a <see cref="Board"/>.</summary>
internal sealed class ReadsElsewhereAsItAdmits(Dispatcher dispatcher, string tag) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is Board)
        {
            await dispatcher.SendAsync(new KeptTally(tag, "globex"), new Member("root", null, Admin: true), ct);
        }
        return null;
    }
}

/// <summary>Reads another partition's tally as it admits grace's call alone: what her handler may then answer from.</summary>
internal sealed class ReadsElsewhereForGrace(Dispatcher dispatcher, string tag) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is GatedBoard && context.Principal.Subject == "grace")
        {
            await dispatcher.SendAsync(new KeptTally(tag, "globex"), new Member("root", null, Admin: true), ct);
        }
        return null;
    }
}

/// <summary>Reads another partition's tally as it admits grace's call the second time: a waiter's own run, after its first turn waited.</summary>
internal sealed class ReadsElsewhereForGraceSecondTime(Dispatcher dispatcher, string tag) : IAdmission
{
    private static readonly ConcurrentDictionary<string, int> Graces = new(StringComparer.Ordinal);

    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is GatedBoard && context.Principal.Subject == "grace" && Graces.AddOrUpdate(tag, 1, (_, n) => n + 1) == 2)
        {
            await dispatcher.SendAsync(new KeptTally(tag, "globex"), new Member("root", null, Admin: true), ct);
        }
        return null;
    }
}
