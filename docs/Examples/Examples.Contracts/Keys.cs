using Levee;

namespace Examples.Contracts;

// begin-snippet: security-marks
[Operation("keys.issue", "member", Summary = "Issues an API key for a tenant's integration.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts)]
public sealed record IssueKey(Guid Id, string Tenant, [property: Personal] string ContactEmail) : IOperation<IssuedKey>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record IssuedKey(Guid Id, [property: Secret] string Key); // answered once, by the write that makes it
// end-snippet
