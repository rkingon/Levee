using System.Net;
using System.Web;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee.IntegrationTests;

/// <summary>
/// Invite-only sign-in: a first sign-in makes an account only for the address it just proved where a pending invitation names it,
/// and anyone else is told who they proved they are, with nothing made; an account that exists signs in as it always did.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static void InviteOnly(SignInMethods m)
    {
        Codes(m);
        m.InviteOnly();
    }

    /// <summary>An invitation to <paramref name="address"/>, pending, in a partition of its own.</summary>
    private static async Task InvitedAsync(WebApplication app, Database db, string address)
    {
        var inviter = $"inviter-{Guid.NewGuid():N}";
        var partition = await PartitionAsync(db, inviter);
        var invited = await app.Services.GetRequiredService<Dispatcher>().SendAsync(new InviteByAddress(partition, address, "inviter"), new Person(inviter), Ct);
        Assert.True(invited.IsSuccess, invited.Error?.Code);
    }

    private static async Task<IdentityUser?> HeldByEmailAsync(WebApplication app, string address)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByEmailAsync(address);
    }

    [Fact]
    public async Task Under_invite_only_a_code_makes_an_account_only_for_an_invited_address_and_one_that_exists_signs_in_as_it_did()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, InviteOnly);
        var (invited, stranger) = (Address(), Address());
        await InvitedAsync(app, db, invited);

        using var strangers = Client(app);
        using (await SendCodeAsync(strangers, stranger))
        {
        }
        using var refused = await VerifyAsync(strangers, stranger);
        var told = await refused.Content.ReadAsStringAsync(Ct);
        using var inviteds = await CodeBrowserAsync(app, invited);
        var made = await HeldByEmailAsync(app, invited);
        // Its invitation accepted, nothing is pending to it: the account it made signs in as any account does.
        Assert.True((await app.Services.GetRequiredService<Dispatcher>().SendAsync(new JoinInvited(await InvitedPartitionAsync(app, made!.Id)), new Person(made.Id), Ct)).IsSuccess);
        using var returning = Client(app);
        using (await SendCodeAsync(returning, invited))
        {
        }
        using var again = await VerifyAsync(returning, invited);

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains($"{stranger} has no invitation here, so no account was made.", told, StringComparison.Ordinal);
        Assert.Null(await HeldByEmailAsync(app, stranger));
        Assert.NotNull(made);
        Assert.Equal("/", again.Headers.Location?.ToString());
    }

    /// <summary>The partition <paramref name="subject"/>'s one pending invitation is to.</summary>
    private static async Task<string> InvitedPartitionAsync(WebApplication app, string subject)
    {
        using var scope = app.Services.CreateScope();
        var addresses = await VerifiedAddresses.OfAsync(scope.ServiceProvider, new Person(subject), "test", Ct);
        var standing = await app.Services.GetRequiredService<Dispatcher>().MemberStandingAsync(subject, addresses, Ct);
        return Assert.Single(standing.Invitations).Partition;
    }

    [Fact]
    public async Task Under_invite_only_an_external_login_makes_an_account_only_for_the_invited_address_its_provider_vouches_for()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => { Vouching(m); m.InviteOnly(); }, services: TestProviderAdded);
        var invited = Address();
        await InvitedAsync(app, db, invited);
        var (wrong, unvouched, right) = (Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));

        using var wrongs = ExternalClient(app, wrong, $"Ada|ada.personal{Guid.NewGuid():N}@example.test|true");
        using var refused = await ExternalAsync(wrongs);
        var told = await refused.Content.ReadAsStringAsync(Ct);
        // A post of the page's own "new here" it never offered is refused too.
        using var forced = await PostAsync(wrongs, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(told)));
        using var anotherAccount = await PostAsync(wrongs, "Identity/Account/ExternalLogin", null, ("Provider", "Test"), ("Another", "true"), ("ReturnUrl", "/"));
        using var unvoucheds = ExternalClient(app, unvouched, $"Ada|{invited}|false");
        using var notVouched = await ExternalAsync(unvoucheds);
        using var rights = ExternalClient(app, right, $"Ada|{invited}|true");
        using var asked = await ExternalAsync(rights);
        var offered = await asked.Content.ReadAsStringAsync(Ct);
        using var made = await PostAsync(rights, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(offered)));

        Assert.Contains("has no invitation here, so no account was made.", told, StringComparison.Ordinal);
        Assert.Contains("Use another account", told, StringComparison.Ordinal);
        Assert.DoesNotContain("I'm new here", told, StringComparison.Ordinal);
        Assert.Contains("I have an account", told, StringComparison.Ordinal);
        Assert.Contains("has no invitation here", await forced.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Null(await HolderOfAsync(app, wrong));
        Assert.Equal(HttpStatusCode.Redirect, anotherAccount.StatusCode);
        Assert.Contains("has no invitation here", await notVouched.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Null(await HolderOfAsync(app, unvouched));
        Assert.Contains("I'm new here", offered, StringComparison.Ordinal);
        Assert.Equal("/", made.Headers.Location?.ToString());
        Assert.NotNull(await HolderOfAsync(app, right));
    }

    [Fact]
    public async Task Under_invite_only_a_login_whose_providers_trust_is_withdrawn_before_its_new_account_is_made_makes_none()
    {
        var db = await DatabaseAsync();
        var trusted = true;
        await using var app = await HostAsync(db, m => { Codes(m.ExternalLogins().EmailVouchedBy("Test", login => Volatile.Read(ref trusted) ? Vouched(login) : null)); m.InviteOnly(); },
            services: TestProviderAdded);
        var (invited, key) = (Address(), Guid.NewGuid().ToString("N"));
        await InvitedAsync(app, db, invited);

        using var http = ExternalClient(app, key, $"Ada|{invited}|true");
        using var asked = await ExternalAsync(http);
        var offered = await asked.Content.ReadAsStringAsync(Ct);
        Volatile.Write(ref trusted, false);
        using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(offered)));

        Assert.Contains("I'm new here", offered, StringComparison.Ordinal);
        Assert.Contains("has no invitation here", await made.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Null(await HolderOfAsync(app, key));
    }

    [Fact]
    public async Task Under_invite_only_a_first_party_verification_of_an_address_no_invitation_names_makes_no_account_and_says_why()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, InviteOnly);
        using var api = Client(app);
        var (stranger, invited) = (Address(), Address());
        await InvitedAsync(app, db, invited);

        var (session, verification) = await FirstVerifiedAsync(api, stranger);
        var (refused, why) = await FirstGrantAsync(api, verification, session);
        var (invitedSession, invitedVerification) = await FirstVerifiedAsync(api, invited);
        var (granted, _) = await FirstGrantAsync(api, invitedVerification, invitedSession);

        Assert.Equal(HttpStatusCode.BadRequest, refused);
        Assert.Equal("access_denied", Field(why, "error"));
        Assert.Equal("uninvited", Field(why, "levee_reason"));
        Assert.Null(await FirstPartyHolderAsync(app, stranger));
        Assert.Equal(HttpStatusCode.OK, granted);
        Assert.NotNull(await FirstPartyHolderAsync(app, invited));
    }

    [Fact]
    public async Task Invite_only_beside_guests_or_a_way_to_register_with_no_address_proved_refuses_the_start_and_with_codes_alone_starts()
    {
        var db = await DatabaseAsync();

        var guests = await Assert.ThrowsAnyAsync<Exception>(() => HostAsync(db, m => { Guests(m); m.InviteOnly(); }));
        var passkeys = await Assert.ThrowsAnyAsync<Exception>(() => HostAsync(db, m => m.Passkeys().InviteOnly()));
        await using var started = await HostAsync(db, InviteOnly);

        Assert.Contains("and starts guests (o.SignIn.Guests(...))", guests.Message, StringComparison.Ordinal);
        Assert.Contains("o.SignIn.Passkeys() registers an account by a name no code proves", passkeys.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_external_login_is_told_who_the_authorization_hints_and_asked_to_offer_every_account_for_another()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: s =>
            s.AddAuthentication().AddGoogle(google => (google.ClientId, google.ClientSecret) = ("google-client", "google-secret")));
        using var http = Client(app);
        var hinted = "/connect/authorize?client_id=web&response_type=code&login_hint=" + HttpUtility.UrlEncode("rod@d2.test");

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", hinted));
        using var unhinted = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        using var another = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", hinted), ("Another", "true"));

        var sent = HttpUtility.ParseQueryString(challenged.Headers.Location!.Query);
        Assert.StartsWith("https://accounts.google.com/", challenged.Headers.Location.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal("rod@d2.test", sent["login_hint"]);
        Assert.Null(sent["prompt"]);
        Assert.Null(HttpUtility.ParseQueryString(unhinted.Headers.Location!.Query)["login_hint"]);
        Assert.Equal("select_account", HttpUtility.ParseQueryString(another.Headers.Location!.Query)["prompt"]);
    }
}
