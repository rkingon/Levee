// fires: LEVEE293
// role: Contracts
using Levee;

namespace Examples.Wrong.Levee293;

// begin-snippet: levee293-wrong
// An account closed across every scope: no partition is its write's, so none is held from other writes as it ends.
[Operation("accounts.close", "platform-admin", Summary = "Closes an account.", Platform = true, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, EndsPartition = true)]
public sealed record CloseAccount(string Account) : IOperation<Unit>;
// end-snippet
