using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A kept table's rows of an ended partition removed once its period has passed since the ending, by Levee's sweep (its jobs'
/// unit, as the runtime role) and the owner's <c>SweepExpiredKeys()</c>, and nothing else: not a row before its period, kept for
/// ever, of a live partition, of a table whose declaration no longer holds, nor one another table references. An append-only kept
/// table gives up a row past its period only to Levee's expiry role. A table that can't be cleared is logged, and the rest go on.
/// </summary>
public sealed partial class PartitionEndingTests
{
    private static string ExpiryRoleOf => "select 'levee_expiry_' || substr(md5(current_database() || '.public'), 1, 16)";

    /// <summary>The ending's tables, Oxbow's too (what Levee's jobs sweep by), and the kept tables a test adds.</summary>
    private async Task<Database> RetentionDatabaseAsync(string tables)
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, OxbowSql.Sql + "\n" + LeveeSchema.ProcessJobTable() + "\n" + tables + "\n" + LeveeSchema.Grants("app"));
        return db;
    }

    private static Task BackdateAsync(Database db, string partition, int days) =>
        OwnerAsync(db.Owner, $"update levee_partition_ended set ended_at = now() - interval '{days} days' where partition = '{partition}'");

    private static async Task<long> RowsAsync(Database db, string table, string partition)
    {
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"select set_config('levee.platform', 'on', true), set_config('levee.holders', 'any', true); select count(*) from {table} where account = '{partition}'",
            connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        await reader.NextResultAsync(Ct);
        await reader.ReadAsync(Ct);
        return reader.GetInt64(0);
    }

    /// <summary>As the runtime role reading as the platform, every holder's: one value.</summary>
    private static async Task<object?> RuntimeScalarAsync(Database db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await OnAsync(connection, "select set_config('levee.platform', 'on', true), set_config('levee.holders', 'any', true)", transaction);
        return await OnAsync(connection, sql, transaction);
    }

    private static async Task<object?> OnAsync(NpgsqlConnection connection, string sql, NpgsqlTransaction? transaction = null)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static string Kept(string table, KeptFor period) => $"""
        create table {table} (id uuid primary key default gen_random_uuid(), account text not null, text text not null default '');
        {LeveeSchema.Isolation(table, "account")}
        {LeveeSchema.KeepAfterEnding(table, "Records the law keeps.", period)}
        """;

    private static string Rows(params string[] tables) => "select set_config('levee.platform', 'on', true);\n"
        + string.Concat(tables.Select(t => $"insert into {t} (id, account) values (gen_random_uuid(), '{Acme}'), (gen_random_uuid(), '{Acme}'), (gen_random_uuid(), '{Globex}');\n"));

    private static int Uncleared(string table) =>
        Logged.Entries.Count(e => e.Message.StartsWith($"The rows of ended partitions kept in {table} past the period", StringComparison.Ordinal));

    [Fact]
    public async Task Kept_rows_past_their_period_are_removed_by_both_sweeps_and_no_other_row_is()
    {
        var db = await RetentionDatabaseAsync(Kept("retention_month", KeptFor.Days(30)) + Kept("retention_ever", KeptFor.Ever)
            + Kept("retention_voided", KeptFor.Days(30)) + Rows("retention_month", "retention_ever", "retention_voided", "ending_kept"));
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);

        var closed = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);
        await BackdateAsync(db, Acme, 40);
        await OwnerAsync(db.Owner, "alter table retention_voided rename to retention_voided_since");
        await dispatcher.SweepProcessKeysAsync("public.oxbow_job", Ct);

        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal(0L, await RowsAsync(db, "retention_month", Acme));
        Assert.Equal(1L, await RowsAsync(db, "retention_month", Globex));
        Assert.Equal(3L, await RowsAsync(db, "ending_kept", Acme));
        Assert.Equal(2L, await RowsAsync(db, "retention_ever", Acme));
        Assert.Equal(2L, await RowsAsync(db, "retention_voided_since", Acme));

        // Undeclared since the rename, the table's rows of another partition would hold its ending.
        await OwnerAsync(db.Owner, $"select set_config('levee.platform', 'on', true); delete from retention_voided_since where account = '{Globex}'");
        var globex = await dispatcher.SendAsync(new CloseAccount(Globex), new Person("cy"), Ct);
        await BackdateAsync(db, Globex, 29);
        await OwnerAsync(db.Owner, LeveeSchema.SweepExpiredKeys());
        var early = await RowsAsync(db, "retention_month", Globex);
        await BackdateAsync(db, Globex, 31);
        await OwnerAsync(db.Owner, LeveeSchema.SweepExpiredKeys());

        Assert.True(globex.IsSuccess, globex.Error?.Message);
        Assert.Equal(1L, early);
        Assert.Equal(0L, await RowsAsync(db, "retention_month", Globex));
        Assert.Equal(1L, await RowsAsync(db, "retention_ever", Globex));
        // A day is UTC's, so the period ends at the same instant whatever the session's time zone, across a change of the clocks.
        await using var newYork = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.Owner) { Timezone = "America/New_York" }.ConnectionString);
        await newYork.OpenAsync(Ct);
        Assert.Equal(new DateTime(2026, 3, 8, 12, 0, 0, DateTimeKind.Utc),
            await OnAsync(newYork, "select levee_partition_kept_until('2026-03-07 12:00+00', interval '1 day')"));
    }

    [Fact]
    public async Task An_append_only_kept_table_gives_up_a_row_past_its_period_to_levees_expiry_alone()
    {
        var db = await RetentionDatabaseAsync($"""
            create table retention_ledger (id uuid primary key default gen_random_uuid(), account text not null, text text not null default '');
            {LeveeSchema.Isolation("retention_ledger", "account")}
            {LeveeSchema.AppendOnly("retention_ledger")}
            {LeveeSchema.KeepAfterEnding("retention_ledger", "Entries the law keeps.", KeptFor.Days(30))}
            create table retention_journal (id uuid primary key default gen_random_uuid(), account text not null, text text not null default '');
            {LeveeSchema.Isolation("retention_journal", "account")}
            {LeveeSchema.KeepAfterEnding("retention_journal", "Entries the law keeps.", KeptFor.Days(30))}
            {LeveeSchema.AppendOnly("retention_journal")}
            {Rows("retention_ledger", "retention_journal")}
            """);
        await OwnerAsync(db.Owner, $"""
            create function retention_purge() returns void language sql security definer set search_path = public, pg_temp
              as $$ delete from retention_ledger where account = '{Acme}' $$;
            revoke all on function retention_purge() from public;
            grant execute on function retention_purge() to app;
            """);
        var role = (string)(await ScalarAsync(db, ExpiryRoleOf))!;
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);

        var closed = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);
        await BackdateAsync(db, Acme, 40);
        var seen = await RuntimeScalarAsync(db, $"select count(*) from retention_ledger where account = '{Acme}'");
        var deleted = await Assert.ThrowsAsync<PostgresException>(() => RuntimeAsync(db, $"""
            select set_config('levee.platform', 'on', true);
            delete from retention_ledger where account = '{Acme}';
            """));
        var purged = await Assert.ThrowsAsync<PostgresException>(() => RuntimeAsync(db, """
            select set_config('levee.platform', 'on', true);
            select retention_purge();
            """));
        var updated = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(db.Owner, $"""
            select set_config('levee.platform', 'on', true);
            update retention_ledger set text = 'changed' where account = '{Acme}';
            """));
        var live = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(db.Owner, $"""
            select set_config('levee.platform', 'on', true), set_config('levee.holders', 'any', true);
            set local role {role};
            delete from retention_ledger where account = '{Globex}';
            """));
        var written = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(db.Owner, $"select levee_partition_expire_rows('retention_ledger', '{Globex}')"));
        await dispatcher.SweepProcessKeysAsync("public.oxbow_job", Ct);

        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal(2L, seen);
        Assert.Equal("retention_ledger is append-only", deleted.MessageText);
        Assert.Equal("retention_ledger is append-only", purged.MessageText);
        Assert.Equal("retention_ledger is append-only", updated.MessageText);
        Assert.Equal("retention_ledger is append-only", live.MessageText);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, written.SqlState);
        Assert.Equal(0L, await RowsAsync(db, "retention_ledger", Acme));
        Assert.Equal(0L, await RowsAsync(db, "retention_journal", Acme));
        Assert.Equal(1L, await RowsAsync(db, "retention_ledger", Globex));
        Assert.Equal(1L, await RowsAsync(db, "retention_journal", Globex));
        Assert.Equal($"{role} f f", await ScalarAsync(db, """
            select concat_ws(' ', pg_get_userbyid(proowner), has_function_privilege('app', oid, 'execute'), has_function_privilege('public', oid, 'execute'))
            from pg_proc where oid = 'levee_partition_expire_rows(regclass, text)'::regprocedure
            """));
        Assert.Equal(2L, await ScalarAsync(db, """
            select count(*) from pg_trigger where tgrelid in ('retention_ledger'::regclass, 'retention_journal'::regclass)
              and tgfoid = 'levee_partition_kept_append_only()'::regprocedure
            """));
        Assert.Equal(3L, await ScalarAsync(db, """
            select count(*) from pg_trigger where tgrelid in ('levee_audit'::regclass, 'levee_audit_aggregate'::regclass, 'levee_audit_part'::regclass)
              and tgfoid = 'levee_append_only()'::regprocedure
            """));
    }

    [Fact]
    public async Task A_kept_table_that_cant_be_cleared_is_logged_and_the_others_are_cleared()
    {
        var db = await RetentionDatabaseAsync(Kept("retention_parent", KeptFor.Days(30)) + Kept("retention_other", KeptFor.Days(30))
            + Kept("retention_raising", KeptFor.Days(30)) + Kept("retention_passing", KeptFor.Days(30)) + Kept("retention_policied", KeptFor.Days(30)) + $"""
            create table retention_child (id uuid primary key, account text not null,
              parent uuid not null references retention_parent (id) on delete cascade);
            {LeveeSchema.Isolation("retention_child", "account")}
            {LeveeSchema.KeepAfterEnding("retention_child", "Records the law keeps.", KeptFor.Ever)}
            create function retention_refuse() returns trigger language plpgsql as $$
              begin if old.text = 'boom' then raise exception 'refused by the app'; end if; return old; end $$;
            create trigger retention_refuse before delete on retention_raising for each row execute function retention_refuse();
            create function retention_pass() returns trigger language plpgsql as $$ begin return null; end $$;
            create trigger retention_pass before delete on retention_passing for each row execute function retention_pass();
            create table retention_selfref (id uuid primary key, account text not null, text text not null,
              other uuid references retention_selfref (id) deferrable initially deferred);
            {LeveeSchema.Isolation("retention_selfref", "account")}
            {LeveeSchema.KeepAfterEnding("retention_selfref", "Records the law keeps.", KeptFor.Days(30))}
            create function retention_keep_first() returns trigger language plpgsql as $$
              begin if old.text = 'first' then return null; end if; return old; end $$;
            create trigger retention_keep_first before delete on retention_selfref for each row execute function retention_keep_first();
            create policy retention_app on retention_policied using (true);
            {Rows("retention_other", "retention_passing", "retention_policied")}
            insert into retention_selfref values ('00000000-0000-0000-0000-0000000000e1', '{Acme}', 'first', '00000000-0000-0000-0000-0000000000e2'),
              ('00000000-0000-0000-0000-0000000000e2', '{Acme}', 'second', null);
            insert into retention_parent (id, account) values ('00000000-0000-0000-0000-0000000000f1', '{Acme}');
            insert into retention_child values (gen_random_uuid(), '{Acme}', '00000000-0000-0000-0000-0000000000f1');
            insert into retention_raising (account, text) values ('{Acme}', 'fine'), ('{Acme}', 'boom');
            """);
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);

        var closed = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);
        await BackdateAsync(db, Acme, 40);
        await dispatcher.SweepProcessKeysAsync("public.oxbow_job", Ct);
        await dispatcher.SweepProcessKeysAsync("public.oxbow_job", Ct);
        var scoped = await Assert.ThrowsAsync<PostgresException>(() => RuntimeAsync(db, "select count(*) from levee_partition_expire()"));
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await OnAsync(owner, "select set_config('levee.platform', 'on', false), set_config('levee.holders', 'agent-1', false), set_config('levee.aggregate', 'a', false), set_config('levee.membered', 'off', false)");
        await OnAsync(owner, "select count(*) from levee_partition_expire()");
        var settings = await OnAsync(owner, "select concat_ws(' ', current_setting('levee.platform'), current_setting('levee.holders'), current_setting('levee.aggregate'), current_setting('levee.membered'))");

        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal(1L, await RowsAsync(db, "retention_parent", Acme));
        Assert.Equal(1L, await RowsAsync(db, "retention_child", Acme));
        Assert.Equal(2L, await RowsAsync(db, "retention_raising", Acme));
        Assert.Equal(2L, await RowsAsync(db, "retention_passing", Acme));
        Assert.Equal(0L, await RowsAsync(db, "retention_other", Acme));
        Assert.Equal(2L, await RowsAsync(db, "retention_selfref", Acme));
        Assert.Equal(2L, await RowsAsync(db, "retention_policied", Acme));
        Assert.Equal(2, Uncleared("retention_selfref"));
        Assert.Equal(2, Uncleared("retention_policied"));
        Assert.Equal(2, Uncleared("retention_parent"));
        Assert.Equal(2, Uncleared("retention_raising"));
        Assert.Equal(2, Uncleared("retention_passing"));
        Assert.Contains(Logged.Entries, e => e.Message.Contains("kept in retention_raising past the period it's kept for weren't removed: refused by the app", StringComparison.Ordinal));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, scoped.SqlState);
        Assert.Equal("on agent-1 a off", settings);
    }

    [Fact]
    public async Task A_table_kept_for_a_period_that_no_one_declaration_holds_is_refused_as_its_declared()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            create table retention_base (id uuid primary key, account text not null);
            {LeveeSchema.Isolation("retention_base", "account")}
            create table retention_sub () inherits (retention_base);
            """);

        var inherited = await Assert.ThrowsAsync<PostgresException>(() =>
            OwnerAsync(db.Owner, LeveeSchema.KeepAfterEnding("retention_base", "Records the law keeps.", KeptFor.Days(30))));
        await OwnerAsync(db.Owner, LeveeSchema.KeepAfterEnding("retention_base", "Records the law keeps.", KeptFor.Ever));
        var aggregate = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(db.Owner,
            LeveeSchema.KeepAfterEnding(Sample.Adapters.SampleDbContext.MembersTable, "Records the law keeps.", KeptFor.Days(30)) + "\n"
            + LeveeSchema.AppendOnly(Sample.Adapters.SampleDbContext.MembersTable)));

        Assert.Equal("22023", inherited.SqlState);
        Assert.StartsWith("retention_base is kept for a period after a partition ends, and it inherits from another table", inherited.MessageText, StringComparison.Ordinal);
        Assert.Equal("0A000", aggregate.SqlState);
        Assert.Equal("Fix: keep it KeptFor.Ever, or don't make it append-only.", aggregate.Hint);
    }
}
