using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// The search function as the app's role calls it directly, whatever it asks, on a database whose owner is no superuser: it
/// answers only rows the table's policy shows that caller, and nothing else of Levee's search is the role's to read or run.
/// </summary>
public sealed class SearchProofDirectTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid A1 = Guid.Parse("10000000-0000-7000-8000-000000000001");

    private static readonly Guid A2 = Guid.Parse("10000000-0000-7000-8000-000000000002");

    private static string Row(Guid id, string? tenant, string name, string? company = null, string? email = null, string? phone = null, string? code = null) =>
        $"('{id}', {Literal(tenant)}, {Literal(name)}, {Literal(company)}, {Literal(email)}, {Literal(phone)}, {Literal(code)})";

    private static string Literal(string? value) => value is null ? "null" : $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    private static string Insert(IEnumerable<string> rows) =>
        $"""insert into proof_rows ("Id", "Tenant", "Name", "Company", "Email", "Phone", "Code") values {string.Join(", ", rows)};""";

    /// <summary>The two rows of a scope the battery asks about, made again under another key for every other scope.</summary>
    private static IEnumerable<string> Pair(string? tenant, Guid first, Guid second) =>
    [
        Row(first, tenant, "Wanda Mills", "Goldsmith Works", "wanda@acme.test", "+1 415 555 0123", "ORD-77"),
        Row(second, tenant, "Wandaa Millsap", "Smith", "wandaa@acme.test", "415-555-0123", "ORD-78"),
    ];

    /// <summary>Each probe of the battery and the keys it must find in the scope, best first.</summary>
    private static readonly (string Text, Guid[] Found)[] Battery =
    [
        ("wanda", [A1, A2]), // exact, then the last word's prefix
        ("mills", [A1, A2]),
        ("smith", [A2, A1]), // exact, then inside a word
        ("wnada", [A1]), // a swap of neighbours is one mistake; two from the other
        ("wanda mills", [A1, A2]),
        ("WANDA@acme.test", [A1]),
        ("(415) 555-0123", [A2, A1]), // the phone whole, then by its end
        ("ord77", [A1]),
    ];

    private async Task<Dictionary<string, IReadOnlyList<ProofHit>>> AnswersAsync(ProofDatabase db, string scope)
    {
        var answers = new Dictionary<string, IReadOnlyList<ProofHit>>(StringComparer.Ordinal);
        foreach (var (text, _) in Battery)
        {
            foreach (var limit in new int?[] { null, 1000, 5000, 1, 0, -5 })
            {
                answers[$"{text} @ {limit?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null"}"] = await SearchProof.DirectAsync(db.App, "proof_rows", scope, text, limit);
            }
        }
        return answers;
    }

    private static string Show(IReadOnlyList<ProofHit> hits) => string.Join(", ", hits.Select(h => $"{h.Key}:{h.Rank}:{h.Truncated}"));

    /// <summary>
    /// A scope's answers (keys, ranks, the truncated flag, whatever limit is asked) are what they were before every other scope was
    /// given the same rows: another tenant, the same key upper-cased, with a space after it, and no scope at all, all written by
    /// one platform statement, the other tenant with more than a thousand matches of its own.
    /// </summary>
    [Fact]
    public async Task Another_scopes_rows_never_show_in_keys_ranks_counts_or_the_truncated_flag()
    {
        var db = await SearchProof.ManagedAsync(postgres);
        await SearchProof.AsPlatformAsync(db, Insert(Pair("acme", A1, A2)));
        var alone = await AnswersAsync(db, "acme");

        var (upper, spaced, nobody) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await SearchProof.AsPlatformAsync(db, Insert(
            Pair("globex", Guid.CreateVersion7(), Guid.CreateVersion7())
                .Concat(Pair("ACME", upper, Guid.CreateVersion7()))
                .Concat(Pair("acme ", spaced, Guid.CreateVersion7()))
                .Concat(Pair(null, nobody, Guid.CreateVersion7()))
                .Concat(Enumerable.Range(0, 1200).Select(i => Row(Guid.CreateVersion7(), "globex", $"Wanda Mills {i}", "Goldsmith", $"w{i}@globex.test", "+1 415 555 0123", "ORD-77")))));
        var crowded = await AnswersAsync(db, "acme");

        foreach (var (key, hits) in alone)
        {
            Assert.True(Show(hits) == Show(crowded[key]), $"{key}: alone [{Show(hits)}], beside the others [{Show(crowded[key])}]");
        }
        foreach (var (text, found) in Battery)
        {
            Assert.Equal([.. found.Select(f => f.ToString())], alone[$"{text} @ null"].Select(h => h.Key));
            Assert.All(alone[$"{text} @ null"], h => Assert.False(h.Truncated));
            Assert.Equal(found.Length, alone[$"{text} @ 5000"].Count);
            foreach (var capped in new[] { "1", "0", "-5" })
            {
                var one = alone[$"{text} @ {capped}"];
                Assert.Equal([found[0].ToString()], one.Select(h => h.Key));
                Assert.Equal(found.Length > 1, one[0].Truncated);
            }
            var ranks = alone[$"{text} @ null"].Select(h => h.Rank!.Value).ToList();
            Assert.Equal(ranks.Order(), ranks);
        }
        // Ranked best first, strictly where the battery says one is better.
        Assert.True(alone["wanda @ null"][0].Rank < alone["wanda @ null"][1].Rank);
        Assert.True(alone["smith @ null"][0].Rank < alone["smith @ null"][1].Rank);
        Assert.True(alone["(415) 555-0123 @ null"][0].Rank < alone["(415) 555-0123 @ null"][1].Rank);

        var other = await SearchProof.DirectAsync(db.App, "proof_rows", "globex", "wanda");
        Assert.Equal(1000, other.Count);
        Assert.All(other, h => Assert.True(h.Truncated));
        Assert.Equal(other, await SearchProof.DirectAsync(db.App, "proof_rows", "globex", "wanda", null));
        // A limit past a thousand reads on, up to the ceiling: every one of them, the first thousand as before, none truncated.
        var asked = await SearchProof.DirectAsync(db.App, "proof_rows", "globex", "wanda", 5000);
        Assert.Equal(1202, asked.Count);
        Assert.Equal(other.Select(h => h.Key), asked.Take(1000).Select(h => h.Key));
        Assert.All(asked, h => Assert.False(h.Truncated));
        Assert.DoesNotContain(other, h => h.Key == A1.ToString() || h.Key == A2.ToString());
        Assert.Contains(upper.ToString(), (await SearchProof.DirectAsync(db.App, "proof_rows", "ACME", "wnada")).Select(h => h.Key));
        Assert.Equal([upper.ToString()], (await SearchProof.DirectAsync(db.App, "proof_rows", "ACME", "wnada")).Select(h => h.Key));
        Assert.Equal([spaced.ToString()], (await SearchProof.DirectAsync(db.App, "proof_rows", "acme ", "wnada")).Select(h => h.Key));
    }

    /// <summary>No scope set, an empty one, one differing only in case or by a space, a scope no row has, and a member's transaction its membership didn't pin: none of a scope's rows.</summary>
    [Fact]
    public async Task No_scope_an_empty_one_or_one_differing_only_in_case_reads_nothing_and_the_platform_reads_every_scope()
    {
        var db = await SearchProof.ManagedAsync(postgres);
        var nobody = Guid.CreateVersion7();
        await SearchProof.AsPlatformAsync(db, Insert(Pair("acme", A1, A2).Append(Row(nobody, null, "Nullonlyzq Row"))));

        foreach (var scope in new[] { null, "", "Acme", "ACME", "acme ", " acme", "acme\t", "acm", "acme%", "globex" })
        {
            Assert.True((await SearchProof.DirectAsync(db.App, "proof_rows", scope, "wanda")).Count == 0, $"scope '{scope}' read acme's rows");
            Assert.Empty(await SearchProof.DirectAsync(db.App, "proof_rows", scope, "nullonlyzq"));
        }
        Assert.Empty(await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "wanda", membered: true));
        Assert.Empty(await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "wanda", platform: true, membered: true));
        Assert.Empty(await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "nullonlyzq"));

        Assert.Equal([nobody.ToString()], (await SearchProof.DirectAsync(db.App, "proof_rows", null, "nullonlyzq", platform: true)).Select(h => h.Key));
        Assert.Equal([A1.ToString(), A2.ToString()], (await SearchProof.DirectAsync(db.App, "proof_rows", "globex", "wanda", platform: true)).Select(h => h.Key));
    }

    /// <summary>The typed functions the app's context reads answer what the search does, on a uuid, a text and a bigint key.</summary>
    [Fact]
    public async Task The_typed_functions_answer_what_the_search_does_for_each_kind_of_key()
    {
        var db = await SearchProof.ManagedAsync(postgres);
        await SearchProof.AsPlatformAsync(db, $"""
            {Insert(Pair("acme", A1, A2).Concat(Pair("globex", Guid.CreateVersion7(), Guid.CreateVersion7())))}
            insert into proof_text ("Id", "Tenant", "Name") values ('k-1', 'acme', 'Typed Okafor'), ('k-2', 'globex', 'Typed Okafor'), ('K-1', 'acme', 'Typed Okafr');
            insert into proof_long ("Id", "Tenant", "Name") values (9007199254740993, 'acme', 'Typed Okafor'), (2, 'globex', 'Typed Okafor');
            """);

        foreach (var (text, _) in Battery)
        {
            Assert.Equal(Show(await SearchProof.DirectAsync(db.App, "proof_rows", "acme", text)),
                Show(await SearchProof.DirectAsync(db.App, "proof_rows", "acme", text, function: "levee_search_uuid")));
        }
        var texts = await SearchProof.DirectAsync(db.App, "proof_text", "acme", "okafor", function: "levee_search_text");
        Assert.Equal(["k-1", "K-1"], texts.Select(h => h.Key));
        Assert.Equal(Show(await SearchProof.DirectAsync(db.App, "proof_text", "acme", "okafor")), Show(texts));
        var longs = await SearchProof.DirectAsync(db.App, "proof_long", "acme", "okafor", function: "levee_search_bigint");
        Assert.Equal(["9007199254740993"], longs.Select(h => h.Key));
    }

    /// <summary>
    /// Every table of Levee's search is beyond the app's role and the drains', through two runs of the grants and the drains' grants
    /// after; every function of it but the search, what a Host's start asks, the typed functions and the pure normalisers is beyond
    /// the app's role too, and the search itself beyond the drains'; and every definer of it is PUBLIC's to run never, and runs
    /// under Levee's schema and pg_temp alone.
    /// </summary>
    [Fact]
    public async Task Every_search_table_is_unreadable_and_every_other_search_function_unrunnable_by_the_apps_role()
    {
        var db = await SearchProof.ManagedAsync(postgres);
        await SearchProof.AsPlatformAsync(db, Insert(Pair("acme", A1, A2)));
        await PostgresFixture.ExecuteOnAsync(db.Owner, LeveeSchema.Grants("app"));
        await PostgresFixture.ExecuteOnAsync(db.Owner, LeveeSchema.Grants("app"));
        await PostgresFixture.ExecuteOnAsync(db.Owner, LeveeSchema.DrainGrants("drain"));

        var reached = await SearchProof.LinesAsync(db.Master, """
            select c.oid::regclass::text || ' (' || c.relkind::text || ')' from pg_class c
            where c.relnamespace = 'public'::regnamespace and c.relname like 'levee\_search%' and c.relkind in ('r', 'p', 'v', 'm', 'S', 'f')
              and exists (select 1 from unnest(array['app', 'drain']) r(role)
                          where case when c.relkind = 'S' then has_sequence_privilege(r.role, c.oid, 'USAGE, SELECT, UPDATE')
                                     else has_table_privilege(r.role, c.oid, 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER')
                                       or has_any_column_privilege(r.role, c.oid, 'SELECT, INSERT, UPDATE, REFERENCES') end)
            """);
        Assert.Empty(reached);
        var tables = await SearchProof.LinesAsync(db.Master, "select c.oid::regclass::text from pg_class c where c.relnamespace = 'public'::regnamespace and c.relname like 'levee\\_search%' and c.relkind = 'r'");
        Assert.True(tables.Count >= 4 * 3 + 1, string.Join(", ", tables));
        foreach (var table in tables)
        {
            foreach (var statement in new[] { $"select 1 from {table} limit 1", $"delete from {table}", $"truncate {table}" })
            {
                var refused = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(db, statement));
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
            }
        }

        var runnable = await SearchProof.LinesAsync(db.Master, """
            select p.oid::regprocedure::text from pg_proc p
            where p.pronamespace = 'public'::regnamespace and p.proname like 'levee\_search%' and has_function_privilege('app', p.oid, 'EXECUTE')
            order by 1
            """);
        string[] allowed =
        [
            "levee_search(regclass,text,integer,text)", "levee_search_problems(text[],text[])",
            "levee_search_uuid(text,text,integer,text)", "levee_search_text(text,text,integer,text)", "levee_search_smallint(text,text,integer,text)",
            "levee_search_integer(text,text,integer,text)", "levee_search_bigint(text,text,integer,text)",
        ];
        string[] normalisers = ["levee_search_fold(text)", "levee_search_words(text)", "levee_search_tokens(text)", "levee_search_token_emails(text)", "levee_search_identifier(text,text)",
            "levee_search_allowance(text,text)", "levee_search_distance(text,text,integer)", "levee_search_near(text,text,integer)",
            "levee_search_cover(integer,bigint)", "levee_search_email_name(text)"];
        // The version of ICU folding runs under: what pg_collation_actual_version tells anyone, read as the caller.
        const string Folding = "levee_search_folding()";
        Assert.Equal("", string.Join(", ", runnable.Except(allowed).Except(normalisers).Except([Folding])));
        Assert.Equal(0, await SearchProof.ScalarAsync(db.Master, $"select count(*) from pg_proc where oid = '{Folding}'::regprocedure and (prosecdef or provolatile = 'v')"));
        // What PUBLIC may run reads nothing and keeps nothing: immutable and no definer.
        Assert.Empty(await SearchProof.LinesAsync(db.Master, $"""
            select p.oid::regprocedure::text from pg_proc p
            where p.oid::regprocedure::text = any (array[{string.Join(", ", normalisers.Select(n => $"'{n}'"))}]) and (p.prosecdef or p.provolatile <> 'i')
            """));
        Assert.Empty(await SearchProof.LinesAsync(db.Master, """
            select p.oid::regprocedure::text from pg_proc p
            where p.pronamespace = 'public'::regnamespace and p.proname like 'levee\_search%' and p.prosecdef
              and (not exists (select 1 from unnest(coalesce(p.proconfig, '{}')) c where c = 'search_path=public, pg_temp')
                   or exists (select 1 from aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) x where x.grantee = 0 and x.privilege_type = 'EXECUTE'))
            """));
        var generation = await SearchProof.TextAsync(db.Master, "select id from levee_search_index where relation = 'proof_rows'::regclass");
        // Every one the catalog says the role can't run, called with each argument its signature has, whatever those are: refused for
        // want of the right to run it, never for how it was called.
        var calls = await SearchProof.LinesAsync(db.Master, """
            select case when p.prokind = 'p' then 'call ' else 'select ' end || p.oid::regproc::text || '('
                || coalesce((select string_agg('null::' || format_type(t, null), ', ' order by o) from unnest(p.proargtypes) with ordinality a(t, o)), '') || ')'
            from pg_proc p
            where p.pronamespace = 'public'::regnamespace and p.proname like 'levee\_search%' and not has_function_privilege('app', p.oid, 'EXECUTE')
            order by 1
            """);
        Assert.Contains(calls, c => c.StartsWith($"select levee_search_{generation}_rows(", StringComparison.Ordinal));
        Assert.Contains(calls, c => c.StartsWith("call levee_search_fill(", StringComparison.Ordinal));
        foreach (var call in calls)
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(db, call));
            Assert.True(refused.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{call}: {refused.SqlState} {refused.MessageText}");
        }
        Assert.Equal(2, (await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "wanda")).Count);
        // The drains' role may call the typed functions, as PUBLIC may, and they call the search it may not run.
        Assert.Equal(0, await SearchProof.ScalarAsync(db.Master, "select count(*) where has_function_privilege('drain', 'levee_search(regclass,text,integer,text)', 'EXECUTE')"));
        Assert.Empty(await SearchProof.LinesAsync(db.Master, """
            select p.oid::regprocedure::text from pg_proc p
            where p.pronamespace = 'public'::regnamespace and p.proname like 'levee\_search%' and has_function_privilege('drain', p.oid, 'EXECUTE')
              and p.oid::regprocedure::text not in ('levee_search_uuid(text,text,integer,text)', 'levee_search_text(text,text,integer,text)', 'levee_search_smallint(text,text,integer,text)',
                'levee_search_integer(text,text,integer,text)', 'levee_search_bigint(text,text,integer,text)', 'levee_search_folding()', 'levee_search_fold(text)', 'levee_search_words(text)', 'levee_search_tokens(text)', 'levee_search_token_emails(text)', 'levee_search_identifier(text,text)',
                'levee_search_allowance(text,text)', 'levee_search_distance(text,text,integer)', 'levee_search_near(text,text,integer)',
                'levee_search_cover(integer,bigint)', 'levee_search_email_name(text)')
            """));
    }

    /// <summary>
    /// A restrictive policy committed after a repeatable-read caller took its snapshot. The policy's row isn't in that snapshot, so a
    /// direct call reads the table as one scope's alone and applies the policy only from the caller's next snapshot: what it answers
    /// of the caller's own scope meanwhile isn't asserted, by design (docs/search.md). What holds in that window: no other scope's
    /// row is answered, and the app's search, which reads the table under its current policy, never returns the row the policy
    /// hides. A fresh snapshot is refused, the table no longer one scope's alone.
    /// </summary>
    [Theory]
    [InlineData("public")]
    [InlineData("app")]
    public async Task A_restrictive_policy_added_after_a_repeatable_read_snapshot_shows_no_other_scope_and_never_its_hidden_row_to_the_apps_search(string to)
    {
        var db = await SearchProof.ManagedAsync(postgres);
        var (hidden, elsewhere) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await SearchProof.AsPlatformAsync(db, Insert([Row(hidden, "acme", "Hiddenzq Okoro"), Row(Guid.CreateVersion7(), "acme", "Visiblezq Okoro"),
            Row(elsewhere, "globex", "Hiddenzq Okoro")]));

        await using var app = new NpgsqlConnection(db.App);
        await app.OpenAsync(Ct);
        await using var tx = await app.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, Ct);
        // The snapshot taken by a read of another table, so the policy's lock on this one isn't held back.
        await using (var snapshot = new NpgsqlCommand("select set_config('levee.scope', 'acme', true), count(*) from levee_audit", app, tx))
        {
            await snapshot.ExecuteNonQueryAsync(Ct);
        }
        await PostgresFixture.ExecuteOnAsync(db.Owner, "create table if not exists between_ids (id int); insert into between_ids values (1);");
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""create policy proof_hide on proof_rows as restrictive for select to {to} using ("Name" <> 'Hiddenzq Okoro')""");

        IReadOnlyList<ProofHit> direct = [];
        // Behind a savepoint, so a refusal leaves the transaction for the app's search after it.
        await tx.SaveAsync("direct", Ct);
        try
        {
            direct = await SearchProof.DirectAsync(app, tx, "proof_rows", "acme", "okoro");
        }
        catch (PostgresException refused) when (refused.SqlState == "LVS04")
        {
            await tx.RollbackAsync("direct", Ct);
        }
        var others = await SearchProof.LinesAsync(db.Master, "select \"Id\"::text from proof_rows where \"Tenant\" is distinct from 'acme'");
        Assert.DoesNotContain(direct, h => h.Key is not null && others.Contains(h.Key));
        await using (var context = new ProofDb(new DbContextOptionsBuilder<ProofDb>().UseNpgsql(app).Options))
        {
            await context.Database.UseTransactionAsync(tx, Ct);
            var page = await context.Set<ProofRow>().AsNoTracking().SearchAsync("okoro", 20, Ct);
            Assert.DoesNotContain(page.Rows, r => r.Id == hidden || r.Id == elsewhere);
            Assert.Contains(page.Rows, r => r.Name == "Visiblezq Okoro");
        }
        await tx.RollbackAsync(Ct);

        var fresh = await Assert.ThrowsAsync<PostgresException>(() => SearchProof.DirectAsync(db.App, "proof_rows", "acme", "okoro"));
        Assert.Equal("LVS04", fresh.SqlState);
    }

    private static async Task AsAppAsync(ProofDatabase db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand($"select set_config('levee.scope', 'acme', true); {sql}", connection, tx);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
