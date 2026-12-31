using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace Levee.IntegrationTests;

internal sealed class ProofRow
{
    public Guid Id { get; set; }

    public string? Tenant { get; set; }

    public required string Name { get; set; }

    public string? Company { get; set; }

    [Personal]
    public string? Note { get; set; }

    [Personal]
    public string? Email { get; set; }

    public string? Phone { get; set; }

    public string? Code { get; set; }

    public int Score { get; set; }

    public bool Hidden { get; set; }
}

internal sealed class ProofFewerRow
{
    public Guid Id { get; set; }

    public required string Tenant { get; set; }

    public required string Name { get; set; }

    public int Score { get; set; }
}

internal sealed class ProofTextRow
{
    public required string Id { get; set; }

    public required string Tenant { get; set; }

    public required string Name { get; set; }
}

internal sealed class ProofLongRow
{
    public long Id { get; set; }

    public required string Tenant { get; set; }

    public required string Name { get; set; }
}

/// <summary>
/// The tables the proof searches, each one scope's: <c>proof_rows</c> (every kind of field, a query filter of the context's),
/// <c>proof_fewer</c> (fewer typos), and a text-keyed and a bigint-keyed table. Each declaration below differs from
/// <see cref="ProofDb"/> in one way, over the same tables.
/// </summary>
internal abstract class ProofModel(DbContextOptions options) : DbContext(options)
{
    protected virtual bool Note => true;

    protected virtual bool Code => true;

    protected virtual SearchTypos Typos => SearchTypos.Forgiven;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<ProofRow>(e =>
        {
            e.ToTable("proof_rows");
            e.HasKey(r => r.Id);
            e.HasQueryFilter(r => !r.Hidden);
            e.HasSearch(s =>
            {
                if (Note)
                {
                    s.Words(r => r.Name, r => r.Company, r => r.Note);
                }
                else
                {
                    s.Words(r => r.Name, r => r.Company);
                }
                s.Email(r => r.Email).Phone(r => r.Phone).Typos(Typos);
                if (Code)
                {
                    s.Code(r => r.Code);
                }
            });
        });
        modelBuilder.Entity<ProofFewerRow>(e =>
        {
            e.ToTable("proof_fewer");
            e.HasKey(r => r.Id);
            e.HasSearch(s => s.Words(r => r.Name).Typos(SearchTypos.Fewer));
        });
        modelBuilder.Entity<ProofTextRow>(e =>
        {
            e.ToTable("proof_text");
            e.HasKey(r => r.Id);
            e.HasSearch(s => s.Words(r => r.Name));
        });
        modelBuilder.Entity<ProofLongRow>(e =>
        {
            e.ToTable("proof_long");
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).ValueGeneratedNever();
            e.HasSearch(s => s.Words(r => r.Name));
        });
    }
}

internal sealed class ProofDb(DbContextOptions<ProofDb> options) : ProofModel(options);

/// <summary>The note, a personal field, searched no more.</summary>
internal sealed class ProofWithoutNoteDb(DbContextOptions<ProofWithoutNoteDb> options) : ProofModel(options)
{
    protected override bool Note => false;
}

/// <summary>The code searched no more: its personal fields kept, in a new generation.</summary>
internal sealed class ProofWithoutCodeDb(DbContextOptions<ProofWithoutCodeDb> options) : ProofModel(options)
{
    protected override bool Code => false;
}

/// <summary>No typo forgiven: what's stored is the same, so the same generation answers.</summary>
internal sealed class ProofStrictDb(DbContextOptions<ProofStrictDb> options) : ProofModel(options)
{
    protected override SearchTypos Typos => SearchTypos.None;
}

/// <summary>A database of its own whose schema's owner is no superuser, as a managed host has it, so row-level security binds it.</summary>
internal sealed record ProofDatabase(string Name, string Owner, string Master, string App);

/// <summary>One answer of <c>levee_search</c>, as the app's role reads it.</summary>
internal sealed record ProofHit(string? Key, int? Rank, bool Truncated);

