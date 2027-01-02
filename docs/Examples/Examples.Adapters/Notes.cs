using System.Collections.Concurrent;
using Examples.Application;
using Examples.Contracts;
using Examples.Domain;
using Examples.Kernel;
using Levee.EntityFrameworkCore;
using Levee;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

// begin-snippet: postgres-context
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public const string OperatorsTable = "operators";

    public DbSet<Note> Notes => Set<Note>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Note>(e =>
        {
            e.ToTable("notes");
            e.HasKey(n => n.Id);
            e.HasFeed(); // read in pages past a cursor (A feed, below)
        });
        modelBuilder.MapTeams();
        modelBuilder.MapCampaigns();
        modelBuilder.MapCustomers();
        modelBuilder.MapAgreements();
        modelBuilder.MapConnections();
        modelBuilder.MapSentMessages();
        modelBuilder.MapWebhookAccounts();
        modelBuilder.MapWebhooks();
        modelBuilder.MapDrive();
        modelBuilder.MapAgentDrive();
        modelBuilder.MapSignOn();
        modelBuilder.MapSignOnDomains();
        modelBuilder.MapModules(); // every module's model this project references (Onboarding's)
        modelBuilder.Entity<Subscription>(e => e.ToTable("subscriptions"));
        modelBuilder.Entity<Reminder>(e => e.ToTable("reminders"));
        modelBuilder.Entity<RestoreAttempt>(e => e.ToTable("restore_attempts"));
        modelBuilder.Entity<OperatorAccount>(e =>
        {
            e.ToTable(OperatorsTable);
            e.HasIndex(o => o.Subject).IsUnique();
        });
    }
}
// end-snippet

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

internal sealed class EfOperatorAccounts(AppDbContext db) : IOperatorAccounts
{
    public Task<bool> HoldsAsync(string subject, CancellationToken ct) => db.Set<OperatorAccount>().AnyAsync(o => o.Subject == subject, ct);
}

internal sealed class EfRestoreAttempts(AppDbContext db) : IRestoreAttempts
{
    public void Add(RestoreAttempt attempt) => db.Set<RestoreAttempt>().Add(attempt);
}

internal sealed class EfNoteCounts(AppDbContext db) : INoteCounts
{
    public Task<int> CountAsync(CancellationToken ct) => db.Notes.CountAsync(ct);
}

// The example's DNS: the proofs published at each domain, none until one is. A deployment's reads the domain's TXT records.
internal sealed class ExampleDns : IDomainProofs
{
    public static readonly ConcurrentDictionary<(string Domain, string Proof), bool> Published = new();

    public Task<bool> PublishedAsync(string domain, string proof, CancellationToken ct) => Task.FromResult(Published.ContainsKey((domain, proof)));
}

internal sealed class FixedTenants : ITenants
{
    public Task<IReadOnlyList<TenantView>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<TenantView>>([new("acme", "Acme")]);
}

// begin-snippet: port-adapters
// Where it comes from: each adapter named, the setting choosing one.
[Adapter("embedded")]
internal sealed class EmbeddedShippingRates : IShippingRates
{
    public Task<Result<ShippingRate>> FindAsync(Zip3 area, CancellationToken ct) =>
        Task.FromResult<Result<ShippingRate>>(new ShippingRate(area, 12.50m));
}

[Adapter("fixed")]
internal sealed class FixedShippingRates : IShippingRates
{
    public Task<Result<ShippingRate>> FindAsync(Zip3 area, CancellationToken ct) =>
        Task.FromResult<Result<ShippingRate>>(Error.NotFound("rates.unknown", $"No rates for {area.Value}."));
}
// end-snippet

internal sealed class EfNoteViews(AppDbContext db) : INoteViews
{
    public async Task<IReadOnlyList<NoteView>> ListAsync(string tenant, CancellationToken ct) =>
        await db.Notes.Where(n => n.Tenant == tenant).OrderBy(n => n.CreatedAt).Select(n => new NoteView(n.Id, n.Text, n.CreatedAt)).ToListAsync(ct);

    public Task<NoteView?> FindAsync(Guid id, CancellationToken ct) =>
        db.Notes.Where(n => n.Id == id).Select(n => new NoteView(n.Id, n.Text, n.CreatedAt)).FirstOrDefaultAsync(ct);
}

internal sealed class SqlDigests(AppDbContext db) : IDigests
{
    public async Task<bool> SentAsync(string tenant, DateOnly day, CancellationToken ct) =>
        await db.Database.SqlQuery<bool>($"select exists (select 1 from digests where tenant = {tenant} and day = {day}) as \"Value\"").SingleAsync(ct);

    public Task RecordAsync(string tenant, DateOnly day, int notes, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"insert into digests (tenant, day, notes) values ({tenant}, {day}, {notes}) on conflict (tenant, day) do nothing", ct);
}

internal sealed class NoTenantSuspended : ITenantStanding
{
    public Task<bool> SuspendedAsync(CancellationToken ct) => Task.FromResult(false);
}
