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

/// <summary>What the pinned organization is called, and the projects under it.</summary>
[Port]
public interface IOrganizationDirectory
{
    /// <summary>Its profile's name, or null where it has none.</summary>
    Task<string?> NameAsync(CancellationToken ct);

    /// <summary>The projects mapped under it now, by key.</summary>
    Task<IReadOnlyList<string>> ProjectsAsync(CancellationToken ct);
}

internal sealed class NameOrganizationHandler(IOrganizationDirectory organizations) : IOperationHandler<NameOrganization, string>
{
    // Blank where it has no profile: the consent page says "An organization you belong to", never its key.
    public async Task<Result<string>> HandleAsync(NameOrganization operation, OperationContext context, CancellationToken ct) =>
        await organizations.NameAsync(ct) ?? "";
}

internal sealed class OrganizationProjectsHandler(IOrganizationDirectory organizations) : IOperationHandler<OrganizationProjects, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(OrganizationProjects operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<string>>.Success(await organizations.ProjectsAsync(ct));
}

// begin-snippet: consents-handlers
internal sealed class MyConnectedAppsHandler(IConsents consents) : IOperationHandler<MyConnectedApps, IReadOnlyList<ConnectedAppView>>
{
    public async Task<Result<IReadOnlyList<ConnectedAppView>>> HandleAsync(MyConnectedApps operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<ConnectedAppView>>.Success([.. (await consents.MineAsync(ct))
            .Select(c => new ConnectedAppView(c.Id, c.Client, c.ClientName, c.Scope, c.Access, c.GrantedAt, c.Parent))]);
}

internal sealed class RevokeConnectedAppHandler(IConsents consents) : IOperationHandler<RevokeConnectedApp, bool>
{
    // The identity store's: revoked at once, its tokens with it, whether or not this write commits; repeated, it's false.
    public async Task<Result<bool>> HandleAsync(RevokeConnectedApp operation, OperationContext context, CancellationToken ct) =>
        await consents.RevokeAsync(operation.Id, ct);
}
// end-snippet
