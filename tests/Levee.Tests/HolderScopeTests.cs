using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

[Operation("probe.holder", "member")]
public sealed record HolderRead(string Tenant) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.holder_unscoped", "member", Unscoped = true)]
public sealed record HolderUnscoped : IOperation<string>;

[Operation("probe.every_holder", "member", Holders = Holders.Any)]
public sealed record EveryHolderRead(string Tenant) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.every_holder_unscoped", "member", Unscoped = true, Holders = Holders.Any)]
public sealed record EveryHolderUnscoped : IOperation<string>;

internal sealed class EveryHolderUnscopedHandler : IOperationHandler<EveryHolderUnscoped, string>
{
    public Task<Result<string>> HandleAsync(EveryHolderUnscoped operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<string>>(context.Scope.Holder ?? "");
}

[Operation("probe.held_for", "member", Internal = true)]
public sealed record HeldFor(string Tenant, string? Holder) : IOperation<string>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Tenant;

    string? IHeldOperation.HolderKey => Holder;
}

/// <summary>The platform's own work for a holder, its own product event.</summary>
[ProductEvent]
[Operation("probe.held_for_counted", "member", Internal = true)]
public sealed record HeldForCounted(string Tenant, string Holder) : IOperation<Unit>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Tenant;

    string? IHeldOperation.HolderKey => Holder;
}

internal sealed class HeldForCountedHandler : IOperationHandler<HeldForCounted, Unit>
{
    public Task<Result<Unit>> HandleAsync(HeldForCounted operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

[Operation("probe.held_every", "member", Internal = true, Holders = Holders.Any)]
public sealed record HeldEvery(string Tenant, string? Holder) : IOperation<string>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Tenant;

    string? IHeldOperation.HolderKey => Holder;
}

[Operation("probe.holder_ticks", "member", Unscoped = true)]
public sealed record HolderTicks : ISubscription<Tick>;

internal sealed class HolderReadHandler : IOperationHandler<HolderRead, string>
{
    public Task<Result<string>> HandleAsync(HolderRead operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<string>>(context.Scope.Holder ?? "");
}

internal sealed class HolderUnscopedHandler : IOperationHandler<HolderUnscoped, string>
{
    public Task<Result<string>> HandleAsync(HolderUnscoped operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<string>>(context.Scope.Holder ?? "");
}

internal sealed class EveryHolderReadHandler : IOperationHandler<EveryHolderRead, string>
{
    public Task<Result<string>> HandleAsync(EveryHolderRead operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<string>>(context.Scope.Holder ?? "");
}

internal sealed class HeldForHandler : IOperationHandler<HeldFor, string>
{
    public Task<Result<string>> HandleAsync(HeldFor operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<string>>(context.Scope.Holder ?? "");
}

internal sealed class HeldEveryHandler : IOperationHandler<HeldEvery, string>
{
    public Task<Result<string>> HandleAsync(HeldEvery operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<string>>(context.Scope.Holder ?? "");
}

internal sealed class HolderTicksHandler : ISubscriptionHandler<HolderTicks, Tick>
{
    public async IAsyncEnumerable<Tick> SubscribeAsync(HolderTicks subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        yield return new Tick(1);
        await Task.Delay(Timeout.Infinite, ct);
    }
}

/// <summary>A holder inside a scope: where its caller or the platform's input gives it, and where it's refused before anything opens.</summary>
public sealed class HolderScopeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Store _store = new();

    private Dispatcher Build() => DispatcherTests.Services(_store, new Outcomes()).GetRequiredService<Dispatcher>();

