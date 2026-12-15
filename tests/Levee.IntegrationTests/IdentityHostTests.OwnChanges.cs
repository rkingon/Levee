using System.Net;
using Levee.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Levee.IntegrationTests;

/// <summary>
/// A person's own change of how their account signs in that moves its stamp (a login removed, a password set, reset or
/// changed) ends every other sign-in of the account and keeps the browser that made it: its sign-in written again, the same
/// one, the stamp alone new.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string IdentityCookie = ".AspNetCore.Identity.Application";

    /// <summary>The provider's own ticket <paramref name="http"/> holds, as its cookie protects it.</summary>
    private static AuthenticationTicket TicketOf(WebApplication app, HttpClient http)
    {
        var value = Sending(http).Split("; ").Select(c => c.Split('=', 2)).Single(c => c[0] == IdentityCookie)[1];
        return app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme).TicketDataFormat.Unprotect(value)!;
    }

    private static async Task<string> StampOfAsync(WebApplication app, string subject)
    {
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        return (await users.GetSecurityStampAsync((await users.FindByIdAsync(subject))!))!;
    }

    private static async Task<HttpClient> CodeBrowserAsync(WebApplication app, string address, HttpClient? http = null)
    {
        http ??= Client(app);
        using (await SendCodeAsync(http, address))
        {
        }
        using (await VerifyAsync(http, address))
        {
        }
        return http;
    }

    private static async Task SignedInAsync(HttpClient http, string page)
    {
        using var shown = await http.GetAsync(page, Ct);
        Assert.Equal(HttpStatusCode.OK, shown.StatusCode);
    }

    /// <summary>
    /// <paramref name="changed"/>, the answer to <paramref name="http"/>'s change, wrote its sign-in again: the same one, every claim
    /// kept but the stamp, which is the account's now; it's still signed in to <paramref name="page"/>, and <paramref name="other"/>,
    /// signed in before, isn't.
    /// </summary>
    private static async Task AssertKeptAsync(WebApplication app, HttpClient http, AuthenticationTicket before, HttpResponseMessage changed, HttpClient other,
        string subject, string page = "Identity/Account/Password")
    {
        Assert.True(WritesIdentitysCookie(changed));
        var after = TicketOf(app, http);
        var stamp = await StampOfAsync(app, subject);
        Assert.NotEqual(before.Principal.FindFirst("AspNet.Identity.SecurityStamp")!.Value, stamp);
        Assert.Equal(stamp, after.Principal.FindFirst("AspNet.Identity.SecurityStamp")!.Value);
        Assert.Equal(Claims(before), Claims(after));
        Assert.Equal(before.Properties.Items.OrderBy(i => i.Key), after.Properties.Items.OrderBy(i => i.Key));
        Assert.Equal((before.Properties.IssuedUtc, before.Properties.ExpiresUtc, before.Properties.IsPersistent),
            (after.Properties.IssuedUtc, after.Properties.ExpiresUtc, after.Properties.IsPersistent));

        using var mine = await http.GetAsync(page, Ct);
        using var theirs = await other.GetAsync(page, Ct);

        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        Assert.Equal("/Identity/Account/Login", At(theirs).AbsolutePath);
        Assert.False(WritesIdentitysCookie(theirs));

        static List<string> Claims(AuthenticationTicket ticket) =>
            [.. ticket.Principal.Claims.Where(c => c.Type != "AspNet.Identity.SecurityStamp").Select(c => $"{c.Type}={c.Value}").Order()];
    }

    [Fact]
    public async Task Removing_a_login_keeps_the_browser_that_removed_it_and_ends_every_other()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: TestProviderAdded);
        var (key, address) = (Guid.NewGuid().ToString("N"), Address());
        using var http = await CodeBrowserAsync(app, address, ExternalClient(app, key, "Ada"));
        using (var added = await PostAsync(http, "Identity/Account/Logins", "Add", ("Provider", "Test")))
        using (await http.GetAsync(added.Headers.Location!.ToString().TrimStart('/'), Ct))
        {
        }
        using var other = await CodeBrowserAsync(app, address);
        await SignedInAsync(other, "Identity/Account/Logins");
        var before = TicketOf(app, http);

        using var removed = await PostAsync(http, "Identity/Account/Logins", "Remove", ("Provider", "Test"), ("Key", key));

        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.Null(await HolderOfAsync(app, key));
        await AssertKeptAsync(app, http, before, removed, other, await AccountOfAsync(app, address), "Identity/Account/Logins");
    }

    [Fact]
    public async Task Removing_a_login_the_account_no_longer_holds_moves_nothing_and_writes_no_cookie()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: TestProviderAdded);
        var address = Address();
        using var http = await CodeBrowserAsync(app, address);
        using var other = await CodeBrowserAsync(app, address);
        await SignedInAsync(other, "Identity/Account/Logins");
        var stamp = await StampOfAsync(app, await AccountOfAsync(app, address));

        using var removed = await PostAsync(http, "Identity/Account/Logins", "Remove", ("Provider", "Test"), ("Key", Guid.NewGuid().ToString("N")));
        using var theirs = await other.GetAsync("Identity/Account/Logins", Ct);

        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.False(WritesIdentitysCookie(removed));
        Assert.Equal(stamp, await StampOfAsync(app, await AccountOfAsync(app, address)));
        Assert.Equal(HttpStatusCode.OK, theirs.StatusCode);
    }

    /// <summary>Identity moves no stamp for a passkey taken off, so nothing is written and no other sign-in ends.</summary>
    [Fact]
    public async Task Removing_a_passkey_moves_no_stamp_and_writes_no_cookie()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => m.Passkeys().ExternalLogins(), services: TestProviderAdded);
        var key = Guid.NewGuid().ToString("N");
        using var http = ExternalClient(app, key, "Ada");
        var authenticator = new SoftwareAuthenticator("localhost");
        using (await PasskeyAsync(http, "Identity/Account/Register", "PasskeyOptions", "Passkey", ("Name", "ada-" + key),
            options => authenticator.Create(options, "https://localhost")))
        {
        }
        using (var added = await PostAsync(http, "Identity/Account/Logins", "Add", ("Provider", "Test")))
        using (await http.GetAsync(added.Headers.Location!.ToString().TrimStart('/'), Ct))
        {
        }
        var subject = (await HolderOfAsync(app, key))!;
        var stamp = await StampOfAsync(app, subject);
        string passkey;
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            passkey = Convert.ToBase64String((await users.GetPasskeysAsync((await users.FindByIdAsync(subject))!)).Single().CredentialId);
        }

        using var removed = await PostAsync(http, "Identity/Account/Passkeys", "Remove", ("Id", passkey));
        using var mine = await http.GetAsync("Identity/Account/Passkeys", Ct);

        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.False(WritesIdentitysCookie(removed));
        Assert.Equal(stamp, await StampOfAsync(app, subject));
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
    }

    [Fact]
    public async Task Setting_a_password_after_a_code_keeps_the_browser_that_set_it_and_ends_every_other()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords()));
        var address = Address();
        using var http = await CodeBrowserAsync(app, address);
        using var other = await CodeBrowserAsync(app, address);
        await SignedInAsync(other, "Identity/Account/Password");
        var before = TicketOf(app, http);

        using var set = await PostAsync(http, "Identity/Account/Password", null, ("Password", "Correct-horse-71"));

        Assert.Contains("Your password is set.", await set.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        await AssertKeptAsync(app, http, before, set, other, await AccountOfAsync(app, address));
    }

    [Fact]
    public async Task Resetting_a_password_after_a_code_keeps_the_browser_that_reset_it_and_ends_every_other()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords()));
        var address = Address();
        using var http = await CodeBrowserAsync(app, address);
        using (await PostAsync(http, "Identity/Account/Password", null, ("Password", "Correct-horse-72")))
        {
        }
        using var other = await CodeBrowserAsync(app, address);
        await SignedInAsync(other, "Identity/Account/Password");
        var before = TicketOf(app, http);

        using var reset = await PostAsync(http, "Identity/Account/Password", null, ("Password", "Correct-horse-73"));

        Assert.Contains("Your password is set.", await reset.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        await AssertKeptAsync(app, http, before, reset, other, await AccountOfAsync(app, address));
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        Assert.True(await users.CheckPasswordAsync((await users.FindByEmailAsync(address))!, "Correct-horse-73"));
    }

    [Fact]
    public async Task Changing_a_password_keeps_the_browser_that_changed_it_and_ends_every_other()
    {
        var db = await DatabaseAsync();
        var time = new ShiftedTime();
        await using var app = await HostAsync(db, m => Codes(m.Passwords()), services: s => s.AddSingleton<TimeProvider>(time));
        var address = Address();
        using var http = await CodeBrowserAsync(app, address);
        using (await PostAsync(http, "Identity/Account/Password", null, ("Password", "Correct-horse-74")))
        {
        }
        using var other = await CodeBrowserAsync(app, address);
        await SignedInAsync(other, "Identity/Account/Password");
        var before = TicketOf(app, http);
        // Past a code's ten minutes: the current password is asked for.
        time.Shift = TimeSpan.FromMinutes(11);

        using var changed = await PostAsync(http, "Identity/Account/Password", null, ("Current", "Correct-horse-74"), ("Password", "Correct-horse-75"));

        Assert.Contains("Your password is set.", await changed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        await AssertKeptAsync(app, http, before, changed, other, await AccountOfAsync(app, address));
    }

    /// <summary>Another browser moves the stamp after this post's cookie was checked and before its change: nothing changes, nothing is written.</summary>
    [Fact]
    public async Task A_change_whose_cookie_another_browser_outdated_meanwhile_changes_nothing_and_writes_no_cookie()
    {
        var db = await DatabaseAsync();
        WebApplication? host = null;
        var armed = 0;
        await using var app = await HostAsync(db, m => Codes(m.Passwords()), services: s => s.Configure<SecurityStampValidatorOptions>(o => o.OnRefreshingPrincipal = async refreshing =>
        {
            if (Interlocked.Exchange(ref armed, 0) == 1)
            {
                using var scope = host!.Services.CreateScope();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
                await users.UpdateSecurityStampAsync((await users.FindByIdAsync(refreshing.NewPrincipal!.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value))!);
            }
        }));
        host = app;
        var address = Address();
        using var http = await CodeBrowserAsync(app, address);
        var token = await FormTokenAsync(http, "Identity/Account/Password");
        Volatile.Write(ref armed, 1);

        using var set = await PostTokenAsync(http, token, "Identity/Account/Password", null, ("Password", "Correct-horse-76"));

        Assert.Equal(HttpStatusCode.SeeOther, set.StatusCode);
        Assert.Equal("/Identity/Account/Password?expired=1", set.Headers.Location!.ToString());
        Assert.False(WritesIdentitysCookie(set));
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        Assert.False(await users.HasPasswordAsync((await users.FindByEmailAsync(address))!));
    }

    /// <summary>The sign-in that made the change is signed out in another tab before its answer: the change holds, and no cookie is written over what that tab left.</summary>
    [Fact]
    public async Task A_change_whose_sign_in_ended_meanwhile_writes_no_cookie()
    {
        var db = await DatabaseAsync();
        var ending = new EndingValidator();
        await using var app = await HostAsync(db, m => Codes(m.Passwords()), services: s => s.AddSingleton<IPasswordValidator<IdentityUser>>(ending));
        ending.Host = app;
        var address = Address();
        using var http = await CodeBrowserAsync(app, address);
        var ticket = TicketOf(app, http);
        ending.Ends = (await AccountOfAsync(app, address), ticket.Properties.Items[Accounts.SignInId]!);

        using var set = await PostAsync(http, "Identity/Account/Password", null, ("Password", "Correct-horse-77"));

        Assert.Contains("Your password is set.", await set.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.False(WritesIdentitysCookie(set));
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        Assert.True(await users.HasPasswordAsync((await users.FindByEmailAsync(address))!));
    }

    /// <summary>The app's refreshing hook changes the principal it's handed in place: the cookie written again is still the one the browser presented.</summary>
    [Fact]
    public async Task A_refreshing_hook_that_changes_the_principal_its_handed_changes_neither_the_check_nor_the_cookie_written_again()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords()), services: s => s.Configure<SecurityStampValidatorOptions>(o => o.OnRefreshingPrincipal = refreshing =>
        {
            foreach (var identity in refreshing.CurrentPrincipal!.Identities)
            {
                foreach (var claim in identity.Claims.Where(c => c.Type is System.Security.Claims.ClaimTypes.AuthenticationMethod or "AspNet.Identity.SecurityStamp").ToList())
                {
                    identity.RemoveClaim(claim);
                }
            }
            return Task.CompletedTask;
        }));
        var address = Address();
        using var http = await CodeBrowserAsync(app, address);
        using var other = await CodeBrowserAsync(app, address);
        await SignedInAsync(other, "Identity/Account/Password");
        var before = TicketOf(app, http);
        Assert.NotNull(before.Principal.FindFirst(System.Security.Claims.ClaimTypes.AuthenticationMethod));

        using var set = await PostAsync(http, "Identity/Account/Password", null, ("Password", "Correct-horse-78"));

        Assert.Contains("Your password is set.", await set.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        await AssertKeptAsync(app, http, before, set, other, await AccountOfAsync(app, address));
    }

    /// <summary>
    /// Another browser moves the stamp after this removal's cookie was checked: the login, the account's only way in, stays,
    /// and the page is shown again rather than saying it's the last way in.
    /// </summary>
    [Fact]
    public async Task A_removal_whose_cookie_another_browser_outdated_meanwhile_is_its_page_again_and_writes_no_cookie()
    {
        var db = await DatabaseAsync();
        WebApplication? host = null;
        var armed = 0;
        await using var app = await HostAsync(db, m => m.ExternalLogins(), services: s =>
        {
            TestProviderAdded(s);
            s.Configure<SecurityStampValidatorOptions>(o => o.OnRefreshingPrincipal = async refreshing =>
            {
                if (Interlocked.Exchange(ref armed, 0) == 1)
                {
                    using var scope = host!.Services.CreateScope();
                    var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
                    await users.UpdateSecurityStampAsync((await users.FindByIdAsync(refreshing.NewPrincipal!.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value))!);
                }
            });
        });
        host = app;
        var key = Guid.NewGuid().ToString("N");
        using var http = ExternalClient(app, key, "Bo");
        using (var asked = await ExternalAsync(http))
        using (await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct)))))
        {
        }
        var token = await FormTokenAsync(http, "Identity/Account/Logins");
        Volatile.Write(ref armed, 1);

        using var removed = await PostTokenAsync(http, token, "Identity/Account/Logins", "Remove", ("Provider", "Test"), ("Key", key));

        Assert.Equal(HttpStatusCode.SeeOther, removed.StatusCode);
        Assert.Equal("/Identity/Account/Logins?expired=1", removed.Headers.Location!.ToString());
        Assert.False(WritesIdentitysCookie(removed));
        Assert.NotNull(await HolderOfAsync(app, key));
    }

    /// <summary>
    /// Another browser moves the stamp while this change is being made, after the account was read for it: Identity's write
    /// over the row as it was read is refused, nothing changes, and the page is shown again.
    /// </summary>
    [Fact]
    public async Task A_change_another_browser_overtakes_while_its_made_changes_nothing_and_writes_no_cookie()
    {
        var db = await DatabaseAsync();
        var overtaking = new OvertakingValidator();
        await using var app = await HostAsync(db, m => Codes(m.Passwords()), services: s => s.AddSingleton<IPasswordValidator<IdentityUser>>(overtaking));
        overtaking.Host = app;
        var address = Address();
        using var http = await CodeBrowserAsync(app, address);
        overtaking.Moves = await AccountOfAsync(app, address);
        var stamp = await StampOfAsync(app, overtaking.Moves);

        using var set = await PostAsync(http, "Identity/Account/Password", null, ("Password", "Correct-horse-79"));

        Assert.Equal(HttpStatusCode.SeeOther, set.StatusCode);
        Assert.Equal("/Identity/Account/Password?expired=1", set.Headers.Location!.ToString());
        Assert.False(WritesIdentitysCookie(set));
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var user = (await users.FindByEmailAsync(address))!;
        Assert.False(await users.HasPasswordAsync(user));
        Assert.NotEqual(stamp, user.SecurityStamp);
    }

    /// <summary>A password validator that, once, moves an account's stamp from another browser as the password is being set.</summary>
    private sealed class OvertakingValidator : IPasswordValidator<IdentityUser>
    {
        public WebApplication? Host { get; set; }

        public string? Moves { get; set; }

        public async Task<IdentityResult> ValidateAsync(UserManager<IdentityUser> manager, IdentityUser user, string? password)
        {
            if (Moves is { } subject)
            {
                Moves = null;
                using var scope = Host!.Services.CreateScope();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
                await users.UpdateSecurityStampAsync((await users.FindByIdAsync(subject))!);
            }
            return IdentityResult.Success;
        }
    }

    /// <summary>A password validator that, once, ends a sign-in as the password it's asked about is being set: a sign-out in another tab meanwhile.</summary>
    private sealed class EndingValidator : IPasswordValidator<IdentityUser>
    {
        public WebApplication? Host { get; set; }

        public (string Subject, string Session)? Ends { get; set; }

        public async Task<IdentityResult> ValidateAsync(UserManager<IdentityUser> manager, IdentityUser user, string? password)
        {
            if (Ends is { } ends)
            {
                Ends = null;
                using var scope = Host!.Services.CreateScope();
                await scope.ServiceProvider.GetRequiredService<SessionEnds>().SignedOutAsync(ends.Subject, ends.Session, CancellationToken.None);
            }
            return IdentityResult.Success;
        }
    }
}
