using Levee;

namespace Examples.Contracts;

public sealed record NoteSummaryView(int Count);

// begin-snippet: cached-read
// Every dashboard asks for it as it opens: kept a minute, dropped as soon as a write in the tenant commits, and one result
// for whoever in the tenant asks.
[Operation("notes.summary", "member", Summary = "How many notes the tenant has, as its dashboard shows it.")]
[Cached(Seconds = 60, Shared = true)]
public sealed record NoteSummary(string Tenant) : IOperation<NoteSummaryView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet
