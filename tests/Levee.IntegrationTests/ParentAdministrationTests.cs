using Levee.EntityFrameworkCore;
using Levee.Generated;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// The platform administers an organization's membership, naming it: its staff, a back-office client and the system list, grant,
/// revoke and invite from a platform operation, a member never; and a Tool imports an organization's members. As the runtime
/// role, never the owner. Each test in a database of its own, since a schema has one hierarchy.
/// </summary>
public sealed partial class ParentAdministrationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Acme = "acme";
    private const string Globex = "globex";
    private const string Initech = "initech";
    private const string Rocket = "rocket";

    private sealed record Database(string Owner, string App);

    /// <summary>Acme over Rocket, Globex and Initech with no project yet. Ada owns acme and bo reads it; Globex and Initech have no member.</summary>
    private async Task<Database> DatabaseAsync(string keyType = "text", bool mapped = true)
    {
        var name = $"parent_admin_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            create table projects (id text primary key, organization_id {keyType} not null);
            {LeveeSchema.ParentIsolation("projects", "organization_id")}
            {(mapped ? LeveeSchema.ScopeParents("projects", "id", "organization_id") : "")}
            create table org_notes (id uuid primary key, organization_id {keyType} not null, text text not null);
            create table org_rows (organization_id {keyType} primary key, owner text not null);
            {LeveeSchema.ParentIsolation("org_rows", "organization_id")}
            {LeveeSchema.ParentIsolation("org_notes", "organization_id")}
            create table project_notes (id uuid primary key, project text not null, text text not null);
            {LeveeSchema.PartitionIsolation("project_notes", "project")}
            {LeveeSchema.Grants("app")}
            """);
        if (keyType == "text" && mapped)
        {
            await OwnerAsync(owner, $"""
                select set_config('levee.platform', 'on', true);
                insert into projects values ('{Rocket}', '{Acme}');
                insert into levee_parent_membership (parent, subject, role) values ('{Acme}', 'ada', 'owner'), ('{Acme}', 'bo', 'reader');
                """);
        }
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
        (string)(await OwnerScalarAsync(db, $"select coalesce(string_agg(subject || ':' || role, ',' order by subject), '') from levee_parent_membership where parent = '{parent}'"))!;

    private static Logs Logged { get; } = new();

    private static IHost Build(Database db, bool invitations = true, Action<IServiceCollection>? services = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.AddProvider(Logged);
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Membership(m => m
            .Role("owner", "org.read", "org.admin", "project.read", "project.write", "member.read")
            .Role("reader", "org.read", "project.read")));
        builder.Services.AddDbContext<OrgDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<OrgDb>();
        builder.Services.AddSingleton<IAccessPolicy, OrgAdminAccess>();
        builder.Services.AddScoped<IVerifiedAddresses, ProbeAddresses>();
        services?.Invoke(builder.Services);
        if (!invitations)
        {
            var composed = builder.Services.Single(d => d.ServiceType == typeof(ComposedModules));
            builder.Services.Remove(composed);
            builder.Services.AddSingleton(new ComposedModules(((ComposedModules)composed.ImplementationInstance!).All.Where(m => m is not Levee.Invitations.InvitationsModule)));
        }
        return builder.Build();
    }

    [Fact]
    public async Task The_platforms_staff_lists_grants_and_revokes_an_organizations_members_by_naming_it()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new OrgStaff("sam");

        var listed = await dispatcher.SendAsync(new PlatformOrgMembers(Acme), staff, Ct);
        var granted = await dispatcher.SendAsync(new PlatformGrant(Acme, "cy", "owner"), staff, Ct);
        var demoted = await dispatcher.SendAsync(new PlatformGrant(Acme, "ada", "reader"), staff, Ct);
        var revoked = await dispatcher.SendAsync(new PlatformRevoke(Acme, "bo"), staff, Ct);
        var none = await dispatcher.SendAsync(new PlatformRevoke(Acme, "zed"), staff, Ct);
        // The organization's role reaches its project, as a member's own grant would.
        var reaches = await dispatcher.SendAsync(new ReadProjectNotes(Rocket), new Person("cy"), Ct);

        Assert.Equal(["ada:owner", "bo:reader"], listed.Value);
        Assert.True(granted.IsSuccess, granted.Error?.Message);
        Assert.True(demoted.IsSuccess, demoted.Error?.Message);
        Assert.True(revoked.Value);
        Assert.False(none.Value);
        Assert.Equal(new OrgSeen(0, "owner", "owner"), reaches.Value);
        Assert.Equal("ada:reader,cy:owner", await OrgMembersAsync(db, Acme));
    }

    [Fact]
    public async Task The_platform_never_leaves_an_organization_with_members_and_no_owner()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var system = new SystemPrincipal("ops");

        var demoted = await dispatcher.SendAsync(new PlatformGrant(Acme, "ada", "reader"), system, Ct);
        var revoked = await dispatcher.SendAsync(new PlatformRevoke(Acme, "ada"), system, Ct);
        var readerFirst = await dispatcher.SendAsync(new PlatformGrant(Globex, "dee", "reader"), system, Ct);
        var ownerFirst = await dispatcher.SendAsync(new PlatformGrant(Globex, "dee", "owner"), system, Ct);

        Assert.Equal(LeveeErrors.LastOwner, demoted.Error?.Code);
        Assert.Equal(LeveeErrors.LastOwner, revoked.Error?.Code);
        Assert.Equal(LeveeErrors.LastOwner, readerFirst.Error?.Code);
        // One message for both: a grant to an organization with no owner removes no one, so it says so, and what to do.
        Assert.Equal(demoted.Error?.Message, readerFirst.Error?.Message);
        Assert.Contains("or grants a lesser one where no one holds it yet. Fix: grant someone the top role first", readerFirst.Error?.Message, StringComparison.Ordinal);
        Assert.True(ownerFirst.IsSuccess, ownerFirst.Error?.Message);
        Assert.Equal("ada:owner,bo:reader", await OrgMembersAsync(db, Acme));
        Assert.Equal("dee:owner", await OrgMembersAsync(db, Globex));
    }

    [Fact]
    public async Task An_organization_with_no_member_is_invited_its_first_owner_by_address_who_accepts_at_its_level()
    {
        var db = await DatabaseAsync();
        ProbeAddresses.Confirmed["gia"] = ["gia@example.test"];
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new OrgStaff("sam");

        var invited = await dispatcher.SendAsync(new PlatformInvite(Globex, "Gia@Example.test", "owner"), staff, Ct);
        var again = await dispatcher.SendAsync(new PlatformInvite(Globex, "gia@example.test", "owner"), staff, Ct);
        var other = await dispatcher.SendAsync(new PlatformInvite(Globex, "hal@example.test", "reader"), staff, Ct);
        var listed = await dispatcher.SendAsync(new PlatformOrgInvitations(Globex), staff, Ct);
        var pulled = await dispatcher.SendAsync(new PlatformRevokeInvitation(Globex, other.Value), staff, Ct);
        var pulledAgain = await dispatcher.SendAsync(new PlatformRevokeInvitation(Globex, other.Value), staff, Ct);
        var joined = await dispatcher.SendAsync(new JoinOrg(Globex), new Person("gia"), Ct);
        var after = await dispatcher.SendAsync(new PlatformOrgInvitations(Globex), staff, Ct);
        var invalid = await dispatcher.SendAsync(new PlatformInvite(Globex, "not an address", "owner"), staff, Ct);

        Assert.True(invited.IsSuccess, invited.Error?.Message);
        Assert.Equal(invited.Value, again.Value);
        Assert.Equal(["hal@example.test:reader:Pending:sam", "gia@example.test:owner:Pending:sam"], listed.Value);
        Assert.True(pulled.Value);
        Assert.False(pulledAgain.Value);
        Assert.Equal(new OrgSeen(0, "owner", null), joined.Value);
        Assert.Equal(["hal@example.test:reader:Revoked:sam", "gia@example.test:owner:Accepted:sam"], after.Value);
        Assert.Equal(LeveeErrors.InvalidInput, invalid.Error?.Code);
        Assert.Equal("gia:owner", await OrgMembersAsync(db, Globex));
    }

    [Fact]
    public async Task A_credential_names_no_role_beyond_its_own_access_granted_invited_or_founded()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        // Its access reaches the platform's administration and what a reader holds, not an owner's.
        var limited = new BackOffice("crm", new HashSet<string>(["org.platform", "org.read", "project.read"], StringComparer.Ordinal));

        var grantOwner = await dispatcher.SendAsync(new PlatformGrant(Acme, "cy", "owner"), limited, Ct);
        var inviteOwner = await dispatcher.SendAsync(new PlatformInvite(Acme, "cy@example.test", "owner"), limited, Ct);
        var grantReader = await dispatcher.SendAsync(new PlatformGrant(Acme, "cy", "reader"), limited, Ct);
        var inviteReader = await dispatcher.SendAsync(new PlatformInvite(Acme, "dee@example.test", "reader"), limited, Ct);
        var staffOwner = await dispatcher.SendAsync(new PlatformGrant(Acme, "eve", "owner"), new OrgStaff("sam"), Ct);
        // Founding makes its subject the top role: held to the same ceiling, and refused with nothing written.
        var foundBeyond = await dispatcher.SendAsync(new PlatformFound(Globex, "fay"), limited, Ct);
        var owning = new BackOffice("crm", new HashSet<string>(["org.platform", "org.read", "org.admin", "project.read", "project.write", "member.read"], StringComparer.Ordinal));
        var foundHeld = await dispatcher.SendAsync(new PlatformFound(Initech, "gus"), owning, Ct);
        var foundByStaff = await dispatcher.SendAsync(new PlatformFound(Globex, "hal"), new OrgStaff("sam"), Ct);

        Assert.Equal(LeveeErrors.AccessBeyondIssuer, grantOwner.Error?.Code);
        Assert.Equal(LeveeErrors.AccessBeyondIssuer, inviteOwner.Error?.Code);
        Assert.Equal(LeveeErrors.AccessBeyondIssuer, foundBeyond.Error?.Code);
        Assert.True(foundHeld.IsSuccess, foundHeld.Error?.Message);
        Assert.True(foundByStaff.IsSuccess, foundByStaff.Error?.Message);
        Assert.Equal("gus:owner", await OrgMembersAsync(db, Initech));
        Assert.Equal("hal:owner", await OrgMembersAsync(db, Globex));
        Assert.True(grantReader.IsSuccess, grantReader.Error?.Message);
        Assert.True(inviteReader.IsSuccess, inviteReader.Error?.Message);
        Assert.True(staffOwner.IsSuccess, staffOwner.Error?.Message);
        Assert.Equal("ada:owner,bo:reader,cy:reader,eve:owner", await OrgMembersAsync(db, Acme));
    }

    [Fact]
    public async Task Naming_or_founding_a_parent_is_the_platforms_declared_write_alone_never_a_members_a_reads_a_vendor_effects_or_one_sent_from_another()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var member = await dispatcher.SendAsync(new MemberNamesParent(Acme, Globex), new Person("ada"), Ct);
        var inRead = await dispatcher.SendAsync(new PlatformGrantInRead(Acme, "cy", "owner"), new OrgStaff("sam"), Ct);
        var inviteOutside = await dispatcher.SendAsync(new PlatformInviteOutside(Globex, "cy@example.test"), new OrgStaff("sam"), Ct);
        var foundOutside = await dispatcher.SendAsync(new PlatformFoundOutside(Initech, "cy"), new OrgStaff("sam"), Ct);
        // A member's reach is their partitions: the platform's operation is never theirs, whatever the policy grants.
        var asMember = await dispatcher.SendAsync(new PlatformGrant(Acme, "cy", "owner"), new Person("ada"), Ct);
        var nested = await dispatcher.SendAsync(new PlatformNested(Globex, Initech, Found: false), new OrgStaff("sam"), Ct);
        var nestedFound = await dispatcher.SendAsync(new PlatformNested(Globex, Initech, Found: true), new OrgStaff("sam"), Ct);
        // Ada's membership row, regranted as it was, is held until the platform's write commits: her write in a project under it would wait on it.
        var nestedWrite = await dispatcher.SendAsync(new PlatformGrantThenWrite(Acme, Rocket, "ada"), new OrgStaff("sam"), Ct);

        Assert.Equal(LeveeErrors.Internal, member.Error?.Code);
        Assert.Equal(LeveeErrors.Internal, inRead.Error?.Code);
        Assert.Equal(MembershipChecks.ParentNamedOutsidePlatform.Format("org_admin.invite_outside", nameof(IInvitations), "invite to", Globex, " that writes",
            "name the parent from a platform write, [Operation(..., Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]; "
            + "a member changes their own organization's at its level, without naming it (Level = ScopeLevel.Parent)"), inviteOutside.Value);
        Assert.Equal(MembershipChecks.FoundParentOutsidePlatform.Format("org_admin.found_outside", Initech, "cy"), foundOutside.Value);
        Assert.Equal(LeveeErrors.NotAMember, asMember.Error?.Code);
        Assert.Equal(LeveeErrors.Internal, nested.Error?.Code);
        Assert.Equal(LeveeErrors.Internal, nestedFound.Error?.Code);
        Assert.Equal(LeveeErrors.Internal, nestedWrite.Error?.Code);
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from project_notes"));
        Assert.Equal("ada:owner,bo:reader", await OrgMembersAsync(db, Acme));
        Assert.Equal("", await OrgMembersAsync(db, Globex));
        Assert.Equal("", await OrgMembersAsync(db, Initech));
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from levee_parent_invitation"));
    }

    [Fact]
    public async Task A_system_read_reaches_an_organizations_members_and_invitations_through_the_platforms_read_it_sends()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        await dispatcher.SendAsync(new PlatformInvite(Acme, "cy@example.test", "reader"), new OrgStaff("sam"), Ct);

        var decided = await dispatcher.SendAsync(new DecideFromOrg(Acme), new SystemPrincipal("levee.identity"), Ct);

        Assert.Equal(["ada:owner", "bo:reader", "cy@example.test:reader:Pending:sam"], decided.Value);
    }

    [Fact]
    public async Task A_kept_read_reaching_the_platforms_invitations_through_another_is_never_kept_past_an_expiry()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        await dispatcher.SendAsync(new PlatformInvite(Acme, "cy@example.test", "reader"), new OrgStaff("sam"), Ct);

        var before = await dispatcher.SendAsync(new KeptOrgInvitations(Rocket, Acme), new Person("ada"), Ct);
        // The owner's write isn't an operation's, so no generation moves: only an answer never kept sees the expiry.
        await OwnerAsync(db.Owner, "update levee_parent_invitation set expires_at = now() - interval '1 minute'");
        var after = await dispatcher.SendAsync(new KeptOrgInvitations(Rocket, Acme), new Person("ada"), Ct);

        Assert.Equal(["cy@example.test:reader:Pending:sam"], before.Value);
        Assert.Equal(["cy@example.test:reader:Expired:sam"], after.Value);
    }

    [Fact]
    public async Task An_organization_is_named_by_its_key_as_its_column_spells_it()
    {
        var db = await DatabaseAsync("integer");
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new OrgStaff("sam");

        var granted = await dispatcher.SendAsync(new PlatformGrant("07", "ada", "owner"), staff, Ct);
        var listed = await dispatcher.SendAsync(new PlatformOrgMembers("7"), staff, Ct);
        var notAKey = await dispatcher.SendAsync(new PlatformOrgMembers("acme"), staff, Ct);

        Assert.True(granted.IsSuccess, granted.Error?.Message);
        Assert.Equal(["ada:owner"], listed.Value);
        Assert.False(notAKey.IsSuccess);
        Assert.Equal("ada:owner", await OrgMembersAsync(db, "7"));
    }

    [Fact]
    public async Task The_platforms_change_and_a_members_take_the_organizations_turn_so_one_owner_is_left()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"insert into levee_parent_membership (parent, subject, role) values ('{Acme}', 'zed', 'owner')");
        await using var platform = new NpgsqlConnection(db.App);
        await platform.OpenAsync(Ct);
        await using var demoting = await platform.BeginTransactionAsync(Ct);
        await AppAsync(platform, demoting, "select set_config('levee.platform', 'on', true), set_config('levee.subject', 'sam', true)");
        await AppAsync(platform, demoting, $"select levee_parent_membership_admin_grant('{Acme}', 'ada', 'reader', 'owner')");

        await using var member = new NpgsqlConnection(db.App);
        await member.OpenAsync(Ct);
        await using var revoking = await member.BeginTransactionAsync(Ct);
        await AppAsync(member, revoking, "select set_config('levee.membered', 'on', true), set_config('levee.subject', 'zed', true)");
        var waiting = Task.Run(async () =>
        {
            await AppAsync(member, revoking, $"select levee_parent_membership_pin('{Acme}')");
            await AppAsync(member, revoking, "select levee_parent_membership_revoke('zed', 'owner')");
        }, Ct);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while ((long)(await OwnerScalarAsync(db, "select count(*) from pg_stat_activity where wait_event_type = 'Lock' and query like '%levee_parent_membership_pin%'"))! == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The member's pin never waited on the platform's turn.");
            await Task.Delay(50, Ct);
        }
        await demoting.CommitAsync(Ct);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => waiting);

        Assert.Equal("LV001", refused.SqlState);
        Assert.Equal("ada:reader,bo:reader,zed:owner", await OrgMembersAsync(db, Acme));
    }

    [Fact]
    public async Task The_runtime_role_reaches_a_named_parent_only_in_the_platforms_transaction_and_its_shared_bodies_not_at_all()
    {
        var db = await DatabaseAsync();
        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);

        async Task<string?> RefusedAsync(string settings, string sql, bool readOnly = false)
        {
            await using var tx = await connection.BeginTransactionAsync(Ct);
            if (readOnly)
            {
                await AppAsync(connection, tx, "set transaction read only");
            }
            try
            {
                await AppAsync(connection, tx, settings);
                await AppAsync(connection, tx, sql);
                return null;
            }
            catch (PostgresException e)
            {
                return e.SqlState;
            }
        }

        const string Platform = "select set_config('levee.platform', 'on', true), set_config('levee.subject', 'sam', true)";
        const string Member = "select set_config('levee.membered', 'on', true), set_config('levee.subject', 'ada', true)";

        Assert.Equal("42501", await RefusedAsync(Member, $"select * from levee_parent_membership_admin_list('{Acme}')"));
        Assert.Equal("42501", await RefusedAsync("select set_config('levee.scope', 'rocket', true)", $"select levee_parent_membership_admin_grant('{Acme}', 'ada', 'reader', 'owner')"));
        Assert.Equal("25006", await RefusedAsync(Platform, $"select levee_parent_membership_admin_revoke('{Acme}', 'bo', 'owner')", readOnly: true));
        Assert.Equal("42501", await RefusedAsync(Platform, $"select * from levee_parent_members_of('{Acme}')"));
        Assert.Equal("42501", await RefusedAsync(Platform, $"select levee_parent_membership_set('{Acme}', 'cy', 'owner', 'owner')"));
        Assert.Null(await RefusedAsync(Platform, $"select * from levee_parent_invitation_admin_list('{Acme}')", readOnly: true));
    }

    [Fact]
    public async Task A_tool_imports_an_organizations_members_once_never_demoting_and_drops_every_kept_read_as_it_commits()
    {
        var db = await DatabaseAsync("integer");
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        async Task<long> SharedAsync() => (long)(await OwnerScalarAsync(db, "select coalesce(sum(writes), 0)::bigint from levee_read_generation where partition = ''"))!;

        bool owner, reader, rerun;
        await using (var tx = await connection.BeginTransactionAsync(Ct))
        {
            reader = await LeveeOwner.GrantParentMembershipAsync(tx, "07", "bo", "reader", Ct);
            owner = await LeveeOwner.GrantParentMembershipAsync(tx, "7", "ada", "owner", Ct);
            await tx.CommitAsync(Ct);
        }
        var moved = await SharedAsync();
        await using (var tx = await connection.BeginTransactionAsync(Ct))
        {
            rerun = await LeveeOwner.GrantParentMembershipAsync(tx, "7", "ada", "reader", Ct);
            await tx.CommitAsync(Ct);
        }
        var unmoved = await SharedAsync();
        await using (var tx = await connection.BeginTransactionAsync(Ct))
        {
            await LeveeOwner.GrantParentMembershipAsync(tx, "8", "cy", "owner", Ct);
            await tx.RollbackAsync(Ct);
        }

        Assert.True(reader);
        Assert.True(owner);
        Assert.False(rerun);
        Assert.True(moved > 0);
        Assert.Equal(moved, unmoved);
        Assert.Equal(moved, await SharedAsync());
        Assert.Equal("ada:owner,bo:reader", await OrgMembersAsync(db, "7"));
        Assert.Equal("", await OrgMembersAsync(db, "8"));
    }

    [Fact]
    public async Task A_host_whose_schema_cant_name_a_parent_says_so_on_the_call_and_answers_again_once_granted()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new OrgStaff("sam");

        var granted = await dispatcher.SendAsync(new PlatformOrgMembers(Acme), staff, Ct);
        // As an earlier release's grants, rerun, leave it.
        await OwnerAsync(db.Owner, $"revoke execute on function {LeveeSchema.ParentAdminFunctions("public")[1]} from app");
        var ungranted = await dispatcher.SendAsync(new PlatformOrgMembers(Acme), staff, Ct);
        await OwnerAsync(db.Owner, LeveeSchema.Grants("app"));
        var regranted = await dispatcher.SendAsync(new PlatformOrgMembers(Acme), staff, Ct);
        // As a schema from before, with one of the calls not there at all.
        await OwnerAsync(db.Owner, $"drop function {LeveeSchema.ParentAdminFunctions("public")[^1]}");
        var missing = await dispatcher.SendAsync(new PlatformOrgMembers(Acme), staff, Ct);

        Assert.True(granted.IsSuccess, granted.Error?.Message);
        Assert.Equal(LeveeErrors.Internal, ungranted.Error?.Code);
        Assert.True(regranted.IsSuccess, regranted.Error?.Message);
        Assert.Equal(LeveeErrors.Internal, missing.Error?.Code);
    }

    /// <summary>
    /// A named parent's invitations are Levee.Invitations' calls: taken back from the app's role under a running Host (an earlier
    /// release's grants rerun), they're refused with the module's fix while the parent's membership is still administered, and
    /// answer again once the grants run.
    /// </summary>
    [Fact]
    public async Task A_named_parents_invitations_ungranted_are_refused_with_the_modules_fix_and_its_membership_still_answers()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new OrgStaff("sam");

        var granted = await dispatcher.SendAsync(new PlatformOrgInvitations(Acme), staff, Ct);
        await OwnerAsync(db.Owner, $"revoke execute on function {Levee.Invitations.InvitationsSchema.NamedParent("public")[^1]} from app");
        var ungranted = await dispatcher.SendAsync(new PlatformOrgInvitations(Acme), staff, Ct);
        var members = await dispatcher.SendAsync(new PlatformOrgMembers(Acme), staff, Ct);
        await OwnerAsync(db.Owner, LeveeSchema.Grants("app"));
        var regranted = await dispatcher.SendAsync(new PlatformOrgInvitations(Acme), staff, Ct);

        Assert.True(granted.IsSuccess, granted.Error?.Message);
        Assert.Equal(LeveeErrors.Internal, ungranted.Error?.Code);
        Assert.Contains(Logged.Entries, e => e.Exception?.Message is { } m && m.Contains($"the parent {Acme}, and public's Levee schema doesn't hold Levee's invitations", StringComparison.Ordinal)
            && m.Contains("run LeveeSchema.Modules(LeveeComposition.Modules), then the runtime role's grants", StringComparison.Ordinal));
        Assert.True(members.IsSuccess, members.Error?.Message);
        Assert.True(regranted.IsSuccess, regranted.Error?.Message);
    }

    private static async Task AppAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>
    /// The membership directory: every parent with a member, a partition under it, or a pending invitation, once each, by key a
    /// page at a time; an expired or ended invitation, and an organization only the app's table holds, list none.
    /// </summary>
    [Fact]
    public async Task The_platform_lists_every_parent_with_a_member_a_partition_or_a_pending_invitation_a_page_at_a_time()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new OrgStaff("sam");
        await dispatcher.SendAsync(new PlatformInvite(Acme, "cy@example.test", "reader"), staff, Ct);
        await dispatcher.SendAsync(new PlatformInvite(Globex, "gia@example.test", "owner"), staff, Ct);
        await OwnerAsync(db.Owner, $"""
            select set_config('levee.platform', 'on', true);
            insert into projects values ('zephyr', 'umbrella');
            insert into levee_parent_invitation (id, parent, address, canonical, role, invited_by, expires_at)
              values (gen_random_uuid(), '{Initech}', 'x@example.test', 'x@example.test', 'owner', 'sam', now() - interval '1 minute'),
                     (gen_random_uuid(), 'hooli', 'y@example.test', 'y@example.test', 'owner', 'sam', now() + interval '1 day');
            update levee_parent_invitation set state = 'revoked', ended_at = now() where parent = 'hooli';
            """);

        var all = await dispatcher.SendAsync(new PlatformDirectory(null, 100), staff, Ct);
        var first = await dispatcher.SendAsync(new PlatformDirectory(null, 1), staff, Ct);
        var second = await dispatcher.SendAsync(new PlatformDirectory(Acme, 1), staff, Ct);
        var last = await dispatcher.SendAsync(new PlatformDirectory(Globex, 1), staff, Ct);
        var full = await dispatcher.SendAsync(new PlatformDirectory(null, 3), staff, Ct);
        var system = await dispatcher.SendAsync(new PlatformDirectory(null, 100), new SystemPrincipal("ops"), Ct);

        Assert.Equal(["acme:2:ada:1:1", "globex:0::0:1", "umbrella:0::1:0", "next:"], all.Value);
        Assert.Equal(["acme:2:ada:1:1", "next:acme"], first.Value);
        Assert.Equal(["globex:0::0:1", "next:globex"], second.Value);
        Assert.Equal(["umbrella:0::1:0", "next:"], last.Value);
        Assert.Equal(["acme:2:ada:1:1", "globex:0::0:1", "umbrella:0::1:0", "next:"], full.Value);
        Assert.Equal(all.Value, system.Value);
    }

    [Fact]
    public async Task The_directory_is_the_platforms_read_alone_and_without_invitations_composed_lists_none_of_theirs()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        await dispatcher.SendAsync(new PlatformInvite(Globex, "gia@example.test", "owner"), new OrgStaff("sam"), Ct);
        using var bare = Build(db, invitations: false);

        var outside = await dispatcher.SendAsync(new DirectoryOutside(Rocket), new Person("ada"), Ct);
        var uninvited = await bare.Services.GetRequiredService<Dispatcher>().SendAsync(new PlatformDirectory(null, 100), new OrgStaff("sam"), Ct);

        Assert.Equal(MembershipChecks.DirectoryOutsidePlatform.Format("org_admin.directory_outside"), outside.Value);
        Assert.Equal(["acme:2:ada:1:-", "next:"], uninvited.Value);
    }

    /// <summary>The directory's functions taken back from the app's role are refused with the fix, while a parent's members still answer.</summary>
    [Fact]
    public async Task The_directory_ungranted_is_refused_with_its_fix_and_a_parents_members_still_answer()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new OrgStaff("sam");

        await OwnerAsync(db.Owner, $"revoke execute on function {LeveeSchema.InvitationDirectoryFunctions("public")[0]} from app");
        var ungranted = await dispatcher.SendAsync(new PlatformDirectory(null, 10), staff, Ct);
        var members = await dispatcher.SendAsync(new PlatformOrgMembers(Acme), staff, Ct);
        await OwnerAsync(db.Owner, LeveeSchema.Grants("app"));
        var regranted = await dispatcher.SendAsync(new PlatformDirectory(null, 10), staff, Ct);

        Assert.Equal(LeveeErrors.Internal, ungranted.Error?.Code);
        Assert.Contains(Logged.Entries, e => e.Exception?.Message is { } m && m.StartsWith(PostgresChecks.DirectoryNotInstalled.Format("org_admin.directory", "public")[..60], StringComparison.Ordinal));
        Assert.True(members.IsSuccess, members.Error?.Message);
        Assert.True(regranted.IsSuccess, regranted.Error?.Message);
    }

    /// <summary>
    /// An install of the invitations from before the directory (version 2) is refused at start until the owner installs the modules
    /// again; its pending invitations are listed then, rows and all, and a second install changes nothing.
    /// </summary>
    [Fact]
    public async Task Invitations_from_before_the_directory_list_their_parents_once_the_owner_installs_them_again()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new OrgStaff("sam");
        await dispatcher.SendAsync(new PlatformInvite(Globex, "gia@example.test", "owner"), staff, Ct);
        await OwnerAsync(db.Owner, $"""
            drop function {LeveeSchema.InvitationDirectoryFunctions("public")[0]};
            drop function {LeveeSchema.InvitationDirectoryFunctions("public")[1]};
            update levee_module set version = 2 where name = 'invitations';
            """);
        async Task<string> AtStartAsync()
        {
            using var scope = host.Services.CreateScope();
            var problems = await ActivatorUtilities.CreateInstance<PostgresUnitOfWorkFactory<OrgDb>>(scope.ServiceProvider).ProblemsAtStartAsync(Ct);
            return string.Join(" ", problems.Where(p => p.Contains("module invitations", StringComparison.Ordinal)));
        }

        var older = await AtStartAsync();
        var refused = await dispatcher.SendAsync(new PlatformDirectory(null, 10), staff, Ct);
        await OwnerAsync(db.Owner, PostgresFixture.Modules);
        await OwnerAsync(db.Owner, PostgresFixture.Modules);
        await OwnerAsync(db.Owner, LeveeSchema.Grants("app"));
        var started = await AtStartAsync();
        var listed = await dispatcher.SendAsync(new PlatformDirectory(null, 10), staff, Ct);

        Assert.StartsWith($"Levee's module invitations in public's schema is version 2, and the package the app runs is version {Levee.Invitations.InvitationsSchema.Version}", older, StringComparison.Ordinal);
        Assert.Equal(LeveeErrors.Internal, refused.Error?.Code);
        Assert.Empty(started);
        Assert.Equal(["acme:2:ada:1:0", "globex:0::0:1", "next:"], listed.Value);
    }

    /// <summary>With no parent mapped, the directory still lists a parent founded or invited by naming it.</summary>
    [Fact]
    public async Task With_no_parent_mapped_the_directory_lists_a_parent_founded_or_invited_by_naming_it()
    {
        var db = await DatabaseAsync(mapped: false);
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new OrgStaff("sam");

        var empty = await dispatcher.SendAsync(new PlatformDirectory(null, 10), staff, Ct);
        await dispatcher.SendAsync(new PlatformFound("solo", "ada"), staff, Ct);
        await dispatcher.SendAsync(new PlatformInvite("lone", "gia@example.test", "owner"), staff, Ct);
        var listed = await dispatcher.SendAsync(new PlatformDirectory(null, 10), staff, Ct);

        Assert.Equal(["next:"], empty.Value);
        Assert.Equal(["lone:0::0:1", "solo:1:ada:0:0", "next:"], listed.Value);
    }
}
