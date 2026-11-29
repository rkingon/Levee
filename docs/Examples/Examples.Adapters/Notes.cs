using Examples.Application;
using Examples.Contracts;
using Examples.Domain;
using Levee;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

// begin-snippet: postgres-context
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
        modelBuilder.Entity<Subscription>(e => e.ToTable("subscriptions"));
    }
}
// end-snippet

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

internal sealed class EfNoteCounts(AppDbContext db) : INoteCounts
{
    public Task<int> CountAsync(CancellationToken ct) => db.Notes.CountAsync(ct);
}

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
