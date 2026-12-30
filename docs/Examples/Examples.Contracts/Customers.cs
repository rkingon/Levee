using Levee;

namespace Examples.Contracts;

// begin-snippet: search-contract
[Operation("customers.find", "member", Summary = "The tenant's customers a search box's text finds, best first.")]
public sealed record FindCustomers(string Tenant, string Text) : IOperation<CustomersFound>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Truncated: more than a thousand customers matched, so some the page could have shown were left out: type more.
public sealed record CustomersFound(IReadOnlyList<CustomerView> Customers, bool Truncated);
// end-snippet

public sealed record CustomerView(Guid Id, [property: Personal] string Name, string? Company);
