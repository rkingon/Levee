using Levee;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Sample.Application;
using Sample.Domain;

namespace Sample.Adapters;

public sealed class SampleDbContext(DbContextOptions<SampleDbContext> options) : DbContext(options)
{
    public const string NotesTable = "notes";

    public const string TeamsTable = "teams";

    public const string MembersTable = "team_members";

    /// <summary>
    /// What the schema's owner runs; the RLS policies are Levee's. A team's members are its child rows: each carries its team's
    /// scope, held to it by a key over both, isolated as the team is.
    /// </summary>
    public static string Sql => $"""
        create table {NotesTable} (id uuid primary key, tenant text not null, text text not null, created_at timestamptz not null);
        {LeveeSchema.Isolation(NotesTable, "tenant")}

        """ + TeamsSql;

    /// <summary>A team and its members: each isolated, the members held to their team's scope.</summary>
    public static string TeamsSql { get; } = $"""
        create table {TeamsTable} (id uuid primary key, tenant text not null, name text not null);
        {LeveeSchema.Isolation(TeamsTable, "tenant")}
        create table {MembersTable} (id uuid primary key, team_id uuid not null references {TeamsTable} (id) on delete cascade, tenant text not null,
          email text not null, lead boolean not null default false, rank text not null, unique (team_id, email));
        {LeveeSchema.Isolation(MembersTable, "tenant")}
        {LeveeSchema.ChildOf(MembersTable, "team_id", TeamsTable, "id", "tenant")}
        """;

    /// <summary>A note's text stored as its value: only a NoteText is ever written, so what's read back is one.</summary>
    public static Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<NoteText, string> TextColumn { get; } =
        new(t => t.Value, v => NoteText.From(v).Value);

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
            e.Property(n => n.Text).HasColumnName("text").HasConversion(TextColumn);
            e.Property(n => n.CreatedAt).HasColumnName("created_at");
        });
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
    }
}

internal sealed class EfNotes(SampleDbContext db) : INotes
{
    public void Add(Note note) => db.Set<Note>().Add(note);

    public async Task<Note?> FindAsync(Guid id, CancellationToken ct) => await db.Set<Note>().FindAsync([id], ct);

    public async Task<IReadOnlyList<Note>> ListAsync(CancellationToken ct) =>
        await db.Set<Note>().OrderBy(n => n.CreatedAt).ToListAsync(ct);
}

internal sealed class EfTeams(SampleDbContext db) : ITeams
{
    public void Add(Team team) => db.Set<Team>().Add(team);

    public Task<Team?> FindAsync(TeamId id, CancellationToken ct) => db.Set<Team>().SingleOrDefaultAsync(t => t.Id == id, ct);
}

[Adapter("none")]
internal sealed class NoBannedWords : IBannedWords
{
    public bool Contains(string text) => false;
}

[Adapter("list")]
internal sealed class ListedBannedWords : IBannedWords
{
    private static readonly string[] Words = ["spam"];

    public bool Contains(string text) => Words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
}
