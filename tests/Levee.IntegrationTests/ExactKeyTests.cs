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
public sealed class ExactKeyTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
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
    public async Task A_key_spelled_another_way_reads_and_writes_none_of_the_owners_rows(string isolation, string type, string own, string alias)
    {
        var db = await DatabaseAsync();
        var install = isolation switch
        {
            "scope" => LeveeSchema.Isolation("owned", "owner"),
            "partition" => LeveeSchema.PartitionIsolation("owned", "owner"),
            _ => LeveeSchema.PartitionReadOnly("owned", "owner"),
        };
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
