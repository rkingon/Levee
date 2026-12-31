using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

internal readonly record struct StockNumber(long Value);

/// <summary>A vehicle found by its words, a model year and a stock number kept as numbers among them.</summary>
internal sealed class FieldVehicle
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; set; }

    public string? Serial { get; set; }

    public int? Year { get; set; }

    public StockNumber Stock { get; set; }

    public short? Doors { get; set; }
}

/// <summary>A person found by their name and phone as words, and by their phone and email whole.</summary>
internal sealed class FieldPerson
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; set; }

    public string? Email { get; set; }

    public string? Phone { get; set; }
}

/// <summary>A contact found by their email's words and by their email whole.</summary>
internal sealed class FieldContact
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public string? Email { get; set; }
}

/// <summary>A reference searched by its words, kept as text by one declaration and as a number by the next.</summary>
internal sealed class FieldReference
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public required string Ref { get; set; }
}

internal sealed class FieldNumberReference
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public int Ref { get; set; }
}

internal sealed class FieldsDb(DbContextOptions<FieldsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<FieldVehicle>(e =>
        {
            e.ToTable("field_vehicles");
            e.HasKey(v => v.Id);
            e.Property(v => v.Stock).HasConversion(s => s.Value, value => new StockNumber(value));
            e.HasSearch(s => s.Words(v => v.Name, v => v.Serial, v => v.Year, v => v.Stock, v => v.Doors));
        });
        modelBuilder.Entity<FieldPerson>(e =>
        {
            e.ToTable("field_people");
            e.HasKey(p => p.Id);
            e.HasSearch(s => s.Words(p => p.Name, p => p.Phone).Phone(p => p.Phone).Email(p => p.Email));
        });
        modelBuilder.Entity<FieldReference>(e =>
        {
            e.ToTable("field_references");
            e.HasKey(r => r.Id);
            e.HasSearch(s => s.Words(r => r.Ref));
        });
        modelBuilder.Entity<FieldContact>(e =>
        {
            e.ToTable("field_contacts");
            e.HasKey(c => c.Id);
            e.HasSearch(s => s.Words(c => c.Email).Email(c => c.Email));
        });
    }
}

/// <summary>The references declared again once their column is a number.</summary>
internal sealed class FieldsNumberedDb(DbContextOptions<FieldsNumberedDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<FieldNumberReference>(e =>
        {
            e.ToTable("field_references");
            e.HasKey(r => r.Id);
            e.HasSearch(s => s.Words(r => r.Ref));
        });
    }
}

