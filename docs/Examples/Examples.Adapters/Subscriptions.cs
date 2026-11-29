using Examples.Application;
using Examples.Domain;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

internal sealed class EfSubscriptions(AppDbContext db) : ISubscriptions
{
    public async Task<Subscription?> FindAsync(Guid id, CancellationToken ct) => await db.Set<Subscription>().FindAsync([id], ct);
}
