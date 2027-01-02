using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Kept rows past their period under an owner that isn't a superuser, as on a managed database: one that can't make roles
/// installs, upgrades, declares and sweeps all the same, and only an append-only table kept for a period is refused, with what a
/// role that makes roles runs; one that can makes the expiry role itself, as often as it's declared. Row-level security the owner
/// is held to hides no referencing row from the sweep. And an installation of the release before, upgraded, sweeps.
/// </summary>
public sealed partial class PartitionEndingTests
{
    /// <summary>A database of its own, owned by a login of its own with <paramref name="attributes"/>, Levee's schema installed by it.</summary>
    private async Task<Database> OwnedDatabaseAsync(string attributes)
    {
        var name = $"retention_{Guid.CreateVersion7():N}";
        var login = $"retention_{Guid.CreateVersion7():N}"[..30];
        await postgres.ExecuteAsync($"create role {login} login password 'owner' nosuperuser nobypassrls {attributes}");
        await postgres.ExecuteAsync($"create database {name} owner {login}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name, Username = login, Password = "owner" }.ConnectionString;
        await OwnerAsync(owner, LeveeSchema.Sql);
        return new(owner, owner);
    }

    private static string Ended(string partition, int days) =>
        $"insert into levee_partition_ended (partition, ended_at, ended_by, finished) values ('{partition}', now() - interval '{days} days', 'ada', true);";

    private static string AppendOnlyKept(string table) => $"""
        create table {table} (id uuid primary key default gen_random_uuid(), account text not null, text text not null default '');
        {LeveeSchema.Isolation(table, "account")}
        {LeveeSchema.AppendOnly(table)}
        """;

    [Fact]
    public async Task An_owner_that_cant_make_roles_sweeps_and_is_refused_only_an_append_only_table_kept_for_a_period()
    {
        var db = await OwnedDatabaseAsync("nocreaterole noinherit");
        await OwnerAsync(db.Owner, LeveeSchema.Upgrade());
        await OwnerAsync(db.Owner, Kept("retention_hidden", KeptFor.Days(30)) + Kept("retention_named", KeptFor.Days(30))
            + Kept("retention_deferred", KeptFor.Days(30)) + Kept("retention_clear", KeptFor.Days(30)) + AppendOnlyKept("retention_ledger") + $"""
            create table retention_dark (id uuid primary key, parent uuid references retention_hidden (id) on delete cascade);
            create table retention_renamed (id uuid primary key, parent uuid references retention_named (id) on delete cascade);
            create table retention_later (id uuid primary key, parent uuid references retention_deferred (id) deferrable initially deferred);
            select set_config('levee.platform', 'on', true);
            insert into retention_hidden (id, account) values ('00000000-0000-0000-0000-0000000000a1', '{Acme}');
            insert into retention_named (id, account) values ('00000000-0000-0000-0000-0000000000a2', '{Acme}');
            insert into retention_deferred (id, account) values ('00000000-0000-0000-0000-0000000000a3', '{Acme}');
            insert into retention_dark values (gen_random_uuid(), '00000000-0000-0000-0000-0000000000a1');
            insert into retention_renamed values (gen_random_uuid(), '00000000-0000-0000-0000-0000000000a2');
            insert into retention_later values (gen_random_uuid(), '00000000-0000-0000-0000-0000000000a3');
            {Rows("retention_clear", "retention_ledger")}
            """);
        await OwnerAsync(db.Owner, """
            alter table retention_dark enable row level security;
            alter table retention_dark force row level security;
            alter table retention_renamed enable row level security;
            alter table retention_renamed force row level security;
            create policy levee_scope on retention_renamed using (false);
            alter table retention_later enable row level security;
            alter table retention_later force row level security;
            create policy retention_own on retention_later using (false);
            """);

        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            OwnerAsync(db.Owner, LeveeSchema.KeepAfterEnding("retention_ledger", "Entries the law keeps.", KeptFor.Days(30))));
        await OwnerAsync(db.Owner, LeveeSchema.KeepAfterEnding("retention_ledger", "Entries the law keeps.", KeptFor.Ever));
        await OwnerAsync(db.Owner, LeveeSchema.Upgrade() + "\n" + Ended(Acme, 40));
        await OwnerAsync(db.Owner, LeveeSchema.SweepExpiredKeys());
        var fix = refused.Hint!;
        await OwnerAsync(new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = new NpgsqlConnectionStringBuilder(db.Owner).Database }.ConnectionString,
            fix[(fix.IndexOf("run: ", StringComparison.Ordinal) + "run: ".Length)..fix.IndexOf(" then this migration again.", StringComparison.Ordinal)]);
        await OwnerAsync(db.Owner, LeveeSchema.KeepAfterEnding("retention_ledger", "Entries the law keeps.", KeptFor.Days(30)));
        var before = await RowsAsync(db, "retention_ledger", Acme);
        await OwnerAsync(db.Owner, LeveeSchema.SweepExpiredKeys());

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        Assert.StartsWith("Fix: as a role that makes roles, run: create role levee_expiry_", fix, StringComparison.Ordinal);
        Assert.Contains("with inherit true, set true;", fix, StringComparison.Ordinal);
        Assert.Equal(1L, await RowsAsync(db, "retention_hidden", Acme));
        Assert.Equal(1L, await RowsAsync(db, "retention_named", Acme));
        Assert.Equal(1L, await RowsAsync(db, "retention_deferred", Acme));
        Assert.Equal(0L, await RowsAsync(db, "retention_clear", Acme));
        Assert.Equal(1L, await RowsAsync(db, "retention_clear", Globex));
        Assert.Equal(2L, before);
        Assert.Equal(0L, await RowsAsync(db, "retention_ledger", Acme));
        Assert.Equal(1L, await RowsAsync(db, "retention_ledger", Globex));
    }

    [Fact]
    public async Task An_owner_that_makes_roles_makes_the_expiry_role_as_often_as_a_table_is_declared()
    {
        var db = await OwnedDatabaseAsync("createrole");
        await OwnerAsync(db.Owner, AppendOnlyKept("retention_ledger")
            + LeveeSchema.KeepAfterEnding("retention_ledger", "Entries the law keeps.", KeptFor.Days(30)) + "\n" + Rows("retention_ledger"));
        await OwnerAsync(db.Owner, LeveeSchema.KeepAfterEnding("retention_ledger", "Entries the law keeps, for a month.", KeptFor.Days(30))
            + "\n" + LeveeSchema.Upgrade() + "\n" + Ended(Acme, 40));
        await OwnerAsync(db.Owner, LeveeSchema.SweepExpiredKeys());

        Assert.Equal(0L, await RowsAsync(db, "retention_ledger", Acme));
        Assert.Equal(1L, await RowsAsync(db, "retention_ledger", Globex));
        Assert.Equal(true, await ScalarAsync(db, $"select pg_get_userbyid(proowner) = ({ExpiryRoleOf}) from pg_proc where oid = 'levee_partition_expire_rows(regclass, text)'::regprocedure"));
    }

    [Fact]
    public async Task An_installation_of_the_release_before_upgraded_sweeps_its_kept_rows()
    {
        var name = $"retention_upgrade_{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"create database {name}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        var db = new Database(owner, new NpgsqlConnectionStringBuilder(postgres.App) { Database = name }.ConnectionString);
        // 0.36.0 changed no schema of 0.35.1's.
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.35.1");
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct));
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + LeveeSchema.Grants("app"));
        await OwnerAsync(owner, Kept("retention_month", KeptFor.Days(30)) + AppendOnlyKept("retention_ledger")
            + LeveeSchema.KeepAfterEnding("retention_ledger", "Entries the law keeps.", KeptFor.Days(30)) + "\n" + Rows("retention_month", "retention_ledger"));
        await OwnerAsync(owner, Ended(Acme, 40));

        await OwnerAsync(owner, LeveeSchema.SweepExpiredKeys());

        Assert.Equal(0L, await RowsAsync(db, "retention_month", Acme));
        Assert.Equal(0L, await RowsAsync(db, "retention_ledger", Acme));
        Assert.Equal(1L, await RowsAsync(db, "retention_ledger", Globex));
        Assert.Equal(true, await ScalarAsync(db, "select has_function_privilege('app', 'levee_partition_expire()', 'execute')"));
    }
}