/// <summary>
/// What the proof stands on: a managed database, the app's role's direct reads, and an exhaustive reference of what docs/search.md
/// says a search matches and how it ranks, written from the documentation, never from Levee's SQL.
/// </summary>
internal static class SearchProof
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static IModel ModelOf<TContext>()
        where TContext : DbContext
    {
        using var db = (TContext)Activator.CreateInstance(typeof(TContext), new DbContextOptionsBuilder<TContext>().UseNpgsql("Host=localhost").Options)!;
        return db.GetService<IDesignTimeModel>().Model;
    }

    public static string Tables()
    {
        using var db = new ProofDb(new DbContextOptionsBuilder<ProofDb>().UseNpgsql("Host=localhost").Options);
        return $"""
            {SearchTests.Migration(null, db)}
            alter table proof_rows alter column "Score" set default 0, alter column "Hidden" set default false;
            alter table proof_fewer alter column "Score" set default 0;
            {LeveeSchema.Isolation("proof_rows", "Tenant")}
            {LeveeSchema.Isolation("proof_fewer", "Tenant")}
            {LeveeSchema.Isolation("proof_text", "Tenant")}
            {LeveeSchema.Isolation("proof_long", "Tenant")}
            """;
    }

    /// <summary>
    /// A database owned by a role that's no superuser and doesn't bypass row-level security: Levee's schema, the proof's tables,
    /// <paramref name="between"/> (rows to search, as the owner, before the search is installed), the search, and the grants.
    /// </summary>
    public static async Task<ProofDatabase> ManagedAsync(PostgresFixture postgres, string between = "", bool search = true)
    {
        var (name, role) = ($"proof_{Guid.CreateVersion7():N}", $"proof_{Guid.CreateVersion7():N}"[..30]);
        await postgres.ExecuteAsync($"create role {role} login password 'owner' nosuperuser nobypassrls nocreaterole nocreatedb");
        await postgres.ExecuteAsync($"create database {name} owner {role}");
        var database = new ProofDatabase(name,
            new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name, Username = role, Password = "owner" }.ConnectionString,
            new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString,
            new NpgsqlConnectionStringBuilder(postgres.App) { Database = name }.ConnectionString);
        await PostgresFixture.ExecuteOnAsync(database.Owner, $"{LeveeSchema.Sql}\n{Tables()}\n{between}");
        if (search)
        {
            await PostgresFixture.ExecuteOnAsync(database.Owner, LeveeSchema.DeclaredSearch(ModelOf<ProofDb>()));
        }
        await PostgresFixture.ExecuteOnAsync(database.Owner, LeveeSchema.Grants("app"));
        return database;
    }

    /// <summary>As the app's role, in one platform transaction that writes every scope: its triggers run as they do for the app.</summary>
    public static Task AsPlatformAsync(ProofDatabase db, string sql) =>
        PostgresFixture.ExecuteOnAsync(db.App, $"begin; select set_config('levee.platform', 'on', true);\n{sql};\ncommit;");

    /// <summary>
    /// What <c>levee_search</c> answers the app's role, in a transaction whose settings are those given: a null scope sets
    /// none, so the transaction starts with no scope at all.
    /// </summary>
    public static async Task<IReadOnlyList<ProofHit>> DirectAsync(string app, string table, string? scope, string text, int? limit = 1000,
        bool platform = false, bool membered = false, string function = "levee_search", System.Data.IsolationLevel isolation = System.Data.IsolationLevel.ReadCommitted,
        string? typos = null)
    {
        await using var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(isolation, Ct);
        return await DirectAsync(connection, tx, table, scope, text, limit, platform, membered, function, typos);
    }

    /// <param name="typos">The strictness the call asks, as <c>levee_search</c>'s fourth argument; null asks none, so the declared one holds.</param>
    public static async Task<IReadOnlyList<ProofHit>> DirectAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string table, string? scope, string text,
        int? limit = 1000, bool platform = false, bool membered = false, string function = "levee_search", string? typos = null)
    {
        await using (var set = new NpgsqlCommand(
            "select set_config('levee.platform', $1, true), set_config('levee.membered', $2, true)" + (scope is null ? "" : ", set_config('levee.scope', $3, true)"), connection, tx))
        {
            set.Parameters.AddWithValue(platform ? "on" : "off");
            set.Parameters.AddWithValue(membered ? "on" : "off");
            if (scope is not null)
            {
                set.Parameters.AddWithValue(scope);
            }
            await set.ExecuteNonQueryAsync(Ct);
        }
        var regclass = function == "levee_search" ? "::regclass" : "";
        await using var search = new NpgsqlCommand($"select key::text, rank, truncated from public.{function}($1{regclass}, $2, $3{(typos is null ? "" : ", $4")})", connection, tx);
        search.Parameters.AddWithValue(table);
        search.Parameters.AddWithValue(text);
        search.Parameters.Add(new NpgsqlParameter { Value = limit is null ? DBNull.Value : limit.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Integer });
        if (typos is not null)
        {
            search.Parameters.AddWithValue(typos);
        }
        var hits = new List<ProofHit>();
        await using var reader = await search.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            hits.Add(new ProofHit(reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetInt32(1), reader.GetBoolean(2)));
        }
        return hits;
    }

    public static async Task<long> ScalarAsync(string connection, string sql, params object[] parameters)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, c);
        foreach (var p in parameters)
        {
            command.Parameters.AddWithValue(p);
        }
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture);
    }

    public static async Task<string> TextAsync(string connection, string sql, params object[] parameters)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, c);
        foreach (var p in parameters)
        {
            command.Parameters.AddWithValue(p);
        }
        return (await command.ExecuteScalarAsync(Ct))?.ToString() ?? "";
    }

    public static async Task<List<string>> LinesAsync(string connection, string sql)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, c);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var lines = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            lines.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
        }
        return lines;
    }

    // ---- What docs/search.md says, as code: the oracle every answer is compared with. ----

    /// <summary>Lower case, accents dropped by Unicode compatibility decomposition.</summary>
    public static string Fold(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormKD);
        var kept = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (c is < '\u0300' or > '\u036f')
            {
                kept.Append(c);
            }
        }
        return kept.ToString().ToLowerInvariant();
    }

    private static string Alnum(string part) => new([.. part.Where(char.IsLetterOrDigit)]);

    private static string Clip(string word) => word.Length > 64 ? word[..64] : word;

    /// <summary>
    /// A field's words: each whitespace-separated part, folded, its punctuation dropped; a part punctuation split kept whole and as
    /// each run of letters and digits.
    /// </summary>
    public static HashSet<string> Words(string? value)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        if (value is null)
        {
            return words;
        }
        foreach (var part in Fold(value).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var whole = Clip(Alnum(part));
            if (whole.Length > 0)
            {
                words.Add(whole);
            }
            if (part.Any(c => !char.IsLetterOrDigit(c)))
            {
                var run = new StringBuilder();
                foreach (var c in part.Append(' '))
                {
                    if (char.IsLetterOrDigit(c))
                    {
                        run.Append(c);
                    }
                    else if (run.Length > 0)
                    {
                        words.Add(Clip(run.ToString()));
                        run.Clear();
                    }
                }
            }
        }
        return words;
    }

    /// <summary>A search's words, in the order typed.</summary>
    public static List<string> Tokens(string text) =>
        [.. Fold(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(p => Clip(Alnum(p))).Where(w => w.Length > 0)];

    /// <summary>
    /// Each of a search's words as the email its part was typed as: a part holding an @ that makes that one word, whole, as an email
    /// is stored; null for every other.
    /// </summary>
    public static List<string?> TokenEmails(string text)
    {
        var emails = new List<string?>();
        foreach (var part in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var words = Tokens(part).Count;
            emails.AddRange(Enumerable.Repeat(words == 1 && part.Contains('@', StringComparison.Ordinal) ? Identifier("email", part) : null, words));
        }
        return emails;
    }

    /// <summary>The stricter of what a table declares and what a call asks: a call never loosens the declaration.</summary>
    public static SearchTypos Stricter(SearchTypos declared, SearchTypos? asked) => asked is { } a && a > declared ? a : declared;

    /// <summary>An identifier as matched: an email trimmed and its case folded, whole; a code folded, letters and digits only; a phone's digits.</summary>
    public static string? Identifier(string kind, string? value)
    {
        if (value is null)
        {
            return null;
        }
        var v = kind switch
        {
            "email" => value.Trim(' ').ToLowerInvariant(),
            "phone" => new string([.. value.Where(c => c is >= '0' and <= '9').Reverse()]),
            _ => Alnum(Fold(value)),
        };
        if (v.Length == 0)
        {
            return null;
        }
        if ((kind == "phone" && v.Length > 32) || v.Length > 256)
        {
            return v[..Math.Min(200, v.Length)] + "#" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(v)));
        }
        return v;
    }

    /// <summary>How many mistakes a search's word forgives: none with a digit in it; otherwise by its length and the strictness.</summary>
    public static int Allowance(string token, SearchTypos typos) =>
        token.Any(char.IsDigit) || typos == SearchTypos.None ? 0
        : typos == SearchTypos.Fewer ? token.Length <= 4 ? 0 : token.Length <= 8 ? 1 : 2
        : token.Length <= 2 ? 0 : token.Length <= 5 ? 1 : 2;

    /// <summary>Optimal string alignment: an insertion, a deletion, a substitution or a swap of two neighbours each one.</summary>
    public static int Distance(string a, string b)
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

    /// <summary>
    /// How well one search word matches one stored word: exact 0, the last word's prefix 1, inside it 2, a typo 1 + 2 per mistake,
    /// and 1 more where its first letter isn't the word's; null for none.
    /// </summary>
    public static int? Score(string token, bool last, string word, SearchTypos typos)
    {
        if (word == token)
        {
            return 0;
        }
        int? best = null;
        if (last && token.Length >= 2 && word.StartsWith(token, StringComparison.Ordinal))
        {
            best = 1;
        }
        if (token.Length >= 3 && word.Contains(token, StringComparison.Ordinal))
        {
            best ??= 2;
        }
        var allowed = Allowance(token, typos);
        if (best is null && allowed > 0 && !word.Any(char.IsDigit) && Math.Abs(word.Length - token.Length) <= allowed)
        {
            var mistakes = Distance(word, token);
            if (mistakes <= allowed)
            {
                best = 1 + (2 * mistakes) + (word[0] == token[0] ? 0 : 1);
            }
        }
        return best;
    }

    /// <summary>
    /// Whether a typed word is two of the row's words typed as one: its first part and the rest, two words, each of three characters or more,
    /// never cut between two digits, and the letters' side of four or more where letters meet digits; the rest a prefix as the last word.
    /// </summary>
    public static bool Split(string token, bool last, IReadOnlyCollection<string> words)
    {
        var runes = token.EnumerateRunes().ToArray();
        for (var n = 3; n <= runes.Length - 3; n++)
        {
            var (before, after) = (Rune.IsDigit(runes[n - 1]), Rune.IsDigit(runes[n]));
            if ((before && after) || (before != after && (before ? runes.Length - n : n) < 4))
            {
                continue;
            }
            var (a, b) = (string.Concat(runes[..n]), string.Concat(runes[n..]));
            if (words.Contains(a) && words.Any(w => w != a && (w == b || (last && w.StartsWith(b, StringComparison.Ordinal)))))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Whether two neighbouring typed words are one of the row's words typed as two: never joined between two digits nor past a word's
    /// 64 characters, the whole word, or its prefix where the second is the last word and could be one alone.
    /// </summary>
    public static bool Joined(string first, string second, bool secondLast, IReadOnlyCollection<string> words)
    {
        if ((Rune.IsDigit(first.EnumerateRunes().Last()) && Rune.IsDigit(second.EnumerateRunes().First()))
            || first.EnumerateRunes().Count() + second.EnumerateRunes().Count() > 64)
        {
            return false;
        }
        var joined = first + second;
        return words.Contains(joined) || (secondLast && second.EnumerateRunes().Count() >= 2 && words.Any(w => w.StartsWith(joined, StringComparison.Ordinal)));
    }

    /// <summary>The part of an address before its last <c>@</c>, cut at its first <c>+</c>; null without an <c>@</c>.</summary>
    public static string? EmailName(string? value) =>
        value?.LastIndexOf('@') is >= 0 and var at ? value[..at].Split('+')[0] : null;

    /// <summary>
    /// The rank a search gives a row, or null where it doesn't find it: an identifier whole 0, a phone's end 1, else 2 plus each word's
    /// score at its best across every word of every words field (a word split in two 2) or two neighbours joined into one word for 2,
    /// whichever covers every word once for least, a word of several typed as the row's email scoring 0.
    /// </summary>
    public static int? Rank(string text, IReadOnlyCollection<string> words, IReadOnlyList<(string Kind, string? Value)> identifiers, SearchTypos typos)
    {
        var tokens = Tokens(text);
        if (tokens.Count == 0)
        {
            return null;
        }
        int? rank = null;
        var emails = tokens.Count > 1 && text.Contains('@', StringComparison.Ordinal) ? TokenEmails(text) : null;
        var addresses = identifiers.Where(i => i.Kind == "email").Select(i => Identifier("email", i.Value)).Where(e => e is not null).ToHashSet(StringComparer.Ordinal);
        var last = tokens.Count - 1;
        // The cheapest way to cover every typed word once: each by a match of its own, or two neighbours by one joined word for 2.
        var cover = new int?[tokens.Count + 1];
        cover[0] = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var best = words.Select(w => Score(tokens[i], i == last, w, typos)).Where(s => s is not null).Min();
            if (best is null or > 2 && Split(tokens[i], i == last, words))
            {
                best = 2;
            }
            if (emails is not null && emails[i] is { } email && addresses.Contains(email))
            {
                best = 0;
            }
            cover[i + 1] = cover[i] + best;
            if (i > 0 && cover[i - 1] is { } before && Joined(tokens[i - 1], tokens[i], i == last, words) && (cover[i + 1] is null || before + 2 < cover[i + 1]))
            {
                cover[i + 1] = before + 2;
            }
        }
        if (cover[tokens.Count] is { } cost)
        {
            rank = 2 + cost;
        }
        var phone = System.Text.RegularExpressions.Regex.IsMatch(text, @"^[\s0-9+().-]+$") ? Identifier("phone", text) : null;
        foreach (var (kind, value) in identifiers)
        {
            var stored = Identifier(kind, value);
            if (stored is null)
            {
                continue;
            }
            if (kind == "phone")
            {
                if (phone is not null && phone == stored)
                {
                    rank = 0;
                }
                else if (phone is not null && phone.Length is >= 7 and <= 32 && stored.StartsWith(phone, StringComparison.Ordinal))
                {
                    rank = Math.Min(rank ?? 1, 1);
                }
            }
            else if (Identifier(kind, text) == stored)
            {
                rank = 0;
            }
        }
        return rank;
    }

    /// <summary>Postgres's order of uuids: their bytes, which is their text's.</summary>
    public static int CompareKeys(Guid a, Guid b) => string.CompareOrdinal(a.ToString(), b.ToString());

    /// <summary>The most candidates a search ranks before its page is said to be truncated.</summary>
    public const int Ceiling = 100_000;

    /// <summary>
    /// A page as docs/search.md says it's taken: every candidate (a row <paramref name="rank"/> finds) by rank then the highest key,
    /// the first <paramref name="take"/> of the best <see cref="Ceiling"/> that <paramref name="keeps"/> keeps, each with its place
    /// among the candidates; truncated where they're fewer than <paramref name="take"/> and candidates were left past the ceiling.
    /// </summary>
    public static (List<(T Row, int Position)> Page, bool Truncated) Page<T>(IEnumerable<T> rows, Func<T, Guid> key, Func<T, int?> rank, Func<T, bool> keeps, int take)
    {
        var candidates = rows.Where(r => rank(r) is not null)
            .OrderBy(rank).ThenByDescending(key, Comparer<Guid>.Create(CompareKeys))
            .Select((r, i) => (Row: r, Position: i))
            .ToList();
        var page = candidates.Take(Ceiling).Where(c => keeps(c.Row)).Take(take).ToList();
        return (page, page.Count < take && candidates.Count > Ceiling);
    }

    // ---- What a fresh fill would hold. ----

    /// <summary>A row of a searched table as the owner reads it past row-level security: its key, scope and each searched column's text.</summary>
    public sealed record StoredRow(string Key, string? Scope, IReadOnlyDictionary<string, string?> Columns);

    /// <summary>What a declaration of <c>proof_rows</c> searches, field by field: its kind and its column.</summary>
    public static HashSet<string> Declared(bool note = true, bool code = true) =>
    [
        "words:Name", "words:Company", .. note ? new[] { "words:Note" } : [], "email:Email", "phone:Phone", .. code ? new[] { "code:Code" } : [],
    ];

    /// <summary>
    /// Every generation of <paramref name="table"/> that's ready (and, with <paramref name="filling"/>, every one still filling, for the
    /// rows <paramref name="filled"/> names) holds exactly what a fresh fill of its rows would: each words field's words, each
    /// identifier normalised, and each word in a scope while a row uses it; the ready one searching exactly the fields
    /// <paramref name="declared"/> names (<see cref="Declared"/>'s by default). A copy of a word no posting names is allowed only
    /// listed loose, and, with <paramref name="cleaned"/>, not at all. Empty where it does; otherwise what differs.
    /// </summary>
    public static async Task<string> FreshFillDiffAsync(string master, string table, bool filling = false, IReadOnlySet<string>? filled = null,
        IReadOnlySet<string>? declared = null, bool cleaned = false)
    {
        var problems = new List<string>();
        var generations = await LinesAsync(master,
            $"select id, state, key_column, scope_column, array_to_string(numbers, ','), array_to_string(kinds, ','), array_to_string(columns, ',') from levee_search_index where relation = '{table}'::regclass order by id");
        if (!generations.Any(g => g.Split('|')[1] == "ready"))
        {
            problems.Add($"{table}: no ready generation");
        }
        foreach (var generation in generations)
        {
            var parts = generation.Split('|');
            var (id, state, key, scope) = (parts[0], parts[1], parts[2], parts[3]);
            if (state != "ready" && !filling)
            {
                continue;
            }
            var numbers = parts[4].Split(',');
            var kinds = parts[5].Split(',');
            var columns = parts[6].Split(',');
            var searched = kinds.Zip(columns, (k, c) => $"{k}:{c}").ToHashSet(StringComparer.Ordinal);
            if (state == "ready" && table == "proof_rows" && !searched.SetEquals(declared ?? Declared()))
            {
                problems.Add($"{table} generation {id} searches [{string.Join(", ", searched.Order(StringComparer.Ordinal))}], not what was declared");
            }
            var rows = await RowsAsync(master, table, key, scope, columns.Distinct(StringComparer.Ordinal).ToArray());
            if (state != "ready")
            {
                rows = [.. rows.Where(r => filled?.Contains(r.Key) == true)];
            }
            var terms = new HashSet<string>(StringComparer.Ordinal);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                for (var f = 0; f < numbers.Length; f++)
                {
                    var value = row.Columns[columns[f]];
                    if (kinds[f] is "words" or "emailname")
                    {
                        foreach (var word in Words(kinds[f] == "emailname" ? EmailName(value) : value))
                        {
                            terms.Add($"{row.Scope ?? ""}|{word}|{numbers[f]}|{row.Key}");
                        }
                    }
                    else if (Identifier(kinds[f], value) is { } identifier)
                    {
                        keys.Add($"{row.Scope ?? ""}|{numbers[f]}|{identifier}|{row.Key}");
                    }
                }
            }
            var words = terms.Select(t => string.Join("|", t.Split('|')[..2])).ToHashSet(StringComparer.Ordinal);
            var actualTerms = (await LinesAsync(master, $"select scope, term, field, key::text from levee_search_{id}_terms")).ToHashSet(StringComparer.Ordinal);
            var actualKeys = (await LinesAsync(master, $"select scope, field, value, key::text from levee_search_{id}_keys")).ToHashSet(StringComparer.Ordinal);
            var copies = await ScalarAsync(master, $"""
                select count(*) from pg_attribute where attrelid = 'levee_search_{id}_terms'::regclass and attname = 'word' and not attisdropped
                """) > 0;
            // A word may be kept in copies; what a fill would hold is each word a posting names. A copy no posting names may
            // outlive a write that couldn't judge it without waiting, but only while it's listed loose, for a later write to drop.
            var actualWords = (await LinesAsync(master, copies
                ? $"select distinct w.scope, w.term from levee_search_{id}_words w where exists (select 1 from levee_search_{id}_terms p where p.word = w.id)"
                : $"select scope, term from levee_search_{id}_words")).ToHashSet(StringComparer.Ordinal);
            if (copies && state == "ready")
            {
                var unlisted = await LinesAsync(master, $"""
                    select w.scope || '|' || w.term || '#' || w.id from levee_search_{id}_words w
                    where not exists (select 1 from levee_search_{id}_terms p where p.word = w.id)
                      and not exists (select 1 from levee_search_{id}_loose l where l.scope = w.scope and l.term = w.term and l.id = w.id)
                    order by 1 limit 10
                    """);
                if (unlisted.Count > 0)
                {
                    problems.Add($"{table} generation {id} keeps copies no posting names and nothing lists loose: {string.Join("; ", unlisted)}");
                }
                var dangling = await LinesAsync(master, $"""
                    select p.scope || '|' || p.term || '#' || p.word from levee_search_{id}_terms p
                    where not exists (select 1 from levee_search_{id}_words w where w.scope = p.scope and w.term = p.term and w.id = p.word)
                    order by 1 limit 10
                    """);
                if (dangling.Count > 0)
                {
                    problems.Add($"{table} generation {id} has postings naming copies that aren't there: {string.Join("; ", dangling)}");
                }
                if (cleaned)
                {
                    var loose = await LinesAsync(master, $"""
                        select 'listed ' || l.scope || '|' || l.term || '#' || l.id from levee_search_{id}_loose l
                        union all
                        select 'kept ' || w.scope || '|' || w.term || '#' || w.id from levee_search_{id}_words w
                        where not exists (select 1 from levee_search_{id}_terms p where p.word = w.id)
                        order by 1 limit 10
                        """);
                    if (loose.Count > 0)
                    {
                        problems.Add($"{table} generation {id} still keeps loose copies once cleaned: {string.Join("; ", loose)}");
                    }
                }
            }
            if (state != "ready")
            {
                // Rows past the cursor nobody touched are rightly absent while it fills: only the rows named are judged.
                actualTerms.RemoveWhere(t => filled?.Contains(t.Split('|')[3]) != true);
                actualKeys.RemoveWhere(t => filled?.Contains(t.Split('|')[3]) != true);
            }
            Diff($"{table} generation {id} ({state}) terms", terms, actualTerms, problems);
            Diff($"{table} generation {id} ({state}) identifiers", keys, actualKeys, problems);
            if (state == "ready")
            {
                Diff($"{table} generation {id} ({state}) words", words, actualWords, problems);
            }
        }
        return string.Join("\n", problems);
    }

    private static void Diff(string what, HashSet<string> expected, HashSet<string> actual, List<string> problems)
    {
        var missing = expected.Except(actual).Order(StringComparer.Ordinal).Take(10).ToList();
        var extra = actual.Except(expected).Order(StringComparer.Ordinal).Take(10).ToList();
        if (missing.Count > 0)
        {
            problems.Add($"{what} missing: {string.Join("; ", missing)}");
        }
        if (extra.Count > 0)
        {
            problems.Add($"{what} extra: {string.Join("; ", extra)}");
        }
    }

    private static async Task<List<StoredRow>> RowsAsync(string master, string table, string key, string scope, string[] columns)
    {
        await using var c = new NpgsqlConnection(master);
        await c.OpenAsync(Ct);
        var select = string.Join(", ", new[] { key, scope }.Concat(columns).Select(n => $"\"{n}\"::text"));
        await using var command = new NpgsqlCommand($"select {select} from {table}", c);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<StoredRow>();
        while (await reader.ReadAsync(Ct))
        {
            var values = new Dictionary<string, string?>(StringComparer.Ordinal);
            for (var i = 0; i < columns.Length; i++)
            {
                values[columns[i]] = reader.IsDBNull(i + 2) ? null : reader.GetString(i + 2);
            }
            rows.Add(new StoredRow(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), values));
        }
        return rows;
    }

    /// <summary>The tables a generation of Levee's search keeps, by its number, as the catalog has them, registered or not.</summary>
    public static Task<long> GenerationTablesAsync(string master, string generation) =>
        ScalarAsync(master, $"select count(*) from pg_class where relname like 'levee\\_search\\_{generation}\\_%' and relkind = 'r'");

    /// <summary>Every term, word and identifier of any generation of <paramref name="table"/> equal to <paramref name="value"/>, as the owner past row-level security.</summary>
    public static async Task<long> KeptAnywhereAsync(string master, string table, string value)
    {
        var total = 0L;
        foreach (var id in await LinesAsync(master, $"select id from levee_search_index where relation = '{table}'::regclass"))
        {
            total += await KeptInAsync(master, id, value);
        }
        return total;
    }

    /// <summary>
    /// Every copy, posting, identifier and loose entry of generation <paramref name="generation"/> holding <paramref name="value"/>:
    /// each a table of Levee's that keeps the value itself.
    /// </summary>
    public static Task<long> KeptInAsync(string master, string generation, string value) => ScalarAsync(master, $"""
        select (select count(*) from levee_search_{generation}_words where term = $1)
             + (select count(*) from levee_search_{generation}_terms where term = $1)
             + (select count(*) from levee_search_{generation}_keys where value = $1)
             + (select count(*) from levee_search_{generation}_loose where term = $1)
        """, value);

    /// <summary>The postings and identifiers of generation <paramref name="generation"/> holding <paramref name="value"/>: what a search reads it by.</summary>
    public static Task<long> PostedInAsync(string master, string generation, string value) => ScalarAsync(master, $"""
        select (select count(*) from levee_search_{generation}_terms where term = $1) + (select count(*) from levee_search_{generation}_keys where value = $1)
        """, value);
}

