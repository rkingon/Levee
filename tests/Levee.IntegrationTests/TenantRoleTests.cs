using Levee.EntityFrameworkCore;
using Levee.Generated;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Roles a tenant defines: a name and the access words it grants, kept as data at its home (the organization over a partition,
/// else the partition), held by members by id beside the declared roles, read as each call opens, and never handed out by a
/// caller who doesn't hold its words. As the runtime role, never the owner; each test in a database of its own.
/// </summary>
public sealed partial class TenantRoleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Acme = "acme";
    private const string Rocket = "rocket";
    private const string Solo = "solo";

    private static readonly SystemPrincipal Staff = new("staff");

    private sealed record Database(string Owner, string App);

    /// <summary>
    /// Acme over Rocket; Solo under no one. Ada owns acme; sol owns solo, where mia manages (no leads.assign, no leads.export).
    /// </summary>
    private async Task<Database> DatabaseAsync()
    {
        var name = $"tenant_roles_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            create table projects (id text primary key, organization_id text not null);
            {LeveeSchema.ParentIsolation("projects", "organization_id")}
            {LeveeSchema.ScopeParents("projects", "id", "organization_id")}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into projects values ('{Rocket}', '{Acme}');
            insert into levee_parent_membership (parent, subject, declared_roles) values ('{Acme}', 'ada', array['owner']);
            insert into levee_membership (partition, subject, declared_roles) values ('{Solo}', 'sol', array['owner']), ('{Solo}', 'mia', array['manager']);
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

    /// <summary>A partition made, moved under a parent or taken from under one: the platform's write, the owner's here.</summary>
    private static Task PlaceAsync(Database db, string partition, string? parent) => OwnerAsync(db.Owner, parent is null
        ? $"delete from projects where id = '{partition}'"
        : $"insert into projects values ('{partition}', '{parent}') on conflict (id) do update set organization_id = excluded.organization_id");

    private static string[] Assignable { get; } = ["leads.read", "leads.assign", "leads.export", "member.read"];

    private static IHost Build(Database db, string[]? assignable = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Membership(m => m
            .Role("owner", "member.read", "member.admin", "role.admin", "leads.read", "leads.assign", "leads.export")
            .Role("manager", "member.read", "member.admin", "role.admin", "leads.read")
            .Role("reader", "member.read")
            .Assignable(assignable ?? Assignable)));
        builder.Services.AddDbContext<TenantRoleDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<TenantRoleDb>();
        builder.Services.AddSingleton<IAccessPolicy, TenantRoleAccess>();
        builder.Services.AddScoped<IVerifiedAddresses, ProbeAddresses>();
        return builder.Build();
    }

    private static string Unique(string name) => $"{name}-{Guid.NewGuid():N}";

    [Fact]
    public async Task A_partition_under_no_parent_defines_a_role_and_a_member_granted_it_does_what_it_grants()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (sol, dan) = (new Person("sol"), new Person("dan"));

        var defined = await dispatcher.SendAsync(new DefineRole(Solo, "Dispatcher", ["leads.assign", "leads.read", "leads.read"]), sol, Ct);
        var granted = await dispatcher.SendAsync(new GrantRoles(Solo, "dan", ["reader", defined.Value.ToString()]), sol, Ct);
        var assigns = await dispatcher.SendAsync(new AssignLeads(Solo), dan, Ct);
        var reads = await dispatcher.SendAsync(new ReadLeads($"{Solo}:test"), dan, Ct);
        var exports = await dispatcher.SendAsync(new ExportLeads(Solo), dan, Ct);
        var listed = await dispatcher.SendAsync(new ListRoles(Solo), dan, Ct);
        var members = await dispatcher.SendAsync(new PlaceMembers(Solo), sol, Ct);

        Assert.True(defined.IsSuccess, defined.Error?.Message);
        Assert.True(granted.IsSuccess, granted.Error?.Message);
        Assert.True(assigns.IsSuccess, assigns.Error?.Message);
        // Shown after the declared ones, by id; a member of a partition is one in each of its modes.
        Assert.Equal($"reader,{defined.Value}", reads.Value);
        Assert.Equal((LeveeErrors.RoleRefused, $"None of the caller's roles here (reader, {defined.Value}) grants 'leads.export'."), (exports.Error?.Code, exports.Error?.Message));
        Assert.Equal([new RoleSeen(defined.Value, "Dispatcher", ScopeLevel.Partition, "leads.assign,leads.read")], listed.Value);
        Assert.Contains($"dan:reader,{defined.Value}", members.Value);
        Assert.Equal($"{{{defined.Value}}}", await OwnerScalarAsync(db, $"select tenant_roles::text from levee_membership where partition = '{Solo}' and subject = 'dan'"));
    }

    [Fact]
    public async Task An_edit_holds_from_the_next_call_and_a_role_a_tenant_names_is_named_once_at_its_home()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (sol, dan) = (new Person("sol"), new Person("dan"));
        var role = (await dispatcher.SendAsync(new DefineRole(Solo, "Dispatcher", ["leads.assign", "leads.read"]), sol, Ct)).Value;
        await dispatcher.SendAsync(new GrantRoles(Solo, "dan", [role.ToString()]), sol, Ct);

        var before = await dispatcher.SendAsync(new AssignLeads(Solo), dan, Ct);
        var edited = await dispatcher.SendAsync(new EditRole(Solo, role, "Reader of leads", ["leads.read"]), sol, Ct);
        var after = await dispatcher.SendAsync(new AssignLeads(Solo), dan, Ct);
        var stillReads = await dispatcher.SendAsync(new ReadLeads(Solo), dan, Ct);
        var taken = await dispatcher.SendAsync(new DefineRole(Solo, "Reader of leads", ["leads.read"]), sol, Ct);
        var other = await dispatcher.SendAsync(new DefineRole(Solo, "Exporter", ["leads.export"]), sol, Ct);
        var renamedOnto = await dispatcher.SendAsync(new EditRole(Solo, other.Value, "Reader of leads", ["leads.export"]), sol, Ct);
        var unknown = await dispatcher.SendAsync(new EditRole(Solo, Guid.CreateVersion7(), "Ghost", ["leads.read"]), sol, Ct);

        Assert.True(before.IsSuccess, before.Error?.Message);
        Assert.True(edited.IsSuccess, edited.Error?.Message);
        Assert.Equal(LeveeErrors.RoleRefused, after.Error?.Code);
        Assert.True(stillReads.IsSuccess, stillReads.Error?.Message);
        Assert.Equal(LeveeErrors.RoleTaken, taken.Error?.Code);
        Assert.True(other.IsSuccess, other.Error?.Message);
        Assert.Equal(LeveeErrors.RoleTaken, renamedOnto.Error?.Code);
        Assert.Equal(LeveeErrors.RoleUnknown, unknown.Error?.Code);
    }

    [Fact]
    public async Task A_role_grants_only_words_the_app_lets_a_tenant_hand_out_and_never_levees_own()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var sol = new Person("sol");

        var unassignable = await dispatcher.SendAsync(new DefineRole(Solo, "Admin", ["member.admin"]), sol, Ct);
        var none = await dispatcher.SendAsync(new DefineRole(Solo, "Nothing", []), sol, Ct);
        var blank = await dispatcher.SendAsync(new DefineRole(Solo, " ", ["leads.read"]), sol, Ct);
        var reserved = await dispatcher.SendAsync(new DefineRole(Solo, "Staff", ["levee.directory.read"]), sol, Ct);

        Assert.Equal((LeveeErrors.AccessUnassignable, "'member.admin' isn't an access word the app lets a tenant's role grant: one of leads.assign, leads.export, leads.read, member.read."),
            (unassignable.Error?.Code, unassignable.Error?.Message));
        Assert.Equal(LeveeErrors.AccessUnassignable, none.Error?.Code);
        Assert.Equal(LeveeErrors.InvalidInput, blank.Error?.Code);
        Assert.Equal(LeveeErrors.AccessReserved, reserved.Error?.Code);
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from levee_tenant_role"));
    }

    [Fact]
    public async Task No_caller_defines_edits_deletes_or_assigns_a_role_granting_a_word_it_doesnt_hold()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (sol, mia) = (new Person("sol"), new Person("mia"));
        var dispatching = (await dispatcher.SendAsync(new DefineRole(Solo, "Dispatcher", ["leads.assign", "leads.read"]), sol, Ct)).Value;
        var reading = (await dispatcher.SendAsync(new DefineRole(Solo, "Reader", ["leads.read"]), sol, Ct)).Value;

        var defines = await dispatcher.SendAsync(new DefineRole(Solo, "Mine", ["leads.read", "leads.assign"]), mia, Ct);
        var assigns = await dispatcher.SendAsync(new GrantRoles(Solo, "dan", [dispatching.ToString()]), mia, Ct);
        var assignsDeclared = await dispatcher.SendAsync(new GrantRoles(Solo, "dan", ["owner"]), mia, Ct);
        var edits = await dispatcher.SendAsync(new EditRole(Solo, dispatching, "Dispatcher", ["leads.read"]), mia, Ct);
        var widens = await dispatcher.SendAsync(new EditRole(Solo, reading, "Reader", ["leads.read", "leads.export"]), mia, Ct);
        var deletes = await dispatcher.SendAsync(new DeleteRole(Solo, dispatching), mia, Ct);
        var within = await dispatcher.SendAsync(new GrantRoles(Solo, "dan", ["reader", reading.ToString()]), mia, Ct);
        // A key of the partition's own mode holds every word, and a membership reaches every mode.
        var key = new Integration("acme-key", $"{Solo}:live", new HashSet<string>(["member.admin", "role.admin", "leads.read", "leads.assign", "member.read"]));
        var byKey = await dispatcher.SendAsync(new GrantRoles($"{Solo}:live", "eve", [reading.ToString()]), key, Ct);
        var definedByKey = await dispatcher.SendAsync(new DefineRole($"{Solo}:live", "Keyed", ["leads.read"]), key, Ct);

        Assert.Equal((LeveeErrors.AccessBeyondIssuer, "The caller doesn't hold 'leads.assign', so it can't define a role that grants it."), (defines.Error?.Code, defines.Error?.Message));
        Assert.Equal((LeveeErrors.AccessBeyondIssuer, "The caller doesn't hold 'leads.assign', so it can't make a member Dispatcher, which grants it."), (assigns.Error?.Code, assigns.Error?.Message));
        Assert.Equal((LeveeErrors.AccessBeyondIssuer, "The caller doesn't hold 'leads.assign', so it can't make a member owner, which grants it."), (assignsDeclared.Error?.Code, assignsDeclared.Error?.Message));
        Assert.Equal((LeveeErrors.AccessBeyondIssuer, "The caller doesn't hold 'leads.assign', so it can't edit Dispatcher, which grants it."), (edits.Error?.Code, edits.Error?.Message));
        Assert.Equal(LeveeErrors.AccessBeyondIssuer, widens.Error?.Code);
        Assert.Equal(LeveeErrors.AccessBeyondIssuer, deletes.Error?.Code);
        Assert.True(within.IsSuccess, within.Error?.Message);
        Assert.Equal((LeveeErrors.AccessBeyondIssuer, "The caller's credential is bound to one scope key, and a membership reaches every mode of the partition."), (byKey.Error?.Code, byKey.Error?.Message));
        Assert.Equal(LeveeErrors.AccessBeyondIssuer, definedByKey.Error?.Code);
        Assert.Equal("leads.assign,leads.read", await OwnerScalarAsync(db, $"select array_to_string(access, ',') from levee_tenant_role where id = '{dispatching}'"));
    }

    [Fact]
    public async Task A_role_held_or_invited_is_never_removed_and_one_no_one_holds_is()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var sol = new Person("sol");
        var role = (await dispatcher.SendAsync(new DefineRole(Solo, "Dispatcher", ["leads.read"]), sol, Ct)).Value;
        await dispatcher.SendAsync(new GrantRoles(Solo, "dan", [role.ToString()]), sol, Ct);

        var held = await dispatcher.SendAsync(new DeleteRole(Solo, role), sol, Ct);
        await dispatcher.SendAsync(new GrantRoles(Solo, "dan", ["reader"]), sol, Ct);
        var invitation = await dispatcher.SendAsync(new InviteRoles(Solo, "eve@example.test", [role.ToString()]), sol, Ct);
        var invited = await dispatcher.SendAsync(new DeleteRole(Solo, role), sol, Ct);
        await dispatcher.SendAsync(new RevokeRoleInvitation(Solo, invitation.Value), sol, Ct);
        var deleted = await dispatcher.SendAsync(new DeleteRole(Solo, role), sol, Ct);
        var again = await dispatcher.SendAsync(new DeleteRole(Solo, role), sol, Ct);
        var grantsGone = await dispatcher.SendAsync(new GrantRoles(Solo, "dan", [role.ToString()]), sol, Ct);

        Assert.Equal(LeveeErrors.RoleHeld, held.Error?.Code);
        Assert.True(invitation.IsSuccess, invitation.Error?.Message);
        Assert.Equal(LeveeErrors.RoleHeld, invited.Error?.Code);
        Assert.True(deleted.Value);
        Assert.False(again.Value);
        Assert.Equal(LeveeErrors.RoleUnknown, grantsGone.Error?.Code);
    }

    /// <summary>A core whose Invitations module isn't installed (or is left at an earlier version) removes and refuses alike.</summary>
    [Fact]
    public async Task A_role_is_removed_where_no_invitations_are_installed_and_still_refused_while_held()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, "drop function levee_tenant_role_invited(uuid, text, text)");
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var sol = new Person("sol");
        var held = (await dispatcher.SendAsync(new DefineRole(Solo, "Held", ["leads.read"]), sol, Ct)).Value;
        var free = (await dispatcher.SendAsync(new DefineRole(Solo, "Free", ["leads.read"]), sol, Ct)).Value;
        await dispatcher.SendAsync(new GrantRoles(Solo, "dan", [held.ToString()]), sol, Ct);

        var refused = await dispatcher.SendAsync(new DeleteRole(Solo, held), sol, Ct);
        var removed = await dispatcher.SendAsync(new DeleteRole(Solo, free), sol, Ct);

        Assert.Equal(LeveeErrors.RoleHeld, refused.Error?.Code);
        Assert.True(removed.Value, removed.Error?.Message);
    }

    [Fact]
    public async Task A_partition_under_a_parent_defines_none_and_its_organizations_roles_reach_every_partition_under_it()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (ada, rex, ora) = (new Person("ada"), new Person("rex"), new Person("ora"));

        var atRocket = await dispatcher.SendAsync(new DefineRole(Rocket, "Local", ["leads.read"]), ada, Ct);
        var regional = await dispatcher.SendAsync(new DefineOrgRole(Acme, "Regional", ["leads.read", "leads.export"]), ada, Ct);
        var orgListed = await dispatcher.SendAsync(new ListOrgRoles(Acme), ada, Ct);
        var rocketListed = await dispatcher.SendAsync(new ListRoles(Rocket), ada, Ct);
        var soloListed = await dispatcher.SendAsync(new ListRoles(Solo), new Person("sol"), Ct);
        var platformListed = await dispatcher.SendAsync(new PlatformListRoles(Acme), Staff, Ct);
        var grantedAtRocket = await dispatcher.SendAsync(new GrantRoles(Rocket, "rex", [regional.Value.ToString()]), ada, Ct);
        var grantedAtOrg = await dispatcher.SendAsync(new GrantOrgRoles(Acme, "ora", [regional.Value.ToString()]), ada, Ct);
        var byPlatform = await dispatcher.SendAsync(new PlatformGrantRoles(Acme, "pia", ["reader", regional.Value.ToString()]), Staff, Ct);
        var elsewhere = await dispatcher.SendAsync(new GrantRoles(Solo, "dan", [regional.Value.ToString()]), new Person("sol"), Ct);
        var rexExports = await dispatcher.SendAsync(new ExportLeads(Rocket), rex, Ct);
        var oraExports = await dispatcher.SendAsync(new ExportLeads(Rocket), ora, Ct);
        var oraAssigns = await dispatcher.SendAsync(new AssignLeads(Rocket), ora, Ct);

        Assert.Equal(LeveeErrors.RoleAtParent, atRocket.Error?.Code);
        var seen = new RoleSeen(regional.Value, "Regional", ScopeLevel.Parent, "leads.export,leads.read");
        Assert.Equal([seen], orgListed.Value);
        Assert.Equal([seen], rocketListed.Value);
        Assert.Empty(soloListed.Value);
        Assert.Equal([seen], platformListed.Value);
        Assert.True(grantedAtRocket.IsSuccess, grantedAtRocket.Error?.Message);
        Assert.True(grantedAtOrg.IsSuccess, grantedAtOrg.Error?.Message);
        Assert.True(byPlatform.IsSuccess, byPlatform.Error?.Message);
        Assert.Equal(LeveeErrors.RoleUnknown, elsewhere.Error?.Code);
        Assert.True(rexExports.IsSuccess, rexExports.Error?.Message);
        Assert.True(oraExports.IsSuccess, oraExports.Error?.Message);
        Assert.Equal(LeveeErrors.RoleRefused, oraAssigns.Error?.Code);
        Assert.Equal($"pia:{{reader}}:{{{regional.Value}}}", await OwnerScalarAsync(db,
            $"select subject || ':' || declared_roles::text || ':' || tenant_roles::text from levee_parent_membership where parent = '{Acme}' and subject = 'pia'"));
    }

    [Fact]
    public async Task A_joining_write_defines_nothing_and_a_kept_read_lists_no_roles()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var eve = new Person(Unique("eve"));
        ProbeAddresses.Confirmed[eve.Subject] = [$"{eve.Subject}@example.test"];
        await dispatcher.SendAsync(new InviteRoles(Solo, $"{eve.Subject}@example.test", ["reader"]), new Person("sol"), Ct);

        var defining = await dispatcher.SendAsync(new AcceptDefining(Solo), eve, Ct);
        var cached = await dispatcher.SendAsync(new CachedListRoles(Solo), new Person("sol"), Ct);

        Assert.Equal(MembershipChecks.ChangedByJoin.Format("tenant_roles.accept_defining", "define a role"), defining.Value);
        Assert.Equal(MembershipChecks.TenantRolesCached.Format("tenant_roles.cached_list"), cached.Value);
    }

    [Fact]
    public async Task The_runtime_role_reaches_the_roles_through_Levees_functions_alone_each_at_its_own_home()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var role = (await dispatcher.SendAsync(new DefineRole(Solo, "Dispatcher", ["leads.read"]), new Person("sol"), Ct)).Value;

        await using var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand($"""
            select set_config('levee.scope', '{Rocket}', true), set_config('levee.platform', 'off', true), set_config('levee.subject', 'ada', true),
              set_config('levee.membered', 'on', true), set_config('levee.member', '', true);
            select count(*) from public.levee_membership_pin_inherited();
            """, connection, transaction))
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }
        await using (var reach = new NpgsqlCommand($"select count(*) from public.levee_tenant_role_resolve(array['{role}']::uuid[], false)", connection, transaction))
        {
            Assert.Equal(0L, await reach.ExecuteScalarAsync(Ct));
        }
        await using var direct = new NpgsqlCommand("select count(*) from public.levee_tenant_role", connection, transaction);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => direct.ExecuteScalarAsync(Ct))).SqlState);
        Assert.Equal(false, await OwnerScalarAsync(db, """
            select has_table_privilege('app', 'levee_tenant_role', 'select') or has_table_privilege('app', 'levee_tenant_role', 'insert')
              or has_function_privilege('app', 'levee_tenant_roles_hold(text, text, uuid[])', 'execute')
              or has_function_privilege('app', 'levee_tenant_role_home(boolean)', 'execute')
            """));
    }
}
