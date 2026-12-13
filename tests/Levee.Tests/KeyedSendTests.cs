using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>
/// A write sent keyed in one partition (<see cref="Dispatcher.SendKeyedAsync"/>, a guest's promotion) runs there alone: an
/// operation that names another once it's read back from its wire is refused before its handler.
/// </summary>
public sealed class KeyedSendTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Member Root = new("root", null, Admin: true);

    [Fact]
    public async Task A_keyed_send_whose_operation_names_another_partition_once_read_back_is_refused_before_its_handler()
    {
        var store = new Store();
        var dispatcher = DispatcherTests.Services(store, new Outcomes()).GetRequiredService<Dispatcher>();
        var (wandering, steady) = (new Wandering(Guid.NewGuid().ToString("N"), Steady: false), new Wandering(Guid.NewGuid().ToString("N"), Steady: true));
        WanderingHandler.Made.Add(wandering, new());

        var (refused, nothing) = await dispatcher.SendKeyedAsync(wandering, Root, "wander-1", "acme", Ct);
        var (sent, _) = await dispatcher.SendKeyedAsync(steady, Root, "wander-2", "acme", Ct);

        Assert.Equal((ErrorKind.Forbidden, LeveeErrors.ScopeViolation), (refused.Error!.Kind, refused.Error.Code));
        Assert.True(nothing);
        Assert.False(WanderingHandler.Ran.ContainsKey(wandering.Tag));
        Assert.True(sent.IsSuccess);
        Assert.True(WanderingHandler.Ran.ContainsKey(steady.Tag));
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
