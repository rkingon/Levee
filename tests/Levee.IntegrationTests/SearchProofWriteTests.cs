using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// What's kept of a searched table after writers race, a fill runs beside them, savepoints and transactions roll back, and a
/// declaration changes: every time, exactly what a fresh fill of the rows as they are would hold, and nothing of a personal
/// value once it's changed, cleared, deleted or no longer searched. The schema's owner is no superuser, as a managed host has it.
/// </summary>
public sealed class SearchProofWriteTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Vocabulary = ["alpha", "bravo", "charlie", "delta", "echo", "foxtrot", "golf", "hotel", "india", "juliet", "kilo", "lima",
        "mike", "november", "oscar", "papa", "quebec", "romeo", "sierra", "tango", "uniform", "victor", "whiskey", "xray", "yankee", "zulu"];

    private static readonly string[] Scopes = ["acme", "globex", "ACME"];

    private static string Literal(string? value) => value is null ? "null" : $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    private static string Phrase(Random random, int words) => string.Join(" ", Enumerable.Range(0, words).Select(_ => Vocabulary[random.Next(Vocabulary.Length)]));

    private static string Values(Random random, Guid id, string scope) =>
        $"('{id}', '{scope}', {Literal(Phrase(random, 2))}, {Literal(random.Next(3) == 0 ? null : Phrase(random, 1) + " Co.")}, "
        + $"{Literal(random.Next(2) == 0 ? null : "note " + Phrase(random, 1))}, {Literal(random.Next(2) == 0 ? null : $"p{random.Next(6)}@race.test")}, "
        + $"{Literal(random.Next(2) == 0 ? null : $"+1 555 010 {random.Next(6):D4}")}, {Literal(random.Next(2) == 0 ? null : $"RC-{random.Next(6)}")})";

    private const string Columns = """("Id", "Tenant", "Name", "Company", "Note", "Email", "Phone", "Code")""";

    /// <summary>The key of the row at a random place in the key's order, read as the writer's own statement runs.</summary>
    private static string Some(Random random) => $"""(select "Id" from proof_rows order by "Id" offset {random.Next(400)} limit 1)""";

    /// <summary>One write of every kind a writer makes: rows sharing words, moved between keys and scopes, many at once, upserted.</summary>
    private static string Write(Random random) => random.Next(9) switch
    {
        0 => $"insert into proof_rows {Columns} values {Values(random, Guid.NewGuid(), Scopes[random.Next(Scopes.Length)])}",
        1 => $"""update proof_rows set "Name" = {Literal(Phrase(random, 2))}, "Note" = {Literal(random.Next(2) == 0 ? null : "note " + Phrase(random, 1))} where "Id" = {Some(random)}""",
        2 => $"""update proof_rows set "Email" = {Literal(random.Next(2) == 0 ? null : $"p{random.Next(6)}@race.test")}, "Phone" = {Literal(random.Next(2) == 0 ? null : $"555-010-{random.Next(6):D4}")}, "Code" = {Literal(random.Next(2) == 0 ? null : $"rc {random.Next(6)}")} where "Id" = {Some(random)}""",
        3 => $"""delete from proof_rows where "Id" = {Some(random)}""",
        4 => $"""update proof_rows set "Id" = gen_random_uuid() where "Id" = {Some(random)}""",
        5 => $"""update proof_rows set "Tenant" = '{Scopes[random.Next(Scopes.Length)]}' where "Id" = {Some(random)}""",
        6 => $"""update proof_rows set "Company" = {Literal(Phrase(random, 1))} where "Name" like '%{Vocabulary[random.Next(Vocabulary.Length)]}%' and "Score" = {random.Next(10)}""",
        7 => $"""insert into proof_rows {Columns} select "Id", "Tenant", {Literal(Phrase(random, 2))}, null, null, null, null, null from proof_rows where "Id" = {Some(random)} on conflict ("Id") do update set "Name" = excluded."Name", "Company" = excluded."Company" """,
        _ => $"""update proof_rows set "Score" = "Score" + 1 where "Id" = {Some(random)}""",
    };

    private static async Task SeedAsync(ProofDatabase db, int rows, Random random)
    {
        foreach (var chunk in Enumerable.Range(0, rows).Chunk(1000))
        {
            await SearchProof.AsPlatformAsync(db, $"""
                insert into proof_rows {Columns} values {string.Join(", ", chunk.Select(_ => Values(random, Guid.NewGuid(), Scopes[random.Next(Scopes.Length)])))};
                update proof_rows set "Score" = (abs(hashtext("Id"::text)::bigint) % 10) where "Score" = 0;
                """);
        }
    }

    /// <summary>
    /// The rows each word of the vocabulary is exactly in, per scope, as the owner reads the table, and as the app's role finds them
    /// by its search in that scope: the same.
    /// </summary>
    private static async Task<string> FoundAsTheyAreAsync(ProofDatabase db)
    {
        // Each word of the vocabulary reaches no other word written, by a typo, inside it or as its prefix, so what it finds is
        // exactly the rows holding it.
        string[] written = [.. Vocabulary, "co", "note"];
        Assert.Empty(Vocabulary.SelectMany(v => written.Where(w => w != v && SearchProof.Score(v, true, w, Levee.EntityFrameworkCore.SearchTypos.Forgiven) is not null)));
        var wrong = new List<string>();
        foreach (var scope in Scopes)
        {
            foreach (var word in Vocabulary)
            {
                var expected = (await SearchProof.LinesAsync(db.Master, $"""
                    select "Id"::text from proof_rows where "Tenant" = '{scope}'
                      and ' ' || lower(concat_ws(' ', "Name", "Company", "Note")) || ' ' ~ '[^a-z]{word}[^a-z]' order by 1
                    """)).ToHashSet(StringComparer.Ordinal);
                var found = (await SearchProof.DirectAsync(db.App, "proof_rows", scope, word)).Select(h => h.Key!).ToHashSet(StringComparer.Ordinal);
                if (!expected.SetEquals(found))
                {
                    wrong.Add($"{scope} '{word}': expected {expected.Count}, found {found.Count}");
                }
            }
        }
        return string.Join("\n", wrong);
    }

    /// <summary>
    /// Six writers at once, each a run of read-committed transactions of one to four writes on rows sharing every word: inserts,
    /// updates of words and identifiers, deletes, key and scope moves, set-based updates and upserts, some inside savepoints
    /// rolled back or released, some whole transactions rolled back, each retried as a job would on a deadlock, a serialization
    /// failure or a lock waited on past its bound. After it, what's kept is a fresh fill of the rows, and every word finds exactly its rows in every scope.
    /// </summary>
    [Fact]
    public async Task Racing_writers_rolled_back_savepoints_and_retries_leave_exactly_what_a_fresh_fill_holds()
    {
        var db = await SearchProof.ManagedAsync(postgres);
        await SeedAsync(db, 400, new Random(1));
        var retried = 0;
        // A correctness test, not a load test: every command shares one deadline, so a run that stalls fails, its writers stopped.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        var token = deadline.Token;

        async Task WriterAsync(int seed)
        {
            var random = new Random(seed);
            await using var connection = new NpgsqlConnection(db.App);
            await connection.OpenAsync(token);
            for (var t = 0; t < 15; t++)
            {
                var writes = Enumerable.Range(0, 1 + random.Next(4)).Select(_ => (Sql: Write(random), Savepoint: random.Next(5))).ToList();
                var commit = random.Next(5) != 0;
                for (var attempt = 0; ; attempt++)
                {
                    await using var tx = await connection.BeginTransactionAsync(token);
                    try
                    {
                        // Every wait bounded, as Levee bounds a call's: past it, retried as the contention it's answered.
                        await RunUntilAsync(connection, tx, "select set_config('levee.platform', 'on', true); set local lock_timeout = '3s'", token);
                        foreach (var (sql, savepoint) in writes)
                        {
                            if (savepoint == 0)
                            {
                                await RunUntilAsync(connection, tx, $"savepoint s; {sql}; rollback to savepoint s", token);
                            }
                            else if (savepoint == 1)
                            {
                                await RunUntilAsync(connection, tx, $"savepoint s; {sql}; release savepoint s", token);
                            }
                            else
                            {
                                await RunUntilAsync(connection, tx, sql, token);
                            }
                        }
                        if (commit)
                        {
                            await tx.CommitAsync(token);
                        }
                        else
                        {
                            await tx.RollbackAsync(token);
                        }
                        break;
                    }
                    catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.LockNotAvailable && attempt < 50)
                    {
                        Interlocked.Increment(ref retried);
                        await tx.RollbackAsync(token);
                    }
                }
            }
        }
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Task.Run(() => WriterAsync(100 + i), token)));
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !Ct.IsCancellationRequested)
        {
            Assert.Fail("the writers stalled past 90 s");
        }

        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows"));
        Assert.Equal("", await FoundAsTheyAreAsync(db));
        // What contended writes left loose, the Tool's fill clears.
        await PostgresFixture.ExecuteOnAsync(db.Owner, LeveeSchema.FillSearch());
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows", cleaned: true));
        TestContext.Current.SendDiagnosticMessage($"{retried} transactions retried");
    }

    /// <summary>
    /// Within one transaction: a row written, its words changed inside a savepoint rolled back, another row deleted inside a savepoint
    /// released. What's kept is what committed, never what the rolled-back savepoint wrote.
    /// </summary>
    [Fact]
    public async Task A_savepoint_rolled_back_keeps_nothing_it_wrote_and_one_released_keeps_what_it_did()
    {
        var db = await SearchProof.ManagedAsync(postgres);
        var (kept, gone) = (Guid.NewGuid(), Guid.NewGuid());
        await SearchProof.AsPlatformAsync(db, $"""insert into proof_rows ("Id", "Tenant", "Name") values ('{gone}', 'acme', 'Gonezq Row')""");
        await SearchProof.AsPlatformAsync(db, $"""
            insert into proof_rows ("Id", "Tenant", "Name", "Note") values ('{kept}', 'acme', 'Savepointzq Row', 'outerzq');
            savepoint inner_write;
            update proof_rows set "Name" = 'Innerzq Row', "Note" = 'innernotezq', "Tenant" = 'globex' where "Id" = '{kept}';
            rollback to savepoint inner_write;
            savepoint removal;
            delete from proof_rows where "Id" = '{gone}';
            release savepoint removal;
            """);

        Assert.Equal(0, await SearchProof.KeptAnywhereAsync(db.Master, "proof_rows", "innerzq"));
        Assert.Equal(0, await SearchProof.KeptAnywhereAsync(db.Master, "proof_rows", "innernotezq"));
        Assert.Equal(0, await SearchProof.KeptAnywhereAsync(db.Master, "proof_rows", "gonezq"));
        Assert.Equal([kept.ToString()], (await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "savepointzq")).Select(h => h.Key));
        Assert.Empty(await SearchProof.DirectAsync(db.App, "proof_rows", "globex", "savepointzq"));
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows", cleaned: true));
    }

    /// <summary>
    /// A table too large to fill in its migration, filled after it while the app writes: one row held by a writer, and, once rows
    /// before it are filled and it isn't, a filled row's words changed, a row still ahead of the fill changed, a row inserted, a filled
    /// row deleted and another moved to another scope, each committed while the search still fills and answers nothing; then the
    /// held row let go unwritten, so only the fill keeps it. Once ready, what's kept is a fresh fill of the rows as they are.
    /// </summary>
    [Fact]
    public async Task Writes_committed_while_a_fill_is_held_mid_way_are_all_kept_once_it_is_ready()
    {
        var db = await SearchProof.ManagedAsync(postgres, search: false);
        await SeedAsync(db, 12_000, new Random(2));
        await PostgresFixture.ExecuteOnAsync(db.Owner, LeveeSchema.DeclaredSearch(SearchProof.ModelOf<ProofDb>()));
        var keys = await SearchProof.LinesAsync(db.Master, """select "Id"::text from proof_rows order by "Id" """);
        var (held, filled, ahead, removed, moved) = (keys[6500], keys[100], keys[9000], keys[200], keys[300]);

        await using var fill = await HeldFill.StartAsync(db.App, db.Master, db.Owner, held, filled);
        var inserted = Guid.NewGuid();
        await SearchProof.AsPlatformAsync(db, $"""
            update proof_rows set "Name" = 'Filledzq Changed', "Email" = 'filled@zq.test' where "Id" = '{filled}';
            update proof_rows set "Name" = 'Aheadzq Changed', "Note" = null where "Id" = '{ahead}';
            insert into proof_rows ("Id", "Tenant", "Name", "Phone") values ('{inserted}', 'acme', 'Insertedzq Meanwhile', '555 123 4567');
            delete from proof_rows where "Id" = '{removed}';
            update proof_rows set "Tenant" = 'moved' where "Id" = '{moved}';
            """);
        var stateMeanwhile = await SearchProof.TextAsync(db.Master, "select state from levee_search_index where relation = 'proof_rows'::regclass");
        var answeredMeanwhile = await Record.ExceptionAsync(() => SearchProof.DirectAsync(db.App, "proof_rows", "acme", "insertedzq"));
        var touched = new HashSet<string>([filled, ahead, inserted.ToString(), removed, moved], StringComparer.Ordinal);
        var meanwhile = await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows", filling: true, filled: touched);
        await fill.ReleaseAsync();

        Assert.Equal("filling", stateMeanwhile);
        Assert.Equal("LVS02", (answeredMeanwhile as PostgresException)?.SqlState);
        // Nothing is ready yet, and what the writes left in the filling generation for the rows they touched is exactly theirs.
        Assert.Equal("proof_rows: no ready generation", meanwhile);
        Assert.Equal("ready", await SearchProof.TextAsync(db.Master, "select state from levee_search_index where relation = 'proof_rows'::regclass"));
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows"));
        Assert.Equal([moved], (await SearchProof.DirectAsync(db.App, "proof_rows", "moved", await NameWordAsync(db, moved))).Select(h => h.Key));
        var (heldScope, heldWord) = (await SearchProof.TextAsync(db.Master, $"""select "Tenant" from proof_rows where "Id" = '{held}'"""), await NameWordAsync(db, held));
        Assert.Contains(held, (await SearchProof.DirectAsync(db.App, "proof_rows", heldScope, heldWord)).Select(h => h.Key));
    }

    private static async Task<string> NameWordAsync(ProofDatabase db, string key) =>
        (await SearchProof.TextAsync(db.Master, $"""select "Name" from proof_rows where "Id" = '{key}'""")).Split(' ')[0];

    /// <summary>
    /// A writer that holds the table, its row not yet committed, as a migration installs the table's search: the install waits for
    /// it, and once it commits its row is kept as every other is.
    /// </summary>
    [Fact]
    public async Task A_write_holding_the_table_as_its_search_is_installed_is_kept_once_it_commits()
    {
        var db = await SearchProof.ManagedAsync(postgres, search: false);
        await SeedAsync(db, 50, new Random(3));
        await using var writer = new NpgsqlConnection(db.App);
        await writer.OpenAsync(Ct);
        await using var tx = await writer.BeginTransactionAsync(Ct);
        await RunAsync(writer, tx, """select set_config('levee.scope', 'acme', true); insert into proof_rows ("Id", "Tenant", "Name") values (gen_random_uuid(), 'acme', 'Holdingzq Writer')""");

        var installing = PostgresFixture.ExecuteOnAsync(db.Owner, LeveeSchema.DeclaredSearch(SearchProof.ModelOf<ProofDb>())
            + LeveeSchema.Grants("app"));
        await UntilAsync(db, $"""
            select count(*) from pg_locks l join pg_stat_activity a on a.pid = l.pid
            where a.datname = '{db.Name}' and not l.granted and l.relation = 'proof_rows'::regclass
            """);
        await tx.CommitAsync(Ct);
        await installing;

        Assert.Single(await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "holdingzq"));
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows"));
    }

    /// <summary>
    /// A personal word and a personal identifier, kept by both the generation answering and the one filling beside it, changed,
    /// cleared, or their row deleted by the app: neither generation keeps any of them, then or once the new one is ready, when the
    /// old one's tables are gone; and a personal field no longer searched leaves none of its words once its replacement is.
    /// </summary>
    [Fact]
    public async Task Personal_values_changed_cleared_or_deleted_while_a_new_generation_fills_leave_nothing_in_either()
    {
        var db = await SearchProof.ManagedAsync(postgres, search: false);
        await SeedAsync(db, 11_000, new Random(4));
        // The first keys in the key's order, so the new generation's first batch keeps them before the held row stops it.
        var (changed, cleared, deleted, mailed, unmailed) = (Guid.Parse("00000000-0000-4000-8000-000000000001"), Guid.Parse("00000000-0000-4000-8000-000000000002"),
            Guid.Parse("00000000-0000-4000-8000-000000000003"), Guid.Parse("00000000-0000-4000-8000-000000000004"), Guid.Parse("00000000-0000-4000-8000-000000000005"));
        await SearchProof.AsPlatformAsync(db, $"""
            insert into proof_rows ("Id", "Tenant", "Name", "Note", "Email") values
              ('{changed}', 'acme', 'Pia Holm', 'diagnosiszqa', null),
              ('{cleared}', 'acme', 'Lev Holm', 'diagnosiszqb', null),
              ('{deleted}', 'acme', 'Ola Holm', 'diagnosiszqc', 'ola.private@zq.test'),
              ('{mailed}', 'acme', 'Eva Holm', null, 'eva.private@zq.test'),
              ('{unmailed}', 'acme', 'Ivo Holm', null, 'ivo.private@zq.test');
            """);
        await PostgresFixture.ExecuteOnAsync(db.Owner, LeveeSchema.DeclaredSearch(SearchProof.ModelOf<ProofDb>()) + LeveeSchema.FillSearch());
        var old = await SearchProof.TextAsync(db.Master, "select id from levee_search_index where relation = 'proof_rows'::regclass");
        var keys = await SearchProof.LinesAsync(db.Master, """select "Id"::text from proof_rows order by "Id" """);
        await PostgresFixture.ExecuteOnAsync(db.Owner, LeveeSchema.DeclaredSearch(SearchProof.ModelOf<ProofWithoutCodeDb>()));
        string[] gone = ["diagnosiszqa", "diagnosiszqb", "diagnosiszqc", "ola.private@zq.test", "eva.private@zq.test", "ivo.private@zq.test"];

        await using (var fill = await HeldFill.StartAsync(db.App, db.Master, db.Owner, keys[5500], unmailed.ToString()))
        {
            foreach (var value in gone)
            {
                Assert.True(await SearchProof.KeptInAsync(db.Master, old, value) > 0, $"{value} not kept by the generation answering");
                Assert.True(await SearchProof.KeptInAsync(db.Master, fill.Generation, value) > 0, $"{value} not kept by the generation filling");
            }
            await using (var app = new NpgsqlConnection(db.App))
            {
                await app.OpenAsync(Ct);
                await using var tx = await app.BeginTransactionAsync(Ct);
                await RunAsync(app, tx, "select set_config('levee.scope', 'acme', true)");
                foreach (var write in new[]
                {
                    $"""update proof_rows set "Note" = 'healedzq' where "Id" = '{changed}'""",
                    $"""update proof_rows set "Note" = null where "Id" = '{cleared}'""",
                    $"""delete from proof_rows where "Id" = '{deleted}'""",
                    $"""update proof_rows set "Email" = 'eva.new@zq.test' where "Id" = '{mailed}'""",
                    $"""update proof_rows set "Email" = null where "Id" = '{unmailed}'""",
                })
                {
                    Assert.Equal(1, await RunAsync(app, tx, write));
                }
                await tx.CommitAsync(Ct);
            }
            foreach (var value in gone)
            {
                Assert.True(await SearchProof.KeptInAsync(db.Master, old, value) == 0, $"{value} kept by the generation answering");
                Assert.True(await SearchProof.KeptInAsync(db.Master, fill.Generation, value) == 0, $"{value} kept by the generation filling");
            }
            await fill.ReleaseAsync();
        }

        Assert.Equal(0, await SearchProof.GenerationTablesAsync(db.Master, old));
        foreach (var value in gone)
        {
            Assert.True(await SearchProof.KeptAnywhereAsync(db.Master, "proof_rows", value) == 0, $"{value} kept once the new generation is ready");
        }
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows", declared: SearchProof.Declared(code: false), cleaned: true));
        Assert.Single(await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "healedzq"));

        var withNote = await SearchProof.TextAsync(db.Master, "select id from levee_search_index where relation = 'proof_rows'::regclass");
        await PostgresFixture.ExecuteOnAsync(db.Owner, LeveeSchema.DeclaredSearch(SearchProof.ModelOf<ProofWithoutNoteDb>()) + LeveeSchema.FillSearch());
        Assert.Equal(0, await SearchProof.GenerationTablesAsync(db.Master, withNote));
        Assert.Equal(0, await SearchProof.KeptAnywhereAsync(db.Master, "proof_rows", "healedzq"));
        Assert.Equal(0, await SearchProof.KeptAnywhereAsync(db.Master, "proof_rows", "note"));
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows", declared: SearchProof.Declared(note: false), cleaned: true));
    }

    /// <summary>
    /// An operation's transaction of three writes while a table's fill runs: a row inserted, a filled row renamed off a word every row
    /// has, and a row of the batch the fill is on deleted. The fill gives way: the operation commits with no error, and once ready
    /// what's kept is a fresh fill of the rows.
    /// </summary>
    [Fact]
    public async Task An_operations_writes_while_a_fill_runs_commit_without_error_and_are_kept_once_ready()
    {
        var db = await SearchProof.ManagedAsync(postgres, search: false);
        await SearchProof.AsPlatformAsync(db, """
            insert into proof_rows ("Id", "Tenant", "Name", "Note")
              select gen_random_uuid(), 't1', 'Upgraded Person' || (g % 500), 'notezq' || (g % 40) from generate_series(1, 12000) g
            """);
        await PostgresFixture.ExecuteOnAsync(db.Owner, LeveeSchema.DeclaredSearch(SearchProof.ModelOf<ProofDb>()));
        var keys = await SearchProof.LinesAsync(db.Master, """select "Id"::text from proof_rows order by "Id" """);

        // Synchronised on the batch before the held row's, so the fill is on the held row's batch as the operation writes.
        await using var fill = await HeldFill.StartAsync(db.App, db.Master, db.Owner, keys[5500], keys[4999]);
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await RunAsync(connection, tx, $"""
            select set_config('levee.scope', 't1', true);
            insert into proof_rows ("Id", "Tenant", "Name", "Note") values (gen_random_uuid(), 't1', 'Meanwhilezq Writer', 'notezq99');
            update proof_rows set "Name" = 'Renamedzq Person', "Note" = null where "Id" = '{keys[100]}';
            """);
        var deleting = RunAsync(connection, tx, $"""delete from proof_rows where "Id" = '{keys[5000]}'""");
        // A fill that still holds the batch's rows makes the delete wait on it: let go only once it does, so the operation is the
        // first to wait, the one a deadlock would take; a fill that holds nothing lets it through.
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!deleting.IsCompleted && await SearchProof.ScalarAsync(db.Master, $"""
            select count(*) from pg_stat_activity where datname = '{db.Name}' and wait_event_type = 'Lock' and query like 'delete from proof_rows%'
            """) == 0)
        {
            Assert.True(DateTime.UtcNow < until, "the delete neither ran nor waited");
            await Task.Delay(25, Ct);
        }
        var releasing = fill.ReleaseAsync();
        Assert.Equal(1, await deleting);
        await tx.CommitAsync(Ct);
        await releasing;

        Assert.Equal("ready", await SearchProof.TextAsync(db.Master, "select state from levee_search_index where relation = 'proof_rows'::regclass"));
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows"));
        Assert.Equal(0, await SearchProof.ScalarAsync(db.Master, $"""select count(*) from proof_rows where "Id" = '{keys[5000]}'"""));
        Assert.Single(await SearchProof.DirectAsync(db.App, "proof_rows", "t1", "meanwhilezq"));
        Assert.Single(await SearchProof.DirectAsync(db.App, "proof_rows", "t1", "renamedzq"));
    }

    /// <summary>
    /// A generation recorded as folded under another version of ICU, upgraded while the app writes: the upgrade leaves a new one
    /// filling beside it; the old one answers meanwhile, kept by every write; once the new one is ready the old one's tables are
    /// gone and what's kept is a fresh fill of the rows.
    /// </summary>
    [Fact]
    public async Task A_generation_folded_under_another_icu_answers_while_its_upgrade_fills_and_is_then_a_fresh_fill()
    {
        var db = await SearchProof.ManagedAsync(postgres, search: false);
        await SeedAsync(db, 12_000, new Random(5));
        await PostgresFixture.ExecuteOnAsync(db.Owner, LeveeSchema.DeclaredSearch(SearchProof.ModelOf<ProofDb>()) + LeveeSchema.FillSearch());
        var old = await SearchProof.TextAsync(db.Master, "select id from levee_search_index where relation = 'proof_rows'::regclass");
        await PostgresFixture.ExecuteOnAsync(db.Master, $"update levee_search_index set folding = '0.0' where id = {old}");
        await PostgresFixture.ExecuteOnAsync(db.Owner, LeveeSchema.Upgrade());
        Assert.Equal($"{old}:ready", string.Join(",", (await SearchProof.LinesAsync(db.Master,
            "select id::text || ':' || state from levee_search_index where relation = 'proof_rows'::regclass order by id")).Take(1)));
        var keys = await SearchProof.LinesAsync(db.Master, """select "Id"::text from proof_rows order by "Id" """);

        var (inserted, renamed, removed) = (Guid.NewGuid(), keys[100], keys[9000]);
        await using (var fill = await HeldFill.StartAsync(db.App, db.Master, db.Owner, keys[6500], keys[200]))
        {
            Assert.NotEqual(old, fill.Generation);
            await SearchProof.AsPlatformAsync(db, $"""
                insert into proof_rows ("Id", "Tenant", "Name") values ('{inserted}', 'acme', 'Zebrafinch Writer');
                update proof_rows set "Name" = 'Lanternfish Person', "Tenant" = 'acme' where "Id" = '{renamed}';
                delete from proof_rows where "Id" = '{removed}';
                """);
            Assert.Equal([inserted.ToString()], (await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "zebrafinch")).Select(h => h.Key));
            Assert.Equal([renamed], (await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "lanternfish")).Select(h => h.Key));
            Assert.True(await SearchProof.KeptInAsync(db.Master, old, "zebrafinch") > 0, "the generation answering doesn't keep the write");
            await fill.ReleaseAsync();
        }

        Assert.Equal(0, await SearchProof.GenerationTablesAsync(db.Master, old));
        Assert.Equal(1, await SearchProof.ScalarAsync(db.Master, "select count(*) from levee_search_index where relation = 'proof_rows'::regclass and state = 'ready'"));
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows"));
        Assert.Equal([inserted.ToString()], (await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "zebrafinch")).Select(h => h.Key));
    }

    private static async Task UntilAsync(ProofDatabase db, string countSql)
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        while (await SearchProof.ScalarAsync(db.Master, countSql) == 0)
        {
            Assert.True(DateTime.UtcNow < until, $"never: {countSql}");
            await Task.Delay(25, Ct);
        }
    }

    private static Task<int> RunAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string sql) => RunUntilAsync(connection, tx, sql, Ct);

    private static async Task<int> RunUntilAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string sql, CancellationToken token)
    {
        await using var command = new NpgsqlCommand(sql, connection, tx);
        return await command.ExecuteNonQueryAsync(token);
    }
}
