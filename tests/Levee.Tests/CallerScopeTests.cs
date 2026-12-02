using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

[Operation("probe.mine", "member", CallerScoped = true)]
public sealed record Mine : IOperation<string>;

internal sealed class MineHandler : IOperationHandler<Mine, string>
{
    public Task<Result<string>> HandleAsync(Mine operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(context.Scope.Key ?? "");
}

[Operation("probe.mine_stream", "member", CallerScoped = true)]
public sealed record WatchMine : ISubscription<Tick>;

internal sealed class WatchMineHandler : ISubscriptionHandler<WatchMine, Tick>
{
    public async IAsyncEnumerable<Tick> SubscribeAsync(WatchMine subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        yield return new Tick(1);
        await Task.Delay(Timeout.Infinite, ct);
    }
}

public sealed class CallerScopeTests
{
    private readonly Store _store = new();

    [Fact]
    public async Task A_caller_scoped_operation_runs_in_its_callers_scope()
    {
        var dispatcher = DispatcherTests.Services(_store, new Outcomes()).GetRequiredService<Dispatcher>();

        var mine = await dispatcher.SendAsync(new Mine(), new Key("key_1", "acme"), CancellationToken.None);
        var unscoped = await dispatcher.SendAsync(new Mine(), new SystemPrincipal("cron"), CancellationToken.None);
        var anonymous = await dispatcher.SendAsync(new Mine(), new AnonymousPrincipal(), CancellationToken.None);

        Assert.Equal("acme", mine.Value);
        Assert.Equal(new WorkScope("acme", ReadOnly: true), Assert.Single(_store.Begun));
        Assert.Equal((ErrorKind.Forbidden, LeveeErrors.CallerUnscoped), (unscoped.Error!.Kind, unscoped.Error.Code));
        Assert.Equal((ErrorKind.Unauthenticated, LeveeErrors.Unauthenticated), (anonymous.Error!.Kind, anonymous.Error.Code));
    }

    [Fact]
    public async Task An_anonymous_caller_never_runs_across_every_scope()
    {
        var dispatcher = DispatcherTests.Services(_store, new Outcomes()).GetRequiredService<Dispatcher>();

        var everyone = await dispatcher.SendAsync(new Crash(), new AnonymousPrincipal(), CancellationToken.None);

        Assert.Equal(ErrorKind.Unauthenticated, everyone.Error!.Kind);
        Assert.Empty(_store.Begun);
    }

    [Fact]
    public void A_job_runs_in_the_scope_its_caller_carried() =>
        Assert.Equal("acme", ((IScopedPrincipal)new JobPrincipal("key_1", System: false, Scope: "acme")).ScopeKey);
}
