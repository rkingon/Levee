using Examples.Application;
using Examples.Contracts;
using Examples.Domain;
using Levee;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public const string NotesTable = "notes";

    public const string TeamsTable = "teams";

    public const string MembersTable = "team_members";

    public DbSet<Note> Notes => Set<Note>();

    /// <summary>What the schema's owner runs: each table isolated, the members held to their team's scope.</summary>
    // begin-snippet: team-schema
    public static string Sql { get; } = $"""
        create table {NotesTable} (id uuid primary key, tenant text not null, text text not null, created_at timestamptz not null);
        {LeveeSchema.Isolation(NotesTable, "tenant")}
        create table {TeamsTable} (id uuid primary key, tenant text not null, name text not null);
        {LeveeSchema.Isolation(TeamsTable, "tenant")}
        create table {MembersTable} (id uuid primary key, team_id uuid not null references {TeamsTable} (id) on delete cascade, tenant text not null,
          email text not null, lead boolean not null default false, rank text not null, unique (team_id, email));
        {LeveeSchema.Isolation(MembersTable, "tenant")}
        {LeveeSchema.ChildOf(MembersTable, "team_id", TeamsTable, "id", "tenant")}
        """;
    // end-snippet

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Note>(e =>
        {
            e.ToTable(NotesTable);
            e.HasKey(n => n.Id);
            e.Property(n => n.Id).HasColumnName("id");
            e.Property(n => n.Tenant).HasColumnName("tenant");
            e.Property(n => n.Text).HasColumnName("text");
            e.Property(n => n.CreatedAt).HasColumnName("created_at");
        });
        // begin-snippet: team-mapping
        modelBuilder.Entity<Team>(e =>
        {
            e.ToTable(TeamsTable);
            e.HasKey(t => t.Id);
            e.Property(t => t.Id).HasColumnName("id").HasConversion(id => id.Value, value => new TeamId(value));
            e.Property(t => t.Tenant).HasColumnName("tenant");
            e.Property(t => t.Name).HasColumnName("name");
            e.HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired();
        });
        modelBuilder.Entity<Member>(e =>
        {
            e.ToTable(MembersTable);
            e.HasKey(m => m.Id);
            e.Property(m => m.Id).HasColumnName("id");
            e.Property(m => m.TeamId).HasColumnName("team_id").HasConversion(id => id.Value, value => new TeamId(value));
            e.Property(m => m.Tenant).HasColumnName("tenant");
            e.Property(m => m.Email).HasColumnName("email");
            e.Property(m => m.Lead).HasColumnName("lead");
            e.ComplexProperty(m => m.Standing, s => s.Property(x => x.Rank).HasColumnName("rank"));
            e.HasIndex(m => new { m.TeamId, m.Email }).IsUnique();
        });
        // end-snippet
        modelBuilder.Entity<Bill>(e =>
        {
            e.ToTable("bills");
            e.HasKey(b => b.Id);
        });
    }
}

// begin-snippet: team-repository
internal sealed class EfTeams(AppDbContext db) : ITeams
{
    public void Add(Team team) => db.Set<Team>().Add(team);

    public Task<Team?> FindAsync(TeamId id, CancellationToken ct) => db.Set<Team>().SingleOrDefaultAsync(t => t.Id == id, ct);
}
// end-snippet

internal sealed class EfBills(AppDbContext db) : IBills
{
    public Task<Bill> FindAsync(Guid id, CancellationToken ct) => db.Set<Bill>().SingleAsync(b => b.Id == id, ct);

    public Task<List<Guid>> DueAsync(DateTimeOffset now, CancellationToken ct) =>
        db.Set<Bill>().Where(b => b.DueAt <= now).Select(b => b.Id).ToListAsync(ct);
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
