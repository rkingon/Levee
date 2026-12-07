using Examples.Application;
using Examples.Domain;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

internal sealed class EfSubscriptions(AppDbContext db) : ISubscriptions
{
    public async Task<Subscription?> FindAsync(Guid id, CancellationToken ct) => await db.Set<Subscription>().FindAsync([id], ct);
}

internal sealed class EfReminders(AppDbContext db) : IReminders
{
    public void Add(Reminder reminder) => db.Set<Reminder>().Add(reminder);

    public async Task<Reminder?> FindAsync(Guid note, CancellationToken ct) => await db.Set<Reminder>().FindAsync([note], ct);
}
