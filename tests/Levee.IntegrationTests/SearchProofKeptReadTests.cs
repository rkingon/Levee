using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>Contacts as <see cref="ContactsDb"/> declares them, forgiving no typo: what's stored is the same, so it's replayed in place.</summary>
internal sealed class ContactsStrictDb(DbContextOptions<ContactsStrictDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Contact>(e =>
        {
            e.ToTable("contacts");
            e.HasKey(c => c.Id);
            e.HasSearch(s => s.Words(c => c.Name, c => c.Company, c => c.Note).Email(c => c.Email).Phone(c => c.Phone).Code(c => c.Code).Typos(SearchTypos.None));
        });
        modelBuilder.Entity<ContactCard>(e =>
        {
            e.ToTable("contact_cards");
            e.Property(c => c.Id).HasConversion(id => id.Value, value => new ContactCardId(value));
            e.HasKey(c => c.Id);
            e.HasQueryFilter(c => !c.Archived);
            e.HasSearch(s => s.Words(c => c.Name));
        });
    }
}

/// <summary>
/// A kept search ([Cached]) is answered from what's kept until something changes what it would answer: a write through the
/// pipeline, and a change of the search itself, as its new generation takes over or its matching is replayed in place.
/// </summary>
public sealed class SearchProofKeptReadTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(string Owner, IHost Host)> DatabaseAsync()
    {
        var name = $"kept_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await PostgresFixture.ExecuteOnAsync(owner, $"""
            {OxbowSql.Sql}
            {ContactsTables()}
            {LeveeSchema.DeclaredSearch(SearchProof.ModelOf<ContactsDb>())}
            {LeveeSchema.Grants("app", "public", OxbowSql.Grants("app", "jobs"))}
            """);
        var builder = Host.CreateApplicationBuilder();
        // The clock a kept read expires by, held still, so none runs out its seconds while the test runs: only a change drops it.
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        builder.Services.Configure<Microsoft.Extensions.Caching.Memory.MemoryCacheOptions>(o => o.Clock = new HeldClock(clock));
        builder.Services.AddDbContext<ContactsDb>(o => o.UseNpgsql(app));
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddLeveePostgres<ContactsDb>();
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(postgres.Jobs) { Database = name }.ConnectionString));
        // Not started: the catalog's other probes name roots this context doesn't map, which start would refuse.
        return (owner, builder.Build());
    }

    private static string ContactsTables()
    {
        using var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql("Host=localhost").Options);
        return $"""
            {SearchTests.Migration(null, db)}
            {LeveeSchema.Isolation("contacts", "Tenant")}
            {LeveeSchema.Isolation("contact_cards", "Tenant")}
            """;
    }

    private static async Task<string> KeptAsync(Dispatcher dispatcher, string tenant, string text)
    {
        var found = await dispatcher.SendAsync(new KeptSearchContacts(tenant, text), new Member("ada", tenant), Ct);
        Assert.True(found.Error is null, found.Error?.Message);
        return string.Join(", ", found.Value.Names);
    }

    /// <summary>
    /// A kept search of a personal word stays kept across a raw insert the pipeline never saw (what's kept is answered), and is
    /// dropped once a declaration that no longer searches that field takes over: the word finds nothing.
    /// </summary>
    [Fact]
    public async Task A_kept_search_is_dropped_when_a_changed_declarations_generation_takes_over()
    {
        var (owner, host) = await DatabaseAsync();
        using var _ = host;
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var tenant = $"t{Guid.CreateVersion7():N}";
        await PostgresFixture.ExecuteOnAsync(owner, $"""
            insert into contacts ("Id", "Tenant", "Name", "Active", "Note") values (gen_random_uuid(), '{tenant}', 'Kept Holm', true, 'diagnosiskq')
            """);

        var first = await KeptAsync(dispatcher, tenant, "diagnosiskq");
        await PostgresFixture.ExecuteOnAsync(owner, $"""
            insert into contacts ("Id", "Tenant", "Name", "Active", "Note") values (gen_random_uuid(), '{tenant}', 'Raw Holm', true, 'diagnosiskq')
            """);
        var stillKept = await KeptAsync(dispatcher, tenant, "diagnosiskq");
        await PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.DeclaredSearch(SearchProof.ModelOf<ContactsWithoutNoteDb>()));
        var after = await KeptAsync(dispatcher, tenant, "diagnosiskq");
        var unkept = await dispatcher.SendAsync(new SearchContacts(tenant, "holm"), new Member("ada", tenant), Ct);

        Assert.Equal(["Kept Holm", "Raw Holm"], unkept.Value.Names.Order(StringComparer.Ordinal));
        Assert.Equal("Kept Holm", first);
        Assert.Equal("Kept Holm", stillKept);
        Assert.Equal("", after);
    }

    /// <summary>
    /// A kept search that found a row by a typo is dropped when the declaration is replayed forgiving none: the same generation, its
    /// matching changed in place, no longer finds it.
    /// </summary>
    [Fact]
    public async Task A_kept_search_is_dropped_when_its_matching_is_replayed_in_place()
    {
        var (owner, host) = await DatabaseAsync();
        using var _ = host;
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var tenant = $"t{Guid.CreateVersion7():N}";
        await PostgresFixture.ExecuteOnAsync(owner, $"""
            insert into contacts ("Id", "Tenant", "Name", "Active") values (gen_random_uuid(), '{tenant}', 'Typo Okafor', true)
            """);
        var generation = await SearchProof.TextAsync(owner, "select id from levee_search_index where relation = 'contacts'::regclass");

        var first = await KeptAsync(dispatcher, tenant, "okafr");
        await PostgresFixture.ExecuteOnAsync(owner, $"""
            insert into contacts ("Id", "Tenant", "Name", "Active") values (gen_random_uuid(), '{tenant}', 'Raw Okafor', true)
            """);
        var stillKept = await KeptAsync(dispatcher, tenant, "okafr");
        await PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.DeclaredSearch(SearchProof.ModelOf<ContactsStrictDb>()));
        var after = await KeptAsync(dispatcher, tenant, "okafr");
        var unkept = await dispatcher.SendAsync(new SearchContacts(tenant, "okafr"), new Member("ada", tenant), Ct);
        var exact = await dispatcher.SendAsync(new SearchContacts(tenant, "okafor"), new Member("ada", tenant), Ct);

        Assert.Empty(unkept.Value.Names);
        Assert.Equal(["Raw Okafor", "Typo Okafor"], exact.Value.Names.Order(StringComparer.Ordinal));
        Assert.Equal(generation, await SearchProof.TextAsync(owner, "select id from levee_search_index where relation = 'contacts'::regclass"));
        Assert.Equal("Typo Okafor", first);
        Assert.Equal("Typo Okafor", stillKept);
        Assert.Equal("", after);
    }
}

/// <summary>The memory cache's clock, read from the test's: the memory cache takes no TimeProvider.</summary>
#pragma warning disable CS0618
internal sealed class HeldClock(TimeProvider clock) : Microsoft.Extensions.Internal.ISystemClock
{
    public DateTimeOffset UtcNow => clock.GetUtcNow();
}
#pragma warning restore CS0618
