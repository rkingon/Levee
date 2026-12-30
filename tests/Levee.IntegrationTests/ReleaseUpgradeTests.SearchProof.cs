using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Npgsql;

namespace Levee.IntegrationTests;

public sealed partial class ReleaseUpgradeTests
{
    /// <summary>
    /// A 0.31.0 installation with more rows than a migration fills in place, upgraded, then given its search: left filling, written
    /// while it waits and while its fill is held part way, then given a changed declaration (a personal field no longer searched)
    /// written while that fill is held too, and its migration replayed. Each time what's kept is a fresh fill of the rows, the field
    /// dropped leaves none of its words, and the replay changes nothing: the same generation, the same words, the same triggers.
    /// </summary>
    [Fact]
    public async Task A_populated_0_31_0_installation_upgraded_searched_written_while_filling_and_redeclared_holds_a_fresh_fill_each_time()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.31.0");
        var owner = await InstalledAsync("searchproof",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(owner, SearchProof.Tables() + PostgresFixture.Grants + """
            begin;
            select set_config('levee.platform', 'on', true);
            insert into proof_rows ("Id", "Tenant", "Name", "Company", "Note", "Email")
              select gen_random_uuid(), 't' || (g % 3), 'Upgraded Person' || (g % 500), 'Firm' || (g % 50), 'notezq' || (g % 40), 'p' || g || '@upgrade.test'
              from generate_series(1, 12000) g;
            commit;
            """);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, OxbowSql.Create("public"));
        await OwnerAsync(owner, LeveeSchema.DeclaredSearch(SearchProof.ModelOf<ProofDb>()));
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString;
        Assert.Equal("filling", await SearchProof.TextAsync(owner, "select state from levee_search_index where relation = 'proof_rows'::regclass"));
        var keys = await SearchProof.LinesAsync(owner, """select "Id"::text from proof_rows order by "Id" """);
        // Each round renames and deletes rows of its own, from the ones the installation had, so no round undoes another's.
        var seeded = await SearchProof.LinesAsync(owner, """select "Id"::text from proof_rows where "Tenant" = 't1' order by "Id" """);
        var inserted = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();

        async Task WriteAsync(int round)
        {
            // Each write its own transaction, as an operation is: an insert, a rename that drops a personal word, a delete.
            foreach (var sql in new[]
            {
                $"""insert into proof_rows ("Id", "Tenant", "Name", "Note") values ('{inserted[round]}', 't1', 'Roundzq{round} Writer', 'notezq{round}')""",
                $"""update proof_rows set "Name" = 'Renamedzq{round} Person', "Note" = null where "Id" = '{seeded[round * 2]}'""",
                $"""delete from proof_rows where "Id" = '{seeded[^(round + 1)]}'""",
            })
            {
                await using var connection = new NpgsqlConnection(app);
                await connection.OpenAsync(Ct);
                await using var tx = await connection.BeginTransactionAsync(Ct);
                await using var write = new NpgsqlCommand($"select set_config('levee.scope', 't1', true); {sql}", connection, tx);
                Assert.Equal(1, await write.ExecuteNonQueryAsync(Ct));
                await tx.CommitAsync(Ct);
            }
        }
        await WriteAsync(1);
        await using (var fill = await HeldFill.StartAsync(app, owner, owner, [keys[6500]], keys[7000]))
        {
            for (var round = 2; round < 6; round++)
            {
                await WriteAsync(round);
            }
            Assert.Equal("filling", await SearchProof.TextAsync(owner, $"select state from levee_search_index where id = {fill.Generation}"));
            await fill.ReleaseAsync();
        }
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(owner, "proof_rows"));
        Assert.Equal([inserted[3].ToString()], (await SearchProof.DirectAsync(app, "proof_rows", "t1", "roundzq3")).Select(h => h.Key));

        var first = await SearchProof.TextAsync(owner, "select id from levee_search_index where relation = 'proof_rows'::regclass");
        await OwnerAsync(owner, LeveeSchema.DeclaredSearch(SearchProof.ModelOf<ProofWithoutNoteDb>()));
        Assert.Equal(2, await SearchProof.ScalarAsync(owner, "select count(*) from levee_search_index where relation = 'proof_rows'::regclass"));
        await WriteAsync(6);
        // The old generation answers while the new one fills, its words kept by every write.
        Assert.Equal([inserted[6].ToString()], (await SearchProof.DirectAsync(app, "proof_rows", "t1", "roundzq6")).Select(h => h.Key));
        await using (var fill = await HeldFill.StartAsync(app, owner, owner, [keys[6500]], keys[7000]))
        {
            await WriteAsync(7);
            Assert.Equal("filling", await SearchProof.TextAsync(owner, $"select state from levee_search_index where id = {fill.Generation}"));
            await fill.ReleaseAsync();
        }

        var declared = SearchProof.Declared(note: false);
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(owner, "proof_rows", declared: declared));
        Assert.Equal(0, await SearchProof.GenerationTablesAsync(owner, first));
        Assert.Equal(1, await SearchProof.ScalarAsync(owner, "select count(*) from levee_search_index where relation = 'proof_rows'::regclass"));
        foreach (var note in Enumerable.Range(0, 40).Select(i => $"notezq{i}"))
        {
            Assert.True(await SearchProof.KeptAnywhereAsync(owner, "proof_rows", note) == 0, $"{note} kept after its field was dropped");
        }
        Assert.Equal([inserted[7].ToString()], (await SearchProof.DirectAsync(app, "proof_rows", "t1", "roundzq7")).Select(h => h.Key));

        var generation = await SearchProof.TextAsync(owner, "select id from levee_search_index where relation = 'proof_rows'::regclass");
        var kept = $"""
            select (select string_agg(id::text || ':' || state, ',') from levee_search_index where relation = 'proof_rows'::regclass)
              || (select string_agg(oid::text || tgname, ',' order by tgname) from pg_trigger where tgrelid = 'proof_rows'::regclass and tgname like 'levee_search%')
              || (select md5(string_agg(scope || '|' || term || '|' || field || '|' || key::text, ',' order by scope, term, field, key)) from levee_search_{generation}_terms)
              || (select md5(string_agg(scope || '|' || field || '|' || value || '|' || key::text, ',' order by scope, field, value, key)) from levee_search_{generation}_keys)
              || (select md5(string_agg(scope || '|' || term, ',' order by scope, term)) from levee_search_{generation}_words)
            """;
        var before = await SearchProof.TextAsync(owner, kept);
        await OwnerAsync(owner, LeveeSchema.DeclaredSearch(SearchProof.ModelOf<ProofWithoutNoteDb>()) + LeveeSchema.FillSearch());
        Assert.Equal(before, await SearchProof.TextAsync(owner, kept));
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(owner, "proof_rows", declared: declared));
    }
}
