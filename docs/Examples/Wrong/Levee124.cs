// fires: LEVEE124
// role: Contracts
using Levee;

namespace Examples.Wrong.Levee124;

// begin-snippet: levee124-wrong
// An organization's own write, run at its level: no project's audit, keys or jobs to keep it under.
[Operation("keywords.add", "webhook", Summary = "Adds a keyword route.", Level = ScopeLevel.Parent, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record AddKeyword(string Keyword, string Project) : IOperation<Unit>;
// end-snippet
