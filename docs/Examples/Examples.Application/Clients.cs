using Examples.Contracts;
using Levee;

namespace Examples.Application;

/// <summary>Whether the tenant the operation runs in is suspended, as the app's own table says.</summary>
[Port]
public interface ITenantStanding
{
    Task<bool> SuspendedAsync(CancellationToken ct);
}

// begin-snippet: registered-clients-handler
internal sealed class RegisterClientHandler(IRegisteredClients clients) : IOperationHandler<RegisterClient, RegisteredClientView>
{
    // Bound to the scope key the write runs in, limited to what its caller may do, its secret answered once and kept as a hash.
    public async Task<Result<RegisteredClientView>> HandleAsync(RegisterClient operation, OperationContext context, CancellationToken ct)
    {
        var issued = await clients.IssueAsync(operation.Id, ["member"], ct);
        return issued.IsSuccess ? new RegisteredClientView(issued.Value.ClientId, issued.Value.Secret) : issued.Error;
    }
}

internal sealed class RevokeClientHandler(IRegisteredClients clients) : IOperationHandler<RevokeClient, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeClient operation, OperationContext context, CancellationToken ct) =>
        await clients.RevokeAsync(operation.Id, ct);
}

internal sealed class ListClientsHandler(IRegisteredClients clients) : IOperationHandler<ListClients, IReadOnlyList<ClientView>>
{
    public async Task<Result<IReadOnlyList<ClientView>>> HandleAsync(ListClients operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<ClientView>>.Success([.. (await clients.ListAsync(ct))
            .Select(c => new ClientView(c.Id, c.ClientId, c.State == RegisteredClientState.Pending, c.RevokedAt))]);
}
// end-snippet

// begin-snippet: client-admission-handler
internal sealed class AdmitClientHandler(ITenantStanding standing) : IOperationHandler<AdmitClient, bool>
{
    // Read in the client's own scope, so the standing is the tenant's alone; a tenant's test mode isn't served in production.
    public async Task<Result<bool>> HandleAsync(AdmitClient operation, OperationContext context, CancellationToken ct) =>
        !context.Scope.Key!.EndsWith(":test", StringComparison.Ordinal) && !await standing.SuspendedAsync(ct);
}
// end-snippet
