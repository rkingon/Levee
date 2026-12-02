using Examples.Kernel;
using Levee;

namespace Examples.Contracts;

// begin-snippet: secret-input
// The handler reads the tax id and sends it on to the bureau; nothing else keeps it.
[Operation("credit.pull", "member", Summary = "Pulls an applicant's credit file.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record PullCredit(Guid Applicant, string Tenant, [property: Secret] TaxId TaxId) : IOperation<CreditPulled>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record CreditPulled(Guid Applicant, string LastFour);
// end-snippet
