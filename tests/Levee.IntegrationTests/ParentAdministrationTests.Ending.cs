using Levee.EntityFrameworkCore;
using Levee.Generated;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// An organization wound down by the platform's write, its app's rows retired with it: its members, its clients and its pending
/// invitations ended at once, or nothing while a project relies on its owner or a receipt to it is open; and the same against
/// a Host of the release before calling Levee's functions as it does (raw SQL as the runtime role), racing it: a project's
/// last owner of its own removed in either order, a project moved under it, an acceptance, a grant, a redemption, a rotation and
/// a token, each in the orders its test names.
/// </summary>
public sealed partial class ParentAdministrationTests
{
    private const string ClientLead = "acme_";

    /// <summary>Acme's project has an owner of its own, pat; acme and globex each a client, a pending invitation and the app's row.</summary>
    private async Task<Database> HeldAsync(bool projectOwned = true)
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            {(projectOwned ? $"insert into levee_membership (partition, subject, declared_roles) values ('{Rocket}', 'pat', array['owner']);" : "")}
            insert into levee_parent_membership (parent, subject, declared_roles) values ('{Globex}', 'gil', array['owner']);
            select set_config('levee.platform', 'on', true);
            insert into org_rows values ('{Acme}', 'ada'), ('{Globex}', 'gil');
            insert into levee_credential_lead (kind, lead, issued) values ('registered_client', '{ClientLead}', true);
            insert into levee_registered_client (id, client_id, hash, parent, access, issued_by)
              values (gen_random_uuid(), '{ClientLead}acmeacmeacmeacme', decode(repeat('00', 32), 'hex'), '{Acme}', array['org.read'], 'sam'),
                     (gen_random_uuid(), '{ClientLead}globexglobexglob', decode(repeat('00', 32), 'hex'), '{Globex}', array['org.read'], 'sam');
            insert into levee_parent_invitation (id, parent, address, canonical, declared_roles, invited_by, expires_at)
              values (gen_random_uuid(), '{Acme}', 'cy@example.test', 'cy@example.test', array['reader'], 'sam', now() + interval '7 days'),
                     (gen_random_uuid(), '{Globex}', 'cy@example.test', 'cy@example.test', array['reader'], 'sam', now() + interval '7 days'),
                     (gen_random_uuid(), '{Acme}', 'old@example.test', 'old@example.test', array['reader'], 'sam', now() - interval '1 day');
            """);
        return db;
    }

    private static async Task<string> EndedStateAsync(Database db, string parent) => (string)(await OwnerScalarAsync(db, $"""
        select concat_ws(' ',
          'members=' || (select count(*) from levee_parent_membership where parent = '{parent}'),
          'clients=' || (select count(*) from levee_registered_client where parent = '{parent}' and revoked_at is null),
          'invitations=' || (select count(*) from levee_parent_invitation where parent = '{parent}' and state = 'pending' and expires_at > now()),
          'rows=' || (select count(*) from org_rows where organization_id::text = '{parent}'))
        """))!;

    [Fact]
    public async Task The_platform_ends_an_organization_its_members_clients_and_invitations_with_the_apps_row_and_another_founds_it_again()
    {
        var db = await HeldAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new OrgStaff("sam");

        var ended = await dispatcher.SendAsync(new PlatformEnd(Acme), staff, Ct);
        var again = await dispatcher.SendAsync(new PlatformEnd(Acme), staff, Ct);
        var acme = await EndedStateAsync(db, Acme);
        // The project's own owner keeps it; the organization's former owner reaches it no more.
        var byPat = await dispatcher.SendAsync(new ReadProjectNotes(Rocket), new Person("pat"), Ct);
        var byAda = await dispatcher.SendAsync(new ReadProjectNotes(Rocket), new Person("ada"), Ct);
        var lesser = await dispatcher.SendAsync(new PlatformGrant(Acme, "cy", "reader"), staff, Ct);
        var refounded = await dispatcher.SendAsync(new PlatformFound(Acme, "cy"), staff, Ct);

        Assert.True(ended.IsSuccess, ended.Error?.Message);
        Assert.True(again.IsSuccess, again.Error?.Message);
        Assert.Equal("members=0 clients=0 invitations=0 rows=0", acme);
        Assert.Equal("members=1 clients=1 invitations=1 rows=1", await EndedStateAsync(db, Globex));
        // One already expired stays as it's listed, expired, never revoked by the ending.
        Assert.Equal("cy@example.test:revoked:sam,old@example.test:pending:", await OwnerScalarAsync(db,
            $"select string_agg(address || ':' || state || ':' || coalesce(ended_by, ''), ',' order by address) from levee_parent_invitation where parent = '{Acme}'"));
        Assert.True(byPat.IsSuccess, byPat.Error?.Message);
        Assert.Equal(LeveeErrors.NotAMember, byAda.Error?.Code);
        Assert.Equal(LeveeErrors.LastOwner, lesser.Error?.Code);
        Assert.True(refounded.IsSuccess, refounded.Error?.Message);
        Assert.Equal("cy:owner", await OrgMembersAsync(db, Acme));
        // The write's audit is the record: what the platform ended, by whom.
        Assert.Equal(2L, await OwnerScalarAsync(db, "select count(*) from levee_audit where operation = 'org_admin.end' and subject = 'sam'"));
    }

    [Fact]
    public async Task An_organization_isnt_ended_while_a_project_holds_no_owner_but_its_or_a_receipt_to_it_is_open_and_its_apps_row_stays()
    {
        var db = await HeldAsync(projectOwned: false);
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new OrgStaff("sam");
        await OwnerAsync(db.Owner, $"""
            insert into levee_credential_receipt (id, request, kind, parent, access, issued_by, redeem_by)
              values (gen_random_uuid(), gen_random_uuid(), 'client', '{Globex}', array['org.read'], 'sam', now() + interval '1 hour');
            """);

        var relied = await dispatcher.SendAsync(new PlatformEnd(Acme), staff, Ct);
        var reliedState = await EndedStateAsync(db, Acme);
        // The project retired in the same write, before the organization is: nothing relies on its owner.
        var retired = await dispatcher.SendAsync(new PlatformEnd(Acme, [Rocket]), staff, Ct);
        var open = await dispatcher.SendAsync(new PlatformEnd(Globex), staff, Ct);
        var openState = await EndedStateAsync(db, Globex);
        await OwnerAsync(db.Owner, $"update levee_credential_receipt set redeem_by = now() - interval '1 second' where parent = '{Globex}'");
        var lapsed = await dispatcher.SendAsync(new PlatformEnd(Globex), staff, Ct);

        Assert.Equal(LeveeErrors.ParentHeld, relied.Error?.Code);
        Assert.Equal(ErrorKind.Conflict, relied.Error?.Kind);
        Assert.Equal($"Ending the parent {Acme} would leave {Rocket} under it with no owner: the parent's were its only ones, so nothing was ended. "
            + "Fix: in the same write, before ending it, retire or move each (the app's row its declared parent column reads, flushed), or give each its own owner.",
            relied.Error?.Message);
        Assert.Equal("members=2 clients=1 invitations=1 rows=1", reliedState);
        Assert.True(retired.IsSuccess, retired.Error?.Message);
        Assert.Equal("members=0 clients=0 invitations=0 rows=0", await EndedStateAsync(db, Acme));
        Assert.Equal(LeveeErrors.ParentHeld, open.Error?.Code);
        Assert.StartsWith($"The parent {Globex} still has 1 credential receipt(s) open for a client at it", open.Error?.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: ", open.Error?.Message, StringComparison.Ordinal);
        Assert.Equal("members=1 clients=1 invitations=1 rows=1", openState);
        Assert.True(lapsed.IsSuccess, lapsed.Error?.Message);
        Assert.Equal("members=0 clients=0 invitations=0 rows=0", await EndedStateAsync(db, Globex));
    }

    [Fact]
    public async Task A_parent_with_no_owner_left_is_ended_whatever_its_projects_hold_and_only_by_the_platforms_write()
    {
        var db = await HeldAsync(projectOwned: false);
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        // Initech has a project and a reader, no owner: ending it takes no owner from anyone.
        await OwnerAsync(db.Owner, $"""
            insert into levee_parent_membership (parent, subject, declared_roles) values ('{Initech}', 'ivy', array['reader']);
            select set_config('levee.platform', 'on', true);
            insert into projects values ('gadget', '{Initech}');
            """);

        var inRead = await dispatcher.SendAsync(new PlatformEndInRead(Acme), new OrgStaff("sam"), Ct);
        var byMember = await dispatcher.SendAsync(new MemberEndsParent(Acme), new Person("ada"), Ct);
        var ownerless = await dispatcher.SendAsync(new PlatformEnd(Initech), new OrgStaff("sam"), Ct);

        Assert.Equal(LeveeErrors.Internal, inRead.Error?.Code);
        Assert.Equal(MembershipChecks.ParentNamedOutsidePlatform.Format("org_admin.member_ends", nameof(IMemberships), "end", Acme, " that writes",
            "name the parent from a platform write, [Operation(..., Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]; "
            + "a member changes their own organization's at its level, without naming it (Level = ScopeLevel.Parent)"), byMember.Value);
        Assert.True(ownerless.IsSuccess, ownerless.Error?.Message);
        Assert.Equal("", await OrgMembersAsync(db, Initech));
        Assert.Equal("ada:owner,bo:reader", await OrgMembersAsync(db, Acme));
    }

    /// <summary>
    /// An installation of the release before, its modules' rows in place (each module installed, then its part of an ending
    /// taken away and its version set back, as that release left it): upgraded and granted, an organization is ended with whatever
    /// it keeps, as the runtime role, by a Host composing both modules whichever the database holds. Before the modules' own
    /// install the ending refuses, its fix said, rather than leave their rows of it live.
    /// </summary>
    [Theory]
    [InlineData("none")]
    [InlineData("invitations")]
    [InlineData("api_access")]
    [InlineData("both")]
    public async Task An_upgraded_installation_ends_an_organization_with_what_each_installed_module_keeps_of_it(string installed)
    {
        var modules = LeveeComposition.Modules.Where(m => installed switch
        {
            "invitations" => m is Invitations.InvitationsModule,
            "api_access" => m is ApiAccess.ApiAccessModule,
            "both" => m is Invitations.InvitationsModule or ApiAccess.ApiAccessModule,
            _ => false,
        }).ToList();
        var name = $"parent_end_{installed}_{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"create database {name}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        var db = new Database(owner, new NpgsqlConnectionStringBuilder(postgres.App) { Database = name }.ConnectionString);
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.19.0");
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct));
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(owner, $"""
            insert into levee_parent_membership (parent, subject, role) values ('{Acme}', 'ada', 'owner'), ('{Globex}', 'gil', 'owner');
            insert into levee_scope_parent (partition, parent) values ('{Rocket}', '{Acme}');
            insert into levee_membership (partition, subject, role) values ('{Rocket}', 'pat', 'owner');
            """);
        var invitations = modules.Any(m => m is Invitations.InvitationsModule);
        var clients = modules.Any(m => m is ApiAccess.ApiAccessModule);
        if (modules.Count > 0)
        {
            await OwnerAsync(owner, LeveeSchema.Modules(modules));
            await OwnerAsync(owner, $"""
                drop function if exists levee_parent_invitations_end(text);
                drop function if exists levee_parent_clients_end(text);
                update levee_module set version = 3;
                """);
        }
        if (invitations)
        {
            await OwnerAsync(owner, $"""
                insert into levee_parent_invitation (id, parent, address, canonical, declared_roles, invited_by, expires_at)
                  values (gen_random_uuid(), '{Acme}', 'cy@example.test', 'cy@example.test', array['reader'], 'sam', now() + interval '7 days'),
                         (gen_random_uuid(), '{Globex}', 'cy@example.test', 'cy@example.test', array['reader'], 'sam', now() + interval '7 days');
                """);
        }
        if (clients)
        {
            await OwnerAsync(owner, $"""
                insert into levee_registered_client (id, client_id, hash, parent, access, issued_by)
                  values (gen_random_uuid(), '{ClientLead}acmeacmeacmeacme', decode(repeat('00', 32), 'hex'), '{Acme}', array['org.read'], 'sam'),
                         (gen_random_uuid(), '{ClientLead}globexglobexglob', decode(repeat('00', 32), 'hex'), '{Globex}', array['org.read'], 'sam');
                """);
        }
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + LeveeSchema.Grants("app"));
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var beforeModules = await dispatcher.SendAsync(new PlatformEndOnly(Acme), new OrgStaff("sam"), Ct);
        var membersBefore = await OrgMembersAsync(db, Acme);
        await OwnerAsync(owner, LeveeSchema.Modules(modules) + "\n" + LeveeSchema.Grants("app"));
        var ended = await dispatcher.SendAsync(new PlatformEndOnly(Acme), new OrgStaff("sam"), Ct);

        if (modules.Count == 0)
        {
            Assert.True(beforeModules.IsSuccess, beforeModules.Error?.Message);
        }
        else
        {
            Assert.Equal(LeveeErrors.Internal, beforeModules.Error?.Code);
            Assert.Equal("ada:owner", membersBefore);
            Assert.Contains(Logged.Entries, e => e.Exception is PostgresException { SqlState: "0A000" } pg
                && pg.MessageText.Contains($"keeps rows of the parent {Acme}", StringComparison.Ordinal)
                && pg.Hint!.StartsWith("Fix: as the schema's owner, run this release's LeveeSchema.Modules with ", StringComparison.Ordinal));
        }
        Assert.True(ended.IsSuccess, ended.Error?.Message);
        Assert.Equal("", await OrgMembersAsync(db, Acme));
        Assert.Equal("gil:owner", await OrgMembersAsync(db, Globex));
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from levee_membership where partition = '{Rocket}'"));
        if (invitations)
        {
            Assert.Equal("globex:pending", await OwnerScalarAsync(db, "select string_agg(parent || ':' || state, ',' order by parent) from levee_parent_invitation where state = 'pending'"));
        }
        if (clients)
        {
            Assert.Equal("globex", await OwnerScalarAsync(db, "select string_agg(parent, ',') from levee_registered_client where revoked_at is null"));
        }
    }

    // As a Host of the release before sends each: the same functions, as the runtime role.
    private const string AsPlatform = "select set_config('levee.platform', 'on', true), set_config('levee.subject', 'sam', true)";
    private const string Ending = $"select coalesce(o_refused, 'ended') || coalesce(':' || o_detail, '') from levee_parent_end('{Acme}', 'owner')";

    private sealed class Held(NpgsqlConnection connection, NpgsqlTransaction transaction, int pid) : IAsyncDisposable
    {
        public int Pid => pid;

        public async Task<object?> RunAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            return await command.ExecuteScalarAsync(Ct);
        }

        public Task CommitAsync() => transaction.CommitAsync(Ct);

        public Task RollbackAsync() => transaction.RollbackAsync(Ct);

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private static async Task<Held> BeginAsync(Database db, string settings)
    {
        var connection = new NpgsqlConnection(db.App);
        await connection.OpenAsync(Ct);
        int pid;
        await using (var command = new NpgsqlCommand("select pg_backend_pid()", connection))
        {
            pid = (int)(await command.ExecuteScalarAsync(Ct))!;
        }
        var held = new Held(connection, await connection.BeginTransactionAsync(Ct), pid);
        await held.RunAsync(settings);
        return held;
    }

    /// <summary>Until <paramref name="pid"/>'s statement waits on a lock another transaction holds.</summary>
    private static async Task WaitingAsync(Database db, int pid, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while ((long)(await OwnerScalarAsync(db, $"select count(*) from pg_stat_activity where pid = {pid} and wait_event_type = 'Lock'"))! == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, $"{what} never waited.");
            await Task.Delay(50, Ct);
        }
    }

    /// <summary>
    /// A project's last owner of its own removed, or their set replaced by one without the top role, against its organization's
    /// ending, each first, pat the project's owner and, or not, a reader of the organization (whose write then holds that row):
    /// one of the two refuses, and the project keeps an owner, its own or the organization's.
    /// </summary>
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    public async Task A_projects_last_owner_of_its_own_removed_against_the_organizations_ending_leaves_it_an_owner_either_way(bool endFirst, bool patInOrg,
        bool replaced)
    {
        var db = await HeldAsync();
        if (patInOrg)
        {
            await OwnerAsync(db.Owner, $"insert into levee_parent_membership (parent, subject, declared_roles) values ('{Acme}', 'pat', array['reader'])");
        }
        const string AsPat = $"select set_config('levee.membered', 'on', true), set_config('levee.subject', 'pat', true), set_config('levee.scope', '{Rocket}', true)";
        var revoke = replaced ? "select true from levee_membership_grant('pat', array['reader'], array[]::uuid[], 'owner')" : "select levee_membership_revoke('pat', 'owner')";

        if (endFirst)
        {
            await using var ending = await BeginAsync(db, AsPlatform);
            Assert.Equal("ended", await ending.RunAsync(Ending));
            await using var child = await BeginAsync(db, AsPat);
            var revoking = Task.Run(async () =>
            {
                await child.RunAsync("select * from levee_membership_pin_inherited()");
                return await child.RunAsync(revoke);
            }, Ct);
            await WaitingAsync(db, child.Pid, "The project's revoke");
            await ending.CommitAsync();
            var refused = await Assert.ThrowsAsync<PostgresException>(() => revoking);
            Assert.Equal("LV001", refused.SqlState);
            Assert.Equal("", await OrgMembersAsync(db, Acme));
            Assert.Equal("pat:owner", await OwnerScalarAsync(db, $"select string_agg(subject || ':' || array_to_string(declared_roles, ','), ',') from levee_membership where partition = '{Rocket}'"));
        }
        else
        {
            await using var child = await BeginAsync(db, AsPat);
            await child.RunAsync("select * from levee_membership_pin_inherited()");
            Assert.Equal(true, await child.RunAsync(revoke));
            await using var ending = await BeginAsync(db, AsPlatform);
            var ended = Task.Run(() => ending.RunAsync(Ending), Ct);
            await WaitingAsync(db, ending.Pid, "The ending");
            await child.CommitAsync();
            Assert.Equal($"partitions:{Rocket}", await ended);
            await ending.CommitAsync();
            Assert.Equal(patInOrg ? "ada:owner,bo:reader,pat:reader" : "ada:owner,bo:reader", await OrgMembersAsync(db, Acme));
            Assert.Equal(replaced ? "pat:reader" : null, await OwnerScalarAsync(db,
                $"select string_agg(subject || ':' || array_to_string(declared_roles, ','), ',') from levee_membership where partition = '{Rocket}'") as string);
        }
    }

    /// <summary>
    /// The ending reads, after each lock, what committed while it waited: in a transaction holding one snapshot it would read
    /// none of it, so it's refused there, nothing ended; and an invitation that expired as the ending's write went on stays expired.
    /// </summary>
    [Fact]
    public async Task An_ending_is_refused_outside_read_committed_and_leaves_an_invitation_expired_as_it_ran()
    {
        var db = await HeldAsync();
        await using (var held = await BeginAsync(db, "set transaction isolation level repeatable read"))
        {
            await held.RunAsync(AsPlatform);
            Assert.Equal("25001", (await Assert.ThrowsAsync<PostgresException>(() => held.RunAsync(Ending))).SqlState);
        }
        await using var ending = await BeginAsync(db, AsPlatform);
        // Expired after the ending's transaction began, so its start time still reads it live.
        await OwnerAsync(db.Owner, $"update levee_parent_invitation set expires_at = clock_timestamp() where parent = '{Acme}' and address = 'cy@example.test'");

        Assert.Equal("members=2 clients=1 invitations=0 rows=1", await EndedStateAsync(db, Acme));
        Assert.Equal("ended", await ending.RunAsync(Ending));
        await ending.CommitAsync();
        Assert.Equal("cy@example.test:pending,old@example.test:pending", await OwnerScalarAsync(db,
            $"select string_agg(address || ':' || state, ',' order by address) from levee_parent_invitation where parent = '{Acme}'"));
    }

    /// <summary>
    /// A project moved under the organization as it's ended, its only owner the organization's: the ending waits for the move
    /// and refuses, the project keeping its owner.
    /// </summary>
    [Fact]
    public async Task A_project_moved_under_the_organization_as_its_ended_is_seen_by_the_ending()
    {
        var db = await HeldAsync();
        await using var moving = await BeginAsync(db, AsPlatform);
        await moving.RunAsync("insert into projects values ('gadget', 'acme')");
        await using var ending = await BeginAsync(db, AsPlatform);
        var ended = Task.Run(() => ending.RunAsync(Ending), Ct);
        await WaitingAsync(db, ending.Pid, "The ending");
        await moving.CommitAsync();

        Assert.Equal("partitions:gadget", await ended);
        await ending.CommitAsync();
        Assert.Equal("ada:owner,bo:reader", await OrgMembersAsync(db, Acme));
    }

    /// <summary>
    /// An invitation accepted, and an owner granted, against the ending: each waits on the organization's turn, so an acceptance
    /// after it finds no invitation (after one rolled back, it joins), and an ending after a grant, committed or rolled back,
    /// leaves no member.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_acceptance_or_a_grant_against_the_ending_takes_the_organizations_turn_before_or_after_it(bool commit)
    {
        var db = await HeldAsync();
        const string AsCy = "select set_config('levee.membered', 'on', true), set_config('levee.subject', 'cy', true), set_config('levee.joining', 'invited', true)";

        await using (var ending = await BeginAsync(db, AsPlatform))
        {
            Assert.Equal("ended", await ending.RunAsync(Ending));
            await using var accepting = await BeginAsync(db, AsCy);
            var accepted = Task.Run(() => accepting.RunAsync(
                $"select array_to_string(o_roles, ',') from levee_parent_invitation_accept('{Acme}', array['cy@example.test'], array['owner', 'reader'], 'owner')"), Ct);
            await WaitingAsync(db, accepting.Pid, "The acceptance");
            await (commit ? ending.CommitAsync() : ending.RollbackAsync());
            if (commit)
            {
                Assert.Equal("LV003", (await Assert.ThrowsAsync<PostgresException>(() => accepted)).SqlState);
                Assert.Equal("", await OrgMembersAsync(db, Acme));
            }
            else
            {
                Assert.Equal("reader", await accepted);
                await accepting.CommitAsync();
                Assert.Equal("ada:owner,bo:reader,cy:reader", await OrgMembersAsync(db, Acme));
            }
        }

        await using var granting = await BeginAsync(db, AsPlatform);
        await granting.RunAsync($"select levee_parent_membership_admin_grant('{Acme}', 'dee', array['owner'], array[]::uuid[], 'owner')");
        await using var after = await BeginAsync(db, AsPlatform);
        var ended = Task.Run(() => after.RunAsync(Ending), Ct);
        await WaitingAsync(db, after.Pid, "The ending");
        await (commit ? granting.CommitAsync() : granting.RollbackAsync());
        Assert.Equal("ended", await ended);
        await after.CommitAsync();
        Assert.Equal("", await OrgMembersAsync(db, Acme));
    }

    /// <summary>
    /// A receipt for a client at the organization redeemed, uncommitted past its deadline, against the ending: the ending waits
    /// for it, then revokes the client it made, or (rolled back) finds the receipt lapsed and nothing to revoke.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_redemption_under_way_past_its_deadline_is_waited_for_and_its_client_revoked(bool commit)
    {
        var db = await HeldAsync();
        var receipt = Guid.CreateVersion7();
        await OwnerAsync(db.Owner, $"""
            insert into levee_credential_receipt (id, request, kind, parent, access, issued_by, redeem_by)
              values ('{receipt}', gen_random_uuid(), 'client', '{Acme}', array['org.read'], 'sam', clock_timestamp() + interval '2 seconds');
            """);

        await using var redeeming = await BeginAsync(db, AsPlatform);
        Assert.Equal(true, await redeeming.RunAsync(
            $"select levee_credential_receipt_redeem('{receipt}', gen_random_uuid(), '{ClientLead}', '{ClientLead}redeemedredeemed', decode(repeat('00', 32), 'hex'))"));
        await Task.Delay(TimeSpan.FromSeconds(2.5), Ct);
        await using var ending = await BeginAsync(db, AsPlatform);
        var ended = Task.Run(() => ending.RunAsync(Ending), Ct);
        await WaitingAsync(db, ending.Pid, "The ending");
        await (commit ? redeeming.CommitAsync() : redeeming.RollbackAsync());

        Assert.Equal("ended", await ended);
        await ending.CommitAsync();
        Assert.Equal(0L, await OwnerScalarAsync(db, $"select count(*) from levee_registered_client where parent = '{Acme}' and revoked_at is null"));
        Assert.Equal(commit ? 2L : 1L, await OwnerScalarAsync(db, $"select count(*) from levee_registered_client where parent = '{Acme}'"));
    }

    /// <summary>
    /// A client the platform rotates at the organization as it's ended, its old one revoked and a new one issued in one write:
    /// the ending waits for the write, then revokes what it left live, the new one or (rolled back) the old.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_client_rotated_at_the_organization_as_its_ended_is_waited_for_and_none_of_its_clients_left_live(bool commit)
    {
        var db = await HeldAsync();
        await using var rotating = await BeginAsync(db, AsPlatform);
        await rotating.RunAsync($"""
            select levee_registered_client_admin_revoke(null, '{Acme}', (select id from levee_registered_client_admin_list(null, '{Acme}') limit 1));
            select levee_registered_client_admin_issue(null, '{Acme}', gen_random_uuid(), '{ClientLead}issuedissuedissu', decode(repeat('00', 32), 'hex'), array['org.read']);
            """);
        await using var ending = await BeginAsync(db, AsPlatform);
        var ended = Task.Run(() => ending.RunAsync(Ending), Ct);
        await WaitingAsync(db, ending.Pid, "The ending");
        await (commit ? rotating.CommitAsync() : rotating.RollbackAsync());

        Assert.Equal("ended", await ended);
        await ending.CommitAsync();
        Assert.Equal(0L, await OwnerScalarAsync(db, $"select count(*) from levee_registered_client where parent = '{Acme}' and revoked_at is null"));
        Assert.Equal(commit ? 2L : 1L, await OwnerScalarAsync(db, $"select count(*) from levee_registered_client where parent = '{Acme}'"));
        Assert.Equal("", await OrgMembersAsync(db, Acme));
    }

    /// <summary>
    /// A platform's rotation at the organization with the ending begun between its revoke and its issue: the ending waits for
    /// the whole write, then revokes the client it made; neither is broken off as a lock cycle.
    /// </summary>
    [Fact]
    public async Task An_ending_begun_between_a_rotations_revoke_and_its_issue_waits_for_the_rotation()
    {
        var db = await HeldAsync();
        await using var rotating = await BeginAsync(db, AsPlatform);
        Assert.Equal(true, await rotating.RunAsync(
            $"select levee_registered_client_admin_revoke(null, '{Acme}', (select id from levee_registered_client_admin_list(null, '{Acme}') limit 1))"));
        await using var ending = await BeginAsync(db, AsPlatform);
        var ended = Task.Run(() => ending.RunAsync(Ending), Ct);
        await WaitingAsync(db, ending.Pid, "The ending");
        await rotating.RunAsync(
            $"select levee_registered_client_admin_issue(null, '{Acme}', gen_random_uuid(), '{ClientLead}issuedissuedissu', decode(repeat('00', 32), 'hex'), array['org.read'])");
        await rotating.CommitAsync();

        Assert.Equal("ended", await ended);
        await ending.CommitAsync();
        Assert.Equal("0/2", await OwnerScalarAsync(db,
            $"select count(*) filter (where revoked_at is null) || '/' || count(*) from levee_registered_client where parent = '{Acme}'"));
    }

    /// <summary>
    /// The organization's clients alone held as it's ended: another organization's client is taken for a token while the ending
    /// is uncommitted; its own waits and is found revoked; a client registered at it waits and is made after; and one taken
    /// before the ending reads as no longer live once the ending commits.
    /// </summary>
    [Fact]
    public async Task An_ending_holds_its_organizations_clients_and_new_registrations_and_never_another_organizations_token()
    {
        var db = await HeldAsync();
        const string AsClients = "select set_config('levee.platform', 'on', true), set_config('levee.system', 'on', true), set_config('levee.subject', 'levee.clients', true)";
        const string AcmeClient = $"{ClientLead}acmeacmeacmeacme";
        var acmeId = await OwnerScalarAsync(db, $"select id from levee_registered_client where client_id = '{AcmeClient}'");
        await using (var before = await BeginAsync(db, AsClients))
        {
            Assert.Equal(1L, await before.RunAsync($"select count(*) from levee_registered_client_take('{AcmeClient}')"));
            await before.CommitAsync();
        }

        await using var ending = await BeginAsync(db, AsPlatform);
        // Made after the ending's transaction began, before its locks: revoked, never before it was issued.
        await OwnerAsync(db.Owner, $"""
            insert into levee_registered_client (id, client_id, hash, parent, access, issued_by)
              values (gen_random_uuid(), '{ClientLead}latelatelatelate', decode(repeat('00', 32), 'hex'), '{Acme}', array['org.read'], 'sam');
            """);
        Assert.Equal("ended", await ending.RunAsync(Ending));
        await using var globex = await BeginAsync(db, AsClients);
        var globexTaken = await globex.RunAsync($"select count(*) from levee_registered_client_take('{ClientLead}globexglobexglob')")
            .WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await globex.CommitAsync();
        await using var acme = await BeginAsync(db, AsClients);
        var acmeTaken = Task.Run(() => acme.RunAsync($"select count(*) from levee_registered_client_take('{AcmeClient}')"), Ct);
        await WaitingAsync(db, acme.Pid, "The organization's own token");
        await using var registering = await BeginAsync(db, AsPlatform);
        var registered = Task.Run(() => registering.RunAsync(
            $"select levee_registered_client_admin_issue(null, '{Acme}', gen_random_uuid(), '{ClientLead}afterafterafterz', decode(repeat('00', 32), 'hex'), array['org.read'])"), Ct);
        await WaitingAsync(db, registering.Pid, "The registration");
        await using var reading = await BeginAsync(db, AsClients);
        Assert.Equal(true, await reading.RunAsync($"select levee_registered_client_live('{acmeId}')"));
        await ending.CommitAsync();

        Assert.Equal(1L, globexTaken);
        Assert.Equal(0L, await acmeTaken);
        await registered;
        await registering.CommitAsync();
        Assert.Equal(false, await reading.RunAsync($"select levee_registered_client_live('{acmeId}')"));
        Assert.Equal($"{ClientLead}afterafterafterz", await OwnerScalarAsync(db,
            $"select string_agg(client_id, ',') from levee_registered_client where parent = '{Acme}' and revoked_at is null"));
        Assert.Equal(0L, await OwnerScalarAsync(db, $"select count(*) from levee_registered_client where parent = '{Acme}' and revoked_at < issued_at"));
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from levee_registered_client where client_id = '{ClientLead}latelatelatelate' and revoked_at is not null"));
    }
}

[Operation("org_admin.end", "org.platform", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PlatformEnd(string Organization, IReadOnlyList<string>? Retire = null) : IOperation<Unit>;

internal sealed class PlatformEndHandler(IMemberships memberships, IAmbientTransaction ambient) : IOperationHandler<PlatformEnd, Unit>
{
    // The app's rows first, so a refusal is seen taking them back with Levee's.
    public async Task<Result<Unit>> HandleAsync(PlatformEnd operation, OperationContext context, CancellationToken ct)
    {
        var (connection, transaction) = ambient.Current!.Value;
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "delete from projects where id = any (@retired); delete from org_rows where organization_id::text = @organization";
        command.Parameters.Add(new NpgsqlParameter("retired", (operation.Retire ?? []).ToArray()));
        command.Parameters.Add(new NpgsqlParameter("organization", operation.Organization));
        await command.ExecuteNonQueryAsync(ct);
        return await memberships.EndParentAsync(operation.Organization, ct);
    }
}

[Operation("org_admin.end_only", "org.platform", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PlatformEndOnly(string Organization) : IOperation<Unit>;

internal sealed class PlatformEndOnlyHandler(IMemberships memberships) : IOperationHandler<PlatformEndOnly, Unit>
{
    public Task<Result<Unit>> HandleAsync(PlatformEndOnly operation, OperationContext context, CancellationToken ct) =>
        memberships.EndParentAsync(operation.Organization, ct);
}

[Operation("org_admin.end_in_read", "org.platform", Platform = true)]
public sealed record PlatformEndInRead(string Organization) : IOperation<Unit>;

internal sealed class PlatformEndInReadHandler(IMemberships memberships) : IOperationHandler<PlatformEndInRead, Unit>
{
    public Task<Result<Unit>> HandleAsync(PlatformEndInRead operation, OperationContext context, CancellationToken ct) =>
        memberships.EndParentAsync(operation.Organization, ct);
}

/// <summary>A member's write at its organization's level ending it by name, as only the platform may: refused.</summary>
[Operation("org_admin.member_ends", "org.admin", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record MemberEndsParent(string Organization) : IOperation<string>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class MemberEndsParentHandler(IMemberships memberships) : IOperationHandler<MemberEndsParent, string>
{
    public Task<Result<string>> HandleAsync(MemberEndsParent operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => memberships.EndParentAsync(operation.Organization, ct));
}
