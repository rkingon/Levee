using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Levee.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Levee.IntegrationTests;

/// <summary>
/// An external login no account holds is the person's to place: an account of its own, or added to one they have once they
/// sign into it and confirm it there; and the Logins page, which adds one just after a sign-in and never removes the last way in.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>
    /// A provider that answers at once, as whoever the browser's <c>X-Test-Login</c> names: <c>key|name</c>, and then the
    /// email it gives, whether it says it's verified, and <c>split</c> (the flag and the email on two identities) or
    /// <c>pad:N</c> (N more claims of 64 characters); with what its <c>X-Test-Claims</c> adds.
    /// </summary>
    private sealed class TestProvider(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());

        protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            var said = Request.Headers["X-Test-Login"].ToString().Split('|');
            var (key, name) = said.Length >= 2 ? (said[0], said[1]) : ("nobody", "Nobody");
            var identity = new ClaimsIdentity([new(ClaimTypes.NameIdentifier, key), new(ClaimTypes.Name, name)], Scheme.Name);
            // What else the provider says of them (X-Test-Claims: type=value;type=value), as a hosted domain or a group would be.
            foreach (var claim in Request.Headers["X-Test-Claims"].ToString().Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                identity.AddClaim(new(claim[..claim.IndexOf('=', StringComparison.Ordinal)], claim[(claim.IndexOf('=', StringComparison.Ordinal) + 1)..]));
            }
            var principal = new ClaimsPrincipal(identity);
            if (said.Length >= 4)
            {
                var verified = new Claim("email_verified", said[3]);
                var email = new Claim(ClaimTypes.Email, said[2]);
                identity.AddClaim(verified);
                if (said is [.., "split"])
                {
                    principal.AddIdentity(new ClaimsIdentity([email], "Other"));
                }
                else
                {
                    identity.AddClaim(email);
                }
                if (said is [.., ['p', 'a', 'd', ':', .. var count]])
                {
                    identity.AddClaims(Enumerable.Range(0, int.Parse(count, System.Globalization.CultureInfo.InvariantCulture)).Select(i => new Claim("group", $"{i:D4}".PadRight(64, 'g'))));
                }
            }
            await Context.SignInAsync(IdentityConstants.ExternalScheme, principal, properties);
            Response.Redirect(properties.RedirectUri!);
        }
    }

    private sealed class ShiftedTime : TimeProvider
    {
        public TimeSpan Shift { get; set; }

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Shift;
    }

    private static void TestProviderAdded(IServiceCollection services) =>
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestProvider>("Test", "Test", _ => { });

    private static HttpClient ExternalClient(Microsoft.AspNetCore.Builder.WebApplication app, string key, string name)
    {
        var http = Client(app);
        http.DefaultRequestHeaders.Add("X-Test-Login", $"{key}|{name}");
        return http;
    }

    /// <summary>Off to the provider and back: the callback's page, which, for a login no account holds, asks where it goes.</summary>
    private static async Task<HttpResponseMessage> ExternalAsync(HttpClient http, string returnUrl = "/")
    {
        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Test"), ("ReturnUrl", returnUrl));
        return await http.GetAsync(challenged.Headers.Location!.ToString().TrimStart('/'), Ct);
    }

    private static string Nonce(string page) => Regex.Match(page, "name=\"Nonce\" value=\"([0-9a-f-]+)\"").Groups[1].Value;

    private static async Task<IList<UserLoginInfo>> LoginsAsync(Microsoft.AspNetCore.Builder.WebApplication app, string id)
    {
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        return await users.GetLoginsAsync((await users.FindByIdAsync(id))!);
    }

    private static async Task<string?> HolderOfAsync(Microsoft.AspNetCore.Builder.WebApplication app, string key)
    {
        using var scope = app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByLoginAsync("Test", key))?.Id;
    }

    private static async Task<string> AccountOfAsync(Microsoft.AspNetCore.Builder.WebApplication app, string address)
    {
        using var scope = app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByEmailAsync(address))!.Id;
    }

    [Fact]
    public async Task The_sign_in_page_and_a_login_read_the_schemes_and_holders_by_their_keys_never_whichever_row_comes_first()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: s =>
        {
            TestProviderAdded(s);
            s.ConfigureDbContext<LeveeUsersDb>(o => o.ConfigureWarnings(w => w.Throw(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.FirstWithoutOrderByAndFilterWarning)));
        });
        using var http = ExternalClient(app, Guid.NewGuid().ToString("N"), "Ada");

        using var page = await http.GetAsync("Identity/Account/Login", Ct);
        using var asked = await ExternalAsync(http);

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("No account here uses this Test login yet.", await asked.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_login_of_a_scheme_named_new_without_asking_makes_its_own_account_at_its_first_sign_in()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins().NewWithoutAsking("Test")), services: TestProviderAdded);
        var key = Guid.NewGuid().ToString("N");
        using var http = ExternalClient(app, key, "Ada");

        using var signedIn = await ExternalAsync(http);
        var holder = await HolderOfAsync(app, key);
        using var again = ExternalClient(app, key, "Ada");
        using var signedInAgain = await ExternalAsync(again);

        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        Assert.Equal("/", signedIn.Headers.Location?.ToString());
        Assert.NotNull(holder);
        Assert.Equal("/", signedInAgain.Headers.Location?.ToString());
        Assert.Equal(holder, await HolderOfAsync(app, key));
    }

    [Fact]
    public async Task New_without_asking_naming_no_scheme_the_sign_in_page_offers_refuses_the_start()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => HostAsync(db, m => Codes(m.ExternalLogins().NewWithoutAsking("Google")), services: TestProviderAdded));

        Assert.Contains("o.SignIn.NewWithoutAsking(\"Google\") names no external login added at start", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_login_no_account_holds_makes_its_own_only_when_the_person_says_theyre_new()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: TestProviderAdded);
        var key = Guid.NewGuid().ToString("N");
        using var http = ExternalClient(app, key, "Ada");

        using var asked = await ExternalAsync(http);
        var page = await asked.Content.ReadAsStringAsync(Ct);
        var before = await HolderOfAsync(app, key);
        using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(page)));

        Assert.Contains("No account here uses this Test login yet.", page, StringComparison.Ordinal);
        Assert.Null(before);
        Assert.Equal("/", made.Headers.Location?.ToString());
        Assert.NotNull(await HolderOfAsync(app, key));
    }

    [Fact]
    public async Task A_login_is_added_to_an_account_that_exists_once_its_owner_signs_into_it_and_confirms()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Vouching, services: TestProviderAdded);
        var (key, address) = (Guid.NewGuid().ToString("N"), Address());
        using (var first = Client(app))
        {
            await SendCodeAsync(first, address);
            using var signedUp = await VerifyAsync(first, address);
        }
        var vouched = Address();
        using var http = ExternalClient(app, key, $"Ada|{vouched}|true");

        using var asked = await ExternalAsync(http, "/after");
        using var link = await PostAsync(http, "Identity/Account/ExternalLogin", "Link", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
        using var login = await http.GetAsync(link.Headers.Location!.ToString().TrimStart('/'), Ct);
        await SendCodeAsync(http, address, "/after");
        using var signedIn = await VerifyAsync(http, address);
        var unconfirmed = await HolderOfAsync(app, key);
        using var confirm = await http.GetAsync(signedIn.Headers.Location!.ToString().TrimStart('/'), Ct);
        var page = await confirm.Content.ReadAsStringAsync(Ct);
        using var added = await PostAsync(http, "Identity/Account/ExternalLogin", "Confirm", ("Nonce", Nonce(page)), ("ReturnUrl", "/after"));

        Assert.Contains("add Test to it", await login.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.StartsWith("/Identity/Account/ExternalLogin?handler=Confirm", signedIn.Headers.Location?.ToString(), StringComparison.Ordinal);
        Assert.Null(unconfirmed);
        Assert.Contains("Add Test (Ada) to this account", page, StringComparison.Ordinal);
        Assert.Equal("/after", added.Headers.Location?.ToString());
        Assert.Equal(await AccountOfAsync(app, address), await HolderOfAsync(app, key));
        Assert.Contains(vouched.ToUpperInvariant(), await VerifiedOfAsync(app, await AccountOfAsync(app, address)));
    }

    [Fact]
    public async Task On_a_shared_browser_the_next_person_to_sign_in_is_asked_and_their_no_adds_nothing()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: TestProviderAdded);
        var (key, theirs) = (Guid.NewGuid().ToString("N"), Address());
        using (var first = Client(app))
        {
            await SendCodeAsync(first, theirs);
            using var signedUp = await VerifyAsync(first, theirs);
        }
        using var shared = ExternalClient(app, key, "Ada");
        // Ada starts adding her login and walks away; Bo signs into his own account on the same browser.
        using var asked = await ExternalAsync(shared);
        using var link = await PostAsync(shared, "Identity/Account/ExternalLogin", "Link", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
        await SendCodeAsync(shared, theirs);
        using var signedIn = await VerifyAsync(shared, theirs);
        var silently = await HolderOfAsync(app, key);
        using var confirm = await shared.GetAsync(signedIn.Headers.Location!.ToString().TrimStart('/'), Ct);
        var page = await confirm.Content.ReadAsStringAsync(Ct);
        using var declined = await PostAsync(shared, "Identity/Account/ExternalLogin", "Decline", ("ReturnUrl", "/"));
        using var after = await PostAsync(shared, "Identity/Account/ExternalLogin", "Confirm", ("Nonce", Nonce(page)), ("ReturnUrl", "/"));

        Assert.Null(silently);
        Assert.Contains("Add Test (Ada) to this account", page, StringComparison.Ordinal);
        Assert.Equal("/", declined.Headers.Location?.ToString());
        Assert.Null(await HolderOfAsync(app, key));
        Assert.Empty(await LoginsAsync(app, await AccountOfAsync(app, theirs)));
    }

    [Fact]
    public async Task A_login_another_account_took_meanwhile_is_refused_at_its_confirmation()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: TestProviderAdded);
        var (key, address) = (Guid.NewGuid().ToString("N"), Address());
        using (var first = Client(app))
        {
            await SendCodeAsync(first, address);
            using var signedUp = await VerifyAsync(first, address);
        }
        using var http = ExternalClient(app, key, "Ada");
        using var asked = await ExternalAsync(http);
        using var link = await PostAsync(http, "Identity/Account/ExternalLogin", "Link", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
        await SendCodeAsync(http, address);
        using var signedIn = await VerifyAsync(http, address);
        using var confirm = await http.GetAsync(signedIn.Headers.Location!.ToString().TrimStart('/'), Ct);
        // Meanwhile, the same login makes an account of its own in another browser.
        using (var other = ExternalClient(app, key, "Ada"))
        {
            using var otherAsked = await ExternalAsync(other);
            using var made = await PostAsync(other, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await otherAsked.Content.ReadAsStringAsync(Ct))));
        }
        var holder = await HolderOfAsync(app, key);

        using var refused = await PostAsync(http, "Identity/Account/ExternalLogin", "Confirm", ("Nonce", Nonce(await confirm.Content.ReadAsStringAsync(Ct))), ("ReturnUrl", "/"));

        Assert.Contains("was just added to another account", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(holder, await HolderOfAsync(app, key));
        Assert.NotEqual(await AccountOfAsync(app, address), holder);
    }

    [Fact]
    public async Task The_Logins_page_adds_one_just_after_a_sign_in_and_keeps_the_last_way_in()
    {
        var db = await DatabaseAsync();
        var time = new ShiftedTime();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: s =>
        {
            TestProviderAdded(s);
            s.AddSingleton<TimeProvider>(time);
        });
        var (key, address, only) = (Guid.NewGuid().ToString("N"), Address(), Guid.NewGuid().ToString("N"));
        using var http = ExternalClient(app, key, "Ada");
        await SendCodeAsync(http, address);
        using var signedIn = await VerifyAsync(http, address);

        using var added = await PostAsync(http, "Identity/Account/Logins", "Add", ("Provider", "Test"));
        using var back = await http.GetAsync(added.Headers.Location!.ToString().TrimStart('/'), Ct);
        var withAddress = await HolderOfAsync(app, key);
        time.Shift = TimeSpan.FromMinutes(11);
        using var stale = await PostAsync(http, "Identity/Account/Logins", "Add", ("Provider", "Test"));
        time.Shift = TimeSpan.Zero;
        using var removed = await PostAsync(http, "Identity/Account/Logins", "Remove", ("Provider", "Test"), ("Key", key));
        // An account whose login is its only way in keeps it.
        using var alone = ExternalClient(app, only, "Bo");
        using var asked = await ExternalAsync(alone);
        using var made = await PostAsync(alone, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
        using var kept = await PostAsync(alone, "Identity/Account/Logins", "Remove", ("Provider", "Test"), ("Key", only));

        Assert.Equal(await AccountOfAsync(app, address), withAddress);
        Assert.Contains("Sign in again first", await stale.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.Null(await HolderOfAsync(app, key));
        Assert.Contains("the only way you have to sign in", await kept.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.NotNull(await HolderOfAsync(app, only));
    }

    [Fact]
    public async Task Two_pages_removing_the_last_two_ways_in_at_once_leave_one()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => m.Passkeys().ExternalLogins(), services: TestProviderAdded);
        var key = Guid.NewGuid().ToString("N");
        using var http = ExternalClient(app, key, "Ada");
        var authenticator = new SoftwareAuthenticator("localhost");
        using var created = await PasskeyAsync(http, "Identity/Account/Register", "PasskeyOptions", "Passkey", ("Name", "ada-" + key),
            options => authenticator.Create(options, "https://localhost"));
        using var added = await PostAsync(http, "Identity/Account/Logins", "Add", ("Provider", "Test"));
        using var back = await http.GetAsync(added.Headers.Location!.ToString().TrimStart('/'), Ct);
        var subject = (await HolderOfAsync(app, key))!;
        string passkey;
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            passkey = Convert.ToBase64String((await users.GetPasskeysAsync((await users.FindByIdAsync(subject))!)).Single().CredentialId);
        }

        var both = await Task.WhenAll(
            PostAsync(http, "Identity/Account/Passkeys", "Remove", ("Id", passkey)),
            PostAsync(http, "Identity/Account/Logins", "Remove", ("Provider", "Test"), ("Key", key)));

        foreach (var response in both)
        {
            response.Dispose();
        }
        using var scoped = app.Services.CreateScope();
        var manager = scoped.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var user = (await manager.FindByIdAsync(subject))!;
        Assert.Equal(1, (await manager.GetPasskeysAsync(user)).Count + (await manager.GetLoginsAsync(user)).Count);
    }
}
