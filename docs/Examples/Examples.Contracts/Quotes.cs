using Levee;

namespace Examples.Contracts;

[Operation("quotes.billed", "member", Summary = "The quotes Acme may bill a tenant for in a month (2026-11).", Errors = ["quotes.month"])]
public sealed record BilledQuotes(string Tenant, string Month) : IOperation<IReadOnlyList<BilledQuoteView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record BilledQuoteView(Guid SendId, DateTimeOffset At, string Operation, string Outcome);
