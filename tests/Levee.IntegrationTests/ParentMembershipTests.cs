using Levee.EntityFrameworkCore;
using Levee.Generated;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Membership at a parent's level: an organization's members reach every project under it, read and change the organization's
/// own membership at its level, and no project's role reaches the organization. As the runtime role, never the owner. Each
/// test in a database of its own, since a schema has one hierarchy.
/// </summary>
public sealed partial class ParentMembershipTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Acme = "acme";
    private const string Globex = "globex";
    private const string Rocket = "rocket";
    private const string Comet = "comet";
    private const string Zephyr = "zephyr";

    private sealed record Database(string Owner, string App);

    /// <summary>
    /// Acme over Rocket and Comet, Globex over Zephyr. Ada owns acme and bo bills it; cy owns rocket alone, where bo develops;
    /// dee owns globex.
    /// </summary>
    private async Task<Database> DatabaseAsync()
    {
        var name = $"parent_membership_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            create table projects (id text primary key, organization_id text not null);
            {LeveeSchema.ParentIsolation("projects", "organization_id")}
            {LeveeSchema.ScopeParents("projects", "id", "organization_id")}
            create table org_notes (id uuid primary key, organization_id text not null, text text not null);
            {LeveeSchema.ParentIsolation("org_notes", "organization_id")}
            create table project_notes (id uuid primary key, project text not null, text text not null);
            {LeveeSchema.PartitionIsolation("project_notes", "project")}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into projects values ('{Rocket}', '{Acme}'), ('{Comet}', '{Acme}'), ('{Zephyr}', '{Globex}');
            insert into org_notes values (gen_random_uuid(), '{Acme}', 'one'), (gen_random_uuid(), '{Acme}', 'two'), (gen_random_uuid(), '{Globex}', 'three');
            insert into project_notes values (gen_random_uuid(), '{Rocket}', 'r'), (gen_random_uuid(), '{Comet}', 'c'), (gen_random_uuid(), '{Zephyr}', 'z');
            insert into levee_parent_membership (parent, subject, declared_roles) values ('{Acme}', 'ada', array['owner']), ('{Acme}', 'bo', array['billing']), ('{Globex}', 'dee', array['owner']);
            insert into levee_membership (partition, subject, declared_roles) values ('{Rocket}', 'cy', array['owner']), ('{Rocket}', 'bo', array['developer']);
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

    private static async Task<string> OrgMembersAsync(Database db, string parent) =>
        (string)(await OwnerScalarAsync(db, $"select coalesce(string_agg(subject || ':' || array_to_string(declared_roles, ','), ',' order by subject), '') from levee_parent_membership where parent = '{parent}'"))!;

    private static IHost Build(Database db, Logs? logs = null)
    {
        var builder = Host.CreateApplicationBuilder();
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Membership(m => m
            .Role("owner", "org.read", "org.admin", "project.read", "project.write", "project.billing", "member.read")
            .Role("billing", "org.read", "project.billing")
            .Role("developer", "project.read", "project.write")
            .Role("reader", "org.read", "project.read"))
            .CredentialLeads(Sample.Adapters.SampleCredentials.Leads));
        builder.Services.AddDbContext<OrgDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<OrgDb>();
        builder.Services.AddSingleton<IAccessPolicy, OrgAccess>();
        builder.Services.AddScoped<IVerifiedAddresses, ProbeAddresses>();
        return builder.Build();
    }

    [Fact]
    public async Task An_organizations_member_reaches_every_project_under_it_with_what_either_role_grants()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var adaRocket = await dispatcher.SendAsync(new ReadProjectNotes(Rocket), new Person("ada"), Ct);
        var adaComet = await dispatcher.SendAsync(new AddProjectNote(Comet), new Person("ada"), Ct);
        var adaZephyr = await dispatcher.SendAsync(new ReadProjectNotes(Zephyr), new Person("ada"), Ct);
        // Disjoint roles add up: bo develops rocket and bills every acme project, and develops none of the others.
        var boWrites = await dispatcher.SendAsync(new AddProjectNote(Rocket), new Person("bo"), Ct);
        var boBills = await dispatcher.SendAsync(new ReadProjectBilling(Rocket), new Person("bo"), Ct);
        var boBillsComet = await dispatcher.SendAsync(new ReadProjectBilling(Comet), new Person("bo"), Ct);
        var boWritesComet = await dispatcher.SendAsync(new AddProjectNote(Comet), new Person("bo"), Ct);
        // A project's owner reaches its project, and no sibling.
        var cyRocket = await dispatcher.SendAsync(new ReadProjectNotes(Rocket), new Person("cy"), Ct);
        var cyComet = await dispatcher.SendAsync(new ReadProjectNotes(Comet), new Person("cy"), Ct);

        Assert.Equal(new OrgSeen(1, "owner", "owner"), adaRocket.Value);
        Assert.True(adaComet.IsSuccess, adaComet.Error?.Message);
        Assert.Equal(LeveeErrors.NotAMember, adaZephyr.Error?.Code);
        Assert.True(boWrites.IsSuccess, boWrites.Error?.Message);
        Assert.Equal(new OrgSeen(2, "developer", "billing"), boBills.Value);
        Assert.Equal(new OrgSeen(2, "billing", "billing"), boBillsComet.Value);
        Assert.Equal(LeveeErrors.RoleRefused, boWritesComet.Error?.Code);
        Assert.Equal(new OrgSeen(2, "owner", null), cyRocket.Value);
        Assert.Equal(LeveeErrors.NotAMember, cyComet.Error?.Code);
    }

    [Fact]
    public async Task A_read_at_an_organizations_level_is_its_members_and_no_projects_role_reaches_it()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var ada = await dispatcher.SendAsync(new ReadOrgNotes(Acme), new Person("ada"), Ct);
        var bo = await dispatcher.SendAsync(new ListOrgMembers(Acme), new Person("bo"), Ct);
        var projectOwner = await dispatcher.SendAsync(new ReadOrgNotes(Acme), new Person("cy"), Ct);
        var projectOwnerGrants = await dispatcher.SendAsync(new GrantOrgMember(Acme, "cy", "owner"), new Person("cy"), Ct);
        var otherOrg = await dispatcher.SendAsync(new ReadOrgNotes(Globex), new Person("ada"), Ct);
        var biller = await dispatcher.SendAsync(new GrantOrgMember(Acme, "bo", "owner"), new Person("bo"), Ct);
        var anonymous = await dispatcher.SendAsync(new ReadOrgNotes(Acme), new AnonymousPrincipal(), Ct);
        var platform = await dispatcher.SendAsync(new ReadOrgNotes(Acme), new SystemPrincipal("ops"), Ct);
        var projectClient = await dispatcher.SendAsync(new ReadOrgNotes(Acme), new Integration("client", Rocket, new HashSet<string> { "org.read" }), Ct);
        // Held to acme by a credential of its own: it reads at acme by that hold, and changes nothing there.
        var held = await dispatcher.SendAsync(new ReadOrgNotes(Acme), new HeldMember("hal", Acme), Ct);
        var heldElsewhere = await dispatcher.SendAsync(new ReadOrgNotes(Globex), new HeldMember("hal", Acme), Ct);
        var heldWrites = await dispatcher.SendAsync(new GrantOrgMember(Acme, "hal", "owner"), new HeldMember("hal", Acme), Ct);
        // Held to no parent at all (a claim its authentication didn't find): never read as a member instead.
        var heldToNone = await dispatcher.SendAsync(new ReadOrgNotes(Acme), new HeldMember("ada", null!), Ct);

        // The organization's own rows, and no project's.
        Assert.Equal(new OrgSeen(2, "owner", null), ada.Value);
        Assert.Equal(["ada:owner", "bo:billing"], bo.Value);
        Assert.Equal([LeveeErrors.NotAMember, LeveeErrors.NotAMember, LeveeErrors.NotAMember],
            new[] { projectOwner.Error, projectOwnerGrants.Error, otherOrg.Error }.Select(e => e?.Code));
        Assert.Equal(LeveeErrors.RoleRefused, biller.Error?.Code);
        Assert.Equal(ErrorKind.Unauthenticated, anonymous.Error?.Kind);
        Assert.Equal(LeveeErrors.NotAMember, platform.Error?.Code);
        Assert.Equal(LeveeErrors.ParentElsewhere, projectClient.Error?.Code);
        Assert.Equal(2L, held.Value.Notes);
        Assert.Equal([LeveeErrors.ParentElsewhere, LeveeErrors.ParentElsewhere, LeveeErrors.ParentElsewhere],
            new[] { heldElsewhere.Error, heldWrites.Error, heldToNone.Error }.Select(e => e?.Code));
        Assert.Equal("ada:owner,bo:billing", await OrgMembersAsync(db, Acme));
    }

    [Fact]
    public async Task An_organizations_members_change_at_its_level_never_leaving_it_without_an_owner()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var granted = await dispatcher.SendAsync(new GrantOrgMember(Acme, "eve", "reader"), new Person("ada"), Ct);
        var eveReads = await dispatcher.SendAsync(new ReadProjectNotes(Comet), new Person("eve"), Ct);
        var leaving = await dispatcher.SendAsync(new RevokeOrgMember(Acme, "ada"), new Person("ada"), Ct);
        var demoted = await dispatcher.SendAsync(new GrantOrgMember(Acme, "ada", "reader"), new Person("ada"), Ct);
        var revoked = await dispatcher.SendAsync(new RevokeOrgMember(Acme, "eve"), new Person("ada"), Ct);
        var eveGone = await dispatcher.SendAsync(new ReadProjectNotes(Comet), new Person("eve"), Ct);
        var undeclared = await dispatcher.SendAsync(new GrantOrgMember(Acme, "eve", "admiral"), new Person("ada"), Ct);

        Assert.True(granted.IsSuccess, granted.Error?.Message);
        Assert.Equal(new OrgSeen(1, "reader", "reader"), eveReads.Value);
        Assert.Equal([LeveeErrors.LastOwner, LeveeErrors.LastOwner], new[] { leaving.Error, demoted.Error }.Select(e => e?.Code));
        Assert.True(revoked.Value);
        Assert.Equal(LeveeErrors.NotAMember, eveGone.Error?.Code);
        Assert.Equal(LeveeErrors.Internal, undeclared.Error?.Code);
        Assert.Equal("ada:owner,bo:billing", await OrgMembersAsync(db, Acme));
        // The audit names the organization whose membership changed, from the pin, whatever the input says.
        Assert.Equal(2L, await OwnerScalarAsync(db, $"select count(*) from levee_audit where operation in ('org_probe.org_grant', 'org_probe.org_revoke') and parent = '{Acme}' and scope is null"));
    }

    [Fact]
    public async Task A_member_lists_its_organizations_apart_from_a_partition_of_the_same_key()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"insert into levee_membership (partition, subject, declared_roles) values ('{Acme}', 'ada', array['reader'])");
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var mine = await dispatcher.SendAsync(new MyPlaces(), new Person("ada"), Ct);

        Assert.Equal(["Partition:acme:reader", "Parent:acme:owner"], mine.Value);
    }

    [Fact]
    public async Task An_invitation_to_an_organization_is_accepted_at_its_level_and_joins_nothing_more()
    {
        var db = await DatabaseAsync();
        ProbeAddresses.Confirmed["fay"] = ["fay@example.test"];
        ProbeAddresses.Confirmed["gus"] = ["gus@example.test"];
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var invited = await dispatcher.SendAsync(new InviteToOrg(Acme, "fay@example.test", "reader"), new Person("ada"), Ct);
        await dispatcher.SendAsync(new InviteToOrg(Acme, "gus@example.test", "reader"), new Person("ada"), Ct);
        var pending = await dispatcher.SendAsync(new MyPlaces(), new Person("fay"), Ct);
        var listed = await dispatcher.SendAsync(new ListOrgMembers(Acme), new Person("ada"), Ct);
        var joined = await dispatcher.SendAsync(new JoinOrg(Acme), new Person("fay"), Ct);
        var again = await dispatcher.SendAsync(new JoinOrg(Acme), new Person("fay"), Ct);
        var reaches = await dispatcher.SendAsync(new ReadProjectNotes(Rocket), new Person("fay"), Ct);
        var uninvited = await dispatcher.SendAsync(new JoinOrg(Globex), new Person("fay"), Ct);
        // The accepting write joins, and nothing more: a handler granting more fails it, and nothing of it stays.
        var promoting = await dispatcher.SendAsync(new JoinOrg(Acme, Promote: true), new Person("gus"), Ct);

        Assert.True(invited.IsSuccess, invited.Error?.Message);
        Assert.Equal(["invited Parent:acme:reader"], pending.Value);
        Assert.Equal(["ada:owner", "bo:billing", "invited:reader:Pending", "invited:reader:Pending"], listed.Value);
        Assert.Equal(new OrgSeen(2, "reader", null), joined.Value);
        Assert.Equal(new OrgSeen(2, "reader", null), again.Value);
        Assert.Equal(new OrgSeen(1, "reader", "reader"), reaches.Value);
        Assert.Equal(LeveeErrors.Uninvited, uninvited.Error?.Code);
        Assert.Equal(LeveeErrors.Internal, promoting.Error?.Code);
        Assert.Equal("ada:owner,bo:billing,fay:reader", await OrgMembersAsync(db, Acme));
    }

    [Fact]
    public async Task A_write_at_an_organizations_level_changes_its_membership_and_nothing_else()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var signal = await dispatcher.SendAsync(new SignalFromOrg(Acme), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.Internal, signal.Error?.Code);
    }

    [Fact]
    public async Task A_write_at_an_organizations_level_sends_nothing_from_its_handler()
    {
        var db = await DatabaseAsync();
        using var logs = new Logs();
        using var host = Build(db, logs);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var sent = await dispatcher.SendAsync(new SendFromOrgWrite(Acme, Rocket), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.Internal, sent.Value);
        Assert.Contains(logs.Entries, e => e.Exception?.Message == MembershipChecks.AtParentWrite.Format("org_probe.org_sends", "sends org_probe.project_notes",
            "send it from the caller once this write has committed, or from a partition's write"));
    }

    [Fact]
    public async Task A_write_at_an_organizations_level_is_never_sent_from_inside_another_operation()
    {
        var db = await DatabaseAsync();
        using var logs = new Logs();
        using var host = Build(db, logs);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var sent = await dispatcher.SendAsync(new SendOrgWriteFromProject(Rocket, Acme), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.Internal, sent.Value);
        Assert.Contains(logs.Entries, e => e.Exception?.Message == MembershipChecks.ParentWriteSent.Format("org_probe.project_sends_org_write", "org_probe.org_grant"));
        Assert.Equal("ada:owner,bo:billing", await OrgMembersAsync(db, Acme));
    }

    [Fact]
    public async Task An_organizations_first_owner_commits_with_the_platforms_write_that_makes_it()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, "select set_config('levee.platform', 'on', true); insert into projects values ('lab', 'initech')");
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var made = await dispatcher.SendAsync(new CreateOrg("initech", "hal"), new SystemPrincipal("signup"), Ct);
        var again = await dispatcher.SendAsync(new CreateOrg("initech", "ivy"), new SystemPrincipal("signup"), Ct);
        var halReads = await dispatcher.SendAsync(new ReadProjectNotes("lab"), new Person("hal"), Ct);
        // A project under an organization is the organization's: no outsider founds it, members or not.
        var founded = await dispatcher.SendAsync(new FoundProject(Comet), new Person("zed"), Ct);

        Assert.True(made.IsSuccess, made.Error?.Message);
        Assert.Equal(LeveeErrors.Taken, again.Error?.Code);
        Assert.Equal(new OrgSeen(0, "owner", "owner"), halReads.Value);
        Assert.Equal(LeveeErrors.Taken, founded.Error?.Code);
        Assert.Equal("hal:owner", await OrgMembersAsync(db, "initech"));
    }

    /// <summary>A transaction as the runtime role, its settings set as the unit of work sets them for a member.</summary>
    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> AsMemberAsync(string app, string subject, string scope, bool readOnly)
    {
        var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        if (readOnly)
        {
            await using var only = new NpgsqlCommand("set transaction read only", connection, transaction);
            await only.ExecuteNonQueryAsync(Ct);
        }
        await using var set = new NpgsqlCommand("""
            select set_config('levee.scope', $1, true), set_config('levee.platform', 'off', true), set_config('levee.subject', $2, true),
              set_config('levee.membered', 'on', true), set_config('levee.member', '', true)
            """, connection, transaction);
        set.Parameters.Add(new NpgsqlParameter { Value = scope });
        set.Parameters.Add(new NpgsqlParameter { Value = subject });
        await set.ExecuteNonQueryAsync(Ct);
        return (connection, transaction);
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        return await command.ExecuteScalarAsync(Ct);
    }

    [Fact]
    public async Task The_database_reads_an_organization_to_a_member_only_through_its_membership_there()
    {
        var db = await DatabaseAsync();

        var (pinned, pinnedTx) = await AsMemberAsync(db.App, "ada", "", readOnly: true);
        await using (pinned)
        {
            Assert.Equal(new[] { "owner" }, await ScalarAsync(pinned, pinnedTx, $"select o_roles from public.levee_parent_membership_pin('{Acme}')"));
            Assert.Equal(2L, await ScalarAsync(pinned, pinnedTx, "select count(*) from org_notes"));
            Assert.Equal(0L, await ScalarAsync(pinned, pinnedTx, "select count(*) from project_notes"));
        }
        // The level's own pin, which a caller held to a parent uses, reads nothing for a member it didn't pin.
        var (levelOnly, levelTx) = await AsMemberAsync(db.App, "cy", "", readOnly: true);
        await using (levelOnly)
        {
            Assert.Equal(true, await ScalarAsync(levelOnly, levelTx, $"select public.levee_scope_parent_pin_level('{Acme}')"));
            Assert.Equal(0L, await ScalarAsync(levelOnly, levelTx, "select count(*) from org_notes"));
            Assert.Equal(DBNull.Value, await ScalarAsync(levelOnly, levelTx, $"select o_roles from public.levee_parent_membership_pin('{Acme}')"));
            Assert.Equal(0L, await ScalarAsync(levelOnly, levelTx, "select count(*) from org_notes"));
        }
        // A member pinned to a project reads its organization's rows as the project's, and changes none of its members.
        var (inProject, projectTx) = await AsMemberAsync(db.App, "cy", Rocket, readOnly: false);
        await using (inProject)
        {
            await ScalarAsync(inProject, projectTx, "select count(*) from public.levee_membership_pin_inherited()");
            Assert.Equal(2L, await ScalarAsync(inProject, projectTx, "select count(*) from org_notes"));
            var refused = await Assert.ThrowsAsync<PostgresException>(() => ScalarAsync(inProject, projectTx, "select public.levee_parent_membership_grant('cy', array['owner'], array[]::uuid[], 'owner')"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
    }

    [Fact]
    public async Task A_revoke_at_the_organization_waits_for_a_project_write_its_role_admitted()
    {
        var db = await DatabaseAsync();
        var (project, projectTx) = await AsMemberAsync(db.App, "bo", Comet, readOnly: false);
        await using (project)
        {
            await ScalarAsync(project, projectTx, "select count(*) from public.levee_membership_pin_inherited()");
            var (org, orgTx) = await AsMemberAsync(db.App, "ada", "", readOnly: false);
            await using (org)
            {
                Assert.Equal(new[] { "owner" }, await ScalarAsync(org, orgTx, $"select o_roles from public.levee_parent_membership_pin('{Acme}')"));
                var revoke = ScalarAsync(org, orgTx, "select public.levee_parent_membership_revoke('bo', 'owner')");
                await Task.Delay(200, Ct);
                Assert.False(revoke.IsCompleted);
                await projectTx.CommitAsync(Ct);
                Assert.Equal(true, await revoke);
                await orgTx.CommitAsync(Ct);
            }
        }
        Assert.Equal("ada:owner", await OrgMembersAsync(db, Acme));
    }

    [Fact]
    public async Task A_client_registered_in_a_project_is_bounded_by_what_its_issuer_holds_there_an_organizations_role_included()
    {
        var db = await DatabaseAsync();
        await OwnerScalarAsync(db, LeveeSchema.CredentialLeads(Sample.Adapters.SampleCredentials.Leads));
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        // Bo bills every acme project by the organization's role alone: comet grants bo nothing of its own.
        var billing = await dispatcher.SendAsync(new RegisterProjectClient(Guid.CreateVersion7(), Comet, ["project.billing"]), new Person("bo"), Ct);
        var writing = await dispatcher.SendAsync(new RegisterProjectClient(Guid.CreateVersion7(), Comet, ["project.write"]), new Person("bo"), Ct);
        var elsewhere = await dispatcher.SendAsync(new RegisterProjectClient(Guid.CreateVersion7(), Zephyr, ["project.billing"]), new Person("bo"), Ct);

        Assert.True(billing.IsSuccess, billing.Error?.Message);
        Assert.Equal(Comet, await OwnerScalarAsync(db, $"select scope_key from levee_registered_client where id = '{billing.Value}'"));
        Assert.Equal(LeveeErrors.AccessBeyondIssuer, writing.Error?.Code);
        Assert.Equal(LeveeErrors.NotAMember, elsewhere.Error?.Code);
    }
}
