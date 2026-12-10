using System.Net;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// The sign-in decision is asked with the person's memberships and the invitations pending to their verified addresses, read
/// as they are each time it's asked, and with the session the tokens it issues carry.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static async Task ConfirmedAsync(WebApplication app, string subject, string email)
    {
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var user = (await users.FindByIdAsync(subject))!;
        user.Email = email;
        user.EmailConfirmed = true;
        Assert.True((await users.UpdateAsync(user)).Succeeded);
    }

    private static DecideSignIn LastAsked(string subject, string client) => Staffing.Asked[subject].Last(d => d.Client == client);

    [Fact]
    public async Task A_web_only_members_sign_into_admits_an_invitee_before_their_first_membership_and_a_member_after()
    {
        var db = await DatabaseAsync();
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.WebClientAsync(source, "members", "members-secret", new Uri(Web), new Uri("https://members.test/signout-callback-oidc"), Ct);
        }
        await using var app = await HostAsync(db, m => Decided(m.Passwords()));
        var ivy = await UserAsync(app, "ivy.members@example.test", "Correct-horse-41");
        await ConfirmedAsync(app, ivy, "ivy.members@example.test");
        using var http = Client(app);
        await PasswordAsync(http, "ivy.members@example.test", "Correct-horse-41");

        var stranger = await AuthorizedAsync(http, "members");
        var inviter = $"inviter-{Guid.NewGuid():N}";
        var partition = await PartitionAsync(db, inviter);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        Assert.True((await dispatcher.SendAsync(new InviteByAddress(partition, "Ivy.Members@example.test", "inviter"), new Person(inviter), Ct)).IsSuccess);
        var invited = await AuthorizedAsync(http, "members");
        var whenInvited = LastAsked(ivy, "members");
        Assert.True((await dispatcher.SendAsync(new JoinInvited(partition), new Person(ivy), Ct)).IsSuccess);
        var refreshed = await RefreshedAsync(http, invited, "members");
        var whenMember = LastAsked(ivy, "members");

        Assert.Equal("access_denied", Error(stranger));
        Assert.True(invited.TryGetProperty("access_token", out _), invited.ToString());
        Assert.Equal([$"invited:{partition}:inviter"], whenInvited.Standing);
        Assert.True(refreshed.TryGetProperty("access_token", out _), refreshed.ToString());
        Assert.Equal([$"member:{partition}:inviter"], whenMember.Standing);
        // The session it's asked with is the one the tokens carry, the same at the refresh.
        Assert.Equal(IdClaims(invited).GetProperty("sid").GetString(), whenInvited.Session);
        Assert.Equal(whenInvited.Session, whenMember.Session);
    }
}
