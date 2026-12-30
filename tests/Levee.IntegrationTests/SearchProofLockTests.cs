using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Two writers in one scope, each on rows of its own: a searched table makes them wait on each other, or deadlock, no more than
/// the same table unsearched does. Two connections, no load; a wait is a lock not granted within a few seconds.
/// </summary>
public sealed class SearchProofLockTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Tx)> WriterAsync(ProofDatabase db)
    {
        var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        var tx = await connection.BeginTransactionAsync(Ct);
        await RunAsync(connection, tx, "select set_config('levee.scope', 'acme', true); set local lock_timeout = '4s'");
        return (connection, tx);
    }

    private static async Task RunAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, tx);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>What became of a write: done, waited past its lock's bound, or a deadlock's victim.</summary>
    private static async Task<string> OutcomeAsync(Task write)
    {
        try
        {
            await write;
            return "done";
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
            await RunAsync(a, atx, Rename(Rows[0], "Alpha"));
            outcomes.Add(await OutcomeAsync(RunAsync(b, btx, other)));
            await btx.RollbackAsync(Ct);
            await atx.RollbackAsync(Ct);
            await a.DisposeAsync();
            await b.DisposeAsync();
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
        await a.DisposeAsync();
        await b.DisposeAsync();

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
        await RunAsync(a, atx, Add("Zyxneworda John"));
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
        await a.DisposeAsync();
        await b.DisposeAsync();

        Assert.Equal("done; done, done, done, done", $"{same}; {crossed}");
    }
}
