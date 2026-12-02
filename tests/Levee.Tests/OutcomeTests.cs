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

internal sealed class Blocking : IOperationOutcome
{
    public Task RecordAsync(OperationOutcome outcome, CancellationToken ct)
    {
        Thread.Sleep(3000);
        return Task.CompletedTask;
    }
}

internal sealed class SlowToBuild : IOperationOutcome
{
    public SlowToBuild() => Thread.Sleep(3000);

    public Task RecordAsync(OperationOutcome outcome, CancellationToken ct) => Task.CompletedTask;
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
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes(), more: s => s
            .AddSingleton<IOperationOutcome, Blocking>()
            .AddSingleton(new LeveeOptions { OutcomeTimeout = TimeSpan.FromMilliseconds(100) })).GetRequiredService<Dispatcher>();
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var result = await dispatcher.SendAsync(new CancelSelf(), Admin, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"{clock.Elapsed}");
    }

    [Fact]
    public async Task A_recorder_slow_to_build_is_bounded_too()
    {
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes(), more: s => s
            .AddScoped<IOperationOutcome, SlowToBuild>()
            .AddSingleton(new LeveeOptions { OutcomeTimeout = TimeSpan.FromMilliseconds(100) })).GetRequiredService<Dispatcher>();
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var result = await dispatcher.SendAsync(new CancelSelf(), Admin, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"{clock.Elapsed}");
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
