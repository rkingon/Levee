using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>
/// A write sent once in one partition alone (<see cref="Dispatcher.SendOnceAsync"/>, a guest's move): an operation that names
/// another once it's read back from its wire is refused before its handler; its claim, burned, answers every send after it
/// without running, and a write its handler sends, which would commit on its own, is refused; one held, or reaching every
/// holder, is refused, since its claim is read back holding none.
/// </summary>
public sealed class SentOnceAloneTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Member Root = new("root", null, Admin: true);

    [Fact]
    public async Task A_send_alone_whose_operation_names_another_partition_once_read_back_is_refused_before_its_handler()
    {
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes()).GetRequiredService<Dispatcher>();
        var (wandering, steady) = (new Wandering(Guid.NewGuid().ToString("N"), Steady: false), new Wandering(Guid.NewGuid().ToString("N"), Steady: true));
        WanderingHandler.Made.Add(wandering, new());

        var refused = await dispatcher.SendOnceAsync(wandering, Root, "acme", "wander-1", Ct, alone: true);
        var sent = await dispatcher.SendOnceAsync(steady, Root, "acme", "wander-2", Ct, alone: true);

        Assert.Equal((ErrorKind.Forbidden, LeveeErrors.ScopeViolation), refused is OnceSent.Failed { Error: var error } ? (error.Kind, error.Code) : default);
        Assert.False(WanderingHandler.Ran.ContainsKey(wandering.Tag));
        Assert.IsType<OnceSent.Done>(sent);
        Assert.True(WanderingHandler.Ran.ContainsKey(steady.Tag));
    }

    [Fact]
    public async Task A_burned_claim_answers_every_send_after_it_unrun_and_a_committed_one_wins_over_a_later_burn()
    {
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes()).GetRequiredService<Dispatcher>();
        var (burned, committed) = (new Wandering(Guid.NewGuid().ToString("N"), Steady: true), new Wandering(Guid.NewGuid().ToString("N"), Steady: true));

        Assert.Equal(SentOnceState.Burned, await dispatcher.BurnOnceAsync(Root, "acme", "burn-1", Ct));
        Assert.IsType<OnceSent.Burned>(await dispatcher.SendOnceAsync(burned, Root, "acme", "burn-1", Ct, alone: true));
        Assert.False(WanderingHandler.Ran.ContainsKey(burned.Tag));
        Assert.Equal(SentOnceState.Burned, await dispatcher.SentOnceStateAsync(Root, "acme", "burn-1", Ct));

        Assert.IsType<OnceSent.Done>(await dispatcher.SendOnceAsync(committed, Root, "acme", "burn-2", Ct, alone: true));
        Assert.Equal(SentOnceState.Committed, await dispatcher.BurnOnceAsync(Root, "acme", "burn-2", Ct));
        Assert.Equal(SentOnceState.Committed, await dispatcher.SentOnceStateAsync(Root, "acme", "burn-2", Ct));
        Assert.Equal(SentOnceState.Absent, await dispatcher.SentOnceStateAsync(Root, "acme", "burn-3", Ct));
    }

    [Fact]
    public async Task A_write_its_handler_sends_while_it_runs_alone_is_refused_and_nothing_of_it_commits()
    {
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes()).GetRequiredService<Dispatcher>();
        var sending = new Sending(Guid.NewGuid().ToString("N"));

        var sent = await dispatcher.SendOnceAsync(sending, Root, "acme", "alone-1", Ct, alone: true);

        Assert.IsType<OnceSent.Failed>(sent);
        Assert.False(WanderingHandler.Ran.ContainsKey(sending.Tag));
        Assert.Equal(SentOnceState.Absent, await dispatcher.SentOnceStateAsync(Root, "acme", "alone-1", Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_send_once_that_would_hold_a_holder_or_every_holder_is_refused_before_its_handler_and_claims_nothing(bool every)
    {
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes()).GetRequiredService<Dispatcher>();
        var tag = Guid.NewGuid().ToString("N");
        IOperation<Unit> held = every ? new EveryHolderOnce(tag) : new HeldOnce(tag, "agent:7");
        // The platform's own work, as sign-in's moves and provisionings are: the one caller that may name a holder.
        var platform = new SystemPrincipal("sign-in");

        var sent = await dispatcher.SendOnceAsync(held, platform, "acme", "held-1", Ct, alone: true);

        Assert.Equal((ErrorKind.Forbidden, LeveeErrors.ScopeViolation), sent is OnceSent.Failed { Error: var error } ? (error.Kind, error.Code) : default);
        Assert.False(WanderingHandler.Ran.ContainsKey(tag));
        Assert.Equal(SentOnceState.Absent, await dispatcher.SentOnceStateAsync(platform, "acme", "held-1", Ct));
    }
}

/// <summary>A write in <c>acme</c> for a holder its input names.</summary>
[Operation("probe.held_once", "member", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record HeldOnce(string Tag, string Holder) : IOperation<Unit>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => "acme";

    string? IHeldOperation.HolderKey => Holder;
}

/// <summary>A write in <c>acme</c> reaching every holder's rows.</summary>
[Operation("probe.every_holder_once", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Holders = Holders.Any)]
public sealed record EveryHolderOnce(string Tag) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => "acme";
}

internal sealed class HeldOnceHandler : IOperationHandler<HeldOnce, Unit>
{
    public Task<Result<Unit>> HandleAsync(HeldOnce operation, OperationContext context, CancellationToken ct)
    {
        WanderingHandler.Ran[operation.Tag] = true;
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class EveryHolderOnceHandler : IOperationHandler<EveryHolderOnce, Unit>
{
    public Task<Result<Unit>> HandleAsync(EveryHolderOnce operation, OperationContext context, CancellationToken ct)
    {
        WanderingHandler.Ran[operation.Tag] = true;
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>A write in <c>acme</c> whose handler sends another write: refused, sent alone.</summary>
[Operation("probe.sending", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record Sending(string Tag) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => "acme";
}

internal sealed class SendingHandler(Dispatcher dispatcher) : IOperationHandler<Sending, Unit>
{
    public async Task<Result<Unit>> HandleAsync(Sending operation, OperationContext context, CancellationToken ct)
    {
        var child = await dispatcher.SendAsync(new Wandering(operation.Tag, Steady: true), context.Principal, ct);
        return child.IsSuccess ? Unit.Value : child.Error;
    }
}

/// <summary>
/// A write in <c>acme</c> as it was made, and in <c>globex</c> once read back from its wire, unless <paramref name="Steady"/>:
/// only the instance a test made is in <see cref="WanderingHandler.Made"/>.
/// </summary>
[Operation("probe.wandering", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record Wandering(string Tag, bool Steady) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Steady || WanderingHandler.Made.TryGetValue(this, out _) ? "acme" : "globex";
}

internal sealed class WanderingHandler : IOperationHandler<Wandering, Unit>
{
    public static readonly ConditionalWeakTable<Wandering, object> Made = new();

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Ran = new();

    public Task<Result<Unit>> HandleAsync(Wandering operation, OperationContext context, CancellationToken ct)
    {
        Ran[operation.Tag] = true;
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}