/// <summary>
/// What a searched field may be: a whole number read as its digits (nullable, value-converted, of each width), and one column as
/// words and as an identifier at once; each found as the app's role, in its own scope, by a database owner that's no superuser.
/// </summary>
public sealed class SearchFieldsTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ProofDatabase> DatabaseAsync()
    {
        var (name, role) = ($"fields_{Guid.CreateVersion7():N}", $"fields_{Guid.CreateVersion7():N}"[..30]);
        await postgres.ExecuteAsync($"create role {role} login password 'owner' nosuperuser nobypassrls nocreaterole nocreatedb");
        await postgres.ExecuteAsync($"create database {name} owner {role}");
        var db = new ProofDatabase(name,
            new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name, Username = role, Password = "owner" }.ConnectionString,
            new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString,
            new NpgsqlConnectionStringBuilder(postgres.App) { Database = name }.ConnectionString);
        using var model = new FieldsDb(new DbContextOptionsBuilder<FieldsDb>().UseNpgsql("Host=localhost").Options);
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            {LeveeSchema.Sql}
            {SearchTests.Migration(null, model)}
            {LeveeSchema.Isolation("field_vehicles", "Tenant")}
            {LeveeSchema.Isolation("field_people", "Tenant")}
            {LeveeSchema.Isolation("field_references", "Tenant")}
            {LeveeSchema.Isolation("field_contacts", "Tenant")}
            {LeveeSchema.DeclaredSearch(SearchProof.ModelOf<FieldsDb>())}
            {LeveeSchema.Grants("app")}
            """);
        return db;
    }

    private static async Task<string[]> FoundAsync(ProofDatabase db, string table, string text, string tenant = "acme") =>
        [.. (await SearchProof.DirectAsync(db.App, table, tenant, text)).Where(h => h.Key is not null).Select(h => h.Key!)];

    /// <summary>
    /// A vehicle's name, serial number, model year, stock number and doors are its words: the typos people make in a make or a model are
    /// forgiven, a word with a digit never is, a number is found by its digits however it's punctuated, a serial number by its end, and an
    /// update that changes only a number moves its words.
    /// </summary>
    [Fact]
    public async Task Whole_numbers_are_words_by_their_digits_and_typos_in_makes_and_models_are_forgiven_never_in_a_word_with_a_digit()
    {
        var db = await DatabaseAsync();
        var ids = Enumerable.Range(0, 10).Select(_ => Guid.CreateVersion7()).ToArray();
        await SearchProof.AsPlatformAsync(db, $"""
            insert into field_vehicles ("Id", "Tenant", "Name", "Serial", "Year", "Stock", "Doors") values
              ('{ids[0]}', 'acme', 'Toyota Camry LE', '4T1BF1FK5CU123456', 2019, 22890, 4),
              ('{ids[1]}', 'acme', 'Toyota Corolla LE', null, 2021, 31007, null),
              ('{ids[2]}', 'acme', 'Honda Civic', null, 2018, 1, null),
              ('{ids[3]}', 'acme', 'BMW X5', null, null, 2, null),
              ('{ids[4]}', 'acme', 'Ford F-150 XLT', null, null, 3, null),
              ('{ids[5]}', 'acme', 'Ford F150 Raptor', null, null, 4, null),
              ('{ids[6]}', 'acme', 'Mazda CX-5', null, null, 5, null),
              ('{ids[7]}', 'acme', 'Mazda CX5 Touring', null, null, 6, null),
              ('{ids[8]}', 'acme', 'Unit T1234', null, null, 7, null),
              ('{ids[9]}', 'globex', 'Toyota Camry LE', '4T1BF1FK5CU123456', 2019, 22890, 4)
            """);
        string[] Of(params int[] rows) => [.. rows.Select(r => ids[r].ToString())];
        async Task<string[]> SortedAsync(string text) => [.. (await FoundAsync(db, "field_vehicles", text)).Order(StringComparer.Ordinal)];
        string[] Sorted(params int[] rows) => [.. Of(rows).Order(StringComparer.Ordinal)];

        Assert.Equal(Sorted(0, 1), await SortedAsync("toytoa"));
        Assert.Equal(Of(0), await FoundAsync(db, "field_vehicles", "camery"));
        Assert.Equal(Of(1), await FoundAsync(db, "field_vehicles", "corola le"));
        Assert.Equal(Of(2), await FoundAsync(db, "field_vehicles", "hnda"));
        Assert.Equal(Of(3), await FoundAsync(db, "field_vehicles", "bmv"));
        // F-150 is f150, f and 150; F150 is f150 alone.
        Assert.Equal(Sorted(4, 5), await SortedAsync("f150"));
        Assert.Equal(Sorted(4, 5), await SortedAsync("f-150"));
        // Typed apart, the words as typed first, then F150 by the two joined.
        Assert.Equal(Of(4, 5), await FoundAsync(db, "field_vehicles", "f 150"));
        Assert.Equal(Sorted(6, 7), await SortedAsync("cx5"));
        Assert.Equal(Of(6, 7), await FoundAsync(db, "field_vehicles", "cx 5"));
        // The stock number, an integer, by its digits whatever punctuates them; the year and the doors alike.
        Assert.Equal(Of(0), await FoundAsync(db, "field_vehicles", "22890"));
        Assert.Equal(Of(0), await FoundAsync(db, "field_vehicles", "22-890"));
        Assert.Equal(Of(0), await FoundAsync(db, "field_vehicles", "camry 2019 4"));
        // The end of a serial number, inside its word.
        Assert.Equal(Of(0), await FoundAsync(db, "field_vehicles", "123456"));
        // A word with a digit is never guessed.
        Assert.Equal(Of(8), await FoundAsync(db, "field_vehicles", "t1234"));
        Assert.Empty(await FoundAsync(db, "field_vehicles", "t1243"));
        Assert.Empty(await FoundAsync(db, "field_vehicles", "22891"));

        // An update of the number alone moves its words; one to null leaves none.
        await SearchProof.AsPlatformAsync(db, $"""
            update field_vehicles set "Stock" = 31008 where "Id" = '{ids[1]}';
            update field_vehicles set "Year" = null where "Id" = '{ids[0]}';
            update field_vehicles set "Doors" = 2 where "Id" = '{ids[2]}'
            """);
        Assert.Equal(Of(1), await FoundAsync(db, "field_vehicles", "31008"));
        Assert.Empty(await FoundAsync(db, "field_vehicles", "31007"));
        Assert.Empty(await FoundAsync(db, "field_vehicles", "camry 2019"));
        Assert.Equal(Of(2), await FoundAsync(db, "field_vehicles", "civic 2"));
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "field_vehicles"));
    }

    /// <summary>
    /// A phone searched as words and as a phone: typed whole it's found as the identifier, first; a part of it among a name's
    /// words, by its words. An address among the words is the row's email whole, though the email isn't searched as words; in
    /// another scope, the same name and address find nothing.
    /// </summary>
    [Fact]
    public async Task One_column_is_words_and_an_identifier_and_an_address_among_words_is_the_rows_email()
    {
        var db = await DatabaseAsync();
        var (jose, ruiz, other) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await SearchProof.AsPlatformAsync(db, $"""
            insert into field_people ("Id", "Tenant", "Name", "Phone", "Email") values
              ('{jose}', 'acme', 'José O''Connor', '+1 305-555-0134', 'J.OConnor@example.com'),
              ('{ruiz}', 'acme', 'Jose Ruiz', '+1 786-555-9999', 'jruiz@example.com')
            """);

        var whole = await SearchProof.DirectAsync(db.App, "field_people", "acme", "+1 305-555-0134");
        Assert.Equal((jose.ToString(), 0), (whole[0].Key, whole[0].Rank));
        Assert.Equal([jose.ToString()], await FoundAsync(db, "field_people", "jose 0134"));
        Assert.Equal([jose.ToString()], await FoundAsync(db, "field_people", "jose j.oconnor@example.com"));
        Assert.Equal([jose.ToString()], await FoundAsync(db, "field_people", "j.oconnor@example.com jose"));
        // A part of punctuation alone makes no word, and one folding into two makes two: the address is still the third.
        Assert.Equal([jose.ToString()], await FoundAsync(db, "field_people", "jose - j.oconnor@example.com"));
        Assert.Equal([jose.ToString()], await FoundAsync(db, "field_people", "jose\u00a8oconnor j.oconnor@example.com"));
        // An address that folds into two words is no address: its words are matched as words, and aren't the row's.
        Assert.Empty(await FoundAsync(db, "field_people", "jose j.oconnor@example.com\u00a8x"));
        // The address is the row's whole, never fuzzy, and never another row's.
        Assert.Empty(await FoundAsync(db, "field_people", "jose j.oconnor@example.co"));
        Assert.Empty(await FoundAsync(db, "field_people", "ruiz j.oconnor@example.com"));

        var before = await SearchProof.DirectAsync(db.App, "field_people", "acme", "jose j.oconnor@example.com");
        await SearchProof.AsPlatformAsync(db, $"""
            insert into field_people ("Id", "Tenant", "Name", "Phone", "Email") values ('{other}', 'globex', 'José O''Connor', '+1 305-555-0134', 'j.oconnor@example.com')
            """);
        Assert.Equal(before, await SearchProof.DirectAsync(db.App, "field_people", "acme", "jose j.oconnor@example.com"));
        Assert.Equal([other.ToString()], await FoundAsync(db, "field_people", "jose j.oconnor@example.com", "globex"));
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "field_people"));
    }

    /// <summary>
    /// An email searched as words and as an email: found whole, first, by the part before the @ as typed, and by any of its words, the
    /// domain's too, the last word typed a prefix.
    /// </summary>
    [Fact]
    public async Task An_email_as_words_and_an_email_is_found_whole_by_its_local_part_and_by_each_word_the_domains_too()
    {
        var db = await DatabaseAsync();
        var (maria, ana) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await SearchProof.AsPlatformAsync(db, $"""
            insert into field_contacts ("Id", "Tenant", "Email") values ('{maria}', 'acme', 'maria.garcia370@example.com'), ('{ana}', 'acme', 'ana@example.org')
            """);

        var whole = await SearchProof.DirectAsync(db.App, "field_contacts", "acme", "maria.garcia370@example.com");
        Assert.Equal((maria.ToString(), 0), (whole[0].Key, whole[0].Rank));
        Assert.Equal([maria.ToString()], await FoundAsync(db, "field_contacts", "maria.garcia"));
        Assert.Equal([maria.ToString()], await FoundAsync(db, "field_contacts", "maria"));
        Assert.Equal([maria.ToString()], await FoundAsync(db, "field_contacts", "garcia"));
        Assert.Equal(new[] { ana.ToString(), maria.ToString() }.Order(StringComparer.Ordinal), (await FoundAsync(db, "field_contacts", "example")).Order(StringComparer.Ordinal));
        Assert.Equal([maria.ToString()], await FoundAsync(db, "field_contacts", "co"));
    }

    /// <summary>
    /// A searched column whose type is changed from text to a number, its rows rewritten with no trigger: a Host's start names it,
    /// and the declaration replayed makes its words again, the number's digits alone. A generation an earlier build made, which
    /// records no types, read text alone, so it's made again too.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_searched_column_made_a_number_is_named_at_start_and_its_words_made_again_from_the_number(bool earlierBuild)
    {
        var db = await DatabaseAsync();
        var (padded, dashed) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await SearchProof.AsPlatformAsync(db, $"""
            insert into field_references ("Id", "Tenant", "Ref") values ('{padded}', 'acme', '0022'), ('{dashed}', 'acme', '22-890')
            """);
        if (earlierBuild)
        {
            await PostgresFixture.ExecuteOnAsync(db.Owner, "update levee_search_index set types = null where relation = 'field_references'::regclass");
        }
        var first = await SearchProof.TextAsync(db.Master, "select id from levee_search_index where relation = 'field_references'::regclass");
        Assert.Equal(1, await SearchProof.ScalarAsync(db.Master, $"select count(*) from levee_search_{first}_terms where term = '890'"));

        await PostgresFixture.ExecuteOnAsync(db.Owner, """
            alter table field_references alter column "Ref" type integer using regexp_replace("Ref", '\D', '', 'g')::integer
            """);
        var declared = Searches.Of(SearchProof.ModelOf<FieldsNumberedDb>()).Select(s => $"{s.Relation}|{s.Definition}").ToArray();
        var problems = await SearchProof.LinesAsync(db.App,
            $"select p from levee_search_problems(array[{string.Join(", ", declared.Select(d => $"'{d}'"))}], '{{}}') p");
        Assert.Contains("field_references: a searched column's type changed since its search was installed", problems);

        await PostgresFixture.ExecuteOnAsync(db.Owner, LeveeSchema.DeclaredSearch(SearchProof.ModelOf<FieldsNumberedDb>()));

        var made = await SearchProof.TextAsync(db.Master, "select id from levee_search_index where relation = 'field_references'::regclass");
        Assert.NotEqual(first, made);
        Assert.Equal("ready", await SearchProof.TextAsync(db.Master, $"select state from levee_search_index where id = {made}"));
        Assert.Empty(await SearchProof.LinesAsync(db.App,
            $"select p from levee_search_problems(array[{string.Join(", ", declared.Select(d => $"'{d}'"))}], '{{}}') p"));
        var exact = await SearchProof.DirectAsync(db.App, "field_references", "acme", "22");
        Assert.Equal((padded.ToString(), 2), (exact[0].Key, exact[0].Rank));
        Assert.Empty(await FoundAsync(db, "field_references", "0022"));
        Assert.Equal(0, await SearchProof.ScalarAsync(db.Master, $"select count(*) from levee_search_{made}_terms where term in ('890', '0022')"));
        Assert.Equal([dashed.ToString()], await FoundAsync(db, "field_references", "22890"));
    }
}
