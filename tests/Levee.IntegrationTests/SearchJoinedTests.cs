using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>Someone found by their name, a company, a product and a number, their phone among the words, their email whole.</summary>
internal sealed class JoinedRow
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; set; }

    public string? Company { get; set; }

    public string? Model { get; set; }

    public int? Number { get; set; }

    public string? Email { get; set; }

    public string? Phone { get; set; }
}

/// <summary>A contact found by the name of their email as words, and by their email whole.</summary>
internal sealed class JoinedContact
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public string? Email { get; set; }
}

internal sealed class JoinedDb(DbContextOptions<JoinedDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<JoinedRow>(e =>
        {
            e.ToTable("joined_rows");
            e.HasKey(r => r.Id);
            e.HasSearch(s => s.Words(r => r.Name, r => r.Company, r => r.Model, r => r.Number, r => r.Phone).Email(r => r.Email).Phone(r => r.Phone));
        });
        modelBuilder.Entity<JoinedContact>(e =>
        {
            e.ToTable("joined_contacts");
            e.HasKey(c => c.Id);
            // A nondeterministic collation, which no substring search may run under: the name is cut byte for byte.
            e.Property(c => c.Email).UseCollation("joined_ci");
            e.HasSearch(s => s.Email(c => c.Email, nameAsWords: true));
        });
    }
}

