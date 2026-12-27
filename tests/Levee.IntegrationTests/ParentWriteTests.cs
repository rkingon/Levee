using Levee.EntityFrameworkCore;
using Levee.Generated;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// An organization's own rows written by its members at its level, held to their role there, and a project's write handing a
/// change of its own project's row to the platform. As the runtime role, never the owner; each test in a database of its own.
/// </summary>
public sealed class ParentWriteTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Acme = "acme";
    private const string Globex = "globex";
    private const string Rocket = "rocket";
    private const string Comet = "comet";
    private const string Zephyr = "zephyr";

    private static readonly Guid AcmeProfile = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid GlobexProfile = Guid.Parse("01900000-0000-7000-8000-000000000002");

    private sealed record Database(string Owner, string App);

    /// <summary>
    /// Acme over Rocket and Comet, Globex over Zephyr. Ada owns acme and bo reads it; cy owns rocket alone; dee owns globex. The
    /// profiles and projects are the organizations' to write; their notes the platform's alone.
    /// </summary>
    private async Task<Database> DatabaseAsync()
    {
        var name = $"parent_write_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            create table projects (id text primary key, organization_id text not null, slug text not null);
            {LeveeSchema.ParentWrites("projects", "organization_id")}
            {LeveeSchema.ScopeParents("projects", "id", "organization_id")}
            create table org_profiles (id uuid primary key, organization_id text not null, name text not null);
            {LeveeSchema.ParentWrites("org_profiles", "organization_id")}
            create table org_notes (id uuid primary key, organization_id text not null, text text not null);
            {LeveeSchema.ParentIsolation("org_notes", "organization_id")}
            {PostgresFixture.Held<OrgRowsDb>()}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into projects values ('{Rocket}', '{Acme}', 'rocket'), ('{Comet}', '{Acme}', 'comet'), ('{Zephyr}', '{Globex}', 'zephyr');
            insert into org_profiles values ('{AcmeProfile}', '{Acme}', 'Acme'), ('{GlobexProfile}', '{Globex}', 'Globex');
            insert into levee_parent_membership (parent, subject, declared_roles) values ('{Acme}', 'ada', array['owner']), ('{Acme}', 'bo', array['reader']), ('{Globex}', 'dee', array['owner']);
            insert into levee_membership (partition, subject, declared_roles) values ('{Rocket}', 'cy', array['owner']);
            """);
        return new(owner, app);
    }

    private static async Task OwnerAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    private static async Task<object?> OwnerScalarAsync(Database db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static IHost Build(Database db)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Membership(m => m
            .Role("owner", "org.read", "org.rename", "project.read", "project.write", "member.read")
            .Role("reader", "org.read", "project.read")
            .Role("inviter", "org.read", "org.admin", "project.read"))
            .CredentialLeads(Sample.Adapters.SampleCredentials.Leads));
        builder.Services.AddDbContext<OrgRowsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<OrgRowsDb>();
        builder.Services.AddSingleton<IAccessPolicy, OrgAccess>();
        builder.Services.AddScoped<IVerifiedAddresses, ProbeAddresses>();
        return builder.Build();
    }

    [Fact]
    public async Task A_member_writes_their_organizations_own_rows_at_its_level_held_to_their_role_there()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var renamed = await dispatcher.SendAsync(new RenameOrgProfile(Acme, "Acme Inc"), new Person("ada"), Ct);
        var project = await dispatcher.SendAsync(new ChangeOrgRows(Acme, OrgChange.RenameProject, Rocket, "rocket-two"), new Person("ada"), Ct);
        // Another organization's project, named from acme: no row of globex's is acme's to write.
        var elsewhere = await dispatcher.SendAsync(new ChangeOrgRows(Acme, OrgChange.RenameProject, Zephyr, "taken"), new Person("ada"), Ct);
        var reader = await dispatcher.SendAsync(new RenameOrgProfile(Acme, "Bo's"), new Person("bo"), Ct);
        var projectOwner = await dispatcher.SendAsync(new RenameOrgProfile(Acme, "Cy's"), new Person("cy"), Ct);
        var otherOrganization = await dispatcher.SendAsync(new RenameOrgProfile(Acme, "Dee's"), new Person("dee"), Ct);
        var held = await dispatcher.SendAsync(new RenameOrgProfile(Acme, "Hal's"), new HeldMember("hal", Acme), Ct);
        var platform = await dispatcher.SendAsync(new RenameOrgProfile(Acme, "Ops'"), new SystemPrincipal("ops"), Ct);

        Assert.Equal("Acme Inc", renamed.Value);
        Assert.Equal(1, project.Value);
        Assert.Equal(0, elsewhere.Value);
        Assert.Equal(LeveeErrors.RoleRefused, reader.Error?.Code);
        Assert.Equal([LeveeErrors.NotAMember, LeveeErrors.NotAMember, LeveeErrors.NotAMember],
            new[] { projectOwner.Error, otherOrganization.Error, platform.Error }.Select(e => e?.Code));
        Assert.Equal(LeveeErrors.ParentElsewhere, held.Error?.Code);
        Assert.Equal("Acme Inc|Globex", await OwnerScalarAsync(db, "select string_agg(name, '|' order by name) from org_profiles"));
        Assert.Equal("rocket-two|zephyr", await OwnerScalarAsync(db, $"select string_agg(slug, '|' order by slug) from projects where id in ('{Rocket}', '{Zephyr}')"));
        Assert.Equal(Acme, await OwnerScalarAsync(db, $"select parent from levee_scope_parent where partition = '{Rocket}'"));
    }

    [Fact]
    public async Task A_write_at_an_organizations_level_is_kept_under_its_parent_and_no_partitions_key()
    {
        var db = await DatabaseAsync();
        // A partition with the organization's own key, which nothing of the organization's may alias.
        await OwnerAsync(db.Owner, $"insert into levee_membership (partition, subject, declared_roles) values ('{Acme}', 'eve', array['owner'])");
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var generation = (long)(await OwnerScalarAsync(db, "select coalesce(sum(writes), 0)::bigint from levee_read_generation where partition = ''"))!;

        var renamed = await dispatcher.SendAsync(new RenameOrgProfile(Acme, "Acme Inc"), new Person("ada"), "rename-1", Ct);
        var replayed = await dispatcher.SendAsync(new RenameOrgProfile(Acme, "Acme Inc"), new Person("ada"), "rename-1", Ct);
        var history = await dispatcher.SendAsync(new OrgProfileHistory(Acme, AcmeProfile), new Person("bo"), Ct);
        var fromProject = await dispatcher.SendAsync(new OrgProfileHistoryFromProject(Rocket, AcmeProfile), new Person("cy"), Ct);
        var fromPartition = await dispatcher.SendAsync(new OrgProfileHistoryFromProject(Acme, AcmeProfile), new Person("eve"), Ct);
        var fromOther = await dispatcher.SendAsync(new OrgProfileHistory(Globex, AcmeProfile), new Person("dee"), Ct);

        Assert.Equal("Acme Inc", renamed.Value);
        Assert.Equal("Acme Inc", replayed.Value);
        Assert.Equal(["org_write.rename:ada"], history.Value);
        Assert.All(new[] { fromProject, fromPartition, fromOther }, read => Assert.Empty(read.Value));
        // The audit's record, its aggregate and its part keep the parent in a column of their own, from the pin: no scope.
        Assert.Equal("aggregate:acme:,audit:acme:", await OwnerScalarAsync(db, """
            select string_agg(t || ':' || coalesce(parent, '-') || ':' || coalesce(scope, ''), ',' order by t) from (
              select 'audit' t, parent, scope from levee_audit where operation = 'org_write.rename'
              union all select 'aggregate', g.parent, g.scope from levee_audit_aggregate g join levee_audit a on a.id = g.audit_id where a.operation = 'org_write.rename') x
            """));
        Assert.False((bool)(await OwnerScalarAsync(db, $"select levee_partition_written('{Acme}')"))!);
        Assert.True((long)(await OwnerScalarAsync(db, "select coalesce(sum(writes), 0)::bigint from levee_read_generation where partition = ''"))! > generation);
    }

    [Fact]
    public async Task One_idempotency_key_at_two_organizations_never_answers_the_other()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"insert into levee_parent_membership (parent, subject, declared_roles) values ('{Globex}', 'ada', array['owner'])");
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var acme = await dispatcher.SendAsync(new RenameOrgProfile(Acme, "Same"), new Person("ada"), "same-key", Ct);
        var globex = await dispatcher.SendAsync(new RenameOrgProfile(Globex, "Same"), new Person("ada"), "same-key", Ct);
        var again = await dispatcher.SendAsync(new RenameOrgProfile(Acme, "Same"), new Person("ada"), "same-key", Ct);

        Assert.Equal("Same", acme.Value);
        Assert.Equal(LeveeErrors.IdempotencyMismatch, globex.Error?.Code);
        Assert.Equal("Same", again.Value);
        Assert.Equal("Globex", await OwnerScalarAsync(db, $"select name from org_profiles where organization_id = '{Globex}'"));
    }

    [Theory]
    [InlineData(OrgChange.RekeyProject, Rocket, "nova")]
    [InlineData(OrgChange.AddProject, "nova", Acme)]
    [InlineData(OrgChange.RemoveProject, Comet, "none")]
    public async Task A_member_at_the_organizations_level_makes_moves_and_removes_no_partition(OrgChange change, string project, string value)
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var refused = await dispatcher.SendAsync(new ChangeOrgRows(Acme, change, project, value), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.ScopeViolation, refused.Error?.Code);
        Assert.Contains("Platform = true", refused.Error?.Message, StringComparison.Ordinal);
        Assert.Equal("comet:acme,rocket:acme,zephyr:globex", await OwnerScalarAsync(db,
            "select string_agg(partition || ':' || parent, ',' order by partition) from levee_scope_parent"));
    }

    [Fact]
    public async Task A_member_moves_no_project_to_another_organization()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        // Refused by the row's own policy, before the projects' trigger: the row would leave the organization the write is pinned to.
        // The caller is told the fix all the same.
        var moved = await dispatcher.SendAsync(new ChangeOrgRows(Acme, OrgChange.MoveProject, Rocket, Globex), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.ScopeViolation, moved.Error?.Code);
        Assert.Contains("never makes, moves or removes a partition. Fix: make, move or remove a partition from a platform write (Platform = true)", moved.Error?.Message,
            StringComparison.Ordinal);
        Assert.Equal(Acme, await OwnerScalarAsync(db, $"select parent from levee_scope_parent where partition = '{Rocket}'"));
    }

    [Fact]
    public async Task No_project_writes_its_organizations_rows_nor_a_member_a_table_its_members_dont_write()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var fromProject = await dispatcher.SendAsync(new ChangeOrgRowsFromProject(Rocket, Acme, "Cy's"), new Person("cy"), Ct);
        var platformOnly = await dispatcher.SendAsync(new ChangeOrgRows(Acme, OrgChange.AddNote, "note", Acme), new Person("ada"), Ct);

        Assert.Equal(0, fromProject.Value);
        Assert.Equal(LeveeErrors.ScopeViolation, platformOnly.Error?.Code);
        Assert.Contains("migrationBuilder.EnableScopeParentWrites(", platformOnly.Error?.Message, StringComparison.Ordinal);
        Assert.Equal("Acme", await OwnerScalarAsync(db, $"select name from org_profiles where organization_id = '{Acme}'"));
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from org_notes"));
    }

    [Theory]
    [InlineData("", "on", "", true)]
    [InlineData("", "", "", false)]
    [InlineData("", "on", "invited", false)]
    [InlineData(Rocket, "on", "", false)]
    public async Task The_database_admits_a_member_write_at_the_parents_level_only_where_the_unit_of_work_declared_it(string scope, string write, string joining, bool admitted)
    {
        var db = await DatabaseAsync();
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        // A member's pin at acme's level, as the unit of work makes it; without levee.parent_write, as a Host before 0.18.0 makes it.
        foreach (var (sql, value) in new[]
        {
            ("""
                select set_config('levee.scope', '', true), set_config('levee.platform', 'off', true), set_config('levee.subject', 'ada', true),
                  set_config('levee.membered', 'on', true), set_config('levee.joining', $1, true)
                """, joining),
            ("select set_config('levee.parent_write', $1, true), levee_parent_membership_pin('acme')", write),
            ("select set_config('levee.scope', $1, true)", scope),
        })
        {
            await using var step = new NpgsqlCommand(sql, connection, transaction);
            step.Parameters.AddWithValue(value);
            await step.ExecuteNonQueryAsync(Ct);
        }
        await using var update = new NpgsqlCommand("update org_profiles set name = 'Pinned' where organization_id = 'acme'", connection, transaction);

        Assert.Equal(admitted ? 1 : 0, await update.ExecuteNonQueryAsync(Ct));
    }

    [Fact]
    public async Task A_projects_write_hands_its_own_projects_rename_to_the_platform_and_both_commit()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        // The rename moves nothing, so it takes no lock the project's write holds for share; a move still does, and is refused
        // where it would wait on that write, the one that sent it.
        var renamed = await dispatcher.SendAsync(new HandChangeToPlatform(Rocket, OrgChange.RenameProject, "rocket-two"), new Person("cy"), Ct);
        var moved = await dispatcher.SendAsync(new HandChangeToPlatform(Rocket, OrgChange.MoveProject, Globex), new Person("cy"), Ct);

        Assert.Equal(1, renamed.Value);
        Assert.Equal(LeveeErrors.Contention, moved.Error?.Code);
        Assert.Equal("rocket-two", await OwnerScalarAsync(db, $"select slug from projects where id = '{Rocket}'"));
        Assert.Equal(Acme, await OwnerScalarAsync(db, $"select parent from levee_scope_parent where partition = '{Rocket}'"));
    }

    [Fact]
    public async Task A_rename_and_a_move_of_one_partition_take_turns_and_the_mapping_follows_the_move()
    {
        var db = await DatabaseAsync();
        await using var renaming = new NpgsqlConnection(db.Owner);
        await renaming.OpenAsync(Ct);
        await using var first = await renaming.BeginTransactionAsync(Ct);
        await new NpgsqlCommand($"select set_config('levee.platform', 'on', true); update projects set slug = 'r2' where id = '{Rocket}'", renaming, first)
            .ExecuteNonQueryAsync(Ct);

        var moving = Task.Run(async () =>
        {
            await using var connection = new NpgsqlConnection(db.Owner);
            await connection.OpenAsync(Ct);
            await using var second = await connection.BeginTransactionAsync(Ct);
            await new NpgsqlCommand($"select set_config('levee.platform', 'on', true); update projects set organization_id = '{Globex}' where id = '{Rocket}'", connection, second)
                .ExecuteNonQueryAsync(Ct);
            await second.CommitAsync(Ct);
        }, Ct);
        await Task.Delay(300, Ct);
        Assert.False(moving.IsCompleted);
        await first.CommitAsync(Ct);
        await moving;

        Assert.Equal(Globex, await OwnerScalarAsync(db, $"select parent from levee_scope_parent where partition = '{Rocket}'"));
        Assert.Equal("r2", await OwnerScalarAsync(db, $"select slug from projects where id = '{Rocket}'"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_invitees_acceptance_at_the_organizations_level_writes_none_of_its_rows(bool flush)
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"insert into levee_parent_membership (parent, subject, declared_roles) values ('{Acme}', 'ivy', array['inviter'])");
        ProbeAddresses.Confirmed["fay"] = ["fay@example.test"];
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var invited = await dispatcher.SendAsync(new InviteToOrg(Acme, "fay@example.test", "reader"), new Person("ivy"), Ct);
        var joined = await dispatcher.SendAsync(new JoinRenaming(Acme, "Fay's", flush), new Person("fay"), Ct);

        Assert.True(invited.IsSuccess, invited.Error?.Message);
        Assert.Equal(LeveeErrors.Internal, joined.Error?.Code);
        Assert.Equal("Acme", await OwnerScalarAsync(db, $"select name from org_profiles where organization_id = '{Acme}'"));
        Assert.Equal(0L, await OwnerScalarAsync(db, $"select count(*) from levee_parent_membership where parent = '{Acme}' and subject = 'fay'"));
    }

    [Fact]
    public async Task A_cascade_from_a_members_write_removes_no_partition()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            create table orgs (id text primary key);
            {LeveeSchema.ParentWrites("orgs", "id")}
            select set_config('levee.platform', 'on', true);
            insert into orgs values ('{Acme}'), ('{Globex}');
            alter table projects add foreign key (organization_id) references orgs (id) on delete cascade;
            """);
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var removed = await dispatcher.SendAsync(new ChangeOrgRows(Acme, OrgChange.RemoveOrganization, "any", Acme), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.ScopeViolation, removed.Error?.Code);
        Assert.Equal(2L, await OwnerScalarAsync(db, $"select count(*) from projects where organization_id = '{Acme}'"));
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from orgs where id = '{Acme}'"));
    }

    [Fact]
    public async Task The_projects_table_opens_to_members_only_by_its_parent_column_and_only_whole()
    {
        var db = await DatabaseAsync();
        var refusals = new List<string>();
        async Task RefusedAsync(string sql)
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(db.Owner, sql));
            refusals.Add(refused.MessageText);
        }

        // Declared first, then opened by another column; opened by another column, then declared.
        await RefusedAsync(LeveeSchema.ParentWrites("projects", "slug"));
        var other = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = $"parent_write_{Guid.CreateVersion7():N}" }.ConnectionString;
        await postgres.DatabaseAsync(new NpgsqlConnectionStringBuilder(other).Database!);
        var second = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(other, $"""
            create table projects (id text primary key, organization_id text not null, slug text not null);
            {LeveeSchema.ParentWrites("projects", "slug")}
            {LeveeSchema.ScopeParents("projects", "id", "organization_id")}
            """));
        // A table that inherits writes past its parent's triggers.
        var third = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = $"parent_write_{Guid.CreateVersion7():N}" }.ConnectionString;
        await postgres.DatabaseAsync(new NpgsqlConnectionStringBuilder(third).Database!);
        var inherited = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(third, $"""
            create table projects (id text primary key, organization_id text not null, slug text not null);
            create table archived_projects () inherits (projects);
            {LeveeSchema.ParentIsolation("projects", "organization_id")}
            {LeveeSchema.ScopeParents("projects", "id", "organization_id")}
            {LeveeSchema.ParentWrites("projects", "organization_id")}
            """));

        Assert.Contains("not slug", refusals[0], StringComparison.Ordinal);
        Assert.Contains("admits a write to more than the platform", second.MessageText, StringComparison.Ordinal);
        Assert.Contains("inherits", inherited.MessageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_mapping_trigger_that_reads_no_transition_tables_is_named_as_the_Host_starts()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, """
            drop trigger levee_scope_parent_update on projects;
            create trigger levee_scope_parent_update after update on projects for each statement execute function levee_scope_parent_sync();
            """);

        var problems = (string)(await OwnerScalarAsync(db, "select string_agg(p, '; ') from levee_scope_parents_problems() p"))!;

        Assert.Contains("levee_scope_parent_update", problems, StringComparison.Ordinal);
    }
}
