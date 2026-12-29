using Levee;

namespace Examples.Contracts;

// begin-snippet: registered-clients-contract
// A tenant's server's OAuth client, registered by the tenant: its secret answered once, by the write that registers it.
[Operation("clients.register", "member", Summary = "Registers an OAuth client for a tenant's server.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts)]
public sealed record RegisterClient(Guid Id, string Tenant) : IOperation<RegisteredClientView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record RegisteredClientView(string ClientId, [property: Secret] string Secret);

// Revoked at once: no token is issued to it again, and the ones it holds are refused on their next call.
[Operation("clients.revoke", "member", Summary = "Revokes one of the tenant's clients.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeClient(Guid Id, string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Pending until it takes its first token, active from then.
[Operation("clients.list", "member", Summary = "The tenant's clients.")]
public sealed record ListClients(string Tenant) : IOperation<IReadOnlyList<ClientView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record ClientView(Guid Id, string ClientId, bool Pending, DateTimeOffset? RevokedAt);
// end-snippet

// begin-snippet: client-admission
// Whether a tenant's client is issued a token now: asked by Levee as the system, in the client's own scope, for every token.
[Operation("sign_in.admit_client", "sign-in", Summary = "Decides whether a tenant's client is issued a token.", Internal = true)]
public sealed record AdmitClient(string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

// begin-snippet: registered-clients-hand-over-contract
// A client whose secret goes to a vault before its server takes it: answered once, let in only by the hand-over write.
[Operation("clients.register_vaulted", "member", Summary = "Registers an OAuth client let in once its secret is in the vault.",
    Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record RegisterVaultedClient(Guid Id, string Tenant) : IOperation<RegisteredClientView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Sent once the vault holds the secret: from then, the client may take a token.
[Operation("clients.hand_over", "member", Summary = "Lets in a client whose secret is in the vault.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record HandOverClient(Guid Id, string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

// begin-snippet: registered-clients-change-access-contract
// A client's words changed, its secret kept: the words to add and the words to remove, never a whole new set.
[Operation("clients.change_access", "member", Summary = "Adds and removes the access words of one of the tenant's clients.",
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ChangeClientAccess(Guid Id, string Tenant, IReadOnlyList<string> Add, IReadOnlyList<string> Remove) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

// begin-snippet: organization-client-contract
// An organization's server's client, registered by its owner at the organization's level: one credential for every project
// under it, each call naming its project.
[Operation("organizations.register_client", "owner", Summary = "Registers an OAuth client for an organization's server.",
    Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record RegisterOrganizationClient(Guid Id, string Organization) : IOperation<RegisteredClientView>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

// Whether an organization's client is issued a token now: asked by Levee at that organization, for every token.
[Operation("sign_in.admit_organization_client", "sign-in", Summary = "Decides whether an organization's client is issued a token.",
    Internal = true, Level = ScopeLevel.Parent)]
public sealed record AdmitOrganizationClient(string Organization) : IOperation<bool>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}
// end-snippet
