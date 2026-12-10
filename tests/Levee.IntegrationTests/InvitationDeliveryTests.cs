using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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

    /// <summary>The fixture's database, its Oxbow tables and all; a workspace of its own, owned by ada.</summary>
    private async Task<(Database Db, string Workspace)> DatabaseAsync()
    {
        var workspace = $"acme-{Guid.NewGuid():N}";
        await using var connection = new NpgsqlConnection(postgres.Owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await LeveeOwner.GrantMembershipAsync(transaction, workspace, "ada", "owner", Ct);
        await transaction.CommitAsync(Ct);
        return (new(postgres.Owner, postgres.App, postgres.Jobs), workspace);
    }

    private sealed class Restores : IJobPrincipals
    {
        public ValueTask<Principal> RestoreAsync(JobPrincipal job, CancellationToken ct) =>
            ValueTask.FromResult<Principal>(job.Member ? new Person(job.Subject) : job);
    }

    /// <summary>Every person; the platform's sender its delivery alone, unless it's withheld.</summary>
    [Refuses("access.denied")]
    private sealed class DeliveryAccess(bool sender) : IAccessPolicy
    {
        public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
            ValueTask.FromResult(request.Operation.Access == "member.deliver"
                ? sender && request.Principal is { Subject: InvitationSender.Subject, Kind: SubjectKind.System } ? null : Error.Forbidden("access.denied", "No.")
                : request.Principal is Person || (request.Operation.Access == "org.platform" && request.Principal is OrgStaff) ? null : Error.Forbidden("access.denied", "No."));
    }

    private static IHost Build(Database db, bool jobs = true, bool sender = true)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Membership(m => m
            .Role("owner", "member.read", "member.write", "member.admin")
            .Role("reader", "member.read")
            .Invitations(invite => new SendInvitation(invite.Id, invite.Address, invite.Partition, invite.Role, invite.InvitedBy))
            .ParentInvitations(invite => new SendInvitation(invite.Id, invite.Address, invite.Partition, invite.Role, invite.InvitedBy))));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<SampleDbContext>();
        if (jobs)
        {
            builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(db.Jobs), o => o.Queues["default"] = new QueueOptions { MaxWorkers = 2 }).AddLeveeJobs();
        }
        builder.Services.AddSingleton<IAccessPolicy>(new DeliveryAccess(sender));
        builder.Services.AddScoped<IJobPrincipals, Restores>();
        builder.Services.AddScoped<IVerifiedAddresses, ProbeAddresses>();
        return builder.Build();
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
    public async Task An_invitation_the_platform_makes_naming_an_organization_is_delivered_as_the_organizations_its_inviter_the_staff()
    {
        var (db, _) = await DatabaseAsync();
        using var host = Build(db);
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (organization, address) = ($"org-{Guid.NewGuid():N}", $"{Guid.NewGuid():N}@example.test");

        var invited = await dispatcher.SendAsync(new PlatformInvite(organization, address, "owner"), new OrgStaff("sam"), Ct);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!SendInvitationHandler.Sent.Any(s => s.Sent.To == address))
        {
            Assert.True(DateTime.UtcNow < deadline, "Waited 30s for the delivery.");
            await Task.Delay(100, Ct);
        }
        await host.StopAsync(Ct);

        Assert.True(invited.IsSuccess, invited.Error?.Message);
        var sent = Assert.Single(SendInvitationHandler.Sent, s => s.Sent.To == address);
        Assert.Equal(new SendInvitation(invited.Value, address, organization, "owner", "sam"), sent.Sent);
        Assert.Equal((InvitationSender.Subject, SubjectKind.System), (sent.By, sent.Kind));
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
}
