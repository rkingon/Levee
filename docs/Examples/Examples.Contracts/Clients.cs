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
