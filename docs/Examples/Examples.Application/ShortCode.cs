using Examples.Contracts;
using Levee;

namespace Examples.Application;

internal sealed class RouteShortCodeTextHandler(IKeywordRoutes keywords) : IOperationHandler<RouteShortCodeText, ShortCodeRoute>
{
    public async Task<Result<ShortCodeRoute>> HandleAsync(RouteShortCodeText operation, OperationContext context, CancellationToken ct) =>
        new ShortCodeRoute(await keywords.ProjectForAsync("short-code", operation.Keyword, ct));
}

internal sealed class ReceiveShortCodeTextHandler(IInbox inbox) : IOperationHandler<ReceiveShortCodeText, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ReceiveShortCodeText operation, OperationContext context, CancellationToken ct)
    {
        await inbox.AddAsync(context.NewId(), context.Scope.Partition!, operation.Connection, operation.EventId, "short-code", operation.Phone, operation.Body, ct);
        return Unit.Value;
    }
}
