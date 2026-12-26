using System.Net;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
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

    [Fact]
    public async Task An_acceptance_committing_while_standing_is_read_shows_the_invitation_or_the_membership_never_neither()
    {
        var db = await DatabaseAsync();
        var accept = new AcceptingAsInvitationsAreRead();
        await using var app = await HostAsync(db, services: s => s.ConfigureDbContext<Sample.Adapters.SampleDbContext>((_, o) => o.AddInterceptors(accept)));
        var ivy = await UserAsync(app, "ivy.snapshot@example.test", "Correct-horse-41");
        await ConfirmedAsync(app, ivy, "ivy.snapshot@example.test");
        var inviter = $"inviter-{Guid.NewGuid():N}";
        var partition = await PartitionAsync(db, inviter);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        Assert.True((await dispatcher.SendAsync(new InviteByAddress(partition, "ivy.snapshot@example.test", "inviter"), new Person(inviter), Ct)).IsSuccess);
        var (organization, invitedTo) = ($"org-{Guid.NewGuid():N}", $"org-{Guid.NewGuid():N}");
        string volatility;
        await using (var owner = new NpgsqlConnection(db.Owner))
        {
            await owner.OpenAsync(Ct);
            await using (var transaction = await owner.BeginTransactionAsync(Ct))
            {
                await LeveeOwner.GrantParentMembershipAsync(transaction, organization, ivy, ["owner"], Ct);
                await transaction.CommitAsync(Ct);
            }
            await using var invite = new NpgsqlCommand(
                "insert into levee_parent_invitation (id, parent, address, canonical, declared_roles, invited_by, expires_at) values ($1, $2, $3, $4, array['reader'], 'inviter', now() + interval '7 days')", owner);
            invite.Parameters.AddWithValue(Guid.CreateVersion7());
            invite.Parameters.AddWithValue(invitedTo);
            invite.Parameters.AddWithValue("ivy.snapshot@example.test");
            invite.Parameters.AddWithValue(Addresses.Canonical("ivy.snapshot@example.test")!);
            await invite.ExecuteNonQueryAsync(Ct);
            await using var stable = new NpgsqlCommand("select provolatile::text from pg_proc where oid = 'levee_invitation_standing(text[])'::regprocedure", owner);
            volatility = (string)(await stable.ExecuteScalarAsync(Ct))!;
        }

        accept.Arm(() => dispatcher.SendAsync(new JoinInvited(partition), new Person(ivy), Ct));
        var standing = await dispatcher.MemberStandingAsync(ivy, [Addresses.Canonical("ivy.snapshot@example.test")!], Ct);

        // The read's one snapshot was taken as it opened, before the acceptance committed: the invitation, not the membership.
        Assert.True(accept.Accepted is { IsSuccess: true });
        Assert.Equal([$"{ScopeLevel.Parent}:{organization}"], standing.Memberships.Select(m => $"{m.Level}:{m.Partition}"));
        Assert.Equal([$"{ScopeLevel.Parent}:{invitedTo}", $"{ScopeLevel.Partition}:{partition}"],
            standing.Invitations.Select(i => $"{i.Level}:{i.Partition}").Order(StringComparer.Ordinal));
        // One statement, memberships and invitations, partitions' and parents', so the snapshot is one whatever the isolation level;
        // the invitations' function stable, so its arms read that statement's snapshot rather than one of their own.
        Assert.All(["levee_membership_mine()", "levee_parent_membership_mine()", "levee_invitation_standing("],
            read => Assert.Contains(read, accept.Read, StringComparison.Ordinal));
        Assert.Equal("s", volatility);
    }

    /// <summary>The invitee's acceptance, committed as the standing's read of invitations is about to run, once.</summary>
    private sealed class AcceptingAsInvitationsAreRead : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        private Func<Task<Result<string>>>? _accept;

        public Result<string>? Accepted { get; private set; }

        /// <summary>The statement that read the invitations, as Postgres was sent it.</summary>
        public string? Read { get; private set; }

        public void Arm(Func<Task<Result<string>>> accept) => _accept = accept;

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("levee_invitation_standing", StringComparison.Ordinal) && Interlocked.Exchange(ref _accept, null) is { } accept)
            {
                Read = command.CommandText;
                Accepted = await accept();
            }
            return result;
        }
    }
}
