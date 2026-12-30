using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// What a person types is data: never run as SQL, never read as a pattern, folded as every stored value is, and input past
/// Levee's limits or that no text holds answered input.invalid through the dispatcher.
/// </summary>
public sealed class SearchProofInputTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Stored =
    [
        "Ann Lee", "abc axc", "O'Brien\\Smith", "50% Off_Ltd", "$$ dollar $levee$ quote", "Robert'); drop table proof_rows;--",
        "José Composed", "Jose\u0301 Decomposed", "ＡＢＣ Fullwidth", "مرحبا بالعالم", "שלום\u200F עולם", "Zero\u200Dwidth",
        "\u202EevilRTL\u202C", "tab\there", "nbsp\u00A0split", "emoji 😀 face", "ctrl\u0001char", "back\\\\slash", "a.b*c+d?",
    ];

    private static readonly string[] Typed =
    [
        "'", "''", "\\", "\\'", "%", "_", "%_%", "a_c", "a%c", "ab%", ".*", "(a|b)*c", "[[:alpha:]]", "^$", "\\d+", "$$", "$levee$",
        "'); drop table proof_rows;--", "robert drop", "obrien\\smith", "o'brien", "brien smith", "50%", "off_ltd", "\\x41", "{1,2}", "*", "?", "+", "|",
        "\u0001", "\t", "\u007F", "\u00A0", "\u200F", "\uFEFF", "ＡＢＣ", "abc", "jose\u0301", "josé", "JOSE", "مرحبا", "مرحيا", "בالعالم", "שלום",
        "zerowidth", "zero\u200Dwidth", "width", "😀", "emoji 😀", "ctrl\u0001char", "ctrlchar", "evilrtl", "tab here", "nbsp split", "backslash",
        "a.b*c+d?", "abcd", "a.b", "*c+", "e\u0301", "dollar levee", "levee",
    ];

    private static string Literal(string value) => $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    /// <summary>
    /// Values full of quotes, backslashes, wildcards, regular expressions' metacharacters, dollar quotes, controls, combining marks,
    /// right-to-left text and its controls are stored and searched: every search answers exactly what the reference does (so no
    /// wildcard or pattern matched as one), and the table and what's kept of it are as a fresh fill of its rows would have them.
    /// </summary>
    [Fact]
    public async Task Typed_text_is_data_never_sql_or_a_pattern_and_is_folded_as_stored_values_are()
    {
        var db = await SearchProof.ManagedAsync(postgres);
        var ids = Stored.Select(_ => Guid.NewGuid()).ToArray();
        await SearchProof.AsPlatformAsync(db, $"""
            insert into proof_rows ("Id", "Tenant", "Name") values {string.Join(", ", Stored.Select((s, i) => $"('{ids[i]}', 'acme', {Literal(s)})"))};
            """);

        // Compared as docs/search.md orders them, best first and ties by the highest key, never by the numbers ranks happen to be.
        static string Grouped(IEnumerable<(string Key, int Rank)> hits) =>
            string.Join(" | ", hits.GroupBy(h => h.Rank).Select(g => string.Join(" ", g.Select(h => h.Key))));
        var wrong = new List<string>();
        foreach (var text in Typed)
        {
            var expected = Grouped(Stored.Select((s, i) => (Key: ids[i].ToString(), Rank: SearchProof.Rank(text, SearchProof.Words(s), [], SearchTypos.Forgiven)))
                .Where(r => r.Rank is not null).OrderBy(r => r.Rank).ThenByDescending(r => Guid.Parse(r.Key), Comparer<Guid>.Create(SearchProof.CompareKeys))
                .Select(r => (r.Key, r.Rank!.Value)));
            var found = Grouped((await SearchProof.DirectAsync(db.App, "proof_rows", "acme", text)).Select(h => (h.Key!, h.Rank!.Value)));
            if (expected != found)
            {
                wrong.Add($"'{Escape(text)}': expected [{Names(expected)}], found [{Names(found)}]");
            }
        }
        string Names(string grouped) => string.Join(" ", grouped.Split(' ').Select(k => k == "|" ? "|" : Escape(Stored[Array.IndexOf(ids, Guid.Parse(k))])));

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.Equal(Stored.Length, await SearchProof.ScalarAsync(db.Master, "select count(*) from proof_rows"));
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows"));
        // Folded alike: a decomposed accent, a composed one, and full-width letters are the letters they're written as.
        Assert.Equal(2, (await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "jose")).Count);
        Assert.Equal(2, (await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "abc")).GroupBy(h => h.Rank).First().Count());
    }

    private static string Escape(string text) => string.Concat(text.Select(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ? $"\\u{(int)c:X4}" : c.ToString()));

    /// <summary>
    /// A word written in digits other than ASCII's (Arabic-Indic, Persian, Devanagari) is a word with digits in it: found whole, and,
    /// as docs/search.md says of every word with a digit, never forgiven a mistake, whichever side holds the digit.
    /// </summary>
    [Fact]
    public async Task A_word_of_digits_in_any_script_is_found_whole_and_never_forgiven_a_mistake()
    {
        var db = await SearchProof.ManagedAsync(postgres);
        await SearchProof.AsPlatformAsync(db, """
            insert into proof_rows ("Id", "Tenant", "Name") values
              (gen_random_uuid(), 'acme', 'Invoice 1234'),
              (gen_random_uuid(), 'acme', 'Arabic ١٢٣٤'),
              (gen_random_uuid(), 'acme', 'Persian ۱۲۳۴'),
              (gen_random_uuid(), 'acme', 'Devanagari १२३४'),
              (gen_random_uuid(), 'acme', 'Mixed ab٣d');
            """);
        async Task<string> FoundAsync(string text) => string.Join(", ", await NamesAsync(db, text));

        Assert.Equal("Invoice 1234", await FoundAsync("1234"));
        Assert.Equal("Arabic ١٢٣٤", await FoundAsync("١٢٣٤"));
        Assert.Equal("Persian ۱۲۳۴", await FoundAsync("۱۲۳۴"));
        Assert.Equal("Devanagari १२३४", await FoundAsync("१२३४"));
        Assert.Equal("", await FoundAsync("1235"));
        Assert.Equal("", await FoundAsync("١٢٣٥"));
        Assert.Equal("", await FoundAsync("۱۲۳۵"));
        Assert.Equal("", await FoundAsync("१२३५"));
        // A stored word holding a digit is never reached by a mistake in a search of letters alone.
        Assert.Equal("", await FoundAsync("abcd"));
        Assert.Equal("Mixed ab٣d", await FoundAsync("ab٣d"));
    }

    private static async Task<List<string>> NamesAsync(ProofDatabase db, string text)
    {
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("select set_config('levee.scope', 'acme', true)", connection, tx))
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand("""
            select r."Name" from public.levee_search_uuid('proof_rows', $1, 1000) h join proof_rows r on r."Id" = h.key order by h.rank, r."Id"
            """, connection, tx);
        command.Parameters.AddWithValue(text);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var names = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            names.Add(reader.GetString(0));
        }
        return names;
    }

    private static readonly SemaphoreSlim Made = new(1, 1);

    private async Task ContactsAsync()
    {
        await Made.WaitAsync(Ct);
        try
        {
            if (await postgres.CountAsync("select count(*) from pg_class where relname = 'contacts'") == 0)
            {
                await using var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql(postgres.Owner).Options);
                await postgres.ExecuteAsync($"""
                    {SearchTests.Migration(null, db)}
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

    /// <summary>
    /// Through the dispatcher, what can't be a search's text (a NUL) and what's past Levee's limits (counted in
    /// characters, however many UTF-16 units each takes) is answered input.invalid; what's within them is answered.
    /// </summary>
    [Fact]
    public async Task Text_no_search_can_hold_or_past_the_limits_is_input_invalid_through_the_dispatcher_and_within_them_is_answered()
    {
        await ContactsAsync();
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddDbContext<ContactsDb>(o => o.UseNpgsql(postgres.App));
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddLeveePostgres<ContactsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        // Not started: the catalog's other probes name roots this context doesn't map, which start would refuse.
        using var host = builder.Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var tenant = $"t{Guid.CreateVersion7():N}";
        var member = new Member("ada", tenant);
        await postgres.ExecuteAsync($"""insert into contacts ("Id", "Tenant", "Name", "Active") values (gen_random_uuid(), '{tenant}', 'Éa Within', true)""");

        var answered = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["256 two-byte"] = new('é', 256),
            ["256 astral"] = string.Concat(Enumerable.Repeat("😀", 256)),
            ["8 words and punctuation"] = "a b c d e f g h % _ -",
            ["a word"] = "within",
            // Half a surrogate pair reaches Postgres as U+FFFD, which is punctuation like any.
            ["a lone surrogate"] = "with\uD800in",
        };
        var refused = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["a NUL"] = "with\0in",
            ["257 two-byte"] = new('é', 257),
            ["257 astral"] = string.Concat(Enumerable.Repeat("😀", 257)),
        };
        var wrong = new List<string>();
        foreach (var (what, text) in answered)
        {
            var result = await dispatcher.SendAsync(new SearchContacts(tenant, text), member, Ct);
            if (result.Error is { } error)
            {
                wrong.Add($"{what}: answered {error.Code} ({error.Message})");
            }
        }
        foreach (var (what, text) in refused)
        {
            var result = await dispatcher.SendAsync(new SearchContacts(tenant, text), member, Ct);
            if (result.Error?.Code != LeveeErrors.InvalidInput)
            {
                wrong.Add($"{what}: answered {result.Error?.Code ?? "a page"} ({result.Error?.Message}), not {LeveeErrors.InvalidInput}");
            }
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.Equal(["Éa Within"], (await dispatcher.SendAsync(new SearchContacts(tenant, "within"), member, Ct)).Value.Names);
    }
}