    [Fact]
    public async Task A_held_caller_runs_in_its_own_scope_as_its_holder_which_is_no_part_of_the_scope_key()
    {
        var sent = await Build().SendAsync(new HolderRead("acme"), new Agent("agent-1", "acme", "agent:1"), Ct);

        Assert.Equal("agent:1", sent.Value);
        var begun = Assert.Single(_store.Begun);
        Assert.Equal(("acme", "acme", (string?)null, "agent:1", false), (begun.Key, begun.Partition, begun.Subscope, begun.Holder, begun.EveryHolder));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task A_blank_holder_holds_none(string holder)
    {
        var sent = await Build().SendAsync(new HolderRead("acme"), new Agent("agent-1", "acme", holder), Ct);

        Assert.Equal("", sent.Value);
        Assert.Null(Assert.Single(_store.Begun).Holder);
    }

    [Fact]
    public async Task A_held_caller_is_refused_every_scope_but_its_own_whatever_the_policy_grants()
    {
        var dispatcher = Build();
        var agent = new Agent("agent-1", "acme", "agent:1");

        var elsewhere = await dispatcher.SendAsync(new HolderRead("globex"), agent, Ct);
        var everyHolder = await dispatcher.SendAsync(new EveryHolderRead("acme"), agent, Ct);
        var everyHolderUnscoped = await dispatcher.SendAsync(new EveryHolderUnscoped(), agent, Ct);
        var unbound = await dispatcher.SendAsync(new HolderRead("acme"), new Unbound("agent-2", "agent:2"), Ct);
        var unscoped = await dispatcher.SendAsync(new HolderUnscoped(), agent, Ct);

        Assert.Equal(LeveeErrors.HolderElsewhere, elsewhere.Error?.Code);
        Assert.Equal(LeveeErrors.HolderElsewhere, everyHolder.Error?.Code);
        Assert.Equal(LeveeErrors.HolderElsewhere, everyHolderUnscoped.Error?.Code);
        Assert.Equal(LeveeErrors.HolderElsewhere, unbound.Error?.Code);
        Assert.Equal("", unscoped.Value);
        Assert.Equal(new WorkScope(null, ReadOnly: true) { Unscoped = true }, Assert.Single(_store.Begun));
    }

    [Fact]
    public async Task An_operation_reaching_every_holder_holds_none_of_its_own()
    {
        var sent = await Build().SendAsync(new EveryHolderRead("acme"), new Member("ada", "acme"), Ct);

        Assert.Equal("", sent.Value);
        var begun = Assert.Single(_store.Begun);
        Assert.Equal(("acme", (string?)null, true), (begun.Key, begun.Holder, begun.EveryHolder));
    }

    [Fact]
    public async Task An_input_names_its_holder_for_the_platform_alone()
    {
        var dispatcher = Build();

        var platform = await dispatcher.SendAsync(new HeldFor("acme", "agent:2"), new SystemPrincipal("rotation"), Ct);
        var unheld = await dispatcher.SendAsync(new HeldFor("acme", null), new SystemPrincipal("rotation"), Ct);
        var member = await dispatcher.SendAsync(new HeldFor("acme", "agent:2"), new Member("ada", "acme", Admin: true), Ct);
        var agent = await dispatcher.SendAsync(new HeldFor("acme", "agent:2"), new Agent("agent-1", "acme", "agent:1"), Ct);
        var job = await dispatcher.SendAsync(new HeldFor("acme", "agent:2"), new JobPrincipal("rotation", System: true, Scope: null), Ct);

        Assert.Equal("agent:2", platform.Value);
        Assert.Equal("", unheld.Value);
        Assert.Equal(LeveeErrors.HolderElsewhere, member.Error?.Code);
        Assert.Equal(LeveeErrors.HolderElsewhere, agent.Error?.Code);
        // Its holder is admitted; what refuses it is the app's policy, which grants this job nothing.
        Assert.NotEqual(LeveeErrors.HolderElsewhere, job.Error?.Code);
        Assert.Equal(["agent:2", null], _store.Begun.Select(b => b.Holder));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task An_input_naming_no_holder_runs_as_its_caller_holds_whoever_sends_it(string? holder)
    {
        var dispatcher = Build();

        var member = await dispatcher.SendAsync(new HeldFor("acme", holder), new Member("ada", "acme", Admin: true), Ct);
        var agent = await dispatcher.SendAsync(new HeldFor("acme", holder), new Agent("agent-1", "acme", "agent:1"), Ct);
        var platform = await dispatcher.SendAsync(new HeldFor("acme", holder), new SystemPrincipal("rotation"), Ct);

        Assert.Equal("", member.Value);
        Assert.Equal("agent:1", agent.Value);
        Assert.Equal("", platform.Value);
    }

    [Fact]
    public async Task A_blank_holder_named_by_an_input_is_refused_as_invalid_by_the_platform_and_as_a_holder_by_anyone_else()
    {
        var dispatcher = Build();

        var platform = await dispatcher.SendAsync(new HeldFor("acme", "  "), new SystemPrincipal("rotation"), Ct);
        var member = await dispatcher.SendAsync(new HeldFor("acme", "  "), new Member("ada", "acme", Admin: true), Ct);

        Assert.Equal(LeveeErrors.InvalidInput, platform.Error?.Code);
        Assert.Equal(LeveeErrors.HolderElsewhere, member.Error?.Code);
    }

    [Fact]
    public async Task One_holder_and_every_holder_are_never_one_call()
    {
        var refused = await Build().SendAsync(new HeldEvery("acme", "agent:2"), new SystemPrincipal("rotation"), Ct);

        Assert.Equal(LeveeErrors.HolderElsewhere, refused.Error?.Code);
        Assert.Empty(_store.Begun);
    }

    [Fact]
    public async Task A_stream_ends_once_its_caller_holds_another_holder_or_holds_it_in_another_scope()
    {
        var dispatcher = Build();
        var agent = new Agent("agent-1", "acme", "agent:1");
        var opened = (await dispatcher.OpenFromClientAsync(Entry.Http, "probe.holder_ticks", JsonSerializer.SerializeToElement(new { }), agent, Ct)).Value;

        var held = await dispatcher.RecheckAsync(opened, agent with { }, Ct);
        var moved = await dispatcher.RecheckAsync(opened, agent with { Tenant = "globex" }, Ct);
        var another = await dispatcher.RecheckAsync(opened, agent with { Holder = "agent:2" }, Ct);
        var lost = await dispatcher.RecheckAsync(opened, new Key("agent-1", "acme"), Ct);

        Assert.Null(held);
        Assert.Equal(LeveeErrors.HolderElsewhere, moved?.Code);
        Assert.Equal(LeveeErrors.HolderElsewhere, another?.Code);
        Assert.Equal(LeveeErrors.HolderElsewhere, lost?.Code);
    }

    [Fact]
    public async Task An_observed_event_carries_the_holder_its_call_ran_as_never_its_credentials_alone()
    {
        var buffer = new ObservedBuffer("test", 100);
        var dispatcher = DispatcherTests.Services(_store, new Outcomes(), more: s => s.AddSingleton(new ObservedEvents([buffer], null)))
            .GetRequiredService<Dispatcher>();
        var agent = new Agent("agent-1", "acme", "agent:1");

        await dispatcher.SendAsync(new HolderRead("acme"), agent, Ct);
        await dispatcher.SendAsync(new HolderUnscoped(), agent, Ct);
        await dispatcher.SendAsync(new HolderRead(""), agent, Ct);
        await dispatcher.SendAsync(new HeldForCounted("acme", "agent:2"), new SystemPrincipal("rotation"), Ct);

        var observed = new List<ProductEvent>();
        while (buffer.Reader.TryRead(out var each))
        {
            observed.Add(each);
        }
        Assert.Equal([("probe.holder", "ok", "agent:1"), ("probe.holder_unscoped", "ok", null), ("probe.holder", "refused", null), ("probe.held_for_counted", "ok", "agent:2")],
            observed.Select(e => (e.Operation, e.Outcome, e.Holder)));
    }
}
