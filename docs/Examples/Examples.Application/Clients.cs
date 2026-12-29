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

// begin-snippet: registered-clients-hand-over
internal sealed class RegisterVaultedClientHandler(IRegisteredClients clients) : IOperationHandler<RegisterVaultedClient, RegisteredClientView>
{
    // Its secret answered once, as any client's; its token requests refused until the hand-over below.
    public async Task<Result<RegisteredClientView>> HandleAsync(RegisterVaultedClient operation, OperationContext context, CancellationToken ct)
    {
        var issued = await clients.IssueForHandOverAsync(operation.Id, ["member"], ct);
        return issued.IsSuccess ? new RegisteredClientView(issued.Value.ClientId, issued.Value.Secret) : issued.Error;
    }
}

internal sealed class HandOverClientHandler(IRegisteredClients clients) : IOperationHandler<HandOverClient, bool>
{
    public async Task<Result<bool>> HandleAsync(HandOverClient operation, OperationContext context, CancellationToken ct) =>
        await clients.HandOverAsync(operation.Id, ct);
}
// end-snippet

// begin-snippet: registered-clients-change-access
internal sealed class ChangeClientAccessHandler(IRegisteredClients clients) : IOperationHandler<ChangeClientAccess, bool>
{
    // A word added is held to what the caller may do; one removed stops the client's tokens at once.
    public Task<Result<bool>> HandleAsync(ChangeClientAccess operation, OperationContext context, CancellationToken ct) =>
        clients.ChangeAccessAsync(operation.Id, operation.Add, operation.Remove, ct);
}
// end-snippet

// begin-snippet: organization-client-handler
internal sealed class RegisterOrganizationClientHandler(IRegisteredClients clients) : IOperationHandler<RegisterOrganizationClient, RegisteredClientView>
{
    // Bound to the organization the write runs at, limited to what its owner's role there grants.
    public async Task<Result<RegisteredClientView>> HandleAsync(RegisterOrganizationClient operation, OperationContext context, CancellationToken ct)
    {
        var issued = await clients.IssueAsync(operation.Id, ["member"], ct);
        return issued.IsSuccess ? new RegisteredClientView(issued.Value.ClientId, issued.Value.Secret) : issued.Error;
    }
}

internal sealed class AdmitOrganizationClientHandler(ITenantStanding standing) : IOperationHandler<AdmitOrganizationClient, bool>
{
    // Read at the organization's level, so the standing is that organization's alone.
    public async Task<Result<bool>> HandleAsync(AdmitOrganizationClient operation, OperationContext context, CancellationToken ct) =>
        !await standing.SuspendedAsync(ct);
}
// end-snippet