/// <summary>
/// A fill run with rows held by another writer, synchronised on what the fill has done: once it keeps <c>later</c>, a row past every
/// held one, while no held row is kept and the generation still fills, it has gone by them without waiting. Let go by
/// <see cref="ReleaseAsync"/>, after which it's awaited to its end; disposed, however the test ended, it's let go and seen out.
/// </summary>
internal sealed class HeldFill : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly NpgsqlConnection _holder;

    private NpgsqlTransaction? _hold;

    private Task _filling = Task.CompletedTask;

    private bool _released;

    private HeldFill(NpgsqlConnection holder) => _holder = holder;

    public string Generation { get; private set; } = "";

    public static async Task<HeldFill> StartAsync(string app, string master, string owner, string[] held, string later, string table = "proof_rows")
    {
        var fill = new HeldFill(new NpgsqlConnection(app));
        try
        {
            await fill._holder.OpenAsync(Ct);
            fill._hold = await fill._holder.BeginTransactionAsync(Ct);
            await using (var lockRows = new NpgsqlCommand($"""
                select set_config('levee.platform', 'on', true);
                select 1 from {table} where "Id" in ({string.Join(", ", held.Select(h => $"'{h}'"))}) for update
                """, fill._holder, fill._hold))
            {
                await lockRows.ExecuteNonQueryAsync(Ct);
            }
            fill.Generation = await SearchProof.TextAsync(master, $"select id from levee_search_index where relation = '{table}'::regclass and state = 'filling'");
            fill._filling = PostgresFixture.ExecuteOnAsync(owner, Levee.EntityFrameworkCore.LeveeSchema.FillSearch());
            var until = DateTime.UtcNow.AddSeconds(60);
            while (await SearchProof.ScalarAsync(master, $"select count(*) from levee_search_{fill.Generation}_terms where key = '{later}'") == 0)
            {
                Assert.True(DateTime.UtcNow < until && !fill._filling.IsCompleted,
                    $"the fill never kept {later}, past the held rows ({(fill._filling.IsFaulted ? fill._filling.Exception!.InnerException!.Message : "still running")})");
                await Task.Delay(25, Ct);
            }
            Assert.Equal(0, await SearchProof.ScalarAsync(master,
                $"select count(*) from levee_search_{fill.Generation}_terms where key in ({string.Join(", ", held.Select(h => $"'{h}'"))})"));
            Assert.Equal("filling", await SearchProof.TextAsync(master, $"select state from levee_search_index where id = {fill.Generation}"));
            return fill;
        }
        catch
        {
            await fill.DisposeAsync();
            throw;
        }
    }

    /// <summary>The held rows written by their holder (when <paramref name="sql"/> is given) and let go, then the fill awaited to its end.</summary>
    public async Task ReleaseAsync(string? sql = null)
    {
        if (sql is not null)
        {
            await using var write = new NpgsqlCommand(sql, _holder, _hold);
            await write.ExecuteNonQueryAsync(Ct);
        }
        _released = true;
        await _hold!.CommitAsync(Ct);
        await _filling;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_released && _hold is not null)
            {
                await _hold.RollbackAsync(CancellationToken.None);
            }
            try
            {
                await _filling;
            }
            catch (PostgresException)
            {
            }
        }
        finally
        {
            if (_hold is not null)
            {
                await _hold.DisposeAsync();
            }
            await _holder.DisposeAsync();
        }
    }
}
