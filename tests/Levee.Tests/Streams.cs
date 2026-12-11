using System.Runtime.CompilerServices;
using Levee;

namespace Levee.Tests;

public sealed record Tick(int Number);

[Operation("probe.ticks", "member", Summary = "Counts.", Platform = true)]
public sealed record Ticks(int Count) : ISubscription<Tick>;

internal sealed class TicksHandler : ISubscriptionHandler<Ticks, Tick>
{
    public async IAsyncEnumerable<Tick> SubscribeAsync(Ticks subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        for (var i = 1; i <= subscription.Count; i++)
        {
            await Task.Yield();
            yield return new Tick(i);
        }
    }
}

[Operation("probe.maybe", "member", Platform = true)]
public sealed record Maybe(bool Some) : IOperation<EchoView?>;

internal sealed class MaybeHandler : IOperationHandler<Maybe, EchoView?>
{
    public Task<Result<EchoView?>> HandleAsync(Maybe operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<EchoView?>>(operation.Some ? new EchoView("yes") : null);
}

[Operation("probe.now", "member", Platform = true)]
public sealed record Now : IOperation<DateTimeOffset>;

internal sealed class NowHandler : IOperationHandler<Now, DateTimeOffset>
{
    public Task<Result<DateTimeOffset>> HandleAsync(Now operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<DateTimeOffset>>(context.Now);
}

/// <summary>A routed set: named adapters, one taken by name.</summary>
[Port(Many = true)]
public interface ILauncher
{
    string Name { get; }
}

[Adapter("docker")]
internal sealed class DockerLauncher : ILauncher
{
    public string Name => "docker";
}

[Adapter("ecs")]
internal sealed class EcsLauncher : ILauncher
{
    public string Name => "ecs";
}

/// <summary>Two facets of one adapter.</summary>
[Port]
public interface IListening
{
    Guid Id { get; }
}

[Port]
public interface ITyping
{
    Guid Id { get; }
}

[Adapter(Lifetime = AdapterLifetime.Singleton)]
internal sealed class Chat : IListening, ITyping
{
    public Guid Id { get; } = Guid.NewGuid();
}

[Operation("probe.forever", "member", Platform = true)]
public sealed record Forever : ISubscription<Tick>;

internal sealed class ForeverHandler : ISubscriptionHandler<Forever, Tick>
{
    public async IAsyncEnumerable<Tick> SubscribeAsync(Forever subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        yield return new Tick(1);
        await Task.Delay(Timeout.Infinite, ct);
    }
}

[Operation("probe.firehose", "member", Platform = true)]
public sealed record Firehose : ISubscription<Tick>;

internal sealed class FirehoseHandler : ISubscriptionHandler<Firehose, Tick>
{
    public async IAsyncEnumerable<Tick> SubscribeAsync(Firehose subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        for (var i = 0; ; i++)
        {
            ct.ThrowIfCancellationRequested();
            // Large and fast: the channel is never empty while the client reads.
            yield return new Tick(i);
            if (i % 1000 == 0)
            {
                await Task.Yield();
            }
        }
    }
}

/// <summary>Sends one tick, then ends on its own once its key is told to.</summary>
[Operation("probe.until_told", "member", Platform = true)]
public sealed record UntilTold(string Key) : ISubscription<Tick>;

internal sealed class UntilToldHandler : ISubscriptionHandler<UntilTold, Tick>
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource> Told = new();

    public static void Tell(string key) => Of(key).TrySetResult();

    private static TaskCompletionSource Of(string key) => Told.GetOrAdd(key, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

    public async IAsyncEnumerable<Tick> SubscribeAsync(UntilTold subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        yield return new Tick(1);
        await Of(subscription.Key).Task.WaitAsync(ct);
    }
}

[Operation("probe.quiet", "member", Platform = true)]
public sealed record Quiet : ISubscription<Tick>;

internal sealed class QuietHandler : ISubscriptionHandler<Quiet, Tick>
{
    public async IAsyncEnumerable<Tick> SubscribeAsync(Quiet subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        yield break;
    }
}

/// <summary>Streams until its reader stops, and says when it did.</summary>
[Operation("probe.watched", "member", Platform = true)]
public sealed record Watched : ISubscription<Tick>;

internal sealed class WatchedHandler : ISubscriptionHandler<Watched, Tick>
{
    public static readonly TaskCompletionSource Stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async IAsyncEnumerable<Tick> SubscribeAsync(Watched subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        try
        {
            for (var i = 1; ; i++)
            {
                yield return new Tick(i);
                await Task.Delay(10, ct);
            }
        }
        finally
        {
            Stopped.TrySetResult();
        }
    }
}
