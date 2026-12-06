using Examples.Contracts;
using Examples.Host;
using Levee;
using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Examples.Tests;

/// <summary>A person in several tenants: its memberships decide where it may work, and an owner adds others.</summary>
[Collection(PipelineFixture.Name)]
public sealed class MembersTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private async Task FirstOwnerAsync(string tenant, string subject)
    {
        await using var owner = new NpgsqlConnection(pipeline.Owner);
        await owner.OpenAsync(Ct);
        await using var transaction = await owner.BeginTransactionAsync(Ct);
        await LeveeOwner.GrantMembershipAsync(transaction, tenant, subject, "owner", Ct);
        await transaction.CommitAsync(Ct);
    }

    [Fact]
    public async Task An_owner_adds_a_member_who_then_works_there_and_nowhere_else()
    {
        var (acme, globex) = ($"acme-{Guid.NewGuid():N}", $"globex-{Guid.NewGuid():N}");
        var (ada, bo) = (new Person($"ada-{Guid.NewGuid():N}"), new Person($"bo-{Guid.NewGuid():N}"));
        await FirstOwnerAsync(acme, ada.Subject);
        await FirstOwnerAsync(globex, ada.Subject);

        var before = await Dispatcher.SendAsync(new MyTenants(), bo, Ct);
        var invited = await Dispatcher.SendAsync(new InviteMember(acme, bo.Subject, MemberRole.Member), ada, Ct);
        var byMember = await Dispatcher.SendAsync(new InviteMember(acme, $"cy-{Guid.NewGuid():N}", MemberRole.Owner), bo, Ct);
        var elsewhere = await Dispatcher.SendAsync(new InviteMember(globex, bo.Subject, MemberRole.Owner), bo, Ct);
        var after = await Dispatcher.SendAsync(new MyTenants(), bo, Ct);
        var adas = await Dispatcher.SendAsync(new MyTenants(), ada, Ct);

        Assert.Empty(before.Value);
        Assert.True(invited.IsSuccess, invited.Error?.Message);
        Assert.Equal((ErrorKind.Forbidden, LeveeErrors.RoleRefused), (byMember.Error!.Kind, byMember.Error.Code));
        Assert.Equal((ErrorKind.Forbidden, LeveeErrors.NotAMember), (elsewhere.Error!.Kind, elsewhere.Error.Code));
        Assert.Equal([new MyTenant(acme, "member")], after.Value);
        Assert.Equal([new MyTenant(acme, "owner"), new MyTenant(globex, "owner")], adas.Value.OrderBy(t => t.Tenant, StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_last_owner_stays()
    {
        var tenant = $"acme-{Guid.NewGuid():N}";
        var ada = new Person($"ada-{Guid.NewGuid():N}");
        await FirstOwnerAsync(tenant, ada.Subject);

        var demoted = await Dispatcher.SendAsync(new InviteMember(tenant, ada.Subject, MemberRole.Member), ada, Ct);

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.LastOwner), (demoted.Error!.Kind, demoted.Error.Code));
    }
}
