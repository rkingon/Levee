using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>
/// Answers which operation is current while its handler runs, and whether it's the context the handler was handed; or leaves
/// a task behind that reads it again once the handler has ended; or asks, as an enqueue does, whether it may send another.
/// </summary>
[Operation("probe.ambient", "member", Platform = true)]
public sealed record Ambient(bool Nested, bool Linger, bool Authorize) : IOperation<string>;

internal sealed class AmbientHandler(Dispatcher dispatcher) : IOperationHandler<Ambient, string>
{
    public async Task<Result<string>> HandleAsync(Ambient operation, OperationContext context, CancellationToken ct)
    {
        var mine = $"{AmbientOperation.Current?.Descriptor.Name}:{ReferenceEquals(AmbientOperation.Current, context)}";
        if (operation.Linger)
        {
            AmbientOperationTests.Lingered = Task.Run(async () =>
            {
                await AmbientOperationTests.HandlerEnded.Task;
                return AmbientOperation.Current;
            }, CancellationToken.None);
        }
        if (operation.Authorize)
        {
            await dispatcher.AuthorizeScopeAsync(new Ambient(Nested: false, Linger: false, Authorize: false), context.Principal, ct);
        }
        if (!operation.Nested)
        {
            return mine;
        }
        var inner = await dispatcher.SendAsync(new Ambient(Nested: false, Linger: false, Authorize: false), context.Principal, ct);
        return $"{mine}/{inner.Value}/{ReferenceEquals(AmbientOperation.Current, context)}";
    }
}

/// <summary>Says, item by item, which operation is current as its handler makes each one, and whether it's the context it was handed.</summary>
[Operation("probe.ambient_items", "member", Platform = true)]
public sealed record AmbientItems(int Count) : ISubscription<string>;

internal sealed class AmbientItemsHandler : ISubscriptionHandler<AmbientItems, string>
{
    public async IAsyncEnumerable<string> SubscribeAsync(AmbientItems subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        for (var i = 0; i < subscription.Count; i++)
        {
            await Task.Yield();
            yield return $"{AmbientOperation.Current?.Descriptor.Name}:{ReferenceEquals(AmbientOperation.Current, context)}";
        }
    }
}

internal sealed class Seen
{
    public List<ICallContext?> Current { get; } = [];
}

internal sealed class SeesAmbient(Seen seen) : IAdmission
{
    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        seen.Current.Add(AmbientOperation.Current);
        return Task.FromResult<Error?>(null);
    }
}

internal sealed class SeesAmbientAccess(Seen seen) : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct)
    {
        seen.Current.Add(AmbientOperation.Current);
        return ValueTask.FromResult<Error?>(null);
    }
}

public sealed class AmbientOperationTests
{
    private static readonly Member Ada = new("ada", "acme", Admin: true);

    internal static TaskCompletionSource HandlerEnded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal static Task<ICallContext?>? Lingered { get; set; }

    private static Dispatcher Dispatcher(Action<IServiceCollection>? more = null) =>
        DispatcherTests.Services(new Store(), new Outcomes(), more: more).GetRequiredService<Dispatcher>();

    [Fact]
    public async Task The_operation_is_current_around_its_handler_alone()
    {
        var said = await Dispatcher().SendAsync(new Ambient(Nested: false, Linger: false, Authorize: false), Ada, CancellationToken.None);

        Assert.Equal("probe.ambient:True", said.Value);
        Assert.Null(AmbientOperation.Current);
    }

    [Fact]
    public async Task An_operation_sent_from_a_handler_is_current_inside_it_and_its_sender_again_after()
    {
        var said = await Dispatcher().SendAsync(new Ambient(Nested: true, Linger: false, Authorize: false), Ada, CancellationToken.None);

        Assert.Equal("probe.ambient:True/probe.ambient:True/True", said.Value);
        Assert.Null(AmbientOperation.Current);
    }

    [Fact]
    public async Task An_admission_of_an_operation_sent_from_a_handler_runs_as_no_operation()
    {
        var seen = new Seen();
        var dispatcher = Dispatcher(s => s.AddSingleton(seen).AddScoped<IAdmission, SeesAmbient>());

        var said = await dispatcher.SendAsync(new Ambient(Nested: true, Linger: false, Authorize: false), Ada, CancellationToken.None);

        // The outer one's admission, then the inner one's: neither is a handler, so neither is the sender's operation.
        Assert.Equal("probe.ambient:True/probe.ambient:True/True", said.Value);
        Assert.Equal([null, null], seen.Current);
    }

    [Fact]
    public async Task An_access_policy_a_handler_asks_as_it_enqueues_runs_as_no_operation()
    {
        var seen = new Seen();
        var dispatcher = Dispatcher(s => s.AddSingleton(seen).AddSingleton<IAccessPolicy, SeesAmbientAccess>());

        var said = await dispatcher.SendAsync(new Ambient(Nested: false, Linger: false, Authorize: true), Ada, CancellationToken.None);

        // The send's own policy, then the one the handler asked, as a job's enqueue does: neither is the handler.
        Assert.Equal("probe.ambient:True", said.Value);
        Assert.Equal([null, null], seen.Current);
    }

    [Fact]
    public async Task A_subscription_is_current_as_its_handler_makes_each_item_and_not_between_them()
    {
        var opened = await Dispatcher().SubscribeAsync(new AmbientItems(2), Ada, CancellationToken.None);
        var said = new List<string>();
        var between = new List<ICallContext?>();

        await foreach (var item in opened.Value)
        {
            said.Add(item);
            between.Add(AmbientOperation.Current);
        }

        Assert.Equal(["probe.ambient_items:True", "probe.ambient_items:True"], said);
        Assert.Equal([null, null], between);
    }

    [Fact]
    public async Task A_task_the_handler_left_running_sees_no_operation_once_the_handler_ended()
    {
        await Dispatcher().SendAsync(new Ambient(Nested: false, Linger: true, Authorize: false), Ada, CancellationToken.None);
        HandlerEnded.SetResult();

        Assert.Null(await Lingered!);
    }
}
