using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// An invitation carries a set of roles, and accepting holds the person every pending invitation's to their addresses, claimed
/// once, so the invitations granted are the ones accepted. As the runtime role.
/// </summary>
public sealed partial class JoiningTests
{
    [Fact]
    public async Task Every_pending_invitation_to_a_persons_addresses_is_accepted_together_holding_the_roles_they_name()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var dee = new Person(Unique("dee"));
        var (work, home) = ($"{dee.Subject}@work.test", $"{dee.Subject}@home.test");
        ProbeAddresses.Confirmed[dee.Subject] = [work, home];

        var toWork = await dispatcher.SendAsync(new InviteByAddress(Acme, work, "reader,inviter"), new Person("ada"), Ct);
        var toHome = await dispatcher.SendAsync(new InviteByAddress(Acme, home, "writer"), new Person("ada"), Ct);
        var accepted = await dispatcher.SendAsync(new AcceptInvitation(Acme), dee, Ct);
        var listed = await dispatcher.SendAsync(new ListInvitations(Acme), new Person("ada"), Ct);

        Assert.Equal("inviter,reader", toWork.Value.Role);
        Assert.True(toHome.IsSuccess, toHome.Error?.Message);
        Assert.Equal(new MemberSeen(2, "writer,inviter,reader"), accepted.Value);
        Assert.Equal($"ada:owner,{dee.Subject}:inviter,reader,writer", await MembersAsync(db, Acme));
        Assert.Equal([InviteState.Accepted, InviteState.Accepted], listed.Value.Select(i => i.State));
    }

    [Fact]
    public async Task The_top_role_a_second_invitation_names_owns_a_partition_and_a_refusal_leaves_every_invitation_pending()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var provisioning = new SystemPrincipal("provisioning");
        var (owned, unowned, dee) = (Unique("owned"), Unique("unowned"), new Person(Unique("dee")));
        var (work, home) = ($"{dee.Subject}@work.test", $"{dee.Subject}@home.test");
        ProbeAddresses.Confirmed[dee.Subject] = [work, home];
        foreach (var (partition, second) in new[] { (owned, "owner"), (unowned, "writer") })
        {
            Assert.True((await dispatcher.SendAsync(new InviteByAddress(partition, work, "reader"), provisioning, Ct)).IsSuccess);
            Assert.True((await dispatcher.SendAsync(new InviteByAddress(partition, home, second), provisioning, Ct)).IsSuccess);
        }

        var owns = await dispatcher.SendAsync(new AcceptInvitation(owned), dee, Ct);
        var refused = await dispatcher.SendAsync(new AcceptInvitation(unowned), dee, Ct);
        var pending = await dispatcher.SendAsync(new MyInvitations(), dee, Ct);

        Assert.Equal(new MemberSeen(0, "owner,reader"), owns.Value);
        Assert.Equal(LeveeErrors.LastOwner, refused.Error?.Code);
        Assert.Equal("", await MembersAsync(db, unowned));
        Assert.Equal([$"{unowned}:reader", $"{unowned}:writer"], pending.Value.Select(i => $"{i.Workspace}:{i.Role}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_member_already_keeps_their_roles_and_every_invitation_to_them_is_accepted()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (ada, bo) = (new Person("ada"), new Person(Unique("bo")));
        var (work, home) = ($"{bo.Subject}@work.test", $"{bo.Subject}@home.test");
        ProbeAddresses.Confirmed[bo.Subject] = [work, home];
        Assert.True((await dispatcher.SendAsync(new GrantMember(Acme, bo.Subject, "reader"), ada, Ct)).IsSuccess);
        await dispatcher.SendAsync(new InviteByAddress(Acme, work, "writer"), ada, Ct);
        await dispatcher.SendAsync(new InviteByAddress(Acme, home, "owner"), ada, Ct);

        var accepted = await dispatcher.SendAsync(new AcceptInvitation(Acme), bo, Ct);
        var listed = await dispatcher.SendAsync(new ListInvitations(Acme), ada, Ct);

        Assert.Equal(new MemberSeen(2, "reader"), accepted.Value);
        Assert.Equal([InviteState.Accepted, InviteState.Accepted], listed.Value.Select(i => i.State));
        Assert.Equal($"ada:owner,{bo.Subject}:reader", await MembersAsync(db, Acme));
    }

    /// <summary>An inviter holds what their roles here grant together: an invitation within that is made, one beyond it is refused.</summary>
    [Fact]
    public async Task An_invitation_grants_no_more_than_the_inviters_roles_here_grant_together()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (ivy, jo) = (new Person(Unique("ivy")), new Person(Unique("jo")));
        Assert.True((await dispatcher.SendAsync(new GrantMember(Acme, ivy.Subject, "inviter,writer"), new Person("ada"), Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new GrantMember(Acme, jo.Subject, "inviter,reader"), new Person("ada"), Ct)).IsSuccess);

        // The top role's words are inviter's and writer's between them.
        var together = await dispatcher.SendAsync(new InviteByAddress(Acme, "a@example.test", "owner"), ivy, Ct);
        var beyond = await dispatcher.SendAsync(new InviteByAddress(Acme, "b@example.test", "reader,writer"), jo, Ct);

        Assert.True(together.IsSuccess, together.Error?.Message);
        Assert.Equal((LeveeErrors.AccessBeyondIssuer, "The caller doesn't hold 'member.write', so it can't invite as writer, which grants it."),
            (beyond.Error?.Code, beyond.Error?.Message));
    }

    /// <summary>A role an invitation names that the app no longer declares grants nothing; one naming only such roles invites no one.</summary>
    [Fact]
    public async Task A_role_no_longer_declared_is_left_out_and_an_invitation_naming_only_such_is_none()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (dee, eve) = (new Person(Unique("dee")), new Person(Unique("eve")));
        ProbeAddresses.Confirmed[dee.Subject] = [$"{dee.Subject}@example.test"];
        ProbeAddresses.Confirmed[eve.Subject] = [$"{eve.Subject}@example.test"];
        await OwnerAsync(db.Owner, $"""
            insert into levee_invitation (id, partition, address, canonical, declared_roles, invited_by, expires_at) values
              (gen_random_uuid(), '{Acme}', '{dee.Subject}@example.test', '{Addresses.Canonical($"{dee.Subject}@example.test")}', array['retired', 'reader'], 'ada', now() + interval '7 days'),
              (gen_random_uuid(), '{Acme}', '{eve.Subject}@example.test', '{Addresses.Canonical($"{eve.Subject}@example.test")}', array['retired'], 'ada', now() + interval '7 days');
            """);

        var mixed = await dispatcher.SendAsync(new AcceptInvitation(Acme), dee, Ct);
        var retired = await dispatcher.SendAsync(new AcceptInvitation(Acme), eve, Ct);

        Assert.Equal(new MemberSeen(2, "reader"), mixed.Value);
        Assert.Equal(LeveeErrors.Uninvited, retired.Error?.Code);
        Assert.Equal("pending", await OwnerScalarAsync(db, $"select state from levee_invitation where address = '{eve.Subject}@example.test'"));
    }

    /// <summary>
    /// An acceptance claims the invitations it grants as it reads them: a refresh of one waits for it, a decline of one finds it
    /// accepted, and one made for another of the person's addresses meanwhile stays pending.
    /// </summary>
    [Fact]
    public async Task An_acceptance_grants_exactly_the_invitations_it_claimed()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var dee = new Person(Unique("dee"));
        var (work, home, phone) = ($"{dee.Subject}@work.test", $"{dee.Subject}@home.test", "+15550100123");
        ProbeAddresses.Confirmed[dee.Subject] = [work, home, phone];
        var (workKey, homeKey) = (Addresses.Canonical(work)!, Addresses.Canonical(home)!);
        await dispatcher.SendAsync(new InviteByAddress(Acme, work, "reader"), new Person("ada"), Ct);
        var toHome = await dispatcher.SendAsync(new InviteByAddress(Acme, home, "writer"), new Person("ada"), Ct);

        await using var accepting = new NpgsqlConnection(db.App);
        await using var refreshing = new NpgsqlConnection(db.App);
        await using var declining = new NpgsqlConnection(db.App);
        foreach (var connection in new[] { accepting, refreshing, declining })
        {
            await connection.OpenAsync(Ct);
        }
        await using var accept = await accepting.BeginTransactionAsync(Ct);
        await RunAsync(accepting, accept, $"""
            select set_config('levee.membered', 'on', true), set_config('levee.subject', '{dee.Subject}', true),
              set_config('levee.scope', '{Acme}', true), set_config('levee.joining', 'invited', true)
            """);
        var granted = await RunAsync(accepting, accept,
            $"select array_to_string(o_roles, ',') from levee_invitation_accept(array['{workKey}', '{homeKey}', '{phone}'], array['owner', 'writer', 'inviter', 'reader'], 'owner')");
        await dispatcher.SendAsync(new InviteByAddress(Acme, phone, "inviter"), new Person("ada"), Ct);
        await using var refresh = await refreshing.BeginTransactionAsync(Ct);
        await RunAsync(refreshing, refresh, $"select set_config('levee.scope', '{Acme}', true), set_config('levee.platform', 'off', true)");
        var refreshed = RunAsync(refreshing, refresh, $"select levee_invitation_slot('{workKey}')");
        await using var decline = await declining.BeginTransactionAsync(Ct);
        await RunAsync(declining, decline, $"select set_config('levee.membered', 'on', true), set_config('levee.subject', '{dee.Subject}', true)");
        var declined = RunAsync(declining, decline, $"select levee_invitation_decline('{toHome.Value.Id}', array['{homeKey}'])");
        await Task.Delay(200, Ct);
        Assert.False(refreshed.IsCompleted || declined.IsCompleted);
        await accept.CommitAsync(Ct);

        Assert.Equal("reader,writer", granted);
        Assert.Equal(DBNull.Value, await refreshed);
        Assert.Equal(false, await declined);
        await refresh.RollbackAsync(Ct);
        await decline.RollbackAsync(Ct);
        Assert.Equal($"ada:owner,{dee.Subject}:reader,writer", await MembersAsync(db, Acme));
        Assert.Equal([$"{Acme}:inviter"], (await dispatcher.SendAsync(new MyInvitations(), dee, Ct)).Value.Select(i => $"{i.Workspace}:{i.Role}"));
    }

    /// <summary>An invitation that lapses while its acceptance waits for the partition's turn grants nothing and stays as it was.</summary>
    [Fact]
    public async Task An_invitation_that_expires_while_its_acceptance_waits_for_the_turn_grants_nothing()
    {
        var db = await DatabaseAsync();
        var eve = Unique("eve");
        var canonical = Addresses.Canonical($"{eve}@example.test")!;
        await OwnerAsync(db.Owner, $"""
            insert into levee_invitation (id, partition, address, canonical, declared_roles, invited_by, expires_at) values
              (gen_random_uuid(), '{Acme}', '{eve}@example.test', '{canonical}', array['reader'], 'ada', clock_timestamp() + interval '2 seconds');
            """);
        await using var holding = new NpgsqlConnection(db.App);
        await using var accepting = new NpgsqlConnection(db.App);
        await holding.OpenAsync(Ct);
        await accepting.OpenAsync(Ct);
        await using var hold = await holding.BeginTransactionAsync(Ct);
        await RunAsync(holding, hold, $"select set_config('levee.scope', '{Acme}', true), set_config('levee.platform', 'off', true)");
        await RunAsync(holding, hold, "select true from levee_membership_grant('zed', array['reader'], array[]::uuid[], 'owner')");
        await using var accept = await accepting.BeginTransactionAsync(Ct);
        await RunAsync(accepting, accept, $"""
            select set_config('levee.membered', 'on', true), set_config('levee.subject', '{eve}', true),
              set_config('levee.scope', '{Acme}', true), set_config('levee.joining', 'invited', true)
            """);
        var accepted = RunAsync(accepting, accept, $"select o_roles from levee_invitation_accept(array['{canonical}'], array['owner', 'writer', 'inviter', 'reader'], 'owner')");
        await Task.Delay(3000, Ct);
        Assert.False(accepted.IsCompleted);
        await hold.RollbackAsync(Ct);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => accepted);
        Assert.Equal("LV003", refused.SqlState);
        await accept.RollbackAsync(Ct);
        Assert.Equal("pending", await OwnerScalarAsync(db, $"select state from levee_invitation where canonical = '{canonical}'"));
    }

    private static async Task<object?> RunAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        return await command.ExecuteScalarAsync(Ct);
    }
}
