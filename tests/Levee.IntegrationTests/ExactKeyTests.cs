using Levee.EntityFrameworkCore;
using Levee.Generated;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// Every isolation compares its key with the owner column's own text, byte for byte: a key Postgres would read as the same
/// value through the column's type ('01' as 1, a uuid upper case or braced) or its collation (text a case-insensitive one
/// takes as one) reads and writes none of the other's rows, as the app's role. A child stays held to its root, the start
/// refuses what compares less exactly, and founding judges a partition by the same key.
/// </summary>
public sealed partial class ExactKeyTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Caseless = "create collation if not exists levee_test_caseless (provider = icu, locale = 'und-u-ks-level2', deterministic = false);";

    private static readonly Guid Owned = Guid.Parse("0193c2a4-5e6f-7a8b-9c0d-1e2f3a4b5c6d");

    private sealed record Database(string Owner, string App);

    private async Task<Database> DatabaseAsync()
    {
        var name = $"exact_keys_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await PostgresFixture.ExecuteOnAsync(owner, Caseless);
        return new(owner, app);
    }

    private static async Task<object?> OwnerScalarAsync(Database db, string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = parameter });
        }
        return await command.ExecuteScalarAsync(Ct);
    }

    /// <summary><paramref name="sql"/> as the runtime role in <paramref name="scope"/>: its answer (the rows a write touched), or the SQLSTATE refusing it.</summary>
    private static async Task<(object? Answer, string? Refused)> AsAppAsync(Database db, string scope, string sql)
    {
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("select set_config('levee.scope', $1, true)", connection, tx) { Parameters = { new() { Value = scope } } })
        {
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, tx);
        try
        {
            var answer = sql.StartsWith("select", StringComparison.Ordinal) ? await command.ExecuteScalarAsync(Ct) : await command.ExecuteNonQueryAsync(Ct);
            await tx.CommitAsync(Ct);
            return (answer, null);
        }
        catch (PostgresException e)
        {
            return (null, e.SqlState);
        }
    }

    public static TheoryData<string, string, string, string> Spellings() => new()
    {
        { "scope", "uuid", Owned.ToString(), Owned.ToString().ToUpperInvariant() },
        { "scope", "uuid", Owned.ToString(), Owned.ToString("B") },
        { "scope", "integer", "1", "01" },
        { "scope", "bigint", "7", "+7" },
        { "scope", "text collate levee_test_caseless", "acme", "ACME" },
        { "scope", "varchar(40) collate levee_test_caseless", "acme", "Acme" },
        { "partition", "integer", "1", "01" },
        { "partition", "uuid", Owned.ToString(), Owned.ToString("N") },
        { "partition", "text collate levee_test_caseless", "acme", "ACME" },
        { "read-only", "smallint", "3", "003" },
        { "read-only", "text collate levee_test_caseless", "acme", "ACME" },
    };

    [Theory]
    [MemberData(nameof(Spellings))]
    public Task A_key_spelled_another_way_reads_and_writes_none_of_the_owners_rows(string isolation, string type, string own, string alias) =>
        SpelledAsync(isolation, type, own, alias, readOnce: false);

    /// <summary>The same policies with each call read once a statement, as a later Tool may write them: a key compared as exactly.</summary>
    [Theory]
    [MemberData(nameof(Spellings))]
    public Task A_key_spelled_another_way_reads_and_writes_none_of_the_owners_rows_read_once_a_statement(string isolation, string type, string own, string alias) =>
        SpelledAsync(isolation, type, own, alias, readOnce: true);

    private async Task SpelledAsync(string isolation, string type, string own, string alias, bool readOnce)
    {
        var db = await DatabaseAsync();
        var install = isolation switch
        {
            "scope" => LeveeSchema.Isolation("owned", "owner"),
            "partition" => LeveeSchema.PartitionIsolation("owned", "owner"),
            _ => LeveeSchema.PartitionReadOnly("owned", "owner"),
        };
        if (readOnce)
        {
            install += "\n" + (isolation switch
            {
                "scope" => ReadOnce.Alter("levee_scope", "owned", ReadOnce.Owns("owner", ReadOnce.Scope)),
                "partition" => ReadOnce.Alter("levee_scope", "owned", ReadOnce.Owns("owner", ReadOnce.Partition)),
                _ => ReadOnce.Alter("levee_partition_read", "owned", ReadOnce.Owns("owner", ReadOnce.Partition), check: false)
                    + ReadOnce.Alter("levee_partition_write", "owned", ReadOnce.Platform),
            });
        }
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            create table owned (id uuid primary key, owner {type} not null, name text not null);
            {install}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into owned values (gen_random_uuid(), '{own}', 'kept');
            """);
        string Key(string key) => isolation == "scope" ? key : WorkScope.Partitioned(key, "live");

        Assert.Equal(1L, (await AsAppAsync(db, Key(own), "select count(*) from owned")).Answer);
        Assert.Equal(0L, (await AsAppAsync(db, Key(alias), "select count(*) from owned")).Answer);
        Assert.Equal(0L, (await AsAppAsync(db, "", "select count(*) from owned")).Answer);
        if (isolation != "read-only")
        {
            Assert.Equal(0, (await AsAppAsync(db, Key(alias), "update owned set name = 'taken'")).Answer);
            Assert.Equal(0, (await AsAppAsync(db, Key(alias), "delete from owned")).Answer);
            Assert.Equal((null, PostgresErrorCodes.InsufficientPrivilege),
                await AsAppAsync(db, Key(alias), $"insert into owned values (gen_random_uuid(), '{own}', 'planted')"));
            Assert.Equal(1, (await AsAppAsync(db, Key(own), "update owned set name = 'kept'")).Answer);
        }
        Assert.Equal(1L, await OwnerScalarAsync(db, "select count(*) from owned"));
    }

    /// <summary>
    /// A parent's rows under a case-insensitive collation: the organization acme's projects read acme's alone, never ACME's, a
    /// parent of its own. The mapping keeps each partition's spelling exactly, a rename that changes only its case included.
    /// </summary>
    [Fact]
    public async Task A_parents_rows_are_read_by_its_key_as_spelled_and_a_partition_renamed_by_its_case_is_mapped_again()
    {
        var db = await DatabaseAsync();
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            create table projects (id text collate levee_test_caseless primary key, org text not null);
            {LeveeSchema.Shared("projects")}
            create table org_members (id uuid primary key, org text collate levee_test_caseless not null, email text not null);
            {LeveeSchema.ParentIsolation("org_members", "org")}
            {LeveeSchema.ScopeParents("projects", "id", "org")}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into projects values ('rocket', 'acme');
            insert into org_members values (gen_random_uuid(), 'acme', 'ada@acme.test'), (gen_random_uuid(), 'ACME', 'zed@other.test');
            """);

        Assert.Equal("ada@acme.test", (await AsAppAsync(db, "rocket", "select string_agg(email, ',') from org_members")).Answer);

        await PostgresFixture.ExecuteOnAsync(db.Owner, "select set_config('levee.platform', 'on', false); update projects set id = 'ROCKET' where id = 'rocket';");

        Assert.Equal("ROCKET", await OwnerScalarAsync(db, "select string_agg(partition, ',') from levee_scope_parent"));
        Assert.Equal(DBNull.Value, (await AsAppAsync(db, "rocket", "select string_agg(email, ',') from org_members")).Answer);
        Assert.Equal("ada@acme.test", (await AsAppAsync(db, "ROCKET", "select string_agg(email, ',') from org_members")).Answer);
    }

    [Fact]
    public async Task Founding_judges_a_partition_by_its_key_as_its_rows_spell_it()
    {
        var db = await DatabaseAsync();
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            create table numbered (id uuid primary key, workspace integer not null);
            {LeveeSchema.PartitionIsolation("numbered", "workspace")}
            create table guided (id uuid primary key, workspace uuid not null);
            {LeveeSchema.Isolation("guided", "workspace")}
            create table spelled (id uuid primary key, scope text collate levee_test_caseless not null);
            {LeveeSchema.Isolation("spelled", "scope")}
            select set_config('levee.platform', 'on', true);
            insert into numbered values (gen_random_uuid(), 1);
            insert into guided values (gen_random_uuid(), '{Owned}');
            insert into spelled values (gen_random_uuid(), 'acme:live');
            """);
        async Task<bool> WrittenAsync(string partition) => (bool)(await OwnerScalarAsync(db, "select levee_partition_written($1)", partition))!;

        Assert.True(await WrittenAsync("1"));
        Assert.False(await WrittenAsync("01"));
        Assert.True(await WrittenAsync(Owned.ToString()));
        Assert.False(await WrittenAsync(Owned.ToString().ToUpperInvariant()));
        Assert.True(await WrittenAsync("acme"));
        Assert.False(await WrittenAsync("ACME"));
    }

    /// <summary>
    /// A key from a child to its root compares the scopes under their columns' collation: a case-insensitive one lets a member
    /// spelled ACME sit under acme's team, which the policies put in two tenants. Refused as the key is made, and at start
    /// where a column was altered to one since.
    /// </summary>
    [Fact]
    public async Task A_child_held_to_its_root_by_a_key_that_takes_two_spellings_as_one_is_refused()
    {
        var db = await DatabaseAsync();
        await PostgresFixture.ExecuteOnAsync(db.Owner, """
            create table loose_teams (id uuid primary key, tenant text collate levee_test_caseless not null);
            create table loose_members (id uuid primary key, team_id uuid not null, tenant text collate levee_test_caseless not null);
            alter table loose_teams add constraint loose_teams_scope unique (id, tenant);
            alter table loose_members add constraint loose_members_team foreign key (team_id, tenant) references loose_teams (id, tenant);
            insert into loose_teams values ('00000000-0000-0000-0000-000000000001', 'acme');
            insert into loose_members values (gen_random_uuid(), '00000000-0000-0000-0000-000000000001', 'ACME');
            """);

        // The key alone takes the pair: what the installer and the start refuse.
        Assert.Equal(1L, await OwnerScalarAsync(db, "select count(*) from loose_members"));
        var refused = await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.ExecuteOnAsync(db.Owner,
            LeveeSchema.ChildOf("loose_members", "team_id", "loose_teams", "id", "tenant")));
        Assert.Contains("A child's key to its root would take two spellings of a scope as one", refused.MessageText, StringComparison.Ordinal);

        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            drop policy levee_scope on {SampleDbContext.TeamsTable};
            drop policy levee_scope on {SampleDbContext.MembersTable};
            alter table {SampleDbContext.TeamsTable} alter column tenant type text collate levee_test_caseless;
            alter table {SampleDbContext.MembersTable} alter column tenant type text collate levee_test_caseless;
            {LeveeSchema.Isolation(SampleDbContext.TeamsTable, "tenant")}
            {LeveeSchema.Isolation(SampleDbContext.MembersTable, "tenant")}
            """);
        var problems = await ProblemsAsync(db);

        var loose = Assert.Single(problems, p => p.Contains("is keyed to teams over a scope column", StringComparison.Ordinal));
        Assert.Contains("team_members, where Team's Members are kept", loose, StringComparison.Ordinal);
        Assert.Contains("text collate levee_test_caseless", loose, StringComparison.Ordinal);
        Assert.Contains("Fix: in a migration, the scope column of both tables text or varchar under a deterministic collation", loose, StringComparison.Ordinal);
    }

    /// <summary>Deterministic text on both sides, keyed by an equality of the app's own that ignores case: the key holds ACME under acme.</summary>
    [Fact]
    public async Task A_child_keyed_to_its_root_by_an_equality_of_the_apps_own_is_refused()
    {
        var db = await DatabaseAsync();
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            create function caseless_eq(text, text) returns boolean language sql immutable as $$ select lower($1) = lower($2) $$;
            create function caseless_lt(text, text) returns boolean language sql immutable as $$ select lower($1) < lower($2) $$;
            create function caseless_le(text, text) returns boolean language sql immutable as $$ select lower($1) <= lower($2) $$;
            create function caseless_gt(text, text) returns boolean language sql immutable as $$ select lower($1) > lower($2) $$;
            create function caseless_ge(text, text) returns boolean language sql immutable as $$ select lower($1) >= lower($2) $$;
            create function caseless_cmp(text, text) returns integer language sql immutable as $$ select bttextcmp(lower($1), lower($2)) $$;
            create operator public.=~= (leftarg = text, rightarg = text, function = caseless_eq);
            create operator public.<~< (leftarg = text, rightarg = text, function = caseless_lt);
            create operator public.<=~ (leftarg = text, rightarg = text, function = caseless_le);
            create operator public.>~> (leftarg = text, rightarg = text, function = caseless_gt);
            create operator public.>=~ (leftarg = text, rightarg = text, function = caseless_ge);
            create operator class caseless_ops for type text using btree as
              operator 1 <~<, operator 2 <=~, operator 3 =~=, operator 4 >=~, operator 5 >~>, function 1 caseless_cmp(text, text);
            drop policy levee_scope on {SampleDbContext.MembersTable};
            alter table {SampleDbContext.MembersTable} drop constraint {SampleDbContext.MembersTable}_levee_root;
            alter table {SampleDbContext.TeamsTable} drop constraint {SampleDbContext.TeamsTable}_levee_scope_key;
            create unique index teams_caseless on {SampleDbContext.TeamsTable} (id, tenant caseless_ops);
            alter table {SampleDbContext.MembersTable} add constraint {SampleDbContext.MembersTable}_levee_root foreign key (team_id, tenant)
              references {SampleDbContext.TeamsTable} (id, tenant) on delete cascade;
            {LeveeSchema.Isolation(SampleDbContext.MembersTable, "tenant")}
            create table team_badges (id uuid primary key, team_id uuid not null, tenant text not null,
              constraint team_badges_team foreign key (team_id, tenant) references {SampleDbContext.TeamsTable} (id, tenant));
            {LeveeSchema.Isolation("team_badges", "tenant")}
            """);

        var compared = Assert.Single(await ProblemsAsync(db), p => p.Contains("is keyed to teams by an equality of the app's own on the scope", StringComparison.Ordinal));

        Assert.Contains("(=~=(text,text))", compared, StringComparison.Ordinal);
        Assert.Contains($"the index the key rests on (CREATE UNIQUE INDEX teams_caseless ON public.{SampleDbContext.TeamsTable} USING btree (id, tenant caseless_ops))",
            compared, StringComparison.Ordinal);
        Assert.Contains($"Fix: in a migration, drop the key {SampleDbContext.MembersTable}_levee_root (FOREIGN KEY (team_id, tenant) REFERENCES "
            + $"{SampleDbContext.TeamsTable}(id, tenant) ON DELETE CASCADE)", compared, StringComparison.Ordinal);

        // As the Fix says: every key resting on the index dropped (a key of another table's too, which Postgres requires), the
        // index made again over the same columns with their own operator classes, and each key added back as it was.
        Assert.Contains("and every other key resting on that index", compared, StringComparison.Ordinal);
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            alter table {SampleDbContext.MembersTable} drop constraint {SampleDbContext.MembersTable}_levee_root;
            alter table team_badges drop constraint team_badges_team;
            drop index teams_caseless;
            create unique index teams_caseless on {SampleDbContext.TeamsTable} (id, tenant);
            alter table {SampleDbContext.MembersTable} add constraint {SampleDbContext.MembersTable}_levee_root foreign key (team_id, tenant)
              references {SampleDbContext.TeamsTable}(id, tenant) on delete cascade;
            alter table team_badges add constraint team_badges_team foreign key (team_id, tenant) references {SampleDbContext.TeamsTable} (id, tenant);
            """);
        Assert.Empty(await ProblemsAsync(db));
    }

    /// <summary>The root's id compared by an equality of the app's own: the scope's pair is compared by Postgres's, so no child sits in another scope.</summary>
    [Fact]
    public async Task A_child_keyed_to_its_root_by_an_equality_of_the_apps_own_on_the_roots_id_alone_is_held()
    {
        var db = await DatabaseAsync();
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            create function same_uuid_eq(uuid, uuid) returns boolean language sql immutable as $$ select $1 = $2 $$;
            create function same_uuid_lt(uuid, uuid) returns boolean language sql immutable as $$ select $1 < $2 $$;
            create function same_uuid_le(uuid, uuid) returns boolean language sql immutable as $$ select $1 <= $2 $$;
            create function same_uuid_gt(uuid, uuid) returns boolean language sql immutable as $$ select $1 > $2 $$;
            create function same_uuid_ge(uuid, uuid) returns boolean language sql immutable as $$ select $1 >= $2 $$;
            create operator public.=~= (leftarg = uuid, rightarg = uuid, function = same_uuid_eq);
            create operator public.<~< (leftarg = uuid, rightarg = uuid, function = same_uuid_lt);
            create operator public.<=~ (leftarg = uuid, rightarg = uuid, function = same_uuid_le);
            create operator public.>~> (leftarg = uuid, rightarg = uuid, function = same_uuid_gt);
            create operator public.>=~ (leftarg = uuid, rightarg = uuid, function = same_uuid_ge);
            create operator class same_uuid_ops for type uuid using btree as
              operator 1 <~<, operator 2 <=~, operator 3 =~=, operator 4 >=~, operator 5 >~>, function 1 uuid_cmp(uuid, uuid);
            alter table {SampleDbContext.MembersTable} drop constraint {SampleDbContext.MembersTable}_levee_root;
            alter table {SampleDbContext.TeamsTable} drop constraint {SampleDbContext.TeamsTable}_levee_scope_key;
            create unique index teams_own_ids on {SampleDbContext.TeamsTable} (id same_uuid_ops, tenant);
            alter table {SampleDbContext.MembersTable} add constraint {SampleDbContext.MembersTable}_levee_root foreign key (team_id, tenant)
              references {SampleDbContext.TeamsTable} (id, tenant) on delete cascade;
            """);

        Assert.Equal(1L, await OwnerScalarAsync(db, $"""
            select count(*) from pg_constraint c, unnest(c.conpfeqop) o
            where c.conname = '{SampleDbContext.MembersTable}_levee_root' and o::regoperator::text = '=~=(uuid,uuid)'
            """));
        Assert.Empty(await ProblemsAsync(db));
    }

    /// <summary>
    /// A numeric key column under 0.14.0's policy, its owners fractional: the start names the migration with the type it moves
    /// to and its condition beside it, since a cast to bigint would take 1.1 and 1.2 as one owner.
    /// </summary>
    [Fact]
    public async Task A_key_column_of_no_keys_type_is_named_at_start_with_the_type_that_keeps_its_owners_apart()
    {
        var db = await DatabaseAsync();
        await PostgresFixture.ExecuteOnAsync(db.Owner, """
            create table weighed (id uuid primary key, owner numeric not null);
            alter table weighed enable row level security;
            alter table weighed force row level security;
            create policy levee_scope on weighed using (levee_platform() or owner = nullif(levee_scope(), '')::numeric)
              with check (levee_platform() or owner = nullif(levee_scope(), '')::numeric);
            grant select, insert, update, delete on weighed to app;
            select set_config('levee.platform', 'on', true);
            insert into weighed values (gen_random_uuid(), 1.1), (gen_random_uuid(), 1.2);
            """);

        var named = Assert.Single(await ProblemsAsync(db), p => p.Contains("is keyed by a column whose text isn't one spelling", StringComparison.Ordinal));

        Assert.Contains("weighed.owner numeric (levee_scope): drop policy if exists levee_scope on weighed; alter table weighed alter column owner type bigint using "
            + "owner::bigint where every value is a whole number in its range (else text, one spelling per owner); "
            + "migrationBuilder.EnableScopeIsolation(\"weighed\", \"owner\")", named, StringComparison.Ordinal);
        Assert.DoesNotContain(await ProblemsAsync(db), p => p.Contains("doesn't compare its key exactly", StringComparison.Ordinal));
    }

    /// <summary>
    /// A parent's rows keyed by a numeric column, and the parent mapping's column numeric with it, as 0.14.0 held them to one
    /// type: the start names the migration that moves both, and following it starts clean, each parent's rows read by its
    /// partitions alone.
    /// </summary>
    [Fact]
    public async Task A_parents_key_column_of_no_keys_type_moves_with_its_mapping_as_the_start_says()
    {
        var db = await DatabaseAsync();
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            create table weighed_projects (id text primary key, org text not null);
            {LeveeSchema.Shared("weighed_projects")}
            {LeveeSchema.ScopeParents("weighed_projects", "id", "org")}
            alter table weighed_projects alter column org type numeric using org::numeric;
            create table weighed_members (id uuid primary key, org numeric not null, email text not null);
            alter table weighed_members enable row level security;
            alter table weighed_members force row level security;
            create policy levee_parent_read on weighed_members for select using (levee_platform() or org = nullif((select levee_parent()), '')::numeric);
            create policy levee_parent_write on weighed_members for all using (levee_platform()) with check (levee_platform());
            grant select on weighed_projects to app;
            grant select, insert, update, delete on weighed_members to app;
            select set_config('levee.platform', 'on', true);
            insert into weighed_projects values ('rocket', 1), ('comet', 2);
            insert into weighed_members values (gen_random_uuid(), 1, 'ada@one.test'), (gen_random_uuid(), 2, 'zed@two.test');
            """);

        var named = Assert.Single(await ProblemsAsync(db), p => p.Contains("is keyed by a column whose text isn't one spelling", StringComparison.Ordinal));

        Assert.Contains("weighed_members.org numeric (levee_parent_read): drop policy if exists levee_parent_read on weighed_members; alter table weighed_members "
            + "alter column org type bigint using org::bigint where every value is a whole number in its range (else text, one spelling per owner), and the "
            + "parent mapping's parent column, where one is declared, to the same type, with every other table named here that reads it, each policy dropped and "
            + "each column moved before any installer runs; migrationBuilder.EnableScopeParentIsolation(\"weighed_members\", \"org\"), then, once for them all, "
            + "migrationBuilder.EnableScopeParents(\"<YourParentsTable>\", \"<YourPartitionColumn>\", \"<YourParentColumn>\"), each call taken out of the migration "
            + "that made it before", named, StringComparison.Ordinal);

        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            drop policy levee_parent_read on weighed_members;
            alter table weighed_members alter column org type bigint using org::bigint;
            alter table weighed_projects alter column org type bigint using org::bigint;
            {LeveeSchema.ParentIsolation("weighed_members", "org")}
            {LeveeSchema.ScopeParents("weighed_projects", "id", "org")}
            {LeveeSchema.Grants("app")}
            """);

        Assert.Empty(await ProblemsAsync(db));
        Assert.Equal("ada@one.test", (await AsAppAsync(db, "rocket", "select string_agg(email, ',') from weighed_members")).Answer);
        Assert.Equal("zed@two.test", (await AsAppAsync(db, "comet", "select string_agg(email, ',') from weighed_members")).Answer);
    }

    /// <summary>
    /// A partition's read-only rows or a parent's, their read policy dropped and the write one kept: the table still has a
    /// policy, which the start's check for one takes, so the pair is judged whole, the table named with its installer.
    /// </summary>
    [Theory]
    [InlineData("read-only")]
    [InlineData("parent")]
    public async Task A_write_policy_left_without_its_read_is_refused_at_start_with_the_installer_that_puts_both_back(string isolation)
    {
        var db = await DatabaseAsync();
        var (install, read) = isolation == "parent"
            ? (LeveeSchema.ParentIsolation("halved", "owner"), "levee_parent_read")
            : (LeveeSchema.PartitionReadOnly("halved", "owner"), "levee_partition_read");
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            create table halved (id uuid primary key, owner text not null);
            {install}
            {LeveeSchema.Grants("app")}
            drop policy {read} on halved;
            """);

        var halved = Assert.Single(await ProblemsAsync(db), p => p.Contains("doesn't compare its key exactly", StringComparison.Ordinal));

        Assert.Contains(isolation == "parent"
            ? "halved (levee_parent_write without its levee_parent_read: EnableScopeParentIsolation(\"halved\", \"<YourParentColumn>\") again)"
            : "halved (levee_partition_write without its levee_partition_read: EnableScopePartitionReadOnly(\"halved\", \"<YourPartitionColumn>\") again)",
            halved, StringComparison.Ordinal);
        await PostgresFixture.ExecuteOnAsync(db.Owner, install);
        Assert.Empty(await ProblemsAsync(db));
    }

    [Fact]
    public async Task An_owner_quoting_every_identifier_installs_each_isolation()
    {
        var db = await DatabaseAsync();
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            set quote_all_identifiers = on;
            create table quoted_texts (id uuid primary key, tenant text not null);
            {LeveeSchema.Isolation("quoted_texts", "tenant")}
            create table quoted_guids (id uuid primary key, tenant uuid not null);
            {LeveeSchema.PartitionReadOnly("quoted_guids", "tenant")}
            create table quoted_teams (id uuid primary key, tenant text not null);
            create table quoted_members (id uuid primary key, team_id uuid not null, tenant text not null);
            {LeveeSchema.ChildOf("quoted_members", "team_id", "quoted_teams", "id", "tenant")}
            """);

        Assert.Equal(2L, await OwnerScalarAsync(db, "select count(*) from pg_policy where polname in ('levee_scope', 'levee_partition_read')"
            + " and polrelid in ('quoted_texts'::regclass, 'quoted_guids'::regclass)"));
    }

    /// <summary>A table the role reaches through a view alone, in a schema it can't name: proven by what the view reads, not by its name.</summary>
    [Fact]
    public async Task A_table_reached_only_through_a_view_in_a_schema_the_role_cant_name_is_proven()
    {
        var db = await DatabaseAsync();
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            create schema hidden;
            create table hidden.rows (id uuid primary key, tenant text not null);
            {LeveeSchema.Isolation("hidden.rows", "tenant")}
            revoke all on schema hidden from app;
            create view hidden_rows with (security_invoker = true) as select * from hidden.rows;
            grant select on hidden_rows to app;
            """);

        var held = await ProblemsAsync(db);
        await PostgresFixture.ExecuteOnAsync(db.Owner, """
            drop policy levee_scope on hidden.rows;
            create policy levee_scope on hidden.rows using (levee_platform() or tenant = nullif(levee_scope(), '')::text)
              with check (levee_platform() or tenant = nullif(levee_scope(), '')::text);
            """);
        var weak = await ProblemsAsync(db);

        Assert.DoesNotContain(held, p => p.Contains("hidden.rows", StringComparison.Ordinal));
        Assert.Contains(weak, p => p.Contains("hidden.rows (levee_scope)", StringComparison.Ordinal));
    }

    /// <summary>A held table the role reaches through a view alone, in a schema it can't name: its holder's policy proven by what the view reads.</summary>
    [Fact]
    public async Task A_held_table_reached_only_through_a_view_in_a_schema_the_role_cant_name_is_proven()
    {
        var db = await DatabaseAsync();
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            create schema hidden;
            create table hidden.rows (id uuid primary key, tenant text not null, holder text);
            {LeveeSchema.Isolation("hidden.rows", "tenant")}
            {LeveeSchema.HolderIsolation("hidden.rows", "holder")}
            revoke all on schema hidden from app;
            create view hidden_rows with (security_invoker = true) as select * from hidden.rows;
            grant select on hidden_rows to app;
            """);

        var held = await ProblemsAsync(db);
        await PostgresFixture.ExecuteOnAsync(db.Owner, """
            drop policy levee_holder on hidden.rows;
            create policy levee_holder on hidden.rows as restrictive for all using (holder is null or holder = nullif(levee_holder(), ''))
              with check (holder is null or holder = nullif(levee_holder(), ''));
            """);
        var weak = await ProblemsAsync(db);

        Assert.DoesNotContain(held, p => p.Contains("hidden.rows", StringComparison.Ordinal));
        Assert.Contains(weak, p => p.Contains("hidden.rows (its levee_holder policy isn't the one EnableScopeHolderIsolation writes)", StringComparison.Ordinal));
    }

    /// <summary>
    /// A partition's parent mapped under another spelling than its table's, beside a route of the partition and one of a
    /// partition gone: the upgrade, run twice in a session a member's settings linger in, maps it again and keeps the route
    /// that's still the partition's, and moves kept reads on once.
    /// </summary>
    [Fact]
    public async Task The_upgrade_maps_a_stale_parent_again_whatever_the_session_says_and_keeps_the_routes_still_held()
    {
        var db = await DatabaseAsync();
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            create table projects (id text collate levee_test_caseless primary key, org text not null);
            {LeveeSchema.PartitionReadOnly("projects", "id")}
            {LeveeSchema.ScopeParents("projects", "id", "org")}
            select set_config('levee.platform', 'on', false);
            insert into projects values ('rocket', 'acme');
            update levee_scope_parent set partition = 'ROCKET' where partition = 'rocket';
            insert into levee_scope_parent values ('rocket-gone', 'acme');
            insert into levee_partition_claim (parent, kind, key, partition) values ('acme', 'route', 'kept', 'rocket'), ('acme', 'route', 'gone', 'rocket-gone');
            """);
        const string Generation = $"select coalesce(sum(writes), 0) from {LeveeSchema.ReadGenerationTable} where partition = ''";
        const string Upgrade = "select set_config('levee.membered', 'on', false), set_config('levee.platform', '', false);";
        var before = await OwnerScalarAsync(db, Generation);

        await PostgresFixture.ExecuteOnAsync(db.Owner, Upgrade + LeveeSchema.Upgrade());
        var moved = await OwnerScalarAsync(db, Generation);
        await PostgresFixture.ExecuteOnAsync(db.Owner, Upgrade + LeveeSchema.Upgrade());

        Assert.Equal("rocket:acme", await OwnerScalarAsync(db, "select string_agg(partition || ':' || parent, ',' order by partition) from levee_scope_parent"));
        Assert.Equal("kept:rocket", await OwnerScalarAsync(db, "select string_agg(key || ':' || partition, ',' order by key) from levee_partition_claim"));
        Assert.NotEqual(before, moved);
        Assert.Equal(moved, await OwnerScalarAsync(db, Generation));
    }

    /// <summary>
    /// An ordinary table the app maps, isolated as 0.14.0 isolated it: the key cast to the column's type. The start names it
    /// and the owner's upgrade, which moves it; a schema that predates the upgrade is refused whole.
    /// </summary>
    [Fact]
    public async Task The_start_refuses_a_policy_that_compares_its_key_as_0_14_0_did_and_a_schema_from_before_it()
    {
        var db = await DatabaseAsync();
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            drop policy levee_scope on {SampleDbContext.NotesTable};
            create policy levee_scope on {SampleDbContext.NotesTable} using (levee_platform() or tenant = nullif(levee_scope(), '')::text)
              with check (levee_platform() or tenant = nullif(levee_scope(), '')::text);
            """);

        var weak = Assert.Single(await ProblemsAsync(db), p => p.Contains("doesn't compare its key exactly", StringComparison.Ordinal));
        Assert.Contains($"{SampleDbContext.NotesTable} (levee_scope)", weak, StringComparison.Ordinal);
        Assert.Contains("Fix: migrationBuilder.UpgradeLeveeSchema() in a migration the owner runs", weak, StringComparison.Ordinal);

        await PostgresFixture.ExecuteOnAsync(db.Owner, LeveeSchema.Upgrade());
        Assert.DoesNotContain(await ProblemsAsync(db), p => p.Contains("doesn't compare its key exactly", StringComparison.Ordinal));

        // Two installers' policies side by side: every scope reads what either admits.
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"create policy levee_shared_read on {SampleDbContext.NotesTable} for select using (true);");
        var together = Assert.Single(await ProblemsAsync(db), p => p.Contains("doesn't compare its key exactly", StringComparison.Ordinal));
        Assert.Contains($"{SampleDbContext.NotesTable} (levee_scope, levee_shared_read together)", together, StringComparison.Ordinal);
        await PostgresFixture.ExecuteOnAsync(db.Owner, LeveeSchema.Isolation(SampleDbContext.NotesTable, "tenant"));
        Assert.Empty(await ProblemsAsync(db));

        // What 0.15.0's upgrade drops counts a membership's owners through a respelled partition: refused by every operation's check.
        await PostgresFixture.ExecuteOnAsync(db.Owner, "create function levee_partition_key(p text) returns text language sql as $$ select p $$;");
        Assert.Contains(await ProblemsAsync(db), p => p.Contains("is from before 0.15.0", StringComparison.Ordinal));
        await PostgresFixture.ExecuteOnAsync(db.Owner, "drop function levee_partition_key(text);");

        await PostgresFixture.ExecuteOnAsync(db.Owner, "drop function levee_keys_exact();");
        var before = Assert.Single(await ProblemsAsync(db), p => p.Contains("is from before 0.15.0", StringComparison.Ordinal));
        Assert.Contains("Fix: as the schema's owner, run LeveeSchema.Upgrade", before, StringComparison.Ordinal);
    }

    private static async Task<IReadOnlyList<string>> ProblemsAsync(Database db)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        return await new IsolationAtStart<SampleDbContext>().ProblemsAsync(scope.ServiceProvider, Ct);
    }
}
