using Levee;

namespace Examples.Contracts;

// begin-snippet: security-marks
// begin-snippet: personal-member
[Operation("keys.issue", "member", Summary = "Issues an API key for a tenant's integration.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts)]
public sealed record IssueKey(Guid Id, string Tenant, [property: Personal] string ContactEmail) : IOperation<IssuedKey>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

public sealed record IssuedKey(Guid Id, [property: Secret] string Key); // answered once, by the write that makes it
// end-snippet

// begin-snippet: api-keys-contract
// Revoked at once: the next call with it is refused.
[Operation("keys.revoke", "member", Summary = "Revokes one of the tenant's API keys.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeKey(Guid Id, string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Never the key itself: what it may do, and when it was last used, to the hour.
[Operation("keys.list", "member", Summary = "The tenant's API keys.")]
public sealed record ListKeys(string Tenant) : IOperation<IReadOnlyList<KeyView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record KeyView(Guid Id, string Prefix, IReadOnlyList<string> Access, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt);
// end-snippet

// begin-snippet: resource-keys-contract
// An agent's own key: issued by the write that manages every agent's, so its caller is the agent, never the member who issued it.
[Operation("keys.issue_agent", "member", Summary = "Issues an API key for one of the tenant's agents.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts, Holders = Holders.Any)]
public sealed record IssueAgentKey(Guid Id, string Tenant, Guid Agent) : IOperation<IssuedKey>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet
