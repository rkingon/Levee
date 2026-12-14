using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Levee.IntegrationTests;

/// <summary>
/// A table 0.14.0 isolated by a numeric column, its installer taken out of the migration that made it and made again in the
/// one that moves the column, as LEVEE189 and the start say: the database upgraded and a new one replaying every migration
/// both end exact.
/// </summary>
public sealed partial class ExactKeyTests
{
    private const string Marks = "replayed_marks";

    /// <summary>A 0.14.0 app's first migration, as LEVEE189's Fix leaves it: the column numeric, its installer moved on.</summary>
    [DbContext(typeof(ReplayDb))]
    [Migration("20261101000000_Initial")]
    private sealed class Initial : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.CreateTable(Marks, table => new
            {
                id = table.Column<Guid>(type: "uuid"),
                owner = table.Column<decimal>(type: "numeric"),
            }, constraints: table => table.PrimaryKey($"PK_{Marks}", x => x.id));
    }

    /// <summary>The migration the start names for it, as it prints it.</summary>
    [DbContext(typeof(ReplayDb))]
    [Migration("20261213000000_MarksKeyed")]
    private sealed class MarksKeyed : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"drop policy if exists levee_scope on {Marks}; alter table {Marks} alter column owner type bigint using owner::bigint;");
            migrationBuilder.EnableScopeIsolation(Marks, "owner");
        }
    }

    private sealed class ReplayDb(DbContextOptions<ReplayDb> options) : DbContext(options);

    /// <summary>
    /// A 0.14.0 app's first migration of two tables of a parent's rows, numeric with their mapping's column, as the start's Fix
    /// leaves it: every installer moved on.
    /// </summary>
    [DbContext(typeof(ParentReplayDb))]
    [Migration("20261101000000_Initial")]
    private sealed class ParentInitial : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($"""
            create table replayed_projects (id text primary key, org numeric not null);
            {LeveeSchema.Shared("replayed_projects")}
            create table replayed_members (id uuid primary key, org numeric not null, email text not null);
            create table replayed_guests (id uuid primary key, org numeric not null, email text not null);
            """);
    }

    /// <summary>The start's Fix for both tables at once: every policy dropped and every column moved before any installer, the mapping's once.</summary>
    [DbContext(typeof(ParentReplayDb))]
    [Migration("20261213000000_OrgsKeyed")]
    private sealed class OrgsKeyed : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                drop policy if exists levee_parent_read on replayed_members;
                drop policy if exists levee_parent_read on replayed_guests;
                alter table replayed_members alter column org type bigint using org::bigint;
                alter table replayed_guests alter column org type bigint using org::bigint;
                alter table replayed_projects alter column org type bigint using org::bigint;
                """);
            migrationBuilder.EnableScopeParentIsolation("replayed_members", "org");
            migrationBuilder.EnableScopeParentIsolation("replayed_guests", "org");
            migrationBuilder.EnableScopeParents("replayed_projects", "id", "org");
        }
    }

    private sealed class ParentReplayDb(DbContextOptions<ParentReplayDb> options) : DbContext(options);

    private static async Task MigrateAsync<TContext>(Database db, Func<DbContextOptions<TContext>, TContext> context, string grants, string? to = null)
        where TContext : DbContext
    {
        await using var migrating = context(new DbContextOptionsBuilder<TContext>().UseNpgsql(db.Owner)
            // Written by hand, with no model snapshot to compare against.
            .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning)).Options);
        await migrating.GetService<IMigrator>().MigrateAsync(to, Ct);
        await PostgresFixture.ExecuteOnAsync(db.Owner, grants);
    }

    private static Task MigrateAsync(Database db, string? to = null) =>
        MigrateAsync<ReplayDb>(db, o => new(o), $"grant select, insert, update, delete on {Marks} to app;", to);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_tables_of_a_parents_numeric_key_moved_as_the_start_says_hold_upgraded_and_on_a_new_database_replaying_every_migration(bool upgraded)
    {
        var db = await DatabaseAsync();
        const string Grants = "grant select on replayed_projects to app; grant select, insert, update, delete on replayed_members, replayed_guests to app;";
        const string Rows = """
            select set_config('levee.platform', 'on', true);
            insert into replayed_projects values ('rocket', 1), ('comet', 2);
            insert into replayed_members values (gen_random_uuid(), 1, 'ada@one.test'), (gen_random_uuid(), 2, 'zed@two.test');
            insert into replayed_guests values (gen_random_uuid(), 1, 'kit@one.test');
            """;
        if (upgraded)
        {
            // As 0.14.0 left it: the mapping made, its column numeric, and each table's read policy casting the parent to it.
            await MigrateAsync<ParentReplayDb>(db, o => new(o), Grants, "20261101000000_Initial");
            var policies = string.Concat(new[] { "replayed_members", "replayed_guests" }.Select(table => $"""
                alter table {table} enable row level security;
                alter table {table} force row level security;
                create policy levee_parent_read on {table} for select using (levee_platform() or org = nullif((select levee_parent()), '')::numeric);
                create policy levee_parent_write on {table} for all using (levee_platform()) with check (levee_platform());
                """));
            await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
                alter table replayed_projects alter column org type text;
                {LeveeSchema.ScopeParents("replayed_projects", "id", "org")}
                alter table replayed_projects alter column org type numeric using org::numeric;
                {policies}
                {Rows}
                """);
            var named = Assert.Single(await ProblemsAsync(db), p => p.Contains("is keyed by a column whose text isn't one spelling", StringComparison.Ordinal));
            Assert.Contains("replayed_members.org numeric (levee_parent_read)", named, StringComparison.Ordinal);
            Assert.Contains("replayed_guests.org numeric (levee_parent_read)", named, StringComparison.Ordinal);
        }

        await MigrateAsync<ParentReplayDb>(db, o => new(o), Grants);
        if (!upgraded)
        {
            await PostgresFixture.ExecuteOnAsync(db.Owner, Rows);
        }

        Assert.DoesNotContain(await ProblemsAsync(db), p => p.Contains("replayed_", StringComparison.Ordinal));
        Assert.Equal("ada@one.test", (await AsAppAsync(db, "rocket", "select string_agg(email, ',') from replayed_members")).Answer);
        Assert.Equal("zed@two.test", (await AsAppAsync(db, "comet", "select string_agg(email, ',') from replayed_members")).Answer);
        Assert.Equal("kit@one.test", (await AsAppAsync(db, "rocket", "select string_agg(email, ',') from replayed_guests")).Answer);
        Assert.Null((await AsAppAsync(db, "comet", "select string_agg(email, ',') from replayed_guests")).Answer as string);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_numeric_key_moved_as_the_start_says_holds_on_the_upgraded_database_and_on_a_new_one_replaying_every_migration(bool upgraded)
    {
        var db = await DatabaseAsync();
        if (upgraded)
        {
            // As 0.14.0 left it: the first migration applied, its installer's policy casting the scope to the column's type.
            await MigrateAsync(db, "20261101000000_Initial");
            await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
                alter table {Marks} enable row level security;
                alter table {Marks} force row level security;
                create policy levee_scope on {Marks} using (levee_platform() or owner = nullif(levee_scope(), '')::numeric)
                  with check (levee_platform() or owner = nullif(levee_scope(), '')::numeric);
                select set_config('levee.platform', 'on', true);
                insert into {Marks} values (gen_random_uuid(), 1), (gen_random_uuid(), 2);
                """);
            Assert.Contains(await ProblemsAsync(db), p => p.Contains($"{Marks}.owner numeric (levee_scope): drop policy if exists levee_scope on {Marks};", StringComparison.Ordinal));
        }

        await MigrateAsync(db);
        if (!upgraded)
        {
            await PostgresFixture.ExecuteOnAsync(db.Owner, $"select set_config('levee.platform', 'on', true); insert into {Marks} values (gen_random_uuid(), 1), (gen_random_uuid(), 2);");
        }

        Assert.DoesNotContain(await ProblemsAsync(db), p => p.Contains(Marks, StringComparison.Ordinal));
        Assert.Equal("bigint", await OwnerScalarAsync(db, $"select format_type(atttypid, null) from pg_attribute where attrelid = '{Marks}'::regclass and attname = 'owner'"));
        Assert.Equal(1L, (await AsAppAsync(db, "1", $"select count(*) from {Marks}")).Answer);
        Assert.Equal(0L, (await AsAppAsync(db, "01", $"select count(*) from {Marks}")).Answer);
    }
}
