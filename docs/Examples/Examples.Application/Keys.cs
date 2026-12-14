using Examples.Contracts;
using Levee;

namespace Examples.Application;

// begin-snippet: api-keys-handler
internal sealed class IssueKeyHandler(IApiKeys keys) : IOperationHandler<IssueKey, IssuedKey>
{
    // Bound to the scope key the write runs in, limited to what its caller may do, answered once and kept as a hash.
    public async Task<Result<IssuedKey>> HandleAsync(IssueKey operation, OperationContext context, CancellationToken ct)
    {
        var issued = await keys.IssueAsync(operation.Id, ["member"], expiresAt: null, ct);
        return issued.IsSuccess ? new IssuedKey(issued.Value.Id, issued.Value.Key) : issued.Error;
    }
}

internal sealed class RevokeKeyHandler(IApiKeys keys) : IOperationHandler<RevokeKey, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeKey operation, OperationContext context, CancellationToken ct) =>
        await keys.RevokeAsync(operation.Id, ct);
}

internal sealed class ListKeysHandler(IApiKeys keys) : IOperationHandler<ListKeys, IReadOnlyList<KeyView>>
{
    public async Task<Result<IReadOnlyList<KeyView>>> HandleAsync(ListKeys operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<KeyView>>.Success([.. (await keys.ListAsync(ct)).Select(k => new KeyView(k.Id, k.Prefix, k.Access, k.LastUsedAt, k.RevokedAt))]);
}
// end-snippet

// begin-snippet: resource-keys-handler
internal sealed class IssueAgentKeyHandler(IApiKeys keys) : IOperationHandler<IssueAgentKey, IssuedKey>
{
    // Issued for the agent, a holder in the tenant: its caller holds it, so it reaches the agent's rows and credentials alone, and
    // what it writes takes the agent from context.Scope.Holder, never its input.
    public async Task<Result<IssuedKey>> HandleAsync(IssueAgentKey operation, OperationContext context, CancellationToken ct)
    {
        var issued = await keys.IssueForAsync(operation.Id, $"agent:{operation.Agent}", ["member"], expiresAt: null, ct);
        return issued.IsSuccess ? new IssuedKey(issued.Value.Id, issued.Value.Key) : issued.Error;
    }
}
// end-snippet
