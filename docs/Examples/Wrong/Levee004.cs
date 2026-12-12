// fires: LEVEE004
// role: Adapter
using Microsoft.EntityFrameworkCore;

namespace Examples.Wrong.Levee004;

public sealed class Note
{
    public Guid Id { get; set; }
}

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Note> Notes => Set<Note>();

    // The docs' Adapter project references a module (Onboarding), whose model its context maps.
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.MapModules();
}

internal sealed class EfNotes(AppDbContext db)
{
    // begin-snippet: levee004-wrong
    public async Task AddAsync(Note note, CancellationToken ct)
    {
        db.Notes.Add(note);
        await db.SaveChangesAsync(ct);
    }
    // end-snippet
}
