using Examples.Contracts;
using Levee;

namespace Examples.Application;

/// <summary>What the scope's tenant is called.</summary>
[Port]
public interface ITenantNames
{
    /// <summary>Its first team's name, or null where it has none yet.</summary>
    Task<string?> NameAsync(CancellationToken ct);
}

internal sealed class NameTenantHandler(ITenantNames tenants) : IOperationHandler<NameTenant, string>
{
    // Blank where the tenant has no team yet: the consent page shows its key instead.
    public async Task<Result<string>> HandleAsync(NameTenant operation, OperationContext context, CancellationToken ct) =>
        await tenants.NameAsync(ct) ?? "";
}

// begin-snippet: consents-handlers
internal sealed class MyConnectedAppsHandler(IConsents consents) : IOperationHandler<MyConnectedApps, IReadOnlyList<ConnectedAppView>>
{
    public async Task<Result<IReadOnlyList<ConnectedAppView>>> HandleAsync(MyConnectedApps operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<ConnectedAppView>>.Success([.. (await consents.MineAsync(ct))
            .Select(c => new ConnectedAppView(c.Id, c.Client, c.ClientName, c.Scope, c.Access, c.GrantedAt))]);
}

internal sealed class RevokeConnectedAppHandler(IConsents consents) : IOperationHandler<RevokeConnectedApp, bool>
{
    // The identity store's: revoked at once, its tokens with it, whether or not this write commits; repeated, it's false.
    public async Task<Result<bool>> HandleAsync(RevokeConnectedApp operation, OperationContext context, CancellationToken ct) =>
        await consents.RevokeAsync(operation.Id, ct);
}
// end-snippet
