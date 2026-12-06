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
/// An invitation's delivery is the app's own operation, enqueued as a job with the invitation, as its inviter: sent only if the
/// invitation commits, and never written when the queue refuses it.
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

    /// <summary>Every person, but one who may not have an invitation sent.</summary>
    [Refuses("access.denied")]
    private sealed class DeliveryAccess : IAccessPolicy
    {
        public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
            ValueTask.FromResult(request.Principal is Person { Subject: not "mute" } || (request.Principal is Person && request.Operation.Access != "member.deliver")
                ? null
                : Error.Forbidden("access.denied", "No."));
    }

    private static IHost Build(Database db, bool jobs = true)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Membership(m => m
            .Role("owner", "member.read", "member.write", "member.admin")
            .Role("reader", "member.read")
            .Invitations(invite => new SendInvitation(invite.Id, invite.Address, invite.Partition, invite.Role))));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<SampleDbContext>();
        if (jobs)
        {
            builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(db.Jobs), o => o.Queues["default"] = new QueueOptions { MaxWorkers = 2 }).AddLeveeJobs();
        }
        builder.Services.AddSingleton<IAccessPolicy, DeliveryAccess>();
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
    public async Task An_invitation_is_delivered_by_the_apps_operation_as_its_inviter_once_it_commits()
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
            Assert.Equal(new SendInvitation(invited.Value.Id, address, acme, "reader"), s.Sent);
            Assert.Equal("ada", s.By);
        });
        // The audit keeps neither the invitation's address nor its delivery's.
        Assert.Equal(0L, await CountAsync(db, $"select count(*) from levee_audit where input::text like '%{address}%' or coalesce(result::text, '') like '%{address}%'"));
        Assert.Equal(4L, await CountAsync(db, $"select count(*) from levee_audit where operation in ('joining.invite', 'joining.send_invitation') and (scope = '{acme}' or scope is null and input::text like '%{invited.Value.Id}%')"));
    }

    [Fact]
    public async Task A_delivery_the_queue_refuses_leaves_no_invitation()
    {
        var (db, acme) = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        Assert.True((await dispatcher.SendAsync(new GrantMember(acme, "mute", "owner"), new Person("ada"), Ct)).IsSuccess);
        var address = $"{Guid.NewGuid():N}@example.test";

        var refused = await dispatcher.SendAsync(new InviteByAddress(acme, address, "reader"), new Person("mute"), Ct);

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
