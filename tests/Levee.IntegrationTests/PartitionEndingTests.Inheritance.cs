using Levee.EntityFrameworkCore;
using Levee.Generated;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A table declared removed with tables below it, by inheritance or as a partitioned table: each one the discovery names goes
/// as its own declaration says, whatever its parent's does; a child it doesn't name holds the ending, and a partitioned table's
/// plain partitions go through its root.
/// </summary>
public sealed partial class PartitionEndingTests
{
    private static string Parent(string disposition) => $"""
        create table ending_parent (id uuid primary key, account text not null);
        {LeveeSchema.Isolation("ending_parent", "account")}
        {disposition}
        """;

    [Fact]
    public async Task A_child_declared_kept_keeps_its_rows_under_a_parent_declared_removed()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            {Parent(LeveeSchema.RemoveAtEnding("ending_parent"))}
            create table ending_consents () inherits (ending_parent);
            {LeveeSchema.Isolation("ending_consents", "account")}
            {LeveeSchema.KeepAfterEnding("ending_consents", "Proof of consent, kept for a dispute.", KeptFor.Ever)}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into ending_parent values (gen_random_uuid(), '{Acme}'), (gen_random_uuid(), '{Globex}');
            insert into ending_consents values (gen_random_uuid(), '{Acme}');
            """);
        using var host = Build(db);

        var closed = await DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal("globex", await ScalarAsync(db, "select string_agg(account, ',') from only ending_parent"));
        Assert.Equal("acme", await ScalarAsync(db, "select string_agg(account, ',') from ending_consents"));
    }

    /// <summary>A child held to its scope by a column of its own: its rows are the partition's by that column, not its parent's.</summary>
    [Fact]
    public async Task A_child_isolated_by_its_own_column_is_judged_by_it_under_a_kept_parent()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            {Parent(LeveeSchema.KeepAfterEnding("ending_parent", "Receipts, kept for the tax authority.", KeptFor.Ever))}
            create table ending_transfers (owner_account text not null) inherits (ending_parent);
            {LeveeSchema.Isolation("ending_transfers", "owner_account")}
            {LeveeSchema.RemoveAtEnding("ending_transfers")}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into ending_transfers values (gen_random_uuid(), '{Acme}', '{Globex}'), (gen_random_uuid(), '{Globex}', '{Acme}');
            """);
        using var host = Build(db);

        var closed = await DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal("globex", await ScalarAsync(db, "select string_agg(owner_account, ',') from ending_transfers"));
    }

    [Fact]
    public async Task A_child_isolated_and_undeclared_holds_the_ending_rather_than_emptied_through_its_parent()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            {Parent(LeveeSchema.RemoveAtEnding("ending_parent"))}
            create table ending_child () inherits (ending_parent);
            {LeveeSchema.Isolation("ending_child", "account")}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into ending_child values (gen_random_uuid(), '{Acme}');
            """);
        using var host = Build(db);

        var closed = await DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.Internal, closed.Error?.Code);
        Assert.Contains(Logged.Entries, e => e.Exception?.Message == PostgresChecks.PartitionLeftBehind.Format("ending.close", Acme,
            "ending_child (undeclared, and it still holds rows of the partition)"));
        Assert.Equal(1L, await ScalarAsync(db, "select count(*) from ending_child"));
    }

    /// <summary>A child with no policy of its own is no table the discovery names, so no declaration decides its rows, its parent's none.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_child_the_discovery_does_not_name_holds_the_ending_under_any_parent(bool removed)
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            {Parent(removed ? LeveeSchema.RemoveAtEnding("ending_parent") : LeveeSchema.KeepAfterEnding("ending_parent", "Receipts, kept for the tax authority.", KeptFor.Ever))}
            create table ending_unisolated () inherits (ending_parent);
            alter table ending_unisolated enable row level security;
            alter table ending_unisolated force row level security;
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into ending_unisolated values (gen_random_uuid(), '{Acme}'), (gen_random_uuid(), '{Globex}');
            """);
        using var host = Build(db);

        var closed = await DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.Internal, closed.Error?.Code);
        Assert.Contains(Logged.Entries, e => e.Exception?.Message == PostgresChecks.PartitionLeftBehind.Format("ending.close", Acme,
            "ending_unisolated (undeclared, and it still holds rows of the partition)"));
        Assert.Equal(2L, await ScalarAsync(db, "select count(*) from ending_parent"));
    }

    [Fact]
    public async Task A_row_written_after_the_finish_into_a_child_the_discovery_does_not_name_fails_the_commit()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            {Parent(LeveeSchema.KeepAfterEnding("ending_parent", "Receipts, kept for the tax authority.", KeptFor.Ever))}
            create table ending_unisolated () inherits (ending_parent);
            {LeveeSchema.Grants("app")}
            grant select, insert on ending_unisolated to app;
            """);
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Ct);
        await using (var ending = new NpgsqlCommand($"""
            select set_config('levee.scope', '{Acme}', true), set_config('levee.subject', 'ada', true), set_config('levee.ends', 'on', true),
              levee_partition_fence('{Acme}', 'exclusive');
            select o_refused from levee_partition_end();
            delete from ending_notes;
            select count(*) from levee_partition_end_finish();
            insert into ending_unisolated values (gen_random_uuid(), '{Acme}');
            """, connection, transaction))
        {
            await ending.ExecuteNonQueryAsync(Ct);
        }

        var refused = await Assert.ThrowsAsync<PostgresException>(() => transaction.CommitAsync(Ct));

        Assert.Equal(LeveeSchema.PartitionUnfinishedState, refused.SqlState);
        Assert.Contains("ending_unisolated", refused.MessageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_kept_childs_row_referencing_its_removed_parents_holds_the_ending()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            {Parent(LeveeSchema.RemoveAtEnding("ending_parent"))}
            create table ending_consents (parent uuid references ending_parent (id) on delete cascade) inherits (ending_parent);
            {LeveeSchema.Isolation("ending_consents", "account")}
            {LeveeSchema.KeepAfterEnding("ending_consents", "Proof of consent, kept for a dispute.", KeptFor.Ever)}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into ending_parent values ('00000000-0000-0000-0000-0000000000f1', '{Acme}');
            insert into ending_consents values (gen_random_uuid(), '{Acme}', '00000000-0000-0000-0000-0000000000f1');
            """);
        using var host = Build(db);

        var closed = await DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.Internal, closed.Error?.Code);
        Assert.Equal(2L, await ScalarAsync(db, "select count(*) from ending_parent"));
        Assert.Equal(0L, await ScalarAsync(db, "select count(*) from levee_partition_ended"));
    }

    [Fact]
    public async Task A_partitioned_table_declared_removed_empties_through_its_root()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            create table ending_events (id uuid not null, account text not null, kind text not null) partition by list (kind);
            create table ending_events_note partition of ending_events for values in ('note');
            create table ending_events_consent partition of ending_events for values in ('consent');
            {LeveeSchema.Isolation("ending_events", "account")}
            {LeveeSchema.RemoveAtEnding("ending_events")}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into ending_events values (gen_random_uuid(), '{Acme}', 'note'), (gen_random_uuid(), '{Globex}', 'note'),
              (gen_random_uuid(), '{Acme}', 'consent');
            """);
        using var host = Build(db);

        var closed = await DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal("globex", await ScalarAsync(db, "select string_agg(account, ',') from ending_events"));
    }

    [Fact]
    public async Task A_partitioned_table_emptied_by_its_partitions_own_removal_is_done()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            create table ending_events (id uuid not null, account text not null, kind text not null) partition by list (kind);
            create table ending_events_note partition of ending_events for values in ('note');
            {LeveeSchema.Isolation("ending_events", "account")}
            {LeveeSchema.Isolation("ending_events_note", "account")}
            {LeveeSchema.RemoveAtEnding("ending_events")}
            {LeveeSchema.RemoveAtEnding("ending_events_note")}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into ending_events values (gen_random_uuid(), '{Acme}', 'note'), (gen_random_uuid(), '{Globex}', 'note');
            """);
        using var host = Build(db);

        var closed = await DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal("globex", await ScalarAsync(db, "select string_agg(account, ',') from ending_events"));
    }

    [Fact]
    public async Task A_partition_declared_kept_holds_the_ending_of_its_partitioned_table_declared_removed()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            create table ending_events (id uuid not null, account text not null, kind text not null) partition by list (kind);
            create table ending_events_note partition of ending_events for values in ('note');
            create table ending_events_consent partition of ending_events for values in ('consent');
            {LeveeSchema.Isolation("ending_events", "account")}
            {LeveeSchema.Isolation("ending_events_consent", "account")}
            {LeveeSchema.RemoveAtEnding("ending_events")}
            {LeveeSchema.KeepAfterEnding("ending_events_consent", "Proof of consent, kept for a dispute.", KeptFor.Ever)}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into ending_events values (gen_random_uuid(), '{Acme}', 'note'), (gen_random_uuid(), '{Acme}', 'consent');
            """);
        using var host = Build(db);

        var closed = await DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.Internal, closed.Error?.Code);
        Assert.Contains(Logged.Entries, e => e.Exception?.Message == PostgresChecks.PartitionLeftBehind.Format("ending.close", Acme,
            "ending_events (declared removed, and a partition of it is held to a scope of its own)"));
        Assert.Equal("acme,acme", await ScalarAsync(db, "select string_agg(account, ',') from ending_events"));
    }
}
