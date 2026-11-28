using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>
/// Answers which operation is current while its handler runs, and whether it's the context the handler was handed; or leaves
/// a task behind that reads it again once the handler has ended.
/// </summary>
[Operation("probe.ambient", "member", Platform = true)]
public sealed record Ambient(bool Nested, bool Linger) : IOperation<string>;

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
        if (!operation.Nested)
        {
            return mine;
        }
        var inner = await dispatcher.SendAsync(new Ambient(Nested: false, Linger: false), context.Principal, ct);
        return $"{mine}/{inner.Value}/{ReferenceEquals(AmbientOperation.Current, context)}";
    }
}

public sealed class AmbientOperationTests
{
    private static readonly Member Ada = new("ada", "acme", Admin: true);

    internal static TaskCompletionSource HandlerEnded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal static Task<OperationContext?>? Lingered { get; set; }

    private static Dispatcher Dispatcher() => DispatcherTests.Services(new Store(), new Outcomes()).GetRequiredService<Dispatcher>();

    [Fact]
    public async Task The_operation_is_current_around_its_handler_alone()
    {
        var said = await Dispatcher().SendAsync(new Ambient(Nested: false, Linger: false), Ada, CancellationToken.None);

        Assert.Equal("probe.ambient:True", said.Value);
        Assert.Null(AmbientOperation.Current);
    }

    [Fact]
    public async Task An_operation_sent_from_a_handler_is_current_inside_it_and_its_sender_again_after()
    {
        var said = await Dispatcher().SendAsync(new Ambient(Nested: true, Linger: false), Ada, CancellationToken.None);

        Assert.Equal("probe.ambient:True/probe.ambient:True/True", said.Value);
        Assert.Null(AmbientOperation.Current);
    }

    [Fact]
    public async Task A_task_the_handler_left_running_sees_no_operation_once_the_handler_ended()
    {
        await Dispatcher().SendAsync(new Ambient(Nested: false, Linger: true), Ada, CancellationToken.None);
        HandlerEnded.SetResult();

        Assert.Null(await Lingered!);
    }
}
