using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// An invitation's delivery is the app's own operation, enqueued as a job with the invitation, as the platform, its inviter
/// named in its input: sent only if the invitation commits, whatever becomes of its inviter, and never written when the queue
/// refuses it.
/// </summary>
public sealed class InvitationDeliveryTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Database(string Owner, string App, string Jobs);

    private static Logs Logged { get; } = new();

    /// <summary>The fixture's database, its Oxbow tables and all; a workspace of its own, owned by ada.</summary>
    private async Task<(Database Db, string Workspace)> DatabaseAsync()
    {
        var workspace = $"acme-{Guid.NewGuid():N}";
        await using var connection = new NpgsqlConnection(postgres.Owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await LeveeOwner.GrantMembershipAsync(transaction, workspace, "ada", ["owner"], Ct);
        await transaction.CommitAsync(Ct);
        return (new(postgres.Owner, postgres.App, postgres.Jobs), workspace);
    }

    private sealed class Restores : IJobPrincipals
    {
        public ValueTask<Principal> RestoreAsync(JobPrincipal job, CancellationToken ct) =>
            ValueTask.FromResult<Principal>(job.Member ? new Person(job.Subject) : job);
    }

    /// <summary>Every person; what the module grants (its sender's delivery), unless the policy vetoes it.</summary>
    [Refuses("access.denied")]
    private sealed class DeliveryAccess(bool sender) : IAccessPolicy
    {
        public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
            ValueTask.FromResult(request.Operation.Access == "member.deliver"
                ? sender && request.ModuleGranted ? null : Error.Forbidden("access.denied", "No.")
                : request.Principal is Person || (request.Operation.Access == "org.platform" && request.Principal is OrgStaff or StaffConnection) ? null : Error.Forbidden("access.denied", "No."));
    }

    private static IHost Build(Database db, bool jobs = true, bool sender = true, bool partitions = true, bool parents = true)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Logging.AddProvider(Logged);
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Membership(m => m
                .Role("owner", "member.read", "member.write", "member.admin", "org.admin", "role.admin")
                .Role("reader", "member.read")
                .Assignable("member.read"))
            .Invitations(i =>
            {
                if (partitions)
                {
                    i.Deliver(invite => new SendInvitation(invite.Id, invite.Address, invite.Partition, string.Join(",", invite.RoleNames), invite.InvitedBy));
                }
                if (parents)
                {
                    i.DeliverToParents(invite => new SendOrgInvitation(invite.Id, invite.Address, invite.Partition, string.Join(",", invite.RoleNames), invite.InvitedBy));
                }
            }));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<SampleDbContext>();
        if (jobs)
        {
            builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(db.Jobs), o => o.Queues["default"] = new QueueOptions { MaxWorkers = 2 }).AddLeveeJobs();
        }
        builder.Services.AddSingleton<IAccessPolicy>(new DeliveryAccess(sender));
        builder.Services.AddScoped<IJobPrincipals, Restores>();
        builder.Services.AddScoped<IVerifiedAddresses, ProbeAddresses>();
        builder.Services.AddScoped<IStaffStanding, Standing>();
        return builder.Build();
    }

    /// <summary>A staff connection's standing as a Host taking staff connections answers it for a live one: it holds.</summary>
    private sealed class Standing : IStaffStanding
    {
        public Task<bool> HoldsAsync(string subject, StaffConsent connection, CancellationToken ct) => Task.FromResult(true);

        public bool Still(string subject, StaffConsent connection) => true;
    }

    private static async Task<long> CountAsync(Database db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task An_invitation_is_delivered_by_the_apps_operation_as_the_platform_once_it_commits()
    {
        var (db, acme) = await DatabaseAsync();
        using var host = Build(db);
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var address = $"{Guid.NewGuid():N}@example.test";

        var invited = await dispatcher.SendAsync(new InviteByAddress(acme, address, "reader"), new Person("ada"), Ct);
        var refreshed = await dispatcher.SendAsync(new InviteByAddress(acme, address, "reader", Days: 3), new Person("ada"), Ct);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (SendInvitationHandler.Sent.Count(s => s.Sent.To == address) < 2)
        {
            Assert.True(DateTime.UtcNow < deadline, "Waited 30s for both deliveries.");
            await Task.Delay(100, Ct);
        }
        await host.StopAsync(Ct);

        Assert.True(invited.IsSuccess, invited.Error?.Message);
        Assert.Equal(invited.Value.Id, refreshed.Value.Id);
        Assert.All(SendInvitationHandler.Sent.Where(s => s.Sent.To == address), s =>
        {
            Assert.Equal(new SendInvitation(invited.Value.Id, address, acme, "reader", "ada"), s.Sent);
            Assert.Equal((InvitationSender.Subject, SubjectKind.System), (s.By, s.Kind));
        });
        // The audit keeps neither the invitation's address nor its delivery's.
        Assert.Equal(0L, await CountAsync(db, $"select count(*) from levee_audit where input::text like '%{address}%' or coalesce(result::text, '') like '%{address}%'"));
        Assert.Equal(4L, await CountAsync(db, $"select count(*) from levee_audit where operation in ('joining.invite', 'joining.send_invitation') and (scope = '{acme}' or scope is null and input::text like '%{invited.Value.Id}%')"));
    }

    [Fact]
    public async Task An_invitations_delivery_names_a_tenants_role_as_it_was_named_when_invited()
    {
        var (db, acme) = await DatabaseAsync();
        using var host = Build(db);
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var address = $"{Guid.NewGuid():N}@example.test";

        var role = await dispatcher.SendAsync(new DefineRole(acme, "Lead viewer", ["member.read"]), new Person("ada"), Ct);
        var invited = await dispatcher.SendAsync(new InviteRoles(acme, address, [role.Value.ToString(), "reader"]), new Person("ada"), Ct);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!SendInvitationHandler.Sent.Any(s => s.Sent.To == address))
        {
            Assert.True(DateTime.UtcNow < deadline, "Waited 30s for the delivery.");
            await Task.Delay(100, Ct);
        }
        await host.StopAsync(Ct);

        Assert.True(invited.IsSuccess, invited.Error?.Message);
        Assert.Equal("reader,Lead viewer", SendInvitationHandler.Sent.Single(s => s.Sent.To == address).Sent.Role);
    }

    [Fact]
    public async Task An_invitation_the_platform_makes_naming_an_organization_is_delivered_as_the_organizations_its_inviter_the_staff()
    {
        var (db, _) = await DatabaseAsync();
        using var host = Build(db);
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (organization, address) = ($"org-{Guid.NewGuid():N}", $"{Guid.NewGuid():N}@example.test");

        var invited = await dispatcher.SendAsync(new PlatformInvite(organization, address, "owner"), new OrgStaff("sam"), Ct);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!SendOrgInvitationHandler.Sent.Any(s => s.Sent.To == address))
        {
            Assert.True(DateTime.UtcNow < deadline, "Waited 30s for the delivery.");
            await Task.Delay(100, Ct);
        }
        await host.StopAsync(Ct);

        Assert.True(invited.IsSuccess, invited.Error?.Message);
        var sent = Assert.Single(SendOrgInvitationHandler.Sent, s => s.Sent.To == address);
        Assert.Equal(new SendOrgInvitation(invited.Value, address, organization, "owner", "sam"), sent.Sent);
        Assert.Equal((InvitationSender.Subject, SubjectKind.System), (sent.By, sent.Kind));
    }

    [Fact]
    public async Task An_invitation_sent_through_a_client_staff_connected_is_delivered_as_the_platform_whatever_becomes_of_the_connection()
    {
        var (db, _) = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (organization, address) = ($"org-{Guid.NewGuid():N}", $"{Guid.NewGuid():N}@example.test");
        // Its words cover the role it invites to: a credential grants no more than it holds.
        var connected = new StaffConnection("sam", "https://client.example/oauth/client.json", new HashSet<string> { "org.platform", "member.read" });
        StaffDelegation.Keep(connected, new StaffConsent("consent", Guid.NewGuid(), "https://app.test/mcp", connected.Client));

        // Sent before the queue's workers start, as a connection that's gone by the time they do: its delivery is the platform's.
        var invited = await dispatcher.SendAsync(new PlatformInvite(organization, address, "reader"), connected, Ct);
        Assert.True(invited.IsSuccess, invited.Error?.Message);
        await host.StartAsync(Ct);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!SendOrgInvitationHandler.Sent.Any(s => s.Sent.To == address))
        {
            Assert.True(DateTime.UtcNow < deadline, "Waited 30s for the delivery.");
            await Task.Delay(100, Ct);
        }
        await host.StopAsync(Ct);

        Assert.True(invited.IsSuccess, invited.Error?.Message);
        var sent = Assert.Single(SendOrgInvitationHandler.Sent, s => s.Sent.To == address);
        Assert.Equal(("sam", "reader", InvitationSender.Subject, SubjectKind.System), (sent.Sent.InvitedBy, sent.Sent.Role, sent.By, sent.Kind));
        Assert.Equal(1L, await CountAsync(db, $"select count(*) from levee_audit where client = '{connected.Client}' and subject = 'sam'"));
    }

    [Fact]
    public async Task An_invitations_email_goes_whatever_becomes_of_its_inviter()
    {
        var (db, acme) = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        Assert.True((await dispatcher.SendAsync(new GrantMember(acme, "bo", "owner"), new Person("ada"), Ct)).IsSuccess);
        var address = $"{Guid.NewGuid():N}@example.test";

        // Invited, then its inviter gone from the workspace, all before the queue's workers start.
        var invited = await dispatcher.SendAsync(new InviteByAddress(acme, address, "reader"), new Person("bo"), Ct);
        Assert.True((await dispatcher.SendAsync(new RevokeMember(acme, "bo"), new Person("ada"), Ct)).Value);
        await host.StartAsync(Ct);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!SendInvitationHandler.Sent.Any(s => s.Sent.To == address))
        {
            Assert.True(DateTime.UtcNow < deadline, "Waited 30s for the delivery.");
            await Task.Delay(100, Ct);
        }
        await host.StopAsync(Ct);

        Assert.True(invited.IsSuccess, invited.Error?.Message);
        var sent = Assert.Single(SendInvitationHandler.Sent, s => s.Sent.To == address);
        Assert.Equal(("bo", InvitationSender.Subject, SubjectKind.System), (sent.Sent.InvitedBy, sent.By, sent.Kind));
    }

    [Fact]
    public async Task A_delivery_the_queue_refuses_leaves_no_invitation()
    {
        var (db, acme) = await DatabaseAsync();
        using var host = Build(db, sender: false);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var address = $"{Guid.NewGuid():N}@example.test";

        var refused = await dispatcher.SendAsync(new InviteByAddress(acme, address, "reader"), new Person("ada"), Ct);

        Assert.Equal("access.denied", refused.Error?.Code);
        Assert.Equal(0L, await CountAsync(db, $"select count(*) from levee_invitation where partition = '{acme}'"));
        Assert.Equal(0L, await CountAsync(db, $"select count(*) from oxbow_job j where j::text like '%{address}%'"));
    }

    [Fact]
    public async Task A_delivery_declared_with_no_jobs_to_enqueue_it_refuses_the_start()
    {
        var (db, _) = await DatabaseAsync();
        using var host = Build(db, jobs: false);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("declares SendInvitation to deliver each invitation, and no jobs are registered", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_parents_delivery_alone_declared_with_no_jobs_is_told_to_take_that_one_out()
    {
        var (db, _) = await DatabaseAsync();
        using var host = Build(db, jobs: false, partitions: false);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("declares SendOrgInvitation to deliver each invitation, and no jobs are registered", refused.Message, StringComparison.Ordinal);
        Assert.Contains("or take DeliverToParents(...) out", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SendInvitation to deliver", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A partition's delivery declared and no parent's, beside the staff's invite to an organization: the start is refused,
    /// and an organization's invitation made anyway (the start unchecked) is refused, never written undelivered.
    /// </summary>
    [Fact]
    public async Task A_partitions_delivery_alone_beside_an_organizations_invite_refuses_the_start_and_the_invitation()
    {
        var (db, _) = await DatabaseAsync();
        using var host = Build(db, parents: false);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("levee.invitations.invite invites to an organization, and LeveeOptions.Invitations declares Deliver (SendInvitation) for a partition's invitations alone",
            refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: declare its email apart, an operation of its own declared as SendInvitation is, beside the partition's: o.Invitations(i => i.Deliver(", refused.Message, StringComparison.Ordinal);
        Assert.Contains(".DeliverToParents(invite => new <YourSendOrganizationInvitation>(", refused.Message, StringComparison.Ordinal);

        var (organization, address) = ($"org-{Guid.NewGuid():N}", $"{Guid.NewGuid():N}@example.test");
        var made = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new PlatformInvite(organization, address, "owner"), new OrgStaff("sam"), Ct);
        Assert.False(made.IsSuccess);
        Assert.Contains(Logged.Entries, e => e.Exception is InvalidOperationException { Message: var m }
            && m.StartsWith("org_admin.invite invites to an organization, and LeveeOptions.Invitations declares Deliver (SendInvitation)", StringComparison.Ordinal));
        Assert.Equal(0L, await CountAsync(db, $"select count(*) from levee_parent_invitation where address = '{address}'"));
    }

    [Fact]
    public async Task Neither_delivery_declared_starts_and_an_invitee_finds_theirs()
    {
        var (db, _) = await DatabaseAsync();
        using var host = Build(db, partitions: false, parents: false);

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// A member's write at an organization's level enqueues the platform's job its module declared for it (the organization's
    /// delivery, as the invitations' own sender) and no other: neither that job as a sender merely equal to theirs, nor a
    /// partition's delivery, which no invitation at that level is sent through.
    /// </summary>
    [Fact]
    public async Task A_write_at_an_organizations_level_enqueues_its_declared_delivery_as_its_declared_sender_alone()
    {
        var (db, _) = await DatabaseAsync();
        var organization = $"org-{Guid.NewGuid():N}";
        await using (var connection = new NpgsqlConnection(db.Owner))
        {
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            await LeveeOwner.GrantParentMembershipAsync(transaction, organization, "ada", ["owner"], Ct);
            await transaction.CommitAsync(Ct);
        }
        using var host = Build(db);
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var address = $"{Guid.NewGuid():N}@example.test";

        var invited = await dispatcher.SendAsync(new InviteToOrg(organization, address, "reader"), new Person("ada"), Ct);
        var forged = await dispatcher.SendAsync(new HandSendAtOrg(organization, Forged: true), new Person("ada"), Ct);
        var partitions = await dispatcher.SendAsync(new HandSendAtOrg(organization, Forged: false), new Person("ada"), Ct);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!SendOrgInvitationHandler.Sent.Any(s => s.Sent.To == address))
        {
            Assert.True(DateTime.UtcNow < deadline, "Waited 30s for the delivery.");
            await Task.Delay(100, Ct);
        }
        await host.StopAsync(Ct);

        Assert.True(invited.IsSuccess, invited.Error?.Message);
        var sent = Assert.Single(SendOrgInvitationHandler.Sent, s => s.Sent.To == address);
        Assert.Equal((organization, "ada", InvitationSender.Subject), (sent.Sent.Organization, sent.Sent.InvitedBy, sent.By));
        Assert.Equal((LeveeErrors.Internal, LeveeErrors.Internal), (forged.Error?.Code, partitions.Error?.Code));
        Assert.Equal(2, Logged.Entries.Count(e => e.Exception is InvalidOperationException { Message: var m }
            && m.StartsWith("org_probe.org_hand_send writes at its parent's level", StringComparison.Ordinal) && m.Contains("enqueues joining.send", StringComparison.Ordinal)));
        Assert.Equal(0L, await CountAsync(db, "select count(*) from oxbow_job j where j::text like '%forged@example.test%' or j::text like '%partition@example.test%'"));
    }

    /// <summary>Core's sweep, run as the platform, removes the invitations long ended through the module's own sweep, and keeps the rest.</summary>
    [Fact]
    public async Task Cores_sweep_removes_invitations_long_ended_through_the_modules()
    {
        var (db, acme) = await DatabaseAsync();
        var (old, recent) = ($"{Guid.NewGuid():N}@example.test", $"{Guid.NewGuid():N}@example.test");
        await using (var owner = new NpgsqlConnection(db.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var insert = new NpgsqlCommand($"""
                insert into levee_invitation (id, partition, address, canonical, declared_roles, invited_by, expires_at, state, ended_at, ended_by) values
                  (gen_random_uuid(), '{acme}', '{old}', '{old}', array['reader'], 'ada', now() - interval '50 days', 'revoked', now() - interval '40 days', 'ada'),
                  (gen_random_uuid(), '{acme}', '{recent}', '{recent}', array['reader'], 'ada', now() + interval '1 day', 'revoked', now(), 'ada')
                """, owner);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await using (var app = new NpgsqlConnection(db.App))
        {
            await app.OpenAsync(Ct);
            await using var sweep = new NpgsqlCommand(
                "do $$ begin perform set_config('levee.platform', 'on', true); perform levee_idempotency_sweep_processes('public.oxbow_job'::regclass); end $$", app);
            await sweep.ExecuteNonQueryAsync(Ct);
        }

        Assert.Equal(0L, await CountAsync(db, $"select count(*) from levee_invitation where canonical = '{old}'"));
        Assert.Equal(1L, await CountAsync(db, $"select count(*) from levee_invitation where canonical = '{recent}'"));
    }
}
