// fires: LEVEE124
// role: Contracts
using Levee;

namespace Examples.Wrong.Levee124;

// begin-snippet: levee124-wrong
// An organization's own write at its level, sent by its webhook's hold on it: its input names no organization, so no member's
// membership there holds it, and a caller held by its credentials only reads at the organization's level.
[Operation("keywords.add", "webhook", Summary = "Adds a keyword route.", Level = ScopeLevel.Parent, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record AddKeyword(string Keyword, string Project) : IOperation<Unit>;
// end-snippet
