using Levee.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>
/// How a word matches, at the edges docs/search.md draws: every strictness's allowance by length, a swap of neighbours as one
/// mistake, and long words, each held to the reference of what the documentation says.
/// </summary>
public sealed class SearchProofMatchingTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    /// <summary>Every word of one to ten letters, and its one- and two-mistake variants: each kind of mistake, and two swaps.</summary>
    private static (string[] Words, string[] Queries) Edges()
    {
        var words = Enumerable.Range(1, 10).Select(n => "abcdefghij"[..n]).ToArray();
        var queries = new HashSet<string>(StringComparer.Ordinal);
        foreach (var word in words)
        {
            queries.Add(word);
            for (var i = 0; i < word.Length; i++)
            {
                var substituted = word[..i] + "x" + word[(i + 1)..];
                queries.Add(substituted);
                queries.Add(word.Remove(i, 1));
                queries.Add(word.Insert(i, "y"));
                if (i + 3 < word.Length)
                {
                    // Two swaps apart: two allowed mistakes, four substitutions to a distance that doesn't know swaps.
                    queries.Add(word[..i] + word[i + 1] + word[i] + word[i + 3] + word[i + 2] + word[(i + 4)..]);
                }
                if (i + 1 < word.Length)
                {
                    queries.Add(word[..i] + word[i + 1] + word[i] + word[(i + 2)..]);
                    queries.Add(substituted[..(i + 1)] + "z" + substituted[(i + 2)..]);
                }
            }
        }
        queries.RemoveWhere(q => q.Length == 0);
        return (words, [.. queries.Order(StringComparer.Ordinal)]);
    }

    /// <summary>
    /// Forgiving, fewer and none, each declared and each asked by the call: what each word of one to ten letters, and each variant
    /// of it, finds is the reference's under the stricter of the two, read as a word that isn't the last (so no prefix is read).
    /// </summary>
    [Fact]
    public async Task Each_strictness_declared_or_asked_forgives_by_length_as_documented_the_stricter_holding_and_a_swap_is_one_mistake()
    {
        var db = await SearchProof.ManagedAsync(postgres);
        var (words, queries) = Edges();
        await SearchProof.AsPlatformAsync(db, $"""
            insert into proof_rows ("Id", "Tenant", "Name") values {string.Join(", ", words.Select(w => $"(gen_random_uuid(), 'acme', '{w} zzcommon')"))};
            insert into proof_fewer ("Id", "Tenant", "Name") values {string.Join(", ", words.Select(w => $"(gen_random_uuid(), 'acme', '{w} zzcommon')"))};
            """);

        var wrong = new List<string>();
        async Task CheckAsync(string table, SearchTypos declared)
        {
            var wordOf = (await SearchProof.LinesAsync(db.Master, $"""select "Id"::text, split_part("Name", ' ', 1) from {table}"""))
                .Select(l => l.Split('|')).ToDictionary(l => l[0], l => l[1], StringComparer.Ordinal);
            foreach (var asked in new SearchTypos?[] { null, SearchTypos.Forgiven, SearchTypos.Fewer, SearchTypos.None })
            {
                var typos = SearchProof.Stricter(declared, asked);
                foreach (var query in queries)
                {
                    var expected = words.Where(w => SearchProof.Rank($"{query} zzcommon", SearchProof.Words($"{w} zzcommon"), [], typos) is not null).Order(StringComparer.Ordinal);
                    var found = (await SearchProof.DirectAsync(db.App, table, "acme", $"{query} zzcommon", typos: asked?.ToString().ToLowerInvariant()))
                        .Select(h => wordOf[h.Key!]).Order(StringComparer.Ordinal);
                    if (!expected.SequenceEqual(found))
                    {
                        wrong.Add($"{table} ({declared}, asked {asked?.ToString() ?? "nothing"}) '{query}': expected [{string.Join(",", expected)}], found [{string.Join(",", found)}]");
                    }
                }
            }
        }
        await CheckAsync("proof_rows", SearchTypos.Forgiven);
        await CheckAsync("proof_fewer", SearchTypos.Fewer);
        await PostgresFixture.ExecuteOnAsync(db.Owner, LeveeSchema.DeclaredSearch(SearchProof.ModelOf<ProofStrictDb>()));
        await CheckAsync("proof_rows", SearchTypos.None);

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    /// <summary>
    /// A word is searched by its first 64 letters (docs/search.md): two words of 68 letters alike in those are found alike, by either
    /// typed whole; a part inside the first 64 finds them, one reaching past them finds nothing; and none of it errs or reaches
    /// another scope's row with the same word.
    /// </summary>
    [Fact]
    public async Task A_word_is_searched_by_its_first_64_letters_alone()
    {
        var db = await SearchProof.ManagedAsync(postgres);
        var stem = string.Concat(Enumerable.Repeat("abcdefgh", 8));
        var (one, two) = (Guid.NewGuid(), Guid.NewGuid());
        await SearchProof.AsPlatformAsync(db, $"""
            insert into proof_rows ("Id", "Tenant", "Name") values ('{one}', 'acme', '{stem}wxyz'), ('{two}', 'acme', '{stem}qrst'),
              (gen_random_uuid(), 'globex', '{stem}wxyz');
            """);
        string[] both = [.. new[] { one.ToString(), two.ToString() }.Order(StringComparer.Ordinal)];
        async Task<string[]> FoundAsync(string text) =>
            [.. (await SearchProof.DirectAsync(db.App, "proof_rows", "acme", text)).Select(h => h.Key!).Order(StringComparer.Ordinal)];

        Assert.Equal(both, await FoundAsync(stem + "wxyz"));
        Assert.Equal(both, await FoundAsync(stem + "qrst"));
        Assert.Equal(both, await FoundAsync("defghabcdefgh"));
        Assert.Empty(await FoundAsync("hwxyz"));
        Assert.Empty(await FoundAsync("wxyz"));
    }
}
