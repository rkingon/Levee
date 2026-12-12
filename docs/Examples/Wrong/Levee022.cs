// fires: LEVEE022
// role: Adapter
using Microsoft.EntityFrameworkCore;

namespace Examples.Wrong.Levee022;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    // The docs' Adapter project references a module (Onboarding), whose model its context maps.
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.MapModules();
}

internal sealed class NoteSignals(AppDbContext db)
{
    // begin-snippet: levee022-wrong
    // Whatever scope the payload names, every tenant's watchers trust it.
    public Task ChangedAsync(string payload, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"select pg_notify('levee_signals', {payload})", ct);
    // end-snippet
}
