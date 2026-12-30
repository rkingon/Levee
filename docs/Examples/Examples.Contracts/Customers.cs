using Levee;

namespace Examples.Contracts;

// begin-snippet: search-contract
[Operation("customers.find", "member", Summary = "The tenant's customers a search box's text finds, best first.")]
public sealed record FindCustomers(string Tenant, string Text) : IOperation<CustomersFound>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Truncated: the search reached its ceiling before the filters filled the page, so customers it could have shown may be left
// out: type more. A full page is the sign more may match.
public sealed record CustomersFound(IReadOnlyList<CustomerView> Customers, bool Truncated);
// end-snippet

public sealed record CustomerView(Guid Id, [property: Personal] string Name, string? Company);
