using Examples.Contracts;
using Levee;

namespace Examples.Application;

// begin-snippet: search-port
[Port]
public interface ICustomerSearch
{
    Task<SearchPage<CustomerView>> FindAsync(string text, int take, CancellationToken ct);
}

internal sealed class FindCustomersHandler(ICustomerSearch search) : IOperationHandler<FindCustomers, CustomersFound>
{
    public async Task<Result<CustomersFound>> HandleAsync(FindCustomers operation, OperationContext context, CancellationToken ct)
    {
        var page = await search.FindAsync(operation.Text, 20, ct);
        return new CustomersFound(page.Rows, page.Truncated);
    }
}
// end-snippet
