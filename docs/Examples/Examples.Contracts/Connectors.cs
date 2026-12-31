using Levee;

namespace Examples.Contracts;

// begin-snippet: partition-name-contract
// What a tenant is called where its member picks one (the consent page, Connected apps): sent by sign-in as the system, in
// the tenant it names, for each tenant the member belongs to.
[Operation("tenants.name", "sign-in", Summary = "What a tenant is called: its first team's name, as its founder named it.", Internal = true)]
public sealed record NameTenant(string Tenant) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

// begin-snippet: organization-name-contract
// What an organization is called where its member picks it as a whole (the consent page, Connected apps): sent by sign-in at the
// organization's level, held to that one organization and this one read, for each organization the member belongs to.
[Operation("organizations.name", "sign-in", Summary = "What an organization is called, as its profile names it.", Internal = true, Level = ScopeLevel.Parent)]
public sealed record NameOrganization(string Organization) : IOperation<string>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}
// end-snippet

// begin-snippet: organization-projects-contract
// The projects under the organization, at its level: what a client connected to all of it reads first, to name the project each
// call is for. Over MCP that client isn't asked for the organization: its connection's fills it. A member reads it by their
// role there, as any read at the organization's level.
[Operation("organizations.projects", "member", Summary = "The projects in the organization: name one in each call that acts in a project.",
    Level = ScopeLevel.Parent)]
public sealed record OrganizationProjects(string Organization) : IOperation<IReadOnlyList<string>>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}
// end-snippet

// begin-snippet: consents-contract
// The apps a person has let act for them, across every tenant: theirs to list and revoke, in no one's scope.
[Operation("consents.mine", "person", Summary = "The apps the caller has let act for them.", Unscoped = true)]
public sealed record MyConnectedApps : IOperation<IReadOnlyList<ConnectedAppView>>;

[Operation("consents.revoke", "person", Summary = "Revokes an app's access, and every token it holds, at once.", Unscoped = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeConnectedApp(Guid Id) : IOperation<bool>;

public sealed record ConnectedAppView(Guid Id, string Client, string Name, string Tenant, IReadOnlyList<string> Access, DateTimeOffset GrantedAt, string? Organization = null);
// end-snippet
