// fires: LEVEE129
// role: Contracts
using Levee;

namespace Examples.Wrong.Levee129;

// begin-snippet: levee129-wrong
// A tenant founded in no one's scope: its caller would join no partition, and its first write lands in none.
[Operation("tenants.found", "person", Summary = "Founds a tenant.", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent,
    Joins = Join.Found)]
public sealed record FoundTenant(string Tenant, string Team) : IOperation<Unit>;
// end-snippet
