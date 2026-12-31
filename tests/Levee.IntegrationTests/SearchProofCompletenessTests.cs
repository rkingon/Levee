using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// What a page holds, held to an exhaustive reference computed here from what docs/search.md says, on rows made at random from a
/// fixed seed: every query's page is the reference's best rows the filters keep, in its order, around and past the first thousand
/// candidates, and its Truncated says exactly whether the ceiling left out rows the filters keep.
/// </summary>
public sealed class SearchProofCompletenessTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Firsts = ["Maria", "María", "MARIA", "Mario", "Marie", "Jon", "John", "Jonh", "Joan", "Ana", "Anna", "Hannah", "Li", "Lee", "Leigh", "José", "Jose", "Zoë"];

    private static readonly string[] Lasts = ["Smith", "Smyth", "Smithers", "Goldsmith", "Garcia", "García", "O'Brien", "Obrien", "Brien", "Nguyen", "Ngyuen", "Ng",
        "Kowalski", "Kowalsky", "Müller", "Mueller", "Muller", "Smith-Jones", "Reyes", "Reyez", "Ann", "Maryann", "Star", "Goldfield"];

    private static readonly string[] Companies = ["Acme", "Acme Co.", "F-150 Parts", "F150", "Globex", "Initech", "Umbrella", "A&B", "50% Off", "Ltd_2", "Smith & Sons", "Ünited",
        "North Star", "Northstar", "Studio54", "Studio 54", "Suite", "Gold Field", "T1234"];

    private static readonly string[] Notes = ["allergy", "vip", "late payer", "2024", "q3", "prefers email", "smith referral", "anna's cousin", "1500", "unit 15 00"];

    private sealed record Made(Guid Id, string Tenant, string Name, string? Company, string? Note, string? Email, string? Phone, string? Code, int Score, bool Hidden);

    private static List<Made> Rows(Random random, string tenant, int count)
    {
        string? Maybe(double chance, Func<string> value) => random.NextDouble() < chance ? value() : null;
        var rows = new List<Made>();
        for (var i = 0; i < count; i++)
        {
            // Maria and her spellings are about half of every scope, so a search of her is capped.
            var first = random.NextDouble() < 0.42 ? Firsts[random.Next(3)] : Firsts[random.Next(Firsts.Length)];
            var digits = string.Concat(Enumerable.Range(0, 10).Select(_ => random.Next(10)));
            rows.Add(new Made(
                Guid.NewGuid(), tenant,
                $"{first} {Lasts[random.Next(Lasts.Length)]}",
                Maybe(0.7, () => Companies[random.Next(Companies.Length)]),
                Maybe(0.3, () => Notes[random.Next(Notes.Length)]),
                Maybe(0.6, () => $"{new string([.. first.Normalize(System.Text.NormalizationForm.FormD).Where(char.IsAsciiLetter)]).ToLowerInvariant()}{(random.Next(2) == 0 ? "." : "+")}{random.Next(30)}@ex{random.Next(3)}.test"),
                Maybe(0.6, () => random.Next(3) switch
                {
                    0 => $"+1 ({digits[..3]}) {digits[3..6]}-{digits[6..]}",
                    1 => $"{digits[..3]}.{digits[3..6]}.{digits[6..]}",
                    _ => digits,
                }),
                Maybe(0.5, () => $"ORD-{random.Next(40):D4}"),
                random.Next(1000),
                random.NextDouble() < 0.1));
        }
        return rows;
    }

    private static string Literal(string? value) => value is null ? "null" : $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    private static string Insert(IEnumerable<Made> rows) => string.Join("\n", rows.Chunk(500).Select(chunk => $"""
        insert into proof_rows ("Id", "Tenant", "Name", "Company", "Note", "Email", "Phone", "Code", "Score", "Hidden") values
        {string.Join(",\n", chunk.Select(r => $"('{r.Id}', '{r.Tenant}', {Literal(r.Name)}, {Literal(r.Company)}, {Literal(r.Note)}, {Literal(r.Email)}, {Literal(r.Phone)}, {Literal(r.Code)}, {r.Score}, {(r.Hidden ? "true" : "false")})"))};
        insert into proof_fewer ("Id", "Tenant", "Name", "Score") values
        {string.Join(",\n", chunk.Select(r => $"('{r.Id}', '{r.Tenant}', {Literal(r.Name)}, {r.Score})"))};
        """));

    private static string Edit(Random random, string word)
    {
        if (word.Length < 2)
        {
            return word + "a";
        }
        var i = random.Next(word.Length - 1);
        return random.Next(4) switch
        {
            0 => word.Remove(i, 1),
            1 => word.Insert(i, "e"),
            2 => word[..i] + "x" + word[(i + 1)..],
            _ => word[..i] + word[i + 1] + word[i] + word[(i + 2)..],
        };
    }

    private static List<string> Queries(Random random, List<Made> rows)
    {
        var vocabulary = Firsts.Concat(Lasts).Concat(Companies).Concat(Notes).SelectMany(v => v.Split(' ')).Distinct(StringComparer.Ordinal).ToArray();
        var queries = new List<string> { "maria", "mária", "maria smith", "mar", "ma", "m", "smith", "smi", "f150", "f-150", "f151", "ltd2", "2024", "2025",
            "obrien", "o'brien", "brien o", "jonh smith", "jhon", "ana", "anna", "hanah", "zoe", "ZOË", "muller", "mueller", "50%", "a&b", "sons smith",
            "smith-jones", "jones", "kowalsky", "ngyuen", "ng", "leigh", "reyes maria", "ünited", "united",
            // A word typed as two of the row's, or two as one.
            "northstar", "north star", "northsta", "north sta", "norths", "maryann", "mary ann", "mary-ann", "maria maryann", "studio 54", "studio54", "suite1500",
            "suite150", "goldfield", "gold field", "smithjones", "smith jones", "t1243", "t1234", "15 00", "1500", "annann", "star north", "smi thjones" };
        for (var i = 0; i < 70; i++)
        {
            var word = vocabulary[random.Next(vocabulary.Length)];
            queries.Add(random.Next(5) switch
            {
                0 => Edit(random, word),
                1 => word.Length > 2 ? word[..(2 + random.Next(word.Length - 2))] : word,
                2 => $"{vocabulary[random.Next(vocabulary.Length)]} {word}",
                3 => $"{Edit(random, word)} {vocabulary[random.Next(vocabulary.Length)][..2]}",
                _ => word.ToUpperInvariant(),
            });
        }
        foreach (var row in rows.Where(r => r.Email is not null || r.Phone is not null || r.Code is not null).OrderBy(_ => random.Next()).Take(25))
        {
            if (row.Email is not null)
            {
                queries.Add(random.Next(2) == 0 ? row.Email.ToUpperInvariant() : " " + row.Email + " ");
                // An address among the words: the row's email stands for it.
                queries.Add($"{row.Name.Split(' ')[0]} {row.Email}");
            }
            if (row.Phone is not null)
            {
                var digits = new string([.. row.Phone.Where(char.IsAsciiDigit)]);
                queries.Add(random.Next(3) switch { 0 => digits, 1 => digits[^7..], _ => digits[^6..] });
            }
            if (row.Code is not null)
            {
                queries.Add(row.Code.ToLowerInvariant().Replace("-", " ", StringComparison.Ordinal));
            }
        }
        return queries;
    }

    private sealed record Filter(string Name, Func<Made, bool> Keeps, Func<IQueryable<ProofRow>, IQueryable<ProofRow>> Apply);

    private static readonly Filter[] Filters =
    [
        new("none", _ => true, q => q),
        new("score % 3 = 0", r => r.Score % 3 == 0, q => q.Where(r => r.Score % 3 == 0)),
        new("score < 40", r => r.Score < 40, q => q.Where(r => r.Score < 40)),
        new("globex, score > 500", r => r.Company == "Globex" && r.Score > 500, q => q.Where(r => r.Company == "Globex").Where(r => r.Score > 500)),
        // Few or none kept: a broad search's page is read past the first thousand candidates.
        new("score > 990", r => r.Score > 990, q => q.Where(r => r.Score > 990)),
        new("score < 0", _ => false, q => q.Where(r => r.Score < 0)),
    ];

    /// <summary>The reference's page of <paramref name="text"/>, and how many of its rows lie past the first thousand candidates.</summary>
    private static (List<Guid> Page, bool Truncated, int Past) Expected(List<Made> rows, string tenant, string text, SearchTypos typos, bool identifiers, Func<Made, bool> keeps, bool queryFilter, int take)
    {
        var candidates = rows.Where(r => r.Tenant == tenant)
            .Select(r => (Row: r, Rank: SearchProof.Rank(text,
                identifiers ? [.. SearchProof.Words(r.Name), .. SearchProof.Words(r.Company), .. SearchProof.Words(r.Note)] : SearchProof.Words(r.Name),
                identifiers ? [("email", r.Email), ("phone", r.Phone), ("code", r.Code)] : [], typos)))
            .ToList();
        var (page, truncated) = SearchProof.Page(candidates, c => c.Row.Id, c => c.Rank, c => keeps(c.Row) && (!queryFilter || !c.Row.Hidden), take);
        return ([.. page.Select(p => p.Row.Row.Id)], truncated, page.Count(p => p.Position >= 1000));
    }

    /// <summary>
    /// Every query, under every filter (the context's query filter always on), at several page sizes, on a table forgiving typos
    /// and one forgiving fewer, each call asking a strictness of its own or none: the page and its Truncated are the reference's
    /// under the stricter of the declared and the asked, and asked again, the same.
    /// </summary>
    [Fact]
    public async Task Every_page_is_the_references_best_rows_the_filters_keep_past_the_first_thousand_and_never_truncated_short_of_the_ceiling()
    {
        var random = new Random(3200);
        var rows = Rows(random, "acme", 2600).Concat(Rows(random, "globex", 600)).ToList();
        var db = await SearchProof.ManagedAsync(postgres);
        await SearchProof.AsPlatformAsync(db, Insert(rows));
        var queries = Queries(random, rows);

        var wrong = new List<string>();
        var past = 0;
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, Ct);
        await using (var scope = new NpgsqlCommand("set transaction read only; select set_config('levee.scope', 'acme', true)", connection, tx))
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }
        await using var context = new ProofDb(new DbContextOptionsBuilder<ProofDb>().UseNpgsql(connection).Options);
        await context.Database.UseTransactionAsync(tx, Ct);
        var takes = new[] { 1, 7, 20, 100 };
        // Each query under one filter in turn; then the broadest under every filter.
        var asked = queries.Select((text, q) => (Text: text, Filter: Filters[q % Filters.Length], Take: takes[(q / Filters.Length) % takes.Length], Q: q))
            .Concat(new[] { "maria", "ma", "mar", "jon" }.SelectMany((text, i) => Filters.Select((filter, f) => (Text: text, Filter: filter, Take: takes[(i + f) % takes.Length], Q: queries.Count + i * Filters.Length + f))))
            .ToList();
        foreach (var (text, filter, take, q) in asked)
        {
            SearchTypos? strictness = (q / 3 % 4) switch { 0 => null, 1 => SearchTypos.Forgiven, 2 => SearchTypos.Fewer, _ => SearchTypos.None };
            Task<SearchPage<T>> SearchAsync<T>(IQueryable<T> query)
                where T : class => strictness is { } typos ? query.SearchAsync(text, take, typos, Ct) : query.SearchAsync(text, take, Ct);
            var page = await SearchAsync(filter.Apply(context.Set<ProofRow>().AsNoTracking()));
            var (expected, truncated, beyond) = Expected(rows, "acme", text, SearchProof.Stricter(SearchTypos.Forgiven, strictness), identifiers: true, filter.Keeps, queryFilter: true, take);
            past += beyond;
            if (!page.Rows.Select(r => r.Id).SequenceEqual(expected) || page.Truncated != truncated)
            {
                wrong.Add($"'{text}' [{filter.Name}, take {take}, asked {strictness?.ToString() ?? "nothing"}]: expected {expected.Count} truncated {truncated} [{string.Join(", ", expected.Take(5))}], "
                    + $"found {page.Rows.Count} truncated {page.Truncated} [{string.Join(", ", page.Rows.Take(5).Select(r => r.Id))}]");
            }
            var again = await SearchAsync(filter.Apply(context.Set<ProofRow>().AsNoTracking()));
            if (!again.Rows.Select(r => r.Id).SequenceEqual(page.Rows.Select(r => r.Id)))
            {
                wrong.Add($"'{text}' [{filter.Name}, take {take}]: asked again, another order");
            }

            var fewer = await SearchAsync(context.Set<ProofFewerRow>().AsNoTracking().Where(r => filter.Name != "score < 40" || r.Score < 40));
            var made = rows.ToDictionary(r => r.Id);
            var (expectedFewer, truncatedFewer, _) = Expected(rows, "acme", text, SearchProof.Stricter(SearchTypos.Fewer, strictness), identifiers: false,
                r => filter.Name != "score < 40" || r.Score < 40, queryFilter: false, take);
            if (!fewer.Rows.Select(r => r.Id).SequenceEqual(expectedFewer) || fewer.Truncated != truncatedFewer)
            {
                wrong.Add($"fewer '{text}' take {take}, asked {strictness?.ToString() ?? "nothing"}: expected {expectedFewer.Count} truncated {truncatedFewer} [{string.Join(", ", expectedFewer.Take(5).Select(id => made[id].Name))}], "
                    + $"found {fewer.Rows.Count} truncated {fewer.Truncated} [{string.Join(", ", fewer.Rows.Take(5).Select(r => r.Name))}]");
            }
        }
        await tx.RollbackAsync(Ct);

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        // Pages do hold rows past the first thousand candidates, so the steps past them are exercised.
        Assert.True(past >= 20, $"only {past} rows were found past the first thousand candidates");
    }
}
