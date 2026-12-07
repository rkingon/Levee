using Examples.Kernel;
using Levee;

namespace Examples.Contracts;

// begin-snippet: secret-input
// The handler reads the tax id and sends it on to the verifier; nothing else keeps it.
[Operation("identity.verify", "member", Summary = "Verifies a person's identity with the provider.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record VerifyIdentity(Guid Person, string Tenant, [property: Secret] TaxId TaxId) : IOperation<IdentityVerified>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record IdentityVerified(Guid Person, string LastFour);
// end-snippet