/// <summary>
/// A word typed as two of the row's (<c>goldfield</c> for Gold Field), or two typed as one of them (<c>studio 54</c> for Studio54), under
/// every strictness, ranked below the words as typed; never a code or a number guessed; and an email's name searched as words, its
/// domain not. Each as the app's role, in its own scope, on a database whose owner is no superuser.
/// </summary>
public sealed class SearchJoinedTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly string[] Strictnesses = ["none", "fewer", "forgiven"];

    private async Task<ProofDatabase> DatabaseAsync()
    {
        var (name, role) = ($"joined_{Guid.CreateVersion7():N}", $"joined_{Guid.CreateVersion7():N}"[..30]);
        await postgres.ExecuteAsync($"create role {role} login password 'owner' nosuperuser nobypassrls nocreaterole nocreatedb");
        await postgres.ExecuteAsync($"create database {name} owner {role}");
        var db = new ProofDatabase(name,
            new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name, Username = role, Password = "owner" }.ConnectionString,
            new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString,
            new NpgsqlConnectionStringBuilder(postgres.App) { Database = name }.ConnectionString);
        using var model = new JoinedDb(new DbContextOptionsBuilder<JoinedDb>().UseNpgsql("Host=localhost").Options);
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            {LeveeSchema.Sql}
            create collation joined_ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
            {SearchTests.Migration(null, model)}
            {LeveeSchema.Isolation("joined_rows", "Tenant")}
            {LeveeSchema.Isolation("joined_contacts", "Tenant")}
            {LeveeSchema.DeclaredSearch(SearchProof.ModelOf<JoinedDb>())}
            {LeveeSchema.Grants("app")}
            """);
        return db;
    }

    private static async Task<string[]> FoundAsync(ProofDatabase db, string table, string text, string? typos = null, string tenant = "acme") =>
        [.. (await SearchProof.DirectAsync(db.App, table, tenant, text, typos: typos)).Where(h => h.Key is not null).Select(h => h.Key!)];

    private static async Task<(string Key, int Rank)[]> RankedAsync(ProofDatabase db, string text, string? typos = null) =>
        [.. (await SearchProof.DirectAsync(db.App, "joined_rows", "acme", text, typos: typos)).Select(h => (h.Key!, h.Rank!.Value))];

    /// <summary>
    /// Each example, under none, fewer and forgiving typos alike: one typed word for two of the row's, across its fields, the second
    /// part a prefix as the last word; two typed words for one; and the row whose words are as typed always above.
    /// </summary>
    [Fact]
    public async Task A_word_typed_as_two_or_two_as_one_finds_the_row_under_every_strictness_below_the_words_as_typed()
    {
        var db = await DatabaseAsync();
        var ids = Enumerable.Range(0, 9).Select(_ => Guid.CreateVersion7()).ToArray();
        await SearchProof.AsPlatformAsync(db, $"""
            insert into joined_rows ("Id", "Tenant", "Name", "Company", "Model", "Number", "Email", "Phone") values
              ('{ids[0]}', 'acme', 'Ada Lovelace', null, 'Gold Field Holdings', 2019, 'ada@example.com', '+1 305-555-0134'),
              ('{ids[1]}', 'acme', 'Bo Diaz', null, 'Grand Suite', 1500, null, null),
              ('{ids[2]}', 'acme', 'Cy Young', null, 'Studio54 Records', null, null, null),
              ('{ids[3]}', 'acme', 'Mary Ann', 'John Lewis', null, null, null, null),
              ('{ids[4]}', 'acme', 'Maryann Smith', null, null, null, null, null),
              ('{ids[5]}', 'acme', 'Di Ross', null, 'Goldfield Partners', null, null, null),
              ('{ids[6]}', 'globex', 'Ada Lovelace', null, 'Gold Field Holdings', 2019, null, null),
              ('{ids[7]}', 'globex', 'Mary Ann', null, 'Goldfield', null, null, null),
              ('{ids[8]}', 'acme', 'Ed Ng', null, 'Suite', null, null, null)
            """);
        string[] Of(params int[] rows) => [.. rows.Select(r => ids[r].ToString())];

        foreach (var typos in Strictnesses)
        {
            // Split: gold + field, its words; Goldfield, the word as typed, first.
            Assert.Equal(Of(5, 0), await FoundAsync(db, "joined_rows", "goldfield", typos));
            // As someone types: the second part a prefix of three letters or more.
            Assert.Equal(Of(5, 0), await FoundAsync(db, "joined_rows", "goldfie", typos));
            // The number in a field of its own.
            Assert.Equal(Of(1), await FoundAsync(db, "joined_rows", "suite1500", typos));
            Assert.Equal(Of(1), await FoundAsync(db, "joined_rows", "suite150", typos));
            // Joined: two typed words for one of the row's, the words as typed first.
            Assert.Equal(Of(2), await FoundAsync(db, "joined_rows", "studio 54", typos));
            Assert.Equal(Of(0, 5), await FoundAsync(db, "joined_rows", "gold field", typos));
            Assert.Equal(Of(0, 5), await FoundAsync(db, "joined_rows", "gold fie", typos));
            Assert.Equal(Of(3, 4), await FoundAsync(db, "joined_rows", "mary ann", typos));
            Assert.Equal(Of(4, 3), await FoundAsync(db, "joined_rows", "maryann", typos));
            Assert.Equal(Of(4, 3), await FoundAsync(db, "joined_rows", "mary-ann", typos));
            // With other words, each still matched: a number, a name, an address among them, a phone's part.
            Assert.Equal(Of(0), await FoundAsync(db, "joined_rows", "goldfield holdings 2019", typos));
            Assert.Equal(Of(3), await FoundAsync(db, "joined_rows", "john maryann", typos));
            Assert.Equal(Of(0), await FoundAsync(db, "joined_rows", "goldfield ada@example.com", typos));
            Assert.Equal(Of(0), await FoundAsync(db, "joined_rows", "goldfield 0134", typos));
            Assert.Empty(await FoundAsync(db, "joined_rows", "goldfield partners holdings", typos));
        }
        // Split, joined and inside a word all score 2; the words as typed 0, a prefix 1.
        Assert.Equal([(ids[5].ToString(), 2), (ids[0].ToString(), 4)], await RankedAsync(db, "goldfield", "none"));
        Assert.Equal([(ids[5].ToString(), 3), (ids[0].ToString(), 4)], await RankedAsync(db, "goldfie", "none"));
        Assert.Equal([(ids[0].ToString(), 2), (ids[5].ToString(), 4)], await RankedAsync(db, "gold field", "none"));
        Assert.Equal([(ids[2].ToString(), 4)], await RankedAsync(db, "studio 54", "none"));
        Assert.Equal([(ids[0].ToString(), 4)], await RankedAsync(db, "goldfield holdings 2019", "none"));
        // In another scope, its own rows alone.
        Assert.Equal(Of(7, 6), await FoundAsync(db, "joined_rows", "goldfield", tenant: "globex"));
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "joined_rows"));
    }

    /// <summary>
    /// What may split and join: two parts of three characters or more, never two digits apart, four letters or more beside a digit,
    /// two words of the row; a join never between two digits nor past a word's 64 characters; each typed word used once. Under none,
    /// so a typo can't stand in, and each mode's own answer where one would.
    /// </summary>
    [Fact]
    public async Task A_code_or_a_number_is_never_guessed_and_each_typed_word_is_used_once()
    {
        var db = await DatabaseAsync();
        var ids = Enumerable.Range(0, 9).Select(_ => Guid.CreateVersion7()).ToArray();
        var long64 = new string('a', 63);
        await SearchProof.AsPlatformAsync(db, $"""
            insert into joined_rows ("Id", "Tenant", "Name", "Company", "Model", "Number") values
              ('{ids[0]}', 'acme', 'Unit T1234', null, null, 1243),
              ('{ids[1]}', 'acme', 'Lot 15', '00 Holdings', null, null),
              ('{ids[2]}', 'acme', 'Ord Smith', 'ORD-4275', null, 4589),
              ('{ids[3]}', 'acme', 'Ann Lee', null, null, null),
              ('{ids[4]}', 'acme', 'Gold Field', null, null, null),
              ('{ids[5]}', 'acme', 'Ab Cd', 'Bc', null, null),
              ('{ids[6]}', 'acme', '{long64}b', null, null, null),
              ('{ids[7]}', 'acme', 'Model 1500', null, null, null),
              ('{ids[8]}', 'acme', 'A𐐨b Field', null, null, null)
            """);
        string[] Of(params int[] rows) => [.. rows.Select(r => ids[r].ToString())];

        foreach (var typos in Strictnesses)
        {
            // A code is never split into a letter and a number found elsewhere, nor a number into two.
            Assert.Empty(await FoundAsync(db, "joined_rows", "t1243", typos));
            Assert.Empty(await FoundAsync(db, "joined_rows", "ord4589", typos));
            Assert.Empty(await FoundAsync(db, "joined_rows", "lot1500", typos));
            Assert.Equal(Of(7), await FoundAsync(db, "joined_rows", "1500", typos));
            // Two numbers typed apart are two, never one.
            Assert.Equal(Of(1), await FoundAsync(db, "joined_rows", "15 00", typos));
            Assert.Equal(Of(7), await FoundAsync(db, "joined_rows", "model1500", typos));
            // One word of the row is never both parts.
            Assert.Empty(await FoundAsync(db, "joined_rows", "annann", typos));
            Assert.Equal(Of(3), await FoundAsync(db, "joined_rows", "annlee", typos));
            // A part of a code point outside the basic plane counts as one character.
            Assert.Equal(Of(8), await FoundAsync(db, "joined_rows", "a𐐨bfield", typos));
            // Joined, past a word's 64 characters the second would count for nothing: not joined.
            Assert.Equal(Of(6), await FoundAsync(db, "joined_rows", $"{long64} b", typos));
            Assert.Empty(await FoundAsync(db, "joined_rows", $"{long64}b z", typos));
            Assert.Empty(await FoundAsync(db, "joined_rows", $"{long64}b bz", typos));
            // b can't be used for both joins: ab and bc, typed a b c, aren't the row.
            Assert.Empty(await FoundAsync(db, "joined_rows", "a b c", typos));
        }
        // The second part a prefix from three letters alone; forgiving, a typo of gold finds it all the same.
        Assert.Empty(await FoundAsync(db, "joined_rows", "goldfi", "none"));
        Assert.Equal(Of(4), await FoundAsync(db, "joined_rows", "goldfi", "forgiven"));
    }

    /// <summary>
    /// A word split or joined scores as a word found inside another: none first finds what's typed with every letter, and stops
    /// there, though forgiving would rank a row matching one word whole and the other with a typo above it.
    /// </summary>
    [Fact]
    public async Task None_first_finds_the_words_with_every_letter_typed_forgiving_ranks_a_typo_of_one_above_two_split()
    {
        var db = await DatabaseAsync();
        var (split, typo) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await SearchProof.AsPlatformAsync(db, $"""
            insert into joined_rows ("Id", "Tenant", "Name", "Model") values ('{split}', 'acme', 'Mary Ann', 'Gold Field'), ('{typo}', 'acme', 'Maryan', 'Goldfield')
            """);

        Assert.Equal([(split.ToString(), 6)], await RankedAsync(db, "goldfield maryann", "none"));
        Assert.Equal([(typo.ToString(), 5), (split.ToString(), 6)], await RankedAsync(db, "goldfield maryann", "forgiven"));
    }

    /// <summary>
    /// A split's or a join's words are the caller's scope's alone: another scope's better, higher-keyed match neither takes the one
    /// candidate asked for nor says there were more; the platform sees both.
    /// </summary>
    [Fact]
    public async Task Another_scopes_split_or_joined_words_take_no_place_among_a_scopes_candidates()
    {
        var db = await DatabaseAsync();
        var (mine, theirs, theirsJoined) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await SearchProof.AsPlatformAsync(db, $"""
            insert into joined_rows ("Id", "Tenant", "Name", "Model") values
              ('{mine}', 'acme', 'Ada', 'Gold Field'), ('{theirs}', 'globex', 'Bo', 'Goldfield'), ('{theirsJoined}', 'globex', 'Cy', 'Gold Field')
            """);

        Assert.Equal([new ProofHit(mine.ToString(), 4, false)], await SearchProof.DirectAsync(db.App, "joined_rows", "acme", "goldfield", limit: 1));
        Assert.Equal([new ProofHit(mine.ToString(), 4, false)], await SearchProof.DirectAsync(db.App, "joined_rows", "acme", "goldfield", limit: 1, function: "levee_search_uuid"));
        Assert.Equal([new ProofHit(mine.ToString(), 2, false)], await SearchProof.DirectAsync(db.App, "joined_rows", "acme", "gold field", limit: 1));
        Assert.Empty(await SearchProof.DirectAsync(db.App, "joined_rows", "acme", "bo goldfield"));
        Assert.Equal([theirs.ToString(), .. new[] { theirsJoined.ToString(), mine.ToString() }.OrderDescending(StringComparer.Ordinal)],
            (await SearchProof.DirectAsync(db.App, "joined_rows", null, "goldfield", platform: true)).Select(h => h.Key!));
    }

    /// <summary>
    /// More than a thousand rows found by a split, equal in rank, a filter keeping only the lowest keys: the page is read past the
    /// first thousand candidates, highest key first among those kept, full and not truncated; the first thousand alone say there
    /// were more.
    /// </summary>
    [Fact]
    public async Task Rows_found_by_a_split_past_the_first_thousand_fill_a_page_highest_key_first()
    {
        var db = await SearchProof.ManagedAsync(postgres);
        // In Postgres's order, their text's: two made in the same millisecond needn't be.
        var keys = Enumerable.Range(0, 1200).Select(_ => Guid.NewGuid()).OrderBy(k => k.ToString(), StringComparer.Ordinal).ToArray();
        await SearchProof.AsPlatformAsync(db, $"""
            insert into proof_rows ("Id", "Tenant", "Name", "Score") values {string.Join(", ", keys.Select((k, i) => $"('{k}', 'acme', 'Gold Field', {(i < 30 ? 1 : 0)})"))}
            """);

        var direct = await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "goldfield", limit: 1000);
        Assert.Equal(1000, direct.Count);
        Assert.All(direct, h => Assert.True(h.Truncated));
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var tx = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var scope = new NpgsqlCommand("select set_config('levee.scope', 'acme', true)", connection, tx))
        {
            await scope.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
        await using var context = new ProofDb(new DbContextOptionsBuilder<ProofDb>().UseNpgsql(connection).Options);
        await context.Database.UseTransactionAsync(tx, TestContext.Current.CancellationToken);
        var page = await context.Set<ProofRow>().AsNoTracking().Where(r => r.Score == 1).SearchAsync("goldfield", 20, SearchTypos.None, TestContext.Current.CancellationToken);

        Assert.False(page.Truncated);
        Assert.Equal(keys[..30].Reverse().Take(20), page.Rows.Select(r => r.Id));
    }

    /// <summary>
    /// An email's name as words: the part before its last @, cut at a +, found by its words and as typed, never by its domain's; the
    /// address still found whole, its tag kept; none for a value with no @; and its words gone once the address changes or is cleared.
    /// </summary>
    [Fact]
    public async Task An_emails_name_is_searched_as_words_its_domain_never_and_the_address_still_whole()
    {
        var db = await DatabaseAsync();
        var (maria, tagged, several, bare) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await SearchProof.AsPlatformAsync(db, $"""
            insert into joined_contacts ("Id", "Tenant", "Email") values
              ('{maria}', 'acme', 'Maria.Garcia370@Example.com'), ('{tagged}', 'acme', 'jo.smith+news@example.org'),
              ('{several}', 'acme', 'ana@dept+tag@host.net'), ('{bare}', 'acme', 'plainname')
            """);

        foreach (var text in new[] { "maria.garcia", "maria", "garcia", "mariag", "maria garcia", "garcia370" })
        {
            Assert.Equal([maria.ToString()], await FoundAsync(db, "joined_contacts", text, "none"));
        }
        foreach (var text in new[] { "example", "com", "co", "maria example" })
        {
            Assert.Empty(await FoundAsync(db, "joined_contacts", text));
        }
        var whole = await SearchProof.DirectAsync(db.App, "joined_contacts", "acme", "maria.garcia370@example.com");
        Assert.Equal((maria.ToString(), 0), (whole[0].Key, whole[0].Rank));
        // A tag routes mail and names no one; the address is found whole with it.
        Assert.Equal([tagged.ToString()], await FoundAsync(db, "joined_contacts", "jo.smith"));
        Assert.Empty(await FoundAsync(db, "joined_contacts", "news"));
        var withTag = await SearchProof.DirectAsync(db.App, "joined_contacts", "acme", "jo.smith+news@example.org");
        Assert.Equal((tagged.ToString(), 0), (withTag[0].Key, withTag[0].Rank));
        // The domain follows the last @.
        Assert.Equal([several.ToString()], await FoundAsync(db, "joined_contacts", "dept"));
        Assert.Empty(await FoundAsync(db, "joined_contacts", "tag"));
        Assert.Empty(await FoundAsync(db, "joined_contacts", "host"));
        // No @, no name: only the value whole.
        Assert.Empty(await FoundAsync(db, "joined_contacts", "plainnam"));
        Assert.Equal([bare.ToString()], await FoundAsync(db, "joined_contacts", "plainname"));
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "joined_contacts"));

        await SearchProof.AsPlatformAsync(db, $"""
            update joined_contacts set "Email" = 'mgarcia@example.com' where "Id" = '{maria}';
            update joined_contacts set "Email" = null where "Id" = '{tagged}'
            """);
        Assert.Empty(await FoundAsync(db, "joined_contacts", "maria"));
        Assert.Equal([maria.ToString()], await FoundAsync(db, "joined_contacts", "mgarcia"));
        Assert.Empty(await FoundAsync(db, "joined_contacts", "smith"));
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "joined_contacts"));
        Assert.Equal(0, await SearchProof.KeptAnywhereAsync(db.Master, "joined_contacts", "maria"));
    }
}
