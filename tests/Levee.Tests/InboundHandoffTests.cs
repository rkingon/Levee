using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>A platform's delivery handed to one partition: as the inbox records it, and only between its sends.</summary>
public sealed class InboundHandoffTests
{
    private readonly Store _store = new();
    private readonly Outcomes _outcomes = new();

    private (InboundSender Send, SystemPrincipal Caller) Sender(InboundBinding binding, Func<string, CancellationToken, Task<string?>> hand)
    {
        var dispatcher = DispatcherTests.Services(_store, _outcomes).GetRequiredService<Dispatcher>();
        var caller = new SystemPrincipal("cms");
        Dispatcher.BindToDelivery(caller, binding);
        var run = new ProcessRun("jobs", 1, (_, _) => Task.CompletedTask, seal: null);
        return (new InboundSender(dispatcher, caller, run, (_, _) => Task.FromResult<string?>(null), (_, result, _) => Task.FromResult(result), hand), caller);
    }

    [Fact]
    public async Task A_handoff_binds_the_delivery_to_the_partition_its_inbox_recorded()
    {
        var (send, caller) = Sender(InboundBinding.Platform("cms"), (partition, _) => Task.FromResult<string?>(partition));

        var handed = await send.HandToAsync("rocket", CancellationToken.None);

        Assert.True(handed.IsSuccess);
        Assert.Equal((true, "rocket"), (Dispatcher.DeliveryBinding(caller)!.Handed, Dispatcher.DeliveryBinding(caller)!.HandedTo));
        Assert.Null(send.HandedElsewhere);
    }

    [Theory]
    [InlineData("comet")]
    [InlineData("")]
    public async Task A_handoff_the_inbox_recorded_otherwise_is_refused_and_binds_nothing(string recorded)
    {
        var (send, caller) = Sender(InboundBinding.Platform("cms"), (_, _) => Task.FromResult<string?>(recorded));

        var handed = await send.HandToAsync("rocket", CancellationToken.None);

        Assert.Equal(LeveeErrors.InboundHandedElsewhere, handed.Error!.Code);
        Assert.Equal(LeveeErrors.InboundHandedElsewhere, send.HandedElsewhere!.Code);
        Assert.False(Dispatcher.DeliveryBinding(caller)!.Handed);
    }

    [Fact]
    public async Task Only_a_platforms_delivery_is_handed_a_partition_and_never_a_subscope()
    {
        var (scoped, _) = Sender(InboundBinding.InScope("ns", "acme"), (partition, _) => Task.FromResult<string?>(partition));
        var (platform, _) = Sender(InboundBinding.Platform("cms"), (partition, _) => Task.FromResult<string?>(partition));

        var bound = await Assert.ThrowsAsync<InvalidOperationException>(() => scoped.HandToAsync("rocket", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => platform.HandToAsync("rocket:live", CancellationToken.None));

        Assert.StartsWith("A vendor's delivery bound to a tenant's scope, a partition or a parent was handed to rocket", bound.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_handoff_waits_for_no_send_and_no_send_starts_during_one()
    {
        var handing = new TaskCompletionSource<string?>();
        var (send, _) = Sender(InboundBinding.Platform("cms"), (_, _) => handing.Task);
        using var cancel = new CancellationTokenSource();

        var waiting = send.ReadAsync(new Wait(), cancel.Token);
        var midSend = await Assert.ThrowsAsync<InvalidOperationException>(() => send.HandToAsync("rocket", CancellationToken.None));
        await cancel.CancelAsync();
        await Record.ExceptionAsync(() => waiting);
        var handoff = send.HandToAsync("rocket", CancellationToken.None);
        var midHandoff = await Assert.ThrowsAsync<InvalidOperationException>(() => send.ReadAsync(new Wait(), CancellationToken.None));
        handing.SetResult("rocket");

        Assert.True((await handoff).IsSuccess);
        Assert.Contains("handed it to a partition while it sent another operation", midSend.Message, StringComparison.Ordinal);
        Assert.Contains("handed it to a partition while it sent probe.wait", midHandoff.Message, StringComparison.Ordinal);
    }
}
