using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// The ending against every other write of its partition, through the dispatcher as the runtime role, in each order: another
/// ending, a write begun before it, a write waiting on it, a write sent from inside a write it's waiting for, and a writer beside
/// a transaction (an OAuth grant's ledger) both its own and another write's.
/// </summary>
public sealed partial class PartitionEndingTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>Until an ending of the database polls for its partition's fence, holding nothing a writer could want.</summary>
    private static Task PollingAsync(Database db) => ActivityAsync(db, "An ending",
        "select count(*) from pg_stat_activity where datname = current_database() and wait_event = 'PgSleep'");

    /// <summary>Until a transaction of the database waits on an advisory lock (a partition's fence, its mapping's).</summary>
    private static Task WaitingAsync(Database db) => ActivityAsync(db, "A transaction",
        "select count(*) from pg_locks l join pg_database d on d.oid = l.database where d.datname = current_database() and l.locktype = 'advisory' and not l.granted");

    private static async Task ActivityAsync(Database db, string what, string count)
    {
        var deadline = DateTime.UtcNow + Patience;
        while ((long)(await ScalarAsync(db, count))! == 0)
        {
            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail($"{what} never waited: {await ScalarAsync(db, "select string_agg(pid || ' ' || coalesce(usename, '') || ' ' || coalesce(state, '') || ' ' || coalesce(wait_event_type, '') || '/' || coalesce(wait_event, '') || ' ' || left(coalesce(query, ''), 200), E'\n') from pg_stat_activity where datname = current_database()")}");
            }
            await Task.Delay(25, Ct);
        }
    }

    private static string Gate() => Guid.CreateVersion7().ToString("N");

    [Fact]
    public async Task Two_endings_at_once_end_the_partition_once_and_the_second_finds_it_ended()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);
        var gate = Gate();

        var first = Task.Run(() => dispatcher.SendAsync(new CloseAccount(Acme, Gate: gate), new Person("ada"), Ct), Ct);
        await EndingGate.For(gate).Reached.Task.WaitAsync(Patience, Ct);
        var second = Task.Run(() => dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct), Ct);
        await PollingAsync(db);
        EndingGate.For(gate).Released.TrySetResult();

        Assert.True((await first).IsSuccess, (await first).Error?.Message);
        Assert.Equal(LeveeErrors.PartitionEnded, (await second).Error?.Code);
        Assert.Equal("members=0 ended=1 notes=0 kept=1 removed=0 held=0 plan=0 profiles=0 addresses=0", await LeftAsync(db, Acme));
    }

    [Fact]
    public async Task A_write_begun_before_the_ending_commits_first_and_the_ending_takes_what_it_wrote()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);
        var gate = Gate();

        var writing = Task.Run(() => dispatcher.SendAsync(new AddEndingNote(Acme, "during", gate), new Person("ada"), Ct), Ct);
        await EndingGate.For(gate).Reached.Task.WaitAsync(Patience, Ct);
        var closing = Task.Run(() => dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct), Ct);
        await PollingAsync(db);
        EndingGate.For(gate).Released.TrySetResult();

        Assert.True((await writing).IsSuccess, (await writing).Error?.Message);
        Assert.True((await closing).IsSuccess, (await closing).Error?.Message);
        Assert.Equal("members=0 ended=1 notes=0 kept=1 removed=0 held=0 plan=0 profiles=0 addresses=0", await LeftAsync(db, Acme));
    }

    [Fact]
    public async Task A_write_waiting_on_the_ending_is_refused_once_it_commits()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);
        var gate = Gate();

        var closing = Task.Run(() => dispatcher.SendAsync(new CloseAccount(Acme, Gate: gate), new Person("ada"), Ct), Ct);
        await EndingGate.For(gate).Reached.Task.WaitAsync(Patience, Ct);
        var writing = Task.Run(() => dispatcher.SendAsync(new AddEndingNote(Acme, "late"), new Person("ada"), Ct), Ct);
        var reading = await dispatcher.SendAsync(new EndingNotes(Acme), new Person("bo"), Ct);
        await WaitingAsync(db);
        EndingGate.For(gate).Released.TrySetResult();

        // A read takes no lock: it's answered from before the ending, whose rows it doesn't see yet.
        Assert.Equal(2L, reading.Value);
        Assert.True((await closing).IsSuccess, (await closing).Error?.Message);
        Assert.Equal(LeveeErrors.PartitionEnded, (await writing).Error?.Code);
        Assert.Equal("members=0 ended=1 notes=0 kept=1 removed=0 held=0 plan=0 profiles=0 addresses=0", await LeftAsync(db, Acme));
    }

    /// <summary>
    /// A write holding its unit open sends a second write to the same partition from its handler (a vendor's access, given once,
    /// kept at once), while an ending waits: the ending never queues for the partition, so the second is neither refused nor held
    /// up, both commit, and the ending ends the partition after them.
    /// </summary>
    [Fact]
    public async Task A_write_sent_from_inside_a_write_the_ending_waits_for_commits_and_so_does_the_ending()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);
        var gate = Gate();

        var outer = Task.Run(() => dispatcher.SendAsync(new EndingOuter(Acme, gate), new Person("ada"), Ct), Ct);
        await EndingGate.For(gate).Reached.Task.WaitAsync(Patience, Ct);
        var closing = Task.Run(() => dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct), Ct);
        await PollingAsync(db);
        EndingGate.For(gate).Released.TrySetResult();

        Assert.Equal("kept", (await outer).Value);
        Assert.True((await closing).IsSuccess, (await closing).Error?.Message);
        Assert.Equal(2L, await ScalarAsync(db, $"select count(*) from levee_audit where scope = '{Acme}' and operation in ('ending.note', 'ending.outer')"));
        Assert.Equal("members=0 ended=1 notes=0 kept=1 removed=0 held=0 plan=0 profiles=0 addresses=0", await LeftAsync(db, Acme));
    }

    private const string GrantRow = "00000000-0000-0000-0000-0000000000c1";

    /// <summary>A consent's tokens the vendor issued, kept in a transaction beside <paramref name="of"/>'s, in the account's scope.</summary>
    private static async Task<bool> ConsentEndedBesideAsync(Database db, int of, long turn)
    {
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Ct);
        await using (var scoped = new NpgsqlCommand($"select set_config('levee.scope', '{Acme}', true), set_config('levee.platform', 'off', true), set_config('levee.beside_of', '{of}', true)",
            connection, transaction))
        {
            await scoped.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand($"""
            select levee_oauth_consent_end('{Acme}', 'bank', 'public', 'ending_notes', '{GrantRow}', '{GrantRow}', {turn}, '\x01', interval '1 hour', '\x02')
            """, connection, transaction) { CommandTimeout = 15 };
        var kept = (bool)(await command.ExecuteScalarAsync(Ct))!;
        await transaction.CommitAsync(Ct);
        return kept;
    }

    private static string PendingGrant => $"""
        insert into levee_oauth_grant (scope, provider, connection, consent, pending, generation)
          values ('{Acme}', 'bank', 'public.ending_notes/{GrantRow}/{GrantRow}', 1, 1, 0);
        """;

    /// <summary>
    /// A write holding its partition, and a transaction beside it keeping a consent's tokens the vendor already issued, while an
    /// ending waits: kept, not held up, and the ending ends the partition after, retiring them.
    /// </summary>
    [Fact]
    public async Task Tokens_kept_beside_a_write_the_ending_waits_for_are_kept_and_the_ending_retires_them()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, PendingGrant);
        using var host = Build(db);
        await using var outer = new NpgsqlConnection(db.App);
        await outer.OpenAsync(Ct);
        await using var holding = await outer.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Ct);
        int pid;
        await using (var fenced = new NpgsqlCommand($"select pg_backend_pid() from (select set_config('levee.scope', '{Acme}', true), levee_partition_fence('{Acme}', 'shared')) f",
            outer, holding))
        {
            pid = (int)(await fenced.ExecuteScalarAsync(Ct))!;
        }

        var closing = Task.Run(() => DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct), Ct);
        await PollingAsync(db);
        var kept = await ConsentEndedBesideAsync(db, pid, 1);
        await holding.CommitAsync(Ct);

        Assert.True(kept);
        Assert.True((await closing).IsSuccess, (await closing).Error?.Message);
        Assert.Equal("2:none:true", await ScalarAsync(db, "select generation || ':' || state || ':' || (access_token is null) from levee_oauth_grant"));
    }

    /// <summary>
    /// An ending that acts at a vendor too (Effects.Write | Effects.External): a transaction beside it uses its partition's grant
    /// before its EndAsync, holding nothing up, and is refused once it has ended the partition.
    /// </summary>
    [Fact]
    public async Task An_ending_that_calls_its_vendor_uses_the_grant_before_it_ends_and_not_after()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, PendingGrant);
        using var host = Build(db);
        var before = Gate();
        var after = Gate();

        var closing = Task.Run(() => DispatcherOf(host).SendAsync(new CloseAccountAtVendor(Acme, before, after), new Person("ada"), Ct), Ct);
        await EndingGate.For(before).Reached.Task.WaitAsync(Patience, Ct);
        var kept = await ConsentEndedBesideAsync(db, EndingGate.For(before).Backend, 1);
        EndingGate.For(before).Released.TrySetResult();
        await EndingGate.For(after).Reached.Task.WaitAsync(Patience, Ct);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => ConsentEndedBesideAsync(db, EndingGate.For(after).Backend, 1));
        EndingGate.For(after).Released.TrySetResult();

        Assert.True(kept);
        Assert.Equal(LeveeSchema.PartitionEndedState, refused.SqlState);
        Assert.True((await closing).IsSuccess, (await closing).Error?.Message);
        Assert.Equal("members=0 ended=1 notes=0 kept=1 removed=0 held=0 plan=0 profiles=0 addresses=0", await LeftAsync(db, Acme));
    }

    /// <summary>A platform's write mapping the partition under a parent against its ending, each first: one or the other, never both.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_partition_mapped_under_a_parent_against_its_ending_is_one_or_the_other(bool endFirst)
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            create table ending_projects (id text primary key, organization text not null);
            {LeveeSchema.Shared("ending_projects")}
            {LeveeSchema.ScopeParents("ending_projects", "id", "organization")}
            {LeveeSchema.Grants("app")}
            """);
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);
        await using var platform = new NpgsqlConnection(db.App);
        await platform.OpenAsync(Ct);
        await using var mapping = await platform.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Ct);
        var map = new NpgsqlCommand($"select set_config('levee.platform', 'on', true); insert into ending_projects values ('{Acme}', 'org-1')", platform, mapping);

        if (endFirst)
        {
            var gate = Gate();
            var closing = Task.Run(() => dispatcher.SendAsync(new CloseAccount(Acme, Gate: gate), new Person("ada"), Ct), Ct);
            await EndingGate.For(gate).Reached.Task.WaitAsync(Patience, Ct);
            var mapped = Task.Run(() => map.ExecuteNonQueryAsync(Ct), Ct);
            await WaitingAsync(db);
            EndingGate.For(gate).Released.TrySetResult();

            Assert.True((await closing).IsSuccess, (await closing).Error?.Message);
            Assert.Equal(LeveeSchema.PartitionEndedState, (await Assert.ThrowsAsync<PostgresException>(() => mapped)).SqlState);
        }
        else
        {
            await map.ExecuteNonQueryAsync(Ct);
            var closing = Task.Run(() => dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct), Ct);
            await WaitingAsync(db);
            await mapping.CommitAsync(Ct);

            Assert.Equal(LeveeErrors.PartitionHeld, (await closing).Error?.Code);
            Assert.Equal("members=2 ended=0 notes=2 kept=1 removed=1 held=4 plan=1 profiles=1 addresses=1", await LeftAsync(db, Acme));
        }
        await map.DisposeAsync();
    }
    /// <summary>
    /// The runtime role calling the ending's functions as no Host of this release would: an ending never finished, or finished
    /// and then written after, doesn't commit.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_ending_left_unfinished_or_written_after_its_finish_doesnt_commit(bool finished)
    {
        var db = await DatabaseAsync();
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Ct);
        await using (var ending = new NpgsqlCommand($"""
            select set_config('levee.scope', '{Acme}', true), set_config('levee.subject', 'ada', true), set_config('levee.ends', 'on', true),
              levee_partition_fence('{Acme}', 'exclusive');
            select o_refused from levee_partition_end();
            delete from ending_notes;
            """ + (finished ? $"""
            select count(*) from levee_partition_end_finish();
            insert into ending_stray values (gen_random_uuid(), '{Acme}');
            """ : ""), connection, transaction))
        {
            await ending.ExecuteNonQueryAsync(Ct);
        }

        var refused = await Assert.ThrowsAsync<PostgresException>(() => transaction.CommitAsync(Ct));

        Assert.Equal(LeveeSchema.PartitionUnfinishedState, refused.SqlState);
        Assert.Equal("members=2 ended=0 notes=2 kept=1 removed=1 held=4 plan=1 profiles=1 addresses=1", await LeftAsync(db, Acme));
    }
    /// <summary>
    /// A connection's first consent begun beside the ending before its EndAsync, still uncommitted as the ending goes on: the
    /// ending waits for it, then retires what it made.
    /// </summary>
    [Fact]
    public async Task A_first_grant_begun_beside_the_ending_is_waited_for_and_retired()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var before = Gate();

        var closing = Task.Run(() => DispatcherOf(host).SendAsync(new CloseAccountAtVendor(Acme, before), new Person("ada"), Ct), Ct);
        await EndingGate.For(before).Reached.Task.WaitAsync(Patience, Ct);
        await using var beside = new NpgsqlConnection(db.App);
        await beside.OpenAsync(Ct);
        await using var consenting = await beside.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Ct);
        await using (var begun = new NpgsqlCommand($"""
            select set_config('levee.scope', '{Acme}', true), set_config('levee.platform', 'off', true), set_config('levee.beside_of', '{EndingGate.For(before).Backend}', true);
            select turn from levee_oauth_consent_begin('{Acme}', 'bank', 'public', 'ending_notes', '{GrantRow}', '{GrantRow}', decode(repeat('ab', 32), 'hex'));
            """, beside, consenting))
        {
            await begun.ExecuteNonQueryAsync(Ct);
        }
        EndingGate.For(before).Released.TrySetResult();
        await PollingAsync(db);
        await consenting.CommitAsync(Ct);

        Assert.True((await closing).IsSuccess, (await closing).Error?.Message);
        Assert.Equal("none:true:1", await ScalarAsync(db, "select state || ':' || (pending is null) || ':' || (select count(*) from levee_oauth_grant_retired) from levee_oauth_grant"));
    }
    /// <summary>
    /// A transaction beside the ending, its own handler's, still open as the ending reaches EndAsync: Postgres sees no cycle in an
    /// in-process wait, so the ending waits a bounded time, then is answered as contention, nothing ended.
    /// </summary>
    [Fact]
    public async Task An_ending_waiting_on_its_own_handlers_beside_transaction_gives_up_as_contention()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var before = Gate();

        var closing = Task.Run(() => DispatcherOf(host).SendAsync(new CloseAccountAtVendor(Acme, before), new Person("ada"), Ct), Ct);
        await EndingGate.For(before).Reached.Task.WaitAsync(Patience, Ct);
        await using var beside = new NpgsqlConnection(db.App);
        await beside.OpenAsync(Ct);
        await using var consenting = await beside.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Ct);
        await using (var begun = new NpgsqlCommand($"""
            select set_config('levee.scope', '{Acme}', true), set_config('levee.platform', 'off', true), set_config('levee.beside_of', '{EndingGate.For(before).Backend}', true);
            select turn from levee_oauth_consent_begin('{Acme}', 'bank', 'public', 'ending_notes', '{GrantRow}', '{GrantRow}', decode(repeat('ab', 32), 'hex'));
            """, beside, consenting))
        {
            await begun.ExecuteNonQueryAsync(Ct);
        }
        EndingGate.For(before).Released.TrySetResult();
        var closed = await closing.WaitAsync(Patience, Ct);
        await consenting.RollbackAsync(Ct);

        Assert.Equal(LeveeErrors.Contention, closed.Error?.Code);
        Assert.Equal("members=2 ended=0 notes=2 kept=1 removed=1 held=4 plan=1 profiles=1 addresses=1", await LeftAsync(db, Acme));
    }

    /// <summary>A scoped client's stream that reads nothing of its account: refused at its recheck once the account is ended, and at its opening after.</summary>
    [Fact]
    public async Task A_scoped_clients_stream_is_refused_at_its_recheck_and_its_opening_once_the_partition_is_ended()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);
        var client = new Integration("tool-client", Acme, new HashSet<string> { "ending.read" });
        var input = System.Text.Json.JsonSerializer.SerializeToElement(new { account = Acme });

        var opened = await dispatcher.OpenFromClientAsync(Entry.Http, "ending.watch", input, client, Ct);
        var held = await dispatcher.RecheckAsync(opened.Value, client, Ct);
        var closed = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);
        var rechecked = await dispatcher.RecheckAsync(opened.Value, client, Ct);
        var reopened = await dispatcher.OpenFromClientAsync(Entry.Http, "ending.watch", input, client, Ct);

        Assert.True(opened.IsSuccess, opened.Error?.Message);
        Assert.Null(held);
        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal(LeveeErrors.PartitionEnded, rechecked?.Code);
        Assert.Equal(LeveeErrors.PartitionEnded, reopened.Error?.Code);
    }

    /// <summary>
    /// The parents' first mapping of a populated table against an ending, each first: an ending holding the partition leaves the
    /// mapping to be run again, which then refuses the ended partition's row; a mapping first leaves the partition under a parent,
    /// which the ending refuses.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_parents_first_mapping_against_an_ending_is_one_or_the_other(bool endFirst)
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            create table ending_projects (id text primary key, organization text not null);
            {LeveeSchema.Shared("ending_projects")}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into ending_projects values ('{Acme}', 'org-1'), ('{Globex}', 'org-2');
            """);
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);
        var mapping = LeveeSchema.ScopeParents("ending_projects", "id", "organization");

        if (endFirst)
        {
            var gate = Gate();
            var closing = Task.Run(() => dispatcher.SendAsync(new CloseAccount(Acme, Gate: gate), new Person("ada"), Ct), Ct);
            await EndingGate.For(gate).Reached.Task.WaitAsync(Patience, Ct);
            var during = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(db.Owner, mapping));
            EndingGate.For(gate).Released.TrySetResult();
            Assert.True((await closing).IsSuccess, (await closing).Error?.Message);
            var after = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(db.Owner, mapping));
            await OwnerAsync(db.Owner, $"select set_config('levee.platform', 'on', true); delete from ending_projects where id = '{Acme}';\n{mapping}");

            Assert.Equal("55P03", during.SqlState);
            Assert.Equal(LeveeSchema.PartitionEndedState, after.SqlState);
            Assert.StartsWith("Fix: delete the ended partition's row from", after.Hint, StringComparison.Ordinal);
            Assert.Equal("globex:org-2", await ScalarAsync(db, "select string_agg(partition || ':' || parent, ',') from levee_scope_parent"));
        }
        else
        {
            await using var owner = new NpgsqlConnection(db.Owner);
            await owner.OpenAsync(Ct);
            await using var mapped = await owner.BeginTransactionAsync(Ct);
            await using (var map = new NpgsqlCommand(mapping, owner, mapped))
            {
                await map.ExecuteNonQueryAsync(Ct);
            }
            var closing = Task.Run(() => dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct), Ct);
            await WaitingAsync(db);
            await mapped.CommitAsync(Ct);

            Assert.Equal(LeveeErrors.PartitionHeld, (await closing).Error?.Code);
            Assert.Equal("members=2 ended=0 notes=2 kept=1 removed=1 held=4 plan=1 profiles=1 addresses=1", await LeftAsync(db, Acme));
        }
    }
    /// <summary>
    /// The fence installed and the runtime role's grant of it taken back: a scoped client's stream that reads nothing is refused
    /// at its opening and at its recheck, rather than run unheld.
    /// </summary>
    [Fact]
    public async Task A_scoped_clients_stream_is_refused_where_the_fence_is_ungranted()
    {
        var db = await DatabaseAsync();
        const string Revoked = "revoke execute on function levee_partition_fence(text, text), levee_partition_fenced(text, text) from app";
        await OwnerAsync(db.Owner, Revoked);
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);
        var client = new Integration("tool-client", Acme, new HashSet<string> { "ending.read" });
        var input = System.Text.Json.JsonSerializer.SerializeToElement(new { account = Acme });

        var refusedOpening = await dispatcher.OpenFromClientAsync(Entry.Http, "ending.watch", input, client, Ct);
        await OwnerAsync(db.Owner, LeveeSchema.Grants("app"));
        var opened = await dispatcher.OpenFromClientAsync(Entry.Http, "ending.watch", input, client, Ct);
        await OwnerAsync(db.Owner, Revoked);
        var rechecked = await dispatcher.RecheckAsync(opened.Value, client, Ct);

        Assert.Equal(LeveeErrors.Internal, refusedOpening.Error?.Code);
        Assert.Contains(Logged.Entries, e => e.Exception?.Message == PostgresChecks.PartitionFenceUngranted.Format(Acme, "public"));
        Assert.True(opened.IsSuccess, opened.Error?.Message);
        Assert.Equal(LeveeErrors.Internal, rechecked?.Code);
    }
}
