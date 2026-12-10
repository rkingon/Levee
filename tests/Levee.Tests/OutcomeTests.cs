using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

internal sealed class TimingOut : IOperationOutcome
{
    public Task RecordAsync(OperationOutcome outcome, CancellationToken ct) => throw new TaskCanceledException("The recorder's own HTTP call timed out.");
}

internal sealed class BrokenToBuild : IOperationOutcome
{
    public BrokenToBuild() => throw new InvalidOperationException("A dependency the recorder needs isn't registered.");

    public Task RecordAsync(OperationOutcome outcome, CancellationToken ct) => Task.CompletedTask;
}

internal sealed class BrokenToDispose : IOperationOutcome, IAsyncDisposable
{
    public Task RecordAsync(OperationOutcome outcome, CancellationToken ct) => Task.CompletedTask;

    public ValueTask DisposeAsync() => throw new InvalidOperationException("The recorder's flush failed.");
}

internal sealed class Hanging : IOperationOutcome
{
    // Ignores its token, as a recorder blocked on a lock would.
    public Task RecordAsync(OperationOutcome outcome, CancellationToken ct) => Task.Delay(Timeout.Infinite, CancellationToken.None);
}

internal sealed class Blocking(Hold held) : IOperationOutcome
{
    public Task RecordAsync(OperationOutcome outcome, CancellationToken ct)
    {
        held.Block();
        return Task.CompletedTask;
    }
}

internal sealed class SlowToBuild : IOperationOutcome
{
    public SlowToBuild(Hold held) => held.Block();

    public Task RecordAsync(OperationOutcome outcome, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// A thread blocked until the test lets it go, as one stuck on a lock is: the dispatcher answering while it's still held is
/// what bounds it, however long the machine takes to get there.
/// </summary>
internal sealed class Hold : IDisposable
{
    private readonly TaskCompletionSource _let = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _ended;

    public bool Ended => Volatile.Read(ref _ended) == 1;

    public void Block()
    {
        // Bounded only so a dispatcher that waited on it fails the test rather than hanging it.
        _let.Task.Wait(TimeSpan.FromSeconds(30));
        Interlocked.Exchange(ref _ended, 1);
    }

    public void Dispose() => _let.TrySetResult();
}

[Refuses]
internal sealed class CancelledAccess(CancellationTokenSource caller) : IAccessPolicy
{
    public async ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct)
    {
        await caller.CancelAsync();
        ct.ThrowIfCancellationRequested();
        return null;
    }
}

public sealed class OutcomeTests
{
    private static readonly Member Admin = new("ada", "acme", Admin: true);

    [Fact]
    public async Task A_cancelled_operation_is_still_told_to_the_outcome()
    {
        var outcomes = new Outcomes();
        var dispatcher = DispatcherTests.Services(new Store(), outcomes).GetRequiredService<Dispatcher>();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatcher.SendAsync(new Wait(), Admin, cancelled.Token));

        Assert.Equal(LeveeErrors.Cancelled, Assert.Single(outcomes.Seen).Error!.Code);
    }

    [Fact]
    public async Task A_recorder_timing_out_after_the_commit_leaves_the_result_standing()
    {
        var store = new Store();
        var dispatcher = DispatcherTests.Services(store, new Outcomes(), more: s => s.AddSingleton<IOperationOutcome, TimingOut>()).GetRequiredService<Dispatcher>();

        var result = await dispatcher.SendAsync(new CancelSelf(), Admin, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, store.Commits);
    }

    [Theory]
    [InlineData(typeof(BrokenToBuild))]
    [InlineData(typeof(BrokenToDispose))]
    public async Task A_recorder_broken_to_build_or_dispose_leaves_the_result_standing(Type recorder)
    {
        var store = new Store();
        var dispatcher = DispatcherTests.Services(store, new Outcomes(), more: s => s.AddScoped(typeof(IOperationOutcome), recorder)).GetRequiredService<Dispatcher>();

        var result = await dispatcher.SendAsync(new CancelSelf(), Admin, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, store.Commits);
    }

    [Fact]
    public async Task A_recorder_that_hangs_is_left_behind()
    {
        var store = new Store();
        var dispatcher = DispatcherTests.Services(store, new Outcomes(), more: s => s
            .AddSingleton<IOperationOutcome, Hanging>()
            .AddSingleton(new LeveeOptions { OutcomeTimeout = TimeSpan.FromMilliseconds(100) })).GetRequiredService<Dispatcher>();

        var result = await dispatcher.SendAsync(new CancelSelf(), Admin, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, store.Commits);
    }

    [Fact]
    public async Task A_recorder_that_blocks_is_bounded_too()
    {
        using var held = new Hold();
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes(), more: s => s
            .AddSingleton<IOperationOutcome>(new Blocking(held))
            .AddSingleton(new LeveeOptions { OutcomeTimeout = TimeSpan.FromMilliseconds(100) })).GetRequiredService<Dispatcher>();

        var result = await dispatcher.SendAsync(new CancelSelf(), Admin, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(held.Ended);
    }

    [Fact]
    public async Task A_recorder_slow_to_build_is_bounded_too()
    {
        using var held = new Hold();
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes(), more: s => s
            .AddScoped<IOperationOutcome>(_ => new SlowToBuild(held))
            .AddSingleton(new LeveeOptions { OutcomeTimeout = TimeSpan.FromMilliseconds(100) })).GetRequiredService<Dispatcher>();

        var result = await dispatcher.SendAsync(new CancelSelf(), Admin, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(held.Ended);
    }

    [Fact]
    public async Task A_subscription_cancelled_as_it_opens_is_told()
    {
        var outcomes = new Outcomes();
        using var caller = new CancellationTokenSource();
        var dispatcher = DispatcherTests.Services(new Store(), outcomes, more: s => s.AddSingleton<IAccessPolicy>(new CancelledAccess(caller))).GetRequiredService<Dispatcher>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatcher.SubscribeFromClientAsync(Entry.Http, "probe.ticks",
            System.Text.Json.JsonDocument.Parse("""{"count":1}""").RootElement.Clone(), Admin, caller.Token));

        Assert.Equal(LeveeErrors.Cancelled, Assert.Single(outcomes.Seen).Error?.Code);
    }
}
