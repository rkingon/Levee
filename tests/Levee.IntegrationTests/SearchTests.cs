using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

internal sealed class Contact
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; set; }

    public string? Company { get; set; }

    public string? Email { get; set; }

    public string? Phone { get; set; }

    public string? Code { get; set; }

    public bool Active { get; set; } = true;

    [Personal]
    public string? Note { get; set; }
}

internal readonly record struct ContactCardId(Guid Value);

/// <summary>A searched table keyed by a typed id, its rows filtered by a query filter of the context's own.</summary>
internal sealed class ContactCard
{
    public ContactCardId Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; set; }

    public bool Archived { get; set; }
}

internal sealed class ContactsDb(DbContextOptions<ContactsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Contact>(e =>
        {
            e.ToTable("contacts");
            e.HasKey(c => c.Id);
            e.HasSearch(s => s.Words(c => c.Name, c => c.Company, c => c.Note).Email(c => c.Email).Phone(c => c.Phone).Code(c => c.Code));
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

/// <summary>Record search as the app's own role reads it, through the unit of work, its tables made by the migration EF writes.</summary>
public sealed class SearchTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SemaphoreSlim Made = new(1, 1);

    internal static string Migration(DbContext? from, DbContext to)
    {
        var differ = to.GetService<IMigrationsModelDiffer>();
        var operations = differ.GetDifferences(from?.GetService<IDesignTimeModel>().Model.GetRelationalModel(), to.GetService<IDesignTimeModel>().Model.GetRelationalModel());
        return string.Join("\n", to.GetService<IMigrationsSqlGenerator>().Generate(operations, to.GetService<IDesignTimeModel>().Model).Select(c => c.CommandText));
    }

    private ContactsDb Model() => new(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql(postgres.Owner).Options);

    private async Task TablesAsync()
    {
        await Made.WaitAsync(Ct);
        try
        {
            if (await postgres.CountAsync("select count(*) from pg_class where relname = 'contacts'") == 0)
            {
                await using var db = Model();
                await postgres.ExecuteAsync($"""
                    {Migration(null, db)}
                    {LeveeSchema.Isolation("contacts", "Tenant")}
                    {LeveeSchema.Isolation("contact_cards", "Tenant")}
                    {LeveeSchema.DeclaredSearch(db.GetService<IDesignTimeModel>().Model)}
                    """);
            }
        }
        finally
        {
            Made.Release();
        }
    }

    private IHost Host(Action<DbContextOptionsBuilder>? options = null, bool operations = false)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Services.AddDbContext<ContactsDb>(o =>
        {
            o.UseNpgsql(postgres.App);
            options?.Invoke(o);
        });
        if (operations)
        {
            builder.Configuration["Sample:BannedWords"] = "list";
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        }
        builder.Services.AddLeveePostgres<ContactsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        return builder.Build();
    }

    private static string NewTenant() => $"t{Guid.CreateVersion7():N}";

    private async Task WriteAsync(string tenant, Func<ContactsDb, Task> write)
    {
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("select set_config('levee.scope', $1, true)", connection, tx))
        {
            scope.Parameters.AddWithValue(tenant);
            await scope.ExecuteNonQueryAsync(Ct);
        }
        await using (var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql(connection).Options))
        {
            await db.Database.UseTransactionAsync(tx, Ct);
            await write(db);
            await db.SaveChangesAsync(Ct);
        }
        await tx.CommitAsync(Ct);
    }

    private Task AddAsync(string tenant, params Contact[] contacts) => WriteAsync(tenant, db =>
    {
        db.AddRange(contacts);
        return Task.CompletedTask;
    });

    private static Contact Person(string tenant, string name, string? company = null, string? email = null, string? phone = null, string? code = null) =>
        new() { Id = Guid.CreateVersion7(), Tenant = tenant, Name = name, Company = company, Email = email, Phone = phone, Code = code };

    /// <summary>A search as the app's role reads it, in an operation's read-only transaction in <paramref name="tenant"/>'s scope.</summary>
    private static async Task<SearchPage<Contact>> SearchAsync(IHost host, string tenant, string text, int take = 20,
        Func<IQueryable<Contact>, IQueryable<Contact>>? filter = null, SearchTypos? typos = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
            .BeginAsync(new WorkScope(tenant, ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        var contacts = (filter ?? (q => q)).Invoke(scope.ServiceProvider.GetRequiredService<ContactsDb>().Set<Contact>());
        return await (typos is { } asked ? contacts.SearchAsync(text, take, asked, Ct) : contacts.SearchAsync(text, take, Ct));
    }

    private static string Names(SearchPage<Contact> page) => string.Join(", ", page.Rows.Select(c => c.Name));

    [Fact]
    public async Task Typos_prefixes_any_order_and_folded_case_accents_and_punctuation_find_the_record()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        await AddAsync(tenant,
            Person(tenant, "John Smith", "Acme"),
            Person(tenant, "José García", "F-150 Parts"),
            Person(tenant, "Mary O'Brien", "Globex"),
            Person(tenant, "Steven Brown", "Initech"));

        Assert.Equal("John Smith", Names(await SearchAsync(host, tenant, "jonh smth")));
        Assert.Equal("John Smith", Names(await SearchAsync(host, tenant, "smith joh")));
        Assert.Equal("John Smith", Names(await SearchAsync(host, tenant, "acme john")));
        Assert.Equal("José García", Names(await SearchAsync(host, tenant, "jose garcia")));
        Assert.Equal("José García", Names(await SearchAsync(host, tenant, "f150")));
        Assert.Equal("Mary O'Brien", Names(await SearchAsync(host, tenant, "obrien")));
        Assert.Equal("Steven Brown", Names(await SearchAsync(host, tenant, "stevn")));
        Assert.Empty((await SearchAsync(host, tenant, "zzz")).Rows);
        await host.StopAsync(Ct);
    }
    [Fact]
    public async Task A_transposition_is_one_mistake_and_a_word_forgives_by_its_length_never_a_digit()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        await AddAsync(tenant,
            Person(tenant, "John Smith"),
            Person(tenant, "Jo Ann"),
            Person(tenant, "Jan Novak"),
            Person(tenant, "Jonathan Pierce"),
            Person(tenant, "Unit F150"));

        // A swap of two letters is one mistake, so a four-letter word forgives it.
        Assert.Equal("John Smith", Names(await SearchAsync(host, tenant, "jhon smiht")));
        // None in a word of two letters: "jx" is no "jo".
        Assert.Empty((await SearchAsync(host, tenant, "jx ann")).Rows);
        // One in three to five letters, not two: "jen" is one from "jan", "jxx" two.
        Assert.Equal("Jan Novak", Names(await SearchAsync(host, tenant, "jen novak")));
        Assert.Empty((await SearchAsync(host, tenant, "jxx novak")).Rows);
        // Two beyond five: "jonatan" and "jonnatham" are within two of "jonathan".
        Assert.Equal("Jonathan Pierce", Names(await SearchAsync(host, tenant, "jonatan pierce")));
        Assert.Equal("Jonathan Pierce", Names(await SearchAsync(host, tenant, "jonnatham pierce")));
        // A digit is never forgiven.
        Assert.Empty((await SearchAsync(host, tenant, "f151 unit")).Rows);
        Assert.Equal("Unit F150", Names(await SearchAsync(host, tenant, "f150 unit")));
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// A digit of any script is a digit, as .NET's <see cref="char.IsDigit(char)"/> has it: a word holding one is found whole and
    /// never forgiven a mistake, whichever side holds it, and a phone is its digits of any script, full-width ones folded.
    /// </summary>
    [Fact]
    public async Task A_digit_of_any_script_is_never_forgiven_and_a_phone_is_its_digits_of_any_script()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        await AddAsync(tenant,
            Person(tenant, "Arabic ١٢٣٤"),
            Person(tenant, "Devanagari १२३४"),
            Person(tenant, "Mixed ab٣d"),
            Person(tenant, "Eastern", phone: "٤١٥ ٥٥٥ ٠١٢٣"),
            Person(tenant, "Wide", phone: "４１５ ５５５ ９８７６"));

        Assert.Equal("Arabic ١٢٣٤", Names(await SearchAsync(host, tenant, "١٢٣٤")));
        Assert.Empty((await SearchAsync(host, tenant, "١٢٣٥")).Rows);
        Assert.Empty((await SearchAsync(host, tenant, "१२३५")).Rows);
        Assert.Empty((await SearchAsync(host, tenant, "1234")).Rows);
        Assert.Empty((await SearchAsync(host, tenant, "abcd")).Rows);
        Assert.Equal("Mixed ab٣d", Names(await SearchAsync(host, tenant, "ab٣d")));
        Assert.Equal("Eastern", Names(await SearchAsync(host, tenant, "٥٥٥ ٠١٢٣")));
        Assert.Equal("Wide", Names(await SearchAsync(host, tenant, "(415) 555-9876")));
        Assert.Equal("Wide", Names(await SearchAsync(host, tenant, "（４１５）５５５－９８７６")));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task Best_first_an_identifier_then_the_exact_word_its_prefix_a_word_containing_it_and_a_typo_then_the_highest_key()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        // Ordered as Postgres orders a uuid, by its text, which isn't how a Guid compares.
        var ids = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).OrderBy(id => id.ToString(), StringComparer.Ordinal).ToArray();
        await AddAsync(tenant,
            new Contact { Id = ids[5], Tenant = tenant, Name = "Mark Typo", Company = "Smiht" },
            new Contact { Id = ids[4], Tenant = tenant, Name = "Mark Inside", Company = "Goldsmith" },
            new Contact { Id = ids[3], Tenant = tenant, Name = "Mark Prefix", Company = "Smithers" },
            new Contact { Id = ids[1], Tenant = tenant, Name = "Mark Exact B", Company = "Smith" },
            new Contact { Id = ids[0], Tenant = tenant, Name = "Mark Exact A", Company = "Smith" },
            new Contact { Id = ids[2], Tenant = tenant, Name = "Code Holder", Code = "SMITH" });

        Assert.Equal("Code Holder, Mark Exact B, Mark Exact A, Mark Prefix, Mark Inside, Mark Typo", Names(await SearchAsync(host, tenant, "smith")));
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// A call asks how many typos it forgives: none finds a word only as typed (whole, the last word's prefix, inside another), so
    /// "rob" isn't Bob, Roi or Ron; the declared strictness is what a call asking none, or a looser one, gets. The usual read asks
    /// none first and forgives typos only where that found nothing.
    /// </summary>
    [Fact]
    public async Task A_call_forgives_no_more_typos_than_it_asks_and_none_finds_only_what_was_typed()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        await AddAsync(tenant,
            Person(tenant, "Rob Stone"), Person(tenant, "Robert Ray"), Person(tenant, "Bob Hale"), Person(tenant, "Roi Kim"), Person(tenant, "Ron Cole"),
            Person(tenant, "John Park"));
        static string Sorted(SearchPage<Contact> page) => string.Join(", ", page.Rows.Select(c => c.Name).Order(StringComparer.Ordinal));

        Assert.Equal("Rob Stone, Robert Ray", Names(await SearchAsync(host, tenant, "rob", typos: SearchTypos.None)));
        // Three letters forgive nothing when fewer typos are asked.
        Assert.Equal("Rob Stone, Robert Ray", Names(await SearchAsync(host, tenant, "rob", typos: SearchTypos.Fewer)));
        Assert.Equal("Bob Hale, Rob Stone, Robert Ray, Roi Kim, Ron Cole", Sorted(await SearchAsync(host, tenant, "rob", typos: SearchTypos.Forgiven)));
        Assert.Equal("Bob Hale, Rob Stone, Robert Ray, Roi Kim, Ron Cole", Sorted(await SearchAsync(host, tenant, "rob")));
        // Typed as written first, then forgiven only where that found nothing.
        Assert.Empty((await SearchAsync(host, tenant, "jhon", typos: SearchTypos.None)).Rows);
        Assert.Equal("John Park", Names(await SearchAsync(host, tenant, "jhon")));

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var contacts = scope.ServiceProvider.GetRequiredService<ContactsDb>().Set<Contact>();
            var refused = Assert.Throws<ArgumentOutOfRangeException>(() => { _ = contacts.SearchAsync("rob", 20, (SearchTypos)7, Ct); });
            Assert.Equal("typos", refused.ParamName);
        }
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// A typo that keeps a word's first letter ranks above one that changes it: "jon" ranks John above Ron, though Ron's key comes
    /// first; a word the last one typed begins ranks above both.
    /// </summary>
    [Fact]
    public async Task A_typo_keeping_the_first_letter_ranks_above_one_changing_it()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).OrderBy(id => id.ToString(), StringComparer.Ordinal).ToArray();
        await AddAsync(tenant,
            new Contact { Id = ids[0], Tenant = tenant, Name = "Ron Cole" },
            new Contact { Id = ids[1], Tenant = tenant, Name = "John Park" },
            new Contact { Id = ids[2], Tenant = tenant, Name = "Mary Ann Smith-Jones" });

        var hits = await SearchProof.DirectAsync(postgres.App, "contacts", tenant, "jon");

        Assert.Equal([(ids[2].ToString(), 3), (ids[1].ToString(), 5), (ids[0].ToString(), 6)], hits.Select(h => (h.Key, h.Rank ?? -1)));
    }

    /// <summary>Called directly, a strictness Levee doesn't know is input it refuses (answered input.invalid); one it knows isn't.</summary>
    [Fact]
    public async Task Called_directly_a_strictness_levee_doesnt_know_is_refused_and_one_it_knows_answers()
    {
        await TablesAsync();
        var tenant = NewTenant();
        await AddAsync(tenant, Person(tenant, "Wanda Mills"));

        foreach (var typos in new[] { "forgiven", "fewer", "none" })
        {
            Assert.Equal(1, await DirectAsync(tenant, "wanda", typos: typos));
        }
        Assert.Equal(1, await DirectAsync(tenant, "wnada", typos: "forgiven"));
        Assert.Equal(0, await DirectAsync(tenant, "wnada", typos: "none"));
        foreach (var typos in new[] { "None", "loose", "" })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => DirectAsync(tenant, "wanda", typos: typos));
            Assert.Equal(LeveeSchema.SearchInputState, refused.SqlState);
        }
    }

    [Fact]
    public async Task An_identifier_matches_whole_by_its_own_normalisation_and_a_phone_by_its_end_from_seven_digits()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        var longest = new string('a', 240);
        await AddAsync(tenant,
            Person(tenant, "Dotted", email: "Jane.Doe@Acme.com"),
            Person(tenant, "Undotted", email: "janedoe@acme.com"),
            Person(tenant, "Plussed", email: "jane+news@acme.com"),
            Person(tenant, "Caller", phone: "+1 415 555 0123"),
            Person(tenant, "Ordered", code: "ORD-0012"),
            Person(tenant, "Long A", email: longest + "1@acme.com"),
            Person(tenant, "Long B", email: longest + "2@acme.com"));

        // Case is folded on the whole address; a dot or a plus keeps two addresses apart.
        Assert.Equal("Dotted", Names(await SearchAsync(host, tenant, "jane.doe@acme.com")));
        Assert.Equal("Undotted", Names(await SearchAsync(host, tenant, "JaneDoe@acme.com")));
        Assert.Equal("Plussed", Names(await SearchAsync(host, tenant, "jane+news@acme.com")));
        // Never fuzzy: one letter off finds no address.
        Assert.Empty((await SearchAsync(host, tenant, "jane.dot@acme.com")).Rows);
        // A phone whole, or by its end from seven digits; six digits need the whole number.
        Assert.Equal("Caller", Names(await SearchAsync(host, tenant, "+14155550123")));
        Assert.Equal("Caller", Names(await SearchAsync(host, tenant, "(415) 555-0123")));
        Assert.Equal("Caller", Names(await SearchAsync(host, tenant, "555-0123")));
        Assert.Empty((await SearchAsync(host, tenant, "55-0123")).Rows);
        Assert.Empty((await SearchAsync(host, tenant, "(415) 555-0124")).Rows);
        // A code's case and punctuation folded.
        Assert.Equal("Ordered", Names(await SearchAsync(host, tenant, "ord0012")));
        // Two long addresses differing past their first 240 characters stay two.
        Assert.Equal("Long A", Names(await SearchAsync(host, tenant, longest + "1@acme.com")));
        Assert.Equal("Long B", Names(await SearchAsync(host, tenant, longest + "2@acme.com")));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task Wildcards_and_escapes_are_text_and_a_blank_or_punctuation_only_search_finds_nothing()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        await AddAsync(tenant, Person(tenant, "Ann Lee"), Person(tenant, "Bo Lee"), Person(tenant, "50% Off Ltd"));

        foreach (var text in new[] { "%", "_", "\\", "%%", "_n", "", "   ", "---", "'\"!?" })
        {
            Assert.Empty((await SearchAsync(host, tenant, text)).Rows);
        }
        Assert.Equal("50% Off Ltd", Names(await SearchAsync(host, tenant, "50%")));
        await Assert.ThrowsAsync<ArgumentNullException>(() => SearchAsync(host, tenant, null!));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_search_past_its_limits_or_holding_a_nul_is_answered_input_invalid_through_the_dispatcher()
    {
        await TablesAsync();
        // Not started: the catalog's other probes name roots this context doesn't map, which start would refuse.
        using var host = Host(operations: true);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var tenant = NewTenant();
        var member = new Member("ada", tenant);
        await AddAsync(tenant, Person(tenant, "John Smith"));

        var found = await dispatcher.SendAsync(new SearchContacts(tenant, "jonh"), member, Ct);
        var long_ = await dispatcher.SendAsync(new SearchContacts(tenant, new string('a', 257)), member, Ct);
        var many = await dispatcher.SendAsync(new SearchContacts(tenant, "a b c d e f g h i"), member, Ct);
        var nul = await dispatcher.SendAsync(new SearchContacts(tenant, "jo\0hn"), member, Ct);

        Assert.Equal(["John Smith"], found.Value.Names);
        Assert.Equal(LeveeErrors.InvalidInput, long_.Error!.Code);
        Assert.Equal(LeveeErrors.InvalidInput, many.Error!.Code);
        Assert.Equal(LeveeErrors.InvalidInput, nul.Error!.Code);
    }

    /// <summary>
    /// The app's filter is applied before the page is taken: a common name whose first hundred candidates the filter drops, and
    /// whose next it keeps, finds that one.
    /// </summary>
    [Fact]
    public async Task The_apps_filter_is_applied_before_the_page_so_the_first_kept_candidate_past_a_hundred_dropped_is_found()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        await AddAsync(tenant, [.. Enumerable.Range(0, 150).Select(_ => new Contact { Id = Guid.CreateVersion7(), Tenant = tenant, Name = "John Smith", Active = false })]);
        var kept = await KeepAsync(tenant, 100);

        var page = await SearchAsync(host, tenant, "john smith", 20, q => q.Where(c => c.Active));

        Assert.Equal([kept], page.Rows.Select(c => c.Id));
        Assert.False(page.Truncated);
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// A row kept only past the first thousand candidates is found by reading on; a page full among them is the first the filters
    /// keep. Neither is truncated: every candidate was ranked.
    /// </summary>
    [Fact]
    public async Task Candidates_past_a_thousand_are_read_on_until_the_page_is_full_or_none_are_left()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var (capped, whole) = (NewTenant(), NewTenant());
        await AddAsync(capped, [.. Enumerable.Range(0, 1001).Select(_ => new Contact { Id = Guid.CreateVersion7(), Tenant = capped, Name = "Ana Reyes", Active = false })]);
        await AddAsync(whole, [.. Enumerable.Range(0, 1000).Select(_ => new Contact { Id = Guid.CreateVersion7(), Tenant = whole, Name = "Ana Reyes", Active = false })]);
        await KeepAsync(capped, 1000);
        await KeepAsync(whole, 999);

        var past = await SearchAsync(host, capped, "ana reyes", 20, q => q.Where(c => c.Active));
        var full = await SearchAsync(host, capped, "ana reyes", 20);
        var last = await SearchAsync(host, whole, "ana reyes", 20, q => q.Where(c => c.Active));
        var none = await SearchAsync(host, whole, "zzz", 20);

        Assert.Equal((1, false), (past.Rows.Count, past.Truncated));
        Assert.Equal((20, false), (full.Rows.Count, full.Truncated));
        Assert.Equal((1, false), (last.Rows.Count, last.Truncated));
        Assert.Equal((0, false), (none.Rows.Count, none.Truncated));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_typed_key_and_a_query_filter_of_the_contexts_are_one_search_tracked_or_not()
    {
        await TablesAsync();
        var commands = new SearchCommands();
        using var host = Host(o => o.AddInterceptors(commands));
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        var (kept, archived) = (new ContactCardId(Guid.CreateVersion7()), new ContactCardId(Guid.CreateVersion7()));
        await WriteAsync(tenant, db =>
        {
            db.AddRange(new ContactCard { Id = kept, Tenant = tenant, Name = "Rosa Parks" }, new ContactCard { Id = archived, Tenant = tenant, Name = "Rosa Parks", Archived = true });
            return Task.CompletedTask;
        });

        await using var scope = host.Services.CreateAsyncScope();
        await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
            .BeginAsync(new WorkScope(tenant, ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        var db = scope.ServiceProvider.GetRequiredService<ContactsDb>();
        var before = commands.Count;
        var tracked = await db.Set<ContactCard>().SearchAsync("rosa", 20, Ct);
        var searched = commands.Count - before;
        var untracked = await db.Set<ContactCard>().AsNoTracking().Where(c => c.Name != "x").SearchAsync("parks", 20, Ct);

        Assert.Equal(1, searched);
        Assert.Equal([kept], tracked.Rows.Select(c => c.Id));
        Assert.Equal(EntityState.Unchanged, db.Entry(tracked.Rows[0]).State);
        Assert.Equal([kept], untracked.Rows.Select(c => c.Id));
        Assert.Single(db.ChangeTracker.Entries<ContactCard>());
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_query_that_isnt_the_searched_set_filtered_is_refused_and_so_is_an_unsearched_set()
    {
        await TablesAsync();
        await using var db = Model();

        var ordered = Assert.Throws<InvalidOperationException>(() => { _ = db.Set<Contact>().OrderBy(c => c.Name).SearchAsync("x", 20, Ct); });
        var projected = Assert.Throws<InvalidOperationException>(() => { _ = db.Set<Contact>().Select(c => c).SearchAsync("x", 20, Ct); });
        Assert.Contains("Fix:", ordered.Message, StringComparison.Ordinal);
        Assert.Contains("Select", projected.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = db.Set<Contact>().SearchAsync("x", 101, Ct); });
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = db.Set<Contact>().SearchAsync("x", 0, Ct); });
    }

    /// <summary>
    /// What a word finds is held to an exhaustive reference over a small dictionary, short words and 64-letter ones among them:
    /// exactly the rows with a word equal to it, containing it (from three letters), or within its allowance of mistakes by
    /// optimal string alignment (none with a digit on either side). The candidate step misses none and adds none.
    /// </summary>
    [Fact]
    public async Task What_a_word_finds_is_exactly_what_an_exhaustive_reference_finds()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        var random = new Random(32);
        string Word(int length) => new([.. Enumerable.Range(0, length).Select(_ => "abcdeo"[random.Next(6)])]);
        var dictionary = new[] { "a", "ab", "ba", "abc", "acb", "bca", "x9", "ab12", "ab13" }
            .Concat(Enumerable.Range(0, 60).Select(i => Word(2 + (i % 9))))
            .Concat([new string('a', 64), new string('a', 63) + "b", "abcdefghij" + new string('o', 54)])
            .Distinct(StringComparer.Ordinal).ToArray();
        await AddAsync(tenant, [.. dictionary.Select(w => Person(tenant, $"{w} zzcommon"))]);
        string Edit(string w)
        {
            var i = random.Next(w.Length);
            return random.Next(4) switch
            {
                0 => w.Remove(i, 1),
                1 => w.Insert(i, "e"),
                2 => w[..i] + "d" + w[(i + 1)..],
                _ when w.Length > 1 && i + 1 < w.Length => w[..i] + w[i + 1] + w[i] + w[(i + 2)..],
                _ => w + "a",
            };
        }
        var queries = dictionary.Take(40).SelectMany(w => new[] { w, Edit(w), Edit(Edit(w)) })
            .Where(q => q.Length > 0 && q.Length <= 64).Distinct(StringComparer.Ordinal).ToArray();

        var wrong = new List<string>();
        foreach (var query in queries)
        {
            var expected = dictionary.Where(w => Matches(query, w)).Select(w => $"{w} zzcommon").Order(StringComparer.Ordinal).ToArray();
            // The word under test isn't the last, so no prefix of it is read: the last is a word every row has.
            var found = (await SearchAsync(host, tenant, $"{query} zzcommon", 100)).Rows.Select(c => c.Name).Order(StringComparer.Ordinal).ToArray();
            if (!expected.SequenceEqual(found, StringComparer.Ordinal))
            {
                wrong.Add($"{query}: expected [{string.Join(", ", expected)}], found [{string.Join(", ", found)}]");
            }
        }
        Assert.Equal("", string.Join("\n", wrong));
        await host.StopAsync(Ct);
    }

    private static bool Matches(string query, string word)
    {
        if (word == query || (query.Length >= 3 && word.Contains(query, StringComparison.Ordinal)))
        {
            return true;
        }
        var allowed = query.Any(char.IsDigit) ? 0 : query.Length <= 2 ? 0 : query.Length <= 5 ? 1 : 2;
        return allowed > 0 && !word.Any(char.IsDigit) && Distance(query, word) <= allowed;
    }

    /// <summary>Optimal string alignment: an insertion, a deletion, a substitution or a swap of two neighbours each one.</summary>
    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
        {
            d[i, 0] = i;
        }
        for (var j = 0; j <= b.Length; j++)
        {
            d[0, j] = j;
        }
        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            }
        }
        return d[a.Length, b.Length];
    }

    /// <summary>The function the app's role may call answers only what the table's policy shows that caller, whatever it asks.</summary>
    [Fact]
    public async Task Called_directly_the_search_answers_only_the_callers_scope_and_the_platform_every_scope()
    {
        await TablesAsync();
        var (tenant, other) = (NewTenant(), NewTenant());
        await AddAsync(tenant, Person(tenant, "Wanda Mills"));
        await AddAsync(other, Person(other, "Wanda Mills"));

        Assert.Equal(1, await DirectAsync(tenant, "wanda"));
        Assert.Equal(1, await DirectAsync(other, "wanda"));
        Assert.Equal(0, await DirectAsync("", "wanda"));
        Assert.Equal(0, await DirectAsync(NewTenant(), "wanda"));
        Assert.True(await DirectAsync(tenant, "wanda", platform: true) >= 2);
        // A member's transaction its membership didn't pin reads no scope.
        Assert.Equal(0, await DirectAsync(tenant, "wanda", membered: true));
    }

    /// <summary>Makes the tenant's row at <paramref name="offset"/> in the order ties fall, highest key first as Postgres orders it, the one its filter keeps.</summary>
    private async Task<Guid> KeepAsync(string tenant, int offset) => Guid.Parse(await postgres.TextAsync($"""
        update contacts set "Active" = true where "Id" = (select "Id" from contacts where "Tenant" = $1 order by "Id" desc offset {offset} limit 1) returning "Id"
        """, tenant));

    /// <summary>The hits <c>levee_search</c> answers the app's role directly, in a transaction set as <paramref name="scope"/>'s.</summary>
    private async Task<long> DirectAsync(string scope, string text, bool platform = false, bool membered = false, string? typos = null)
    {
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using var set = new NpgsqlCommand(
            "select set_config('levee.scope', $1, true), set_config('levee.platform', $2, true), set_config('levee.membered', $3, true)", connection, tx);
        set.Parameters.AddWithValue(scope);
        set.Parameters.AddWithValue(platform ? "on" : "off");
        set.Parameters.AddWithValue(membered ? "on" : "off");
        await set.ExecuteNonQueryAsync(Ct);
        await using var search = new NpgsqlCommand($"select count(*) from public.levee_search('contacts', $1, 1000{(typos is null ? "" : ", $2")})", connection, tx);
        search.Parameters.AddWithValue(text);
        if (typos is not null)
        {
            search.Parameters.AddWithValue(typos);
        }
        return (long)(await search.ExecuteScalarAsync(Ct))!;
    }

    private sealed class SearchCommands : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        private int _count;

        public int Count => _count;

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("levee_search", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _count);
            }
            return ValueTask.FromResult(result);
        }
    }
}
