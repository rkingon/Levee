using Examples.Application;
using Examples.Domain;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

internal sealed class EfTenantNames(AppDbContext db) : ITenantNames
{
    // Ids are made in time order, so the first is the team the tenant was founded with.
    public Task<string?> NameAsync(CancellationToken ct) => db.Set<Team>().OrderBy(t => t.Id).Select(t => t.Name).FirstOrDefaultAsync(ct);
}
