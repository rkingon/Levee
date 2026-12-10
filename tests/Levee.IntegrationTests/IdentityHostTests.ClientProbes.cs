namespace Levee.IntegrationTests;

/// <summary>A client registered in a scope, let in only once its hand-over write records its secret delivered.</summary>
[Operation("identity.clients_issue_for_hand_over", "keys", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record IssueHeldProbeClient(Guid Id, string Scope, IReadOnlyList<string> Access) : IOperation<IssuedProbeClient>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class IssueHeldProbeClientHandler(IRegisteredClients clients) : IOperationHandler<IssueHeldProbeClient, IssuedProbeClient>
{
    public async Task<Result<IssuedProbeClient>> HandleAsync(IssueHeldProbeClient operation, OperationContext context, CancellationToken ct)
    {
        var issued = await clients.IssueForHandOverAsync(operation.Id, operation.Access, ct);
        return issued.IsSuccess ? new IssuedProbeClient(issued.Value.Id, issued.Value.ClientId, issued.Value.Secret) : issued.Error;
    }
}

[Operation("identity.clients_hand_over", "keys", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record HandOverProbeClient(Guid Id, string Scope) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class HandOverProbeClientHandler(IRegisteredClients clients) : IOperationHandler<HandOverProbeClient, bool>
{
    public async Task<Result<bool>> HandleAsync(HandOverProbeClient operation, OperationContext context, CancellationToken ct) =>
        await clients.HandOverAsync(operation.Id, ct);
}

/// <summary>An organization's own server's client, registered by its member at its level.</summary>
[Operation("identity.org_clients_issue", "member.read", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record IssueOrgProbeClient(Guid Id, string Organization, IReadOnlyList<string> Access) : IOperation<IssuedProbeClient>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class IssueOrgProbeClientHandler(IRegisteredClients clients) : IOperationHandler<IssueOrgProbeClient, IssuedProbeClient>
{
    public async Task<Result<IssuedProbeClient>> HandleAsync(IssueOrgProbeClient operation, OperationContext context, CancellationToken ct)
    {
        var issued = await clients.IssueAsync(operation.Id, operation.Access, ct);
        return issued.IsSuccess ? new IssuedProbeClient(issued.Value.Id, issued.Value.ClientId, issued.Value.Secret) : issued.Error;
    }
}

[Operation("identity.org_clients_revoke", "member.read", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeOrgProbeClient(Guid Id, string Organization) : IOperation<bool>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class RevokeOrgProbeClientHandler(IRegisteredClients clients) : IOperationHandler<RevokeOrgProbeClient, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeOrgProbeClient operation, OperationContext context, CancellationToken ct) =>
        await clients.RevokeAsync(operation.Id, ct);
}

[Operation("identity.org_clients_list", "member.read", Level = ScopeLevel.Parent)]
public sealed record ListOrgProbeClients(string Organization) : IOperation<IReadOnlyList<string>>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class ListOrgProbeClientsHandler(IRegisteredClients clients) : IOperationHandler<ListOrgProbeClients, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(ListOrgProbeClients operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<string>>.Success([.. (await clients.ListAsync(ct)).Select(c => $"{c.ClientId}:{c.State}")]);
}

/// <summary>Whether an organization's client is issued a token: one organization is suspended.</summary>
[Operation("sign_in.admit_org_client", "sign-in", Internal = true, Level = ScopeLevel.Parent)]
public sealed record AdmitOrgClient(string Organization) : IOperation<bool>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class AdmitOrgClientHandler : IOperationHandler<AdmitOrgClient, bool>
{
    public Task<Result<bool>> HandleAsync(AdmitOrgClient operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<bool>>(context.Scope.Parent == operation.Organization && operation.Organization != "suspended-org");
}
