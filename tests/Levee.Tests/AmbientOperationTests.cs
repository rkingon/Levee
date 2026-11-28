using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>Answers which operation is current while its handler runs, and whether it's the context the handler was handed.</summary>
[Operation("probe.ambient", "member", Platform = true)]
public sealed record Ambient(bool Nested) : IOperation<string>;

internal sealed class AmbientHandler(Dispatcher dispatcher) : IOperationHandler<Ambient, string>
{
    public async Task<Result<string>> HandleAsync(Ambient operation, OperationContext context, CancellationToken ct)
    {
        var mine = $"{AmbientOperation.Current?.Descriptor.Name}:{ReferenceEquals(AmbientOperation.Current, context)}";
        if (!operation.Nested)
        {
            return mine;
        }
        var inner = await dispatcher.SendAsync(new Ambient(Nested: false), context.Principal, ct);
        return $"{mine}/{inner.Value}/{ReferenceEquals(AmbientOperation.Current, context)}";
    }
}

public sealed class AmbientOperationTests
{
    private static readonly Member Ada = new("ada", "acme", Admin: true);

    [Fact]
    public async Task The_operation_is_current_around_its_handler_alone()
    {
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes()).GetRequiredService<Dispatcher>();

        var said = await dispatcher.SendAsync(new Ambient(Nested: false), Ada, CancellationToken.None);

        Assert.Equal("probe.ambient:True", said.Value);
        Assert.Null(AmbientOperation.Current);
    }

    [Fact]
    public async Task An_operation_sent_from_a_handler_is_current_inside_it_and_its_sender_again_after()
    {
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes()).GetRequiredService<Dispatcher>();

        var said = await dispatcher.SendAsync(new Ambient(Nested: true), Ada, CancellationToken.None);

        Assert.Equal("probe.ambient:True/probe.ambient:True/True", said.Value);
        Assert.Null(AmbientOperation.Current);
    }
}
