using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>A member holds a set of roles in a partition, granted whole, and may do what any of them grants. As the runtime role.</summary>
public sealed partial class MembershipTests
{
    [Fact]
    public async Task A_member_holding_several_roles_is_admitted_by_what_any_of_them_grants_and_a_grant_replaces_the_set()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (ada, dee) = (new Person("ada"), new Person("dee"));

        var granted = await dispatcher.SendAsync(new GrantMember(Acme, "dee", "noter,reader,noter"), ada, Ct);
        var reads = await dispatcher.SendAsync(new ReadMemberNotes(Acme), dee, Ct);
        var writes = await dispatcher.SendAsync(new AddMemberNote(Acme, "by dee"), dee, Ct);
        var listed = await dispatcher.SendAsync(new ListMembers(Acme), new Person("bo"), Ct);
        var stored = await MembersAsync(db, Acme);
        var replaced = await dispatcher.SendAsync(new GrantMember(Acme, "dee", "reader"), ada, Ct);
        var writesAfter = await dispatcher.SendAsync(new AddMemberNote(Acme, "by dee again"), dee, Ct);

        Assert.True(granted.IsSuccess, granted.Error?.Message);
        // Shown as declared, the top role first; kept each once, in one order.
        Assert.Equal(new MemberSeen(2, "reader,noter"), reads.Value);
        Assert.True(writes.IsSuccess, writes.Error?.Message);
        Assert.Contains("dee:reader,noter", listed.Value.Select(m => $"{m.Subject}:{m.Role}"));
        Assert.Equal("ada:owner,bo:reader,dee:noter,reader", stored);
        Assert.True(replaced.IsSuccess, replaced.Error?.Message);
        Assert.Equal((LeveeErrors.RoleRefused, "None of the caller's roles here (reader) grants 'member.write'."), (writesAfter.Error?.Code, writesAfter.Error?.Message));
        Assert.Equal("ada:owner,bo:reader,dee:reader", await MembersAsync(db, Acme));
    }

    [Fact]
    public async Task A_grant_names_at_least_one_role_and_each_one_declared()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var ada = new Person("ada");

        var none = await dispatcher.SendAsync(new GrantMemberSet(Acme, "dee", []), ada, Ct);
        var undeclared = await dispatcher.SendAsync(new GrantMemberSet(Acme, "dee", ["reader", "admin"]), ada, Ct);
        var declared = await dispatcher.SendAsync(new GrantMemberSet(Acme, "dee", ["reader", "noter"]), ada, Ct);

        Assert.StartsWith("A membership holds at least one role: revoke it to take every role away.", none.Value, StringComparison.Ordinal);
        Assert.Equal(MembershipChecks.UndeclaredRole.Format("membership.grant_set", "admin", "owner, writer, reader, noter"), undeclared.Value);
        Assert.Equal("granted", declared.Value);
        Assert.Equal("ada:owner,bo:reader,dee:noter,reader", await MembersAsync(db, Acme));
    }

    [Fact]
    public async Task A_set_without_the_top_role_takes_it_only_where_another_holds_it()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (ada, bo) = (new Person("ada"), new Person("bo"));
        const string Initech = "initech";

        var last = await dispatcher.SendAsync(new GrantMember(Acme, "ada", "writer,reader"), ada, Ct);
        var second = await dispatcher.SendAsync(new GrantMember(Acme, "bo", "owner,reader"), ada, Ct);
        var stepsDown = await dispatcher.SendAsync(new GrantMember(Acme, "ada", "writer"), ada, Ct);
        var leavesLast = await dispatcher.SendAsync(new RevokeMember(Acme, "bo"), bo, Ct);
        var ownerless = await dispatcher.SendAsync(new GrantMember(Initech, "gus", "reader,writer"), new SystemPrincipal("provisioning"), Ct);
        var founded = await dispatcher.SendAsync(new GrantMember(Initech, "gus", "reader,owner"), new SystemPrincipal("provisioning"), Ct);

        Assert.Equal(LeveeErrors.LastOwner, last.Error?.Code);
        Assert.True(second.IsSuccess, second.Error?.Message);
        Assert.True(stepsDown.IsSuccess, stepsDown.Error?.Message);
        Assert.Equal(LeveeErrors.LastOwner, leavesLast.Error?.Code);
        Assert.Equal(LeveeErrors.LastOwner, ownerless.Error?.Code);
        Assert.True(founded.IsSuccess, founded.Error?.Message);
        Assert.Equal("ada:writer,bo:owner,reader", await MembersAsync(db, Acme));
        Assert.Equal("gus:owner,reader", await MembersAsync(db, Initech));
    }

    /// <summary>
    /// A member's write holds their row for share as it's pinned, so taking a role away from them waits for its commit, and the
    /// next call holds the set left.
    /// </summary>
    [Fact]
    public async Task Replacing_a_members_set_waits_for_a_write_one_of_its_roles_admitted()
    {
        var db = await DatabaseAsync();
        await BootstrapAsync(db.Owner, Acme, "dee", "noter");
        await OwnerAsync(db.Owner, $"update levee_membership set declared_roles = array['noter', 'reader'] where partition = '{Acme}' and subject = 'dee'");

        var (writing, writingTx) = await AsMemberAsync(db.App, "dee", Acme, pin: true);
        await using (writing)
        {
            await using var changer = new NpgsqlConnection(db.App);
            await changer.OpenAsync(Ct);
            await using var changing = await changer.BeginTransactionAsync(Ct);
            await ScalarAsync(changer, changing, $"select set_config('levee.scope', '{Acme}', true), set_config('levee.platform', 'off', true)");
            var replace = ScalarAsync(changer, changing, "select public.levee_membership_grant('dee', array['reader'], array[]::uuid[], 'owner')");
            await Task.Delay(200, Ct);
            Assert.False(replace.IsCompleted);
            await writingTx.CommitAsync(Ct);
            await replace;
            await changing.CommitAsync(Ct);
        }

        var (pinned, pinnedTx) = await AsMemberAsync(db.App, "dee", Acme, pin: false);
        await using (pinned)
        {
            Assert.Equal(new[] { "reader" }, await ScalarAsync(pinned, pinnedTx, "select o_roles from public.levee_membership_pin_inherited()"));
        }
    }
}
