using Examples.Contracts;
using Levee;

namespace Examples.Application;

/// <summary>An organization's keywords, each naming the project a text that starts with it goes to.</summary>
[Port]
public interface IKeywordRoutes
{
    Task<string?> ProjectForAsync(string line, string keyword, CancellationToken ct);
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

// begin-snippet: parent-handed-write-handler
internal sealed class ReceiveTextHandler(IPartitionClaims claims, IInbox inbox) : IOperationHandler<ReceiveText, TextReceived>
{
    public async Task<Result<TextReceived>> HandleAsync(ReceiveText operation, OperationContext context, CancellationToken ct)
    {
        // Once per delivery across the organization: a redelivery is answered, and written nowhere.
        if (!(await claims.ClaimAsync(ClaimKind.Dedup, $"event:{operation.Connection}:{operation.EventId}", ct)).Acquired)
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
        await inbox.AddAsync(context.NewId(), operation.Project, operation.Connection, operation.EventId, operation.Line, operation.Phone, operation.Body, ct);
        return new TextReceived(Duplicate: false);
    }
}
// end-snippet
