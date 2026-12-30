using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Two writers in one scope, each on rows of its own: a searched table makes them wait on each other, or deadlock, no more than
/// the same table unsearched does. Two connections, no load; a wait is a lock not granted within a few seconds.
/// </summary>
public sealed class SearchProofLockTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Every connection a test opened, closed when it ends however it ends, so no open transaction outlives it.</summary>
    private readonly List<NpgsqlConnection> _opened = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var connection in _opened)
        {
            await connection.DisposeAsync();
        }
    }

    private async Task<NpgsqlConnection> OpenAsync(ProofDatabase db)
    {
        var connection = new NpgsqlConnection(db.App);
        _opened.Add(connection);
        await connection.OpenAsync(Ct);
        return connection;
    }

    private static readonly Guid[] Rows = [.. Enumerable.Range(1, 6).Select(i => Guid.Parse($"20000000-0000-7000-8000-00000000000{i}"))];

    private async Task<ProofDatabase> TableAsync(bool searched)
    {
        var db = await SearchProof.ManagedAsync(postgres, search: searched);
        await SearchProof.AsPlatformAsync(db, $"""
            insert into proof_rows ("Id", "Tenant", "Name") values
              ('{Rows[0]}', 'acme', 'John Alpha'), ('{Rows[1]}', 'acme', 'Smith Beta'), ('{Rows[2]}', 'acme', 'Smith Gamma'),
              ('{Rows[3]}', 'acme', 'John Delta'), ('{Rows[4]}', 'acme', 'John Smith'), ('{Rows[5]}', 'acme', 'Ann Lee');
            """);
        return db;
    }

    private async Task<(NpgsqlConnection Connection, NpgsqlTransaction Tx)> WriterAsync(ProofDatabase db)
    {
        var connection = await OpenAsync(db);
        var tx = await connection.BeginTransactionAsync(Ct);
        await RunAsync(connection, tx, "select set_config('levee.scope', 'acme', true); set local lock_timeout = '4s'");
        return (connection, tx);
    }

    private static async Task<int> RunAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, tx);
        return await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>
    /// What became of a write of one row: done, waited past its lock's bound, or a deadlock's victim; one that wrote no row (hidden by
    /// the policy, its row gone) says so, so a write that took no lock never passes as one that waited on none.
    /// </summary>
    private static async Task<string> OutcomeAsync(Task<int> write)
    {
        try
        {
            var rows = await write;
            return rows == 1 ? "done" : $"{rows} rows";
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return "waited";
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.DeadlockDetected)
        {
            return "deadlocked";
        }
    }

    private static string Rename(Guid row, string name) => $"""update proof_rows set "Name" = '{name}' where "Id" = '{row}'""";

    private static string Add(string name) => $"""insert into proof_rows ("Id", "Tenant", "Name") values (gen_random_uuid(), 'acme', '{name}')""";

    /// <summary>
    /// A row loses a word other rows still have ("john"), its transaction open; another writer inserts a row with that word, changes
    /// another word of a row that keeps it, or gives it to a row that hadn't it. None of them waits, as none would on the table unsearched.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_row_losing_a_word_others_still_use_makes_no_other_writer_of_that_word_wait(bool searched)
    {
        var db = await TableAsync(searched);
        var outcomes = new List<string>();
        foreach (var other in new[] { Add("John Brown"), Rename(Rows[3], "John Delto"), Rename(Rows[5], "John Lee") })
        {
            var (a, atx) = await WriterAsync(db);
            var (b, btx) = await WriterAsync(db);
            Assert.Equal(1, await RunAsync(a, atx, Rename(Rows[0], "Alpha")));
            outcomes.Add(await OutcomeAsync(RunAsync(b, btx, other)));
            await btx.RollbackAsync(Ct);
            await atx.RollbackAsync(Ct);
        }
        Assert.Equal("done, done, done", string.Join(", ", outcomes));
    }

    /// <summary>
    /// Two writers each drop two words other rows still have ("john", "smith") from two rows of their own, in opposite orders. Neither waits and neither is a deadlock's victim, as on the table unsearched.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_writers_dropping_shared_words_in_opposite_orders_never_deadlock(bool searched)
    {
        var db = await TableAsync(searched);
        var (a, atx) = await WriterAsync(db);
        var (b, btx) = await WriterAsync(db);
        var steps = new List<string>
        {
            await OutcomeAsync(RunAsync(a, atx, Rename(Rows[0], "Alpha"))),
            await OutcomeAsync(RunAsync(b, btx, Rename(Rows[2], "Gamma"))),
        };
        var first = OutcomeAsync(RunAsync(a, atx, Rename(Rows[1], "Beta")));
        await Task.Delay(1500, Ct);
        var second = await OutcomeAsync(RunAsync(b, btx, Rename(Rows[3], "Delta")));
        steps.Add(await first);
        steps.Add(second);
        var outcomes = string.Join(", ", steps);
        await atx.RollbackAsync(Ct);
        await btx.RollbackAsync(Ct);

        Assert.Equal("done, done, done, done", outcomes);
    }

    /// <summary>
    /// Two writers inserting rows with words no row had before: one the other's brand-new word, its transaction open; then each the
    /// other's in opposite orders. Neither waits, nor deadlocks, as on the table unsearched.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Inserts_of_brand_new_words_never_wait_on_or_deadlock_with_each_other(bool searched)
    {
        var db = await TableAsync(searched);
        var (a, atx) = await WriterAsync(db);
        var (b, btx) = await WriterAsync(db);
        Assert.Equal(1, await RunAsync(a, atx, Add("Zyxneworda John")));
        var same = await OutcomeAsync(RunAsync(b, btx, Add("Zyxneworda Ann")));
        await btx.RollbackAsync(Ct);
        await atx.RollbackAsync(Ct);

        (a, atx) = await WriterAsync(db);
        (b, btx) = await WriterAsync(db);
        var setup = $"{await OutcomeAsync(RunAsync(a, atx, Add("Zyxnewordb John")))}, {await OutcomeAsync(RunAsync(b, btx, Add("Zyxnewordc John")))}";
        var first = RunAsync(a, atx, Add("Zyxnewordc Ann"));
        await Task.Delay(1500, Ct);
        var second = OutcomeAsync(RunAsync(b, btx, Add("Zyxnewordb Ann")));
        var crossed = $"{setup}, {await OutcomeAsync(first)}, {await second}";
        await atx.RollbackAsync(Ct);
        await btx.RollbackAsync(Ct);

        Assert.Equal("done; done, done, done, done", $"{same}; {crossed}");
    }

    /// <summary>
    /// Two writers at once, each in <paramref name="isolation"/>, both snapshots taken before either writes: the first's write, then
    /// the second's, which may wait on it, then the first commits and the second does. A write refused as contention is sent again
    /// as a job would; one refused outright is left undone. Whatever each came to: "committed" (after contention or not), or the
    /// refusal's state.
    /// </summary>
    private async Task<(string First, string Second)> RaceAsync(ProofDatabase db, System.Data.IsolationLevel isolation, string first, string second)
    {
        async Task<(NpgsqlConnection, NpgsqlTransaction)> BeginAsync()
        {
            var connection = await OpenAsync(db);
            var tx = await connection.BeginTransactionAsync(isolation, Ct);
            await RunAsync(connection, tx, "select set_config('levee.scope', 'acme', true); set local lock_timeout = '10s'; select count(*) from levee_audit");
            return (connection, tx);
        }
        async Task<string> FinishAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Task<int> write, string sql)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    if (await write != 1)
                    {
                        await tx.RollbackAsync(Ct);
                        return "no row";
                    }
                    await tx.CommitAsync(Ct);
                    return attempt == 0 ? "committed" : "committed after contention";
                }
                catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.LockNotAvailable && attempt < 5)
                {
                    await tx.RollbackAsync(Ct);
                    (connection, tx) = await BeginAsync();
                    write = RunAsync(connection, tx, sql);
                }
                catch (PostgresException e)
                {
                    await tx.RollbackAsync(Ct);
                    return e.SqlState;
                }
            }
        }
        var (a, atx) = await BeginAsync();
        var (b, btx) = await BeginAsync();
        var firstWrite = RunAsync(a, atx, first);
        try
        {
            await firstWrite;
        }
        catch (PostgresException)
        {
        }
        var secondWrite = RunAsync(b, btx, second);
        await Task.WhenAny(secondWrite, Task.Delay(1000, Ct));
        return (await FinishAsync(a, atx, firstWrite, first), await FinishAsync(b, btx, secondWrite, second));
    }

    /// <summary>
    /// The last two rows using a word, each dropped by its own writer at once: once both commit, no posting of it is left and no
    /// search finds it, what's kept is a fresh fill of the rows but for a copy of it listed loose, and later writes leave none. Either may wait, or be refused as contention and sent again; neither is
    /// refused outright, as neither would be on the table unsearched.
    /// </summary>
    [Theory]
    [InlineData(System.Data.IsolationLevel.ReadCommitted, true)]
    [InlineData(System.Data.IsolationLevel.ReadCommitted, false)]
    [InlineData(System.Data.IsolationLevel.RepeatableRead, true)]
    [InlineData(System.Data.IsolationLevel.RepeatableRead, false)]
    public async Task The_last_two_uses_of_a_word_dropped_at_once_leave_neither_the_word_nor_a_posting(System.Data.IsolationLevel isolation, bool deleted)
    {
        var db = await TableAsync(searched: true);
        var (one, two) = (Guid.NewGuid(), Guid.NewGuid());
        await SearchProof.AsPlatformAsync(db, $"""insert into proof_rows ("Id", "Tenant", "Name") values ('{one}', 'acme', 'Lastzq One'), ('{two}', 'acme', 'Lastzq Two')""");

        var (first, second) = await RaceAsync(db, isolation,
            deleted ? $"""delete from proof_rows where "Id" = '{one}'""" : Rename(one, "One"),
            Rename(two, "Two"));

        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows"));
        Assert.True(first.StartsWith("committed", StringComparison.Ordinal) && second.StartsWith("committed", StringComparison.Ordinal), $"refused: {first}, {second}");
        Assert.Empty(await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "lastzq"));
        Assert.Empty(await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "lastqz"));
        await LaterWritesAsync(db);
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows", cleaned: true));
        Assert.Equal(0, await SearchProof.KeptAnywhereAsync(db.Master, "proof_rows", "lastzq"));
    }

    /// <summary>
    /// Later writes of the app's, read committed, in the scope, each on a row of its own: what clears a copy of a word an earlier
    /// write couldn't judge without waiting.
    /// </summary>
    private static async Task LaterWritesAsync(ProofDatabase db)
    {
        for (var i = 0; i < 3; i++)
        {
            await using var connection = new NpgsqlConnection(db.App);
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await RunAsync(connection, tx, $"""select set_config('levee.scope', 'acme', true); insert into proof_rows ("Id", "Tenant", "Name") values (gen_random_uuid(), 'acme', 'Later Writer')""");
            await tx.CommitAsync(Ct);
        }
    }

    /// <summary>
    /// One writer drops the last use of a word while another adds a row with it, in either order: the added row is found by the word
    /// and by a typo of it, and what's kept is a fresh fill of the rows, after later writes with no loose copy left.
    /// </summary>
    [Theory]
    [InlineData(System.Data.IsolationLevel.ReadCommitted, true)]
    [InlineData(System.Data.IsolationLevel.ReadCommitted, false)]
    [InlineData(System.Data.IsolationLevel.RepeatableRead, true)]
    [InlineData(System.Data.IsolationLevel.RepeatableRead, false)]
    public async Task A_words_last_use_dropped_while_another_writer_adds_it_leaves_the_added_row_found_exactly_and_by_a_typo(System.Data.IsolationLevel isolation, bool dropFirst)
    {
        var db = await TableAsync(searched: true);
        var (gone, added) = (Guid.NewGuid(), Guid.NewGuid());
        await SearchProof.AsPlatformAsync(db, $"""insert into proof_rows ("Id", "Tenant", "Name") values ('{gone}', 'acme', 'Lastzq Gone')""");
        var drop = Rename(gone, "Gone");
        var add = $"""insert into proof_rows ("Id", "Tenant", "Name") values ('{added}', 'acme', 'Lastzq Added')""";

        var (first, second) = await RaceAsync(db, isolation, dropFirst ? drop : add, dropFirst ? add : drop);

        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows"));
        Assert.True(first.StartsWith("committed", StringComparison.Ordinal) && second.StartsWith("committed", StringComparison.Ordinal), $"refused: {first}, {second}");
        Assert.Equal([added.ToString()], (await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "lastzq")).Select(h => h.Key));
        Assert.Equal([added.ToString()], (await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "lastqz")).Select(h => h.Key));
        await LaterWritesAsync(db);
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows", cleaned: true));
        Assert.Equal([added.ToString()], (await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "lastzq")).Select(h => h.Key));
    }

    /// <summary>
    /// A repeatable-read or serializable writer that renames a row, clears a field and deletes a row, each dropping words other rows
    /// still use: taken, as the table unsearched takes it; the row deleted is found by none of its words, and later writes leave no
    /// copy of them loose.
    /// </summary>
    [Theory]
    [InlineData(false, System.Data.IsolationLevel.RepeatableRead)]
    [InlineData(true, System.Data.IsolationLevel.RepeatableRead)]
    [InlineData(false, System.Data.IsolationLevel.Serializable)]
    [InlineData(true, System.Data.IsolationLevel.Serializable)]
    public async Task A_repeatable_read_or_serializable_write_dropping_words_is_taken_as_the_unsearched_table_takes_it(bool searched, System.Data.IsolationLevel isolation)
    {
        var db = await TableAsync(searched);
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(isolation, Ct);
        await RunAsync(connection, tx, "select set_config('levee.scope', 'acme', true)");

        Assert.Equal(1, await RunAsync(connection, tx, Rename(Rows[0], "Alpha")));
        Assert.Equal(1, await RunAsync(connection, tx, $"""update proof_rows set "Name" = 'John' where "Id" = '{Rows[4]}'"""));
        Assert.Equal(1, await RunAsync(connection, tx, $"""delete from proof_rows where "Id" = '{Rows[1]}'"""));
        await tx.CommitAsync(Ct);

        if (searched)
        {
            Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows"));
            Assert.Empty(await SearchProof.DirectAsync(db.App, "proof_rows", "acme", "beta"));
            await LaterWritesAsync(db);
            Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows", cleaned: true));
        }
    }

    /// <summary>
    /// A repeatable-read write changes a row, then, with nothing else running, a read committed write deletes another row sharing a
    /// word with it ("john"): the delete is uncontended, so it leaves nothing loose, and later writes leave nothing loose either.
    /// </summary>
    [Fact]
    public async Task An_uncontended_delete_after_a_repeatable_read_write_leaves_nothing_loose()
    {
        var db = await TableAsync(searched: true);
        await using (var connection = new NpgsqlConnection(db.App))
        {
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, Ct);
            await RunAsync(connection, tx, "select set_config('levee.scope', 'acme', true)");
            Assert.Equal(1, await RunAsync(connection, tx, Rename(Rows[0], "John Alphb")));
            await tx.CommitAsync(Ct);
        }
        await using (var connection = new NpgsqlConnection(db.App))
        {
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await RunAsync(connection, tx, "select set_config('levee.scope', 'acme', true)");
            Assert.Equal(1, await RunAsync(connection, tx, $"""delete from proof_rows where "Id" = '{Rows[3]}'"""));
            await tx.CommitAsync(Ct);
        }

        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows", cleaned: true));
        await LaterWritesAsync(db);
        Assert.Equal("", await SearchProof.FreshFillDiffAsync(db.Master, "proof_rows", cleaned: true));
    }
}
