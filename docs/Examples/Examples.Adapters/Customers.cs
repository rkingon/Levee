using Examples.Application;
using Examples.Contracts;
using Examples.Domain;
using Levee;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

internal static class CustomerModel
{
    public const string CustomersTable = "customers";

    // begin-snippet: search-model
    public static void MapCustomers(this ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Customer>(e =>
        {
            e.ToTable(CustomersTable);
            e.HasKey(c => c.Id);
            // Found by their words, typos forgiven, in any order across both fields, and by their email or phone whole.
            e.HasSearch(s => s.Words(c => c.Name, c => c.Company).Email(c => c.Email).Phone(c => c.Phone));
        });
    // end-snippet
}

// begin-snippet: search-read
internal sealed class EfCustomerSearch(AppDbContext db) : ICustomerSearch
{
    // The set and its filters, searched, then mapped. Row-level security holds what's found and what's read to the tenant.
    public async Task<SearchPage<CustomerView>> FindAsync(string text, int take, CancellationToken ct)
    {
        var customers = db.Set<Customer>().AsNoTracking().Where(c => !c.Archived);
        // As typed first, so a near name never crowds out the one typed; typos forgiven only where that found nothing at all.
        var page = await customers.SearchAsync(text, take, SearchTypos.None, ct);
        if (page.Rows.Count == 0 && !page.Truncated)
        {
            page = await customers.SearchAsync(text, take, SearchTypos.Forgiven, ct);
        }
        return new SearchPage<CustomerView>([.. page.Rows.Select(c => new CustomerView(c.Id, c.Name, c.Company))], page.Truncated);
    }
}
// end-snippet
