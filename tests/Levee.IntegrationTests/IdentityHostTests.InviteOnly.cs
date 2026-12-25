using System.Net;
using System.Text.RegularExpressions;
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

    private static async Task<Guid> GrantedAsync(WebApplication app, IOperation<StaffSeen> grant)
    {
        var granted = await app.Services.GetRequiredService<Dispatcher>().SendAsync(grant, PlatformAdmin, Ct);
        Assert.True(granted.IsSuccess, granted.Error?.Code);
        return granted.Value.Id;
    }

    /// <summary>The grant <paramref name="subject"/> is matched to by the addresses their account holds, as their next sign-in's decision matches it.</summary>
    private static async Task<Guid?> StaffMatchedAsync(WebApplication app, string subject)
    {
        using var scope = app.Services.CreateScope();
        var addresses = await VerifiedAddresses.OfAsync(scope.ServiceProvider, new Person(subject), "test", Ct);
        return await app.Services.GetRequiredService<StaffUnit>().MatchAsync(subject, addresses, Ct);
    }

    private static async Task<string> CodeRefusedAsync(WebApplication app, string address)
    {
        using var http = Client(app);
        using (await SendCodeAsync(http, address))
        {
        }
        using var refused = await VerifyAsync(http, address);
        return await refused.Content.ReadAsStringAsync(Ct);
    }

    /// <summary>A wrong code for <paramref name="address"/>: its status and its error, which say nothing of who the address is.</summary>
    private static async Task<(HttpStatusCode Status, string Error)> WrongCodeAsync(WebApplication app, string address)
    {
        using var http = Client(app);
        using (await SendCodeAsync(http, address))
        {
        }
        using var wrong = await VerifyAsync(http, address, Outbox.Last(address) == "000000" ? "111111" : "000000");
        var page = await wrong.Content.ReadAsStringAsync(Ct);
        return (wrong.StatusCode, string.Join(" ", Regex.Matches(page, "role=\"alert\"[^>]*>([^<]+)<").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value).Trim()).Where(t => t.Length > 0)));
    }

    [Fact]
    public async Task Under_invite_only_a_live_staff_grant_admits_a_new_account_for_an_address_it_would_match_and_then_matches_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, InviteOnly, staff: true);
        var domain = $"staff{Guid.NewGuid():N}.test";
        var (kim, lee, byAddress, revoked, taken, stranger) = ($"kim@{domain}", $"lee@{domain}", Address(), Address(), Address(), Address());
        var domainGrant = await GrantedAsync(app, new GrantStaffDomain(domain));
        var addressGrant = await GrantedAsync(app, new GrantStaff(byAddress));
        await StaffRevokedAsync(app, await GrantedAsync(app, new GrantStaff(revoked)));
        await GrantedAsync(app, new GrantStaff(taken));
        await app.Services.GetRequiredService<StaffUnit>().MatchAsync($"another-{Guid.NewGuid():N}", [Addresses.Canonical(taken)!], Ct);

        // A code's send says nothing of a grant: it answers a granted address as any other.
        using var sending = Client(app);
        using var strangers = Client(app);
        using var grantedSend = await SendCodeAsync(sending, kim);
        using var strangerSend = await SendCodeAsync(strangers, stranger);
        using (await CodeBrowserAsync(app, kim))
        {
        }
        using (await CodeBrowserAsync(app, byAddress))
        {
        }
        using var api = Client(app);
        var (session, verification) = await FirstVerifiedAsync(api, lee);
        var (firstParty, tokens) = await FirstGrantAsync(api, verification, session);
        var refused = new[] { await CodeRefusedAsync(app, revoked), await CodeRefusedAsync(app, taken), await CodeRefusedAsync(app, stranger) };
        var wrongStranger = Address();
        var (grantedWrong, strangerWrong) = (await WrongCodeAsync(app, $"ann@{domain}"), await WrongCodeAsync(app, wrongStranger));
        var (grantedWrongHeld, strangerWrongHeld) = (await HeldByEmailAsync(app, $"ann@{domain}"), await HeldByEmailAsync(app, wrongStranger));
        var kimMatched = await StaffMatchedAsync(app, (await HeldByEmailAsync(app, kim))!.Id);
        var who = await WhoAsync(api, tokens);
        // With no decision declared, the grant admits the account and issues no staff token.
        await StaffRevokedAsync(app, domainGrant);
        var afterRevoked = await WhoAsync(api, tokens);

        Assert.Equal((grantedSend.StatusCode, grantedSend.Headers.Location?.ToString().Split('?')[0]), (strangerSend.StatusCode, strangerSend.Headers.Location?.ToString().Split('?')[0]));
        Assert.Equal(strangerWrong, grantedWrong);
        Assert.Contains("That code isn't right.", grantedWrong.Error, StringComparison.Ordinal);
        Assert.Null(grantedWrongHeld);
        Assert.Null(strangerWrongHeld);
        Assert.Equal(("Person", (await FirstPartyHolderAsync(app, lee))!.Id), (who.Kind, who.Subject));
        Assert.Equal(who.Subject, afterRevoked.Subject);
        Assert.Equal(addressGrant, await StaffMatchedAsync(app, (await HeldByEmailAsync(app, byAddress))!.Id));
        Assert.Equal(HttpStatusCode.OK, firstParty);
        Assert.Equal(domainGrant, kimMatched);
        Assert.All(refused, told => Assert.Contains("has no invitation here, so no account was made.", told, StringComparison.Ordinal));
        Assert.Null(await HeldByEmailAsync(app, revoked));
        Assert.Null(await HeldByEmailAsync(app, taken));
        Assert.Null(await HeldByEmailAsync(app, stranger));
    }

    [Fact]
    public async Task Under_invite_only_a_staff_grant_admits_no_one_where_the_app_no_longer_declares_staff()
    {
        var db = await DatabaseAsync();
        var domain = $"staff{Guid.NewGuid():N}.test";
        await using (var granting = await HostAsync(db, InviteOnly, staff: true))
        {
            await GrantedAsync(granting, new GrantStaffDomain(domain));
        }
        await using var app = await HostAsync(db, InviteOnly);

        var told = await CodeRefusedAsync(app, $"kim@{domain}");

        Assert.Contains("has no invitation here, so no account was made.", told, StringComparison.Ordinal);
        Assert.Null(await HeldByEmailAsync(app, $"kim@{domain}"));
    }

    [Fact]
    public async Task Under_invite_only_a_google_only_login_vouching_a_granted_address_makes_its_account_which_the_grant_then_matches()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => m.ExternalLogins().EmailVouchedBy("Test", Vouched).NewWithoutAsking("Test").InviteOnly(), services: TestProviderAdded, staff: true);
        var domain = $"staff{Guid.NewGuid():N}.test";
        var grant = await GrantedAsync(app, new GrantStaffDomain(domain));
        var (kim, unvouched, unkept) = (Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));

        using var kims = ExternalClient(app, kim, $"Kim|kim@{domain}|true");
        using var made = await ExternalAsync(kims);
        using var unvoucheds = ExternalClient(app, unvouched, $"Ann|ann@{domain}|false");
        using var notVouched = await ExternalAsync(unvoucheds);
        // An answer too large to keep vouches for nothing at the next match, so it admits nothing now.
        using var unkepts = ExternalClient(app, unkept, $"Bo|bo@{domain}|true|pad:160");
        using var notKept = await ExternalAsync(unkepts);
        // So does an invitation's: an account it admitted would never be matched to it.
        var (invited, invitedUnkept) = (Address(), Guid.NewGuid().ToString("N"));
        await InvitedAsync(app, db, invited);
        using var invitedUnkepts = ExternalClient(app, invitedUnkept, $"Cy|{invited}|true|pad:160");
        using var invitedNotKept = await ExternalAsync(invitedUnkepts);

        Assert.Equal("/", made.Headers.Location?.ToString());
        Assert.Equal(grant, await StaffMatchedAsync(app, (await HolderOfAsync(app, kim))!));
        Assert.Contains("has no invitation here", await notVouched.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Null(await HolderOfAsync(app, unvouched));
        Assert.Null(await HolderOfAsync(app, unkept));
        Assert.Null(await HolderOfAsync(app, invitedUnkept));
    }

    [Fact]
    public async Task Under_invite_only_a_staff_grant_revoked_before_new_here_is_posted_makes_no_account()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => { Vouching(m); m.InviteOnly(); }, services: TestProviderAdded, staff: true);
        var (address, key) = (Address(), Guid.NewGuid().ToString("N"));
        var grant = await GrantedAsync(app, new GrantStaff(address));

        using var http = ExternalClient(app, key, $"Kim|{address}|true");
        using var asked = await ExternalAsync(http);
        var offered = await asked.Content.ReadAsStringAsync(Ct);
        await StaffRevokedAsync(app, grant);
        using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(offered)));

        Assert.Contains("I'm new here", offered, StringComparison.Ordinal);
        Assert.Contains("has no invitation here", await made.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Null(await HolderOfAsync(app, key));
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
