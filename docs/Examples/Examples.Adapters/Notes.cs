using Examples.Application;
using Examples.Contracts;
using Examples.Domain;
using Levee;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Note> Notes => Set<Note>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Note>(e =>
        {
            e.ToTable("notes");
            e.HasKey(n => n.Id);
        });
    }
}

// begin-snippet: levee004-right
internal sealed class EfNotes(AppDbContext db, IFlush flush) : INotes
{
    public async Task AddAsync(Note note, CancellationToken ct)
    {
        db.Notes.Add(note);
        await flush.FlushAsync(ct);
    }
}
// end-snippet

internal sealed class FixedTenants : ITenants
{
    public Task<IReadOnlyList<TenantView>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<TenantView>>([new("acme", "Acme")]);
}

// begin-snippet: adapters
// Where it comes from: each adapter named, the setting choosing one.
[Adapter("embedded")]
internal sealed class EmbeddedHomePrices : IHomePrices
{
    public Task<Result<HomePrice>> FindAsync(Zip3 area, CancellationToken ct) =>
        Task.FromResult<Result<HomePrice>>(new HomePrice(area, 350_000m));
}

[Adapter("fixed")]
internal sealed class FixedHomePrices : IHomePrices
{
    public Task<Result<HomePrice>> FindAsync(Zip3 area, CancellationToken ct) =>
        Task.FromResult<Result<HomePrice>>(Error.NotFound("prices.unknown", $"No prices for {area.Value}."));
}
// end-snippet

internal sealed class EfNoteViews(AppDbContext db) : INoteViews
{
    public async Task<IReadOnlyList<NoteView>> ListAsync(string tenant, CancellationToken ct) =>
        await db.Notes.Where(n => n.Tenant == tenant).OrderBy(n => n.CreatedAt).Select(n => new NoteView(n.Id, n.Text, n.CreatedAt)).ToListAsync(ct);

    public Task<NoteView?> FindAsync(Guid id, CancellationToken ct) =>
        db.Notes.Where(n => n.Id == id).Select(n => new NoteView(n.Id, n.Text, n.CreatedAt)).FirstOrDefaultAsync(ct);
}

internal sealed class OutboxMailer : IMailer
{
    public Task<Result<Unit>> SendAsync(Mail mail, string key, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}
