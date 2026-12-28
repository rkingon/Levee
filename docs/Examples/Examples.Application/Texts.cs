using Examples.Contracts;
using Levee;

namespace Examples.Application;

/// <summary>An organization's keywords, each naming the project a text that starts with it goes to.</summary>
[Port]
public interface IKeywordRoutes
{
    Task<string?> ProjectForAsync(string line, string keyword, CancellationToken ct);
}

/// <summary>The numbers an organization holds, each assigned to one of its lines.</summary>
[Port]
public interface INumbers
{
    Task<bool> HoldsAsync(string number, CancellationToken ct);
}

/// <summary>A project's inbound texts: the vendor's event as it came, and the message it carries.</summary>
[Port]
public interface IInbox
{
    Task AddAsync(Guid id, string project, string connection, string eventId, string line, string phone, string body, CancellationToken ct);
}

// begin-snippet: parent-level-read-handler
internal sealed class RouteTextHandler(IPartitionClaims claims, IKeywordRoutes keywords) : IOperationHandler<RouteText, TextRoute>
{
    // The conversation's project, where it began; a new one by the organization's keyword.
    public async Task<Result<TextRoute>> HandleAsync(RouteText operation, OperationContext context, CancellationToken ct) =>
        new TextRoute(await claims.FindAsync($"conversation:{operation.Line}:{operation.Phone}", ct)
            ?? await keywords.ProjectForAsync(operation.Line, operation.Keyword, ct));
}
// end-snippet

internal sealed class HoldsNumberHandler(INumbers numbers) : IOperationHandler<HoldsNumber, bool>
{
    public async Task<Result<bool>> HandleAsync(HoldsNumber operation, OperationContext context, CancellationToken ct) => await numbers.HoldsAsync(operation.Number, ct);
}

// begin-snippet: parent-handed-write-handler
internal sealed class ReceiveTextHandler(IPartitionClaims claims, IInbox inbox) : IOperationHandler<ReceiveText, TextReceived>
{
    public async Task<Result<TextReceived>> HandleAsync(ReceiveText operation, OperationContext context, CancellationToken ct)
    {
        // The line is the caller's, never an input's: the database holds the write to the organization, but a foreign key
        // finds any organization's line.
        var line = context.PrincipalAs<ConnectionUnderParent>().Connection;
        // Once per delivery across the organization: a redelivery is answered, and written nowhere.
        if (!(await claims.ClaimAsync(ClaimKind.Dedup, $"event:{line}:{operation.EventId}", ct)).Acquired)
        {
            return new TextReceived(Duplicate: true);
        }
        // The conversation stays where it began: begun in another project since the route was read, this write fails, its
        // claims rolled back with it, and the route sends it there.
        var route = await claims.ClaimAsync(ClaimKind.Route, $"conversation:{operation.Line}:{operation.Phone}", ct);
        if (route.Partition != context.Scope.Partition)
        {
            return Error.Conflict("routing.elsewhere", "The conversation began in another project.")
                with { Fields = new Dictionary<string, IReadOnlyList<string>> { ["project"] = [route.Partition] } };
        }
        await inbox.AddAsync(context.NewId(), operation.Project, $"{line}", operation.EventId, operation.Line, operation.Phone, operation.Body, ct);
        return new TextReceived(Duplicate: false);
    }
}
// end-snippet

// begin-snippet: inbound-replay
internal sealed class ListTextDeliveriesHandler(IInboundDeliveries deliveries) : IOperationHandler<ListTextDeliveries, IReadOnlyList<TextDelivery>>
{
    // Never a payload: what was received, and how each ended.
    public async Task<Result<IReadOnlyList<TextDelivery>>> HandleAsync(ListTextDeliveries operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<TextDelivery>>.Success([.. (await deliveries.ListAsync("texts", operation.Since, 200, ct))
            .Select(d => new TextDelivery(d.Id, d.EventId, d.State.ToString(), d.Code, d.Replayable))]);
}

internal sealed class ReplayTextHandler(IInboundDeliveries deliveries) : IOperationHandler<ReplayText, Unit>
{
    // Processed again where it was: what its writes committed is answered, not written twice.
    public async Task<Result<Unit>> HandleAsync(ReplayText operation, OperationContext context, CancellationToken ct) =>
        await deliveries.ReplayAsync(operation.Delivery, ct) switch
        {
            InboundReplay.Replayed or InboundReplay.Unfinished => Unit.Value,
            var other => Error.Conflict("texts.not_replayable", $"The text can't be processed again: {other}."),
        };
}
// end-snippet
