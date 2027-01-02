using Levee.EntityFrameworkCore;
using Levee.Generated;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A table declared removed against a migration adding a foreign key into it, through the dispatcher as the runtime role: a key
/// added while the ending looks for what references the table's rows waits for the ending, and one the ending waits on is seen
/// once committed, so no cascade reaches a row kept or another partition's; and two partitions' endings over the same tables
/// run beside each other.
/// </summary>
public sealed partial class PartitionEndingTests
{
    // ending_linked_gate's key is one the ending's look reads and holds the ending on, while the test holds the table.
    private static string LinkedTables => $"""
        create table ending_linked (id uuid primary key, account text not null);
        {LeveeSchema.Isolation("ending_linked", "account")}
        {LeveeSchema.RemoveAtEnding("ending_linked")}
        create table ending_linked_gate (linked uuid references ending_linked (id));
        create table ending_links (id uuid primary key, account text not null, linked uuid not null);
        {LeveeSchema.Isolation("ending_links", "account")}
        {LeveeSchema.KeepAfterEnding("ending_links", "Transfers, kept for the regulator.", KeptFor.Ever)}
        {LeveeSchema.Grants("app")}
        select set_config('levee.platform', 'on', true);
        insert into ending_linked values ('00000000-0000-0000-0000-0000000000a1', '{Acme}'), ('00000000-0000-0000-0000-0000000000b1', '{Globex}');
        insert into ending_links values (gen_random_uuid(), '{Acme}', '00000000-0000-0000-0000-0000000000a1'),
          (gen_random_uuid(), '{Globex}', '00000000-0000-0000-0000-0000000000a1'), (gen_random_uuid(), '{Globex}', '00000000-0000-0000-0000-0000000000b1');
        """;

    private static string Ungranted(string relation, string mode) => $"""
        select count(*) from pg_locks l join pg_database d on d.oid = l.database
        where d.datname = current_database() and l.relation = '{relation}'::regclass and l.mode = '{mode}' and not l.granted
        """;

    [Fact]
    public async Task A_foreign_key_added_while_the_ending_looks_for_references_waits_for_it_and_cascades_into_nothing()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, LinkedTables);
        using var host = Build(db);
        await using var gate = new NpgsqlConnection(db.Owner);
        await gate.OpenAsync(Ct);
        await using var held = await gate.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand("lock table ending_linked_gate in access exclusive mode", gate, held))
        {
            await hold.ExecuteNonQueryAsync(Ct);
        }

        var closing = Task.Run(() => DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct), Ct);
        await ActivityAsync(db, "The ending's look", Ungranted("ending_linked_gate", "AccessShareLock"));
        var adding = Task.Run(() => OwnerAsync(db.Owner, "alter table ending_links add foreign key (linked) references ending_linked (id) on delete cascade"), Ct);
        var waited = await WaitedAsync(db, adding, Ungranted("ending_linked", "ShareRowExclusiveLock"));
        await held.RollbackAsync(Ct);
        var closed = await closing;
        var added = await Record.ExceptionAsync(() => adding);

        Assert.True(waited, "The foreign key was added while the ending held the table.");
        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, (added as PostgresException)?.SqlState);
        Assert.Equal("acme:a1,globex:a1,globex:b1", await ScalarAsync(db,
            "select string_agg(account || ':' || right(linked::text, 2), ',' order by account, linked) from ending_links"));
        Assert.Equal("globex", await ScalarAsync(db, "select string_agg(account, ',') from ending_linked"));
    }

    [Fact]
    public async Task A_foreign_key_the_ending_waits_on_is_seen_once_committed_and_holds_the_ending()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, LinkedTables);
        using var host = Build(db);
        await using var migration = new NpgsqlConnection(db.Owner);
        await migration.OpenAsync(Ct);
        await using var adding = await migration.BeginTransactionAsync(Ct);
        await using (var add = new NpgsqlCommand("alter table ending_links add foreign key (linked) references ending_linked (id) on delete cascade", migration, adding))
        {
            await add.ExecuteNonQueryAsync(Ct);
        }

        var closing = Task.Run(() => DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct), Ct);
        await ActivityAsync(db, "The ending", Ungranted("ending_linked", "RowExclusiveLock"));
        await adding.CommitAsync(Ct);
        var closed = await closing;

        Assert.Equal(LeveeErrors.Internal, closed.Error?.Code);
        Assert.Contains(Logged.Entries, e => e.Exception?.Message == PostgresChecks.PartitionLeftBehind.Format("ending.close", Acme,
            "ending_linked (declared removed, and rows of another table, or of another partition, still reference its rows)"));
        Assert.Equal("acme:a1,globex:a1,globex:b1", await ScalarAsync(db,
            "select string_agg(account || ':' || right(linked::text, 2), ',' order by account, linked) from ending_links"));
        Assert.Equal("acme,globex", await ScalarAsync(db, "select string_agg(account, ',' order by account) from ending_linked"));
    }

    [Fact]
    public async Task Two_partitions_endings_over_the_same_removed_tables_run_beside_each_other()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"select set_config('levee.platform', 'on', true); delete from ending_notes where account = '{Acme}'");
        using var host = Build(db);
        await using var ending = await BeginAsync(db.App, $"""
            select set_config('levee.scope', '{Acme}', true), set_config('levee.subject', 'ada', true), set_config('levee.ends', 'on', true),
              levee_partition_fence('{Acme}', 'exclusive')
            """);
        Assert.False(await ending.RunAsync("select o_refused from levee_partition_end()") is string);
        Assert.Equal(0L, await ending.RunAsync("select count(*) from levee_partition_end_finish()"));

        var closed = await DispatcherOf(host).SendAsync(new CloseAccount(Globex), new Person("cy"), Ct).WaitAsync(Patience, Ct);
        await ending.CommitAsync();

        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal("members=0 ended=1 notes=0 kept=1 removed=0 held=0 plan=0 profiles=0 addresses=0", await LeftAsync(db, Acme));
        Assert.Equal("members=0 ended=1 notes=0 kept=1 removed=0 held=0 plan=0 profiles=0 addresses=0", await LeftAsync(db, Globex));
    }

    /// <summary>Whether <paramref name="task"/> came to wait, as <paramref name="count"/> counts, before it finished.</summary>
    private static async Task<bool> WaitedAsync(Database db, Task task, string count)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!task.IsCompleted)
        {
            if ((long)(await ScalarAsync(db, count))! > 0)
            {
                return true;
            }
            Assert.True(DateTime.UtcNow < deadline, "It neither waited nor finished.");
            await Task.Delay(25, Ct);
        }
        return false;
    }
}
