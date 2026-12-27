using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Under <c>dotnet levee dev</c>, Levee's dev provider stands in for every external scheme: a challenge lands on its page,
/// whoever it names comes back through the scheme's own handler and callback, and everything after runs as it would.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string Collector = "http://127.0.0.1:9/";

    /// <summary>The process's environment as dotnet levee dev hands a Host its collector.</summary>
    private static string? Handed(string name) => name switch
    {
        "LEVEE_DEV_COLLECTOR" => Collector,
        "LEVEE_DEV_TOKEN" => "run-token",
        _ => null,
    };

    /// <summary>The collector, as a Host's dev provider asks it: what it's armed with, taken once; and each ask it was sent.</summary>
    private class ArmedCollector() : DevSignInCollector(new Uri(Collector), "run-token")
    {
        public DevSignInArm? Armed { get; set; }

        public List<DevSignInTake> Asked { get; } = [];

        public override Task<DevSignInArm?> TakeAsync(DevSignInTake take, CancellationToken ct)
        {
            Asked.Add(take);
            var armed = Armed is { } arm && arm.Fits(take) ? arm : null;
            Armed = armed is null ? Armed : null;
            return Task.FromResult(armed);
        }
    }

    /// <summary>Google as the Examples add it (its word on email_verified, its hosted domain), with no client id or secret set.</summary>
    private static Action<IServiceCollection> Google(ArmedCollector collector, Action<ClaimsPrincipal>? received = null, Action<IServiceCollection>? also = null) => services =>
    {
        services.Replace(ServiceDescriptor.Singleton<DevSignInCollector>(collector));
        services.AddAuthentication().AddGoogle(google =>
        {
            google.ClaimActions.MapCustomJson("email_verified",
                user => user.TryGetProperty("email_verified", out var verified) && verified.ValueKind == JsonValueKind.True ? "true" : null);
            google.ClaimActions.MapJsonKey("hd", "hd");
            google.Events.OnTicketReceived = context =>
            {
                received?.Invoke(context.Principal!);
                return Task.CompletedTask;
            };
        });
        also?.Invoke(services);
    };

    /// <summary>Where the dev provider's page is unless the Host moves it (<c>o.Paths.DevSignIn</c>).</summary>
    private const string PickerPath = "/dev/sign-in";

    /// <param name="before">What the app registers before sign-in's, beside the Sample's context.</param>
    private Task<Microsoft.AspNetCore.Builder.WebApplication> DevHostAsync(Database db, Action<IServiceCollection> services, Action<SignInMethods>? methods = null,
        IReadOnlyDictionary<string, string?>? settings = null, Action<Microsoft.AspNetCore.Builder.WebApplication>? map = null, string? pathBase = null,
        Action<LeveeIdentityOptions>? identity = null, Action<IServiceCollection>? before = null) =>
        HostAsync(db, methods ?? (m => m.Passwords().ExternalLogins()), identity: o =>
        {
            o.Variables = Handed;
            identity?.Invoke(o);
        }, services: services, environment: "Development", settings: settings, map: map, pathBase: pathBase, context: before is null ? null : s =>
        {
            s.AddDbContext<Sample.Adapters.SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            s.AddLeveePostgres<Sample.Adapters.SampleDbContext>();
            before(s);
        });

    private static Action<IServiceCollection> GoogleOfTheApps(AppSaw saw, Action<IServiceCollection>? after = null) => services =>
    {
        services.Replace(ServiceDescriptor.Singleton<DevSignInCollector>(new ArmedCollector()));
        services.AddAuthentication().AddGoogle(google => (google.ClientId, google.ClientSecret) = ("app-client", "app-secret"));
        after?.Invoke(services);
    };

    /// <summary>The picker's handle a challenge's redirect names, or fails.</summary>
    private static string Picker(HttpResponseMessage challenged, string root = "", string path = PickerPath)
    {
        Assert.Equal(HttpStatusCode.Redirect, challenged.StatusCode);
        var location = challenged.Headers.Location!.OriginalString;
        Assert.StartsWith(root + path + "/", location, StringComparison.Ordinal);
        Assert.DoesNotContain("refused", location, StringComparison.Ordinal);
        return location;
    }

    /// <summary>The picker's page, as the browser the challenge redirected there shows it: once, since each showing asks the collector.</summary>
    private static async Task<string> ShownAsync(HttpClient http, string picker)
    {
        using var page = await http.GetAsync(picker.TrimStart('/'), Ct);
        return await TextAsync(page);
    }

    /// <summary>As a browser submits the form <paramref name="shown"/> holds: with its token, and Origin null, the page sending no referrer.</summary>
    private static Task<HttpResponseMessage> PickAsync(HttpClient http, string picker, string shown, string? origin = "null", params (string Key, string Value)[] fields) =>
        PostPickAsync(http, picker, origin, [(DevSignInPages.FormField, FormTokenOf(shown) ?? throw new InvalidOperationException($"No form token on the page: {shown}")), .. fields]);

    private static async Task<HttpResponseMessage> PostPickAsync(HttpClient http, string picker, string? origin, params (string Key, string Value)[] fields)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, picker.TrimStart('/')) { Content = new FormUrlEncodedContent(fields.Select(f => KeyValuePair.Create(f.Key, f.Value))) };
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }
        return await http.SendAsync(request, Ct);
    }

    private static string? FormTokenOf(string page) => FormToken().Match(page) is { Success: true } m ? m.Groups[1].Value : null;

    [GeneratedRegex("<input type=hidden name=form value=\"([^\"]+)\">")]
    private static partial Regex FormToken();

    /// <summary>Through the callback the picker sent the browser to, then the page the external sign-in lands on.</summary>
    private static async Task<HttpResponseMessage> CalledBackFromPickerAsync(HttpClient http, HttpResponseMessage picked, string callback)
    {
        Assert.Equal(HttpStatusCode.Redirect, picked.StatusCode);
        var back = picked.Headers.Location!;
        Assert.Equal(callback, back.GetLeftPart(UriPartial.Path));
        using var called = await http.GetAsync(back.PathAndQuery.TrimStart('/'), Ct);
        Assert.Equal(HttpStatusCode.Redirect, called.StatusCode);
        return await http.GetAsync(called.Headers.Location!.ToString().TrimStart('/'), Ct);
    }

    private static async Task<string?> LoginHolderAsync(Microsoft.AspNetCore.Builder.WebApplication app, string scheme, string key)
    {
        using var scope = app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByLoginAsync(scheme, key))?.Id;
    }

    [Fact]
    public async Task Google_with_no_client_id_or_secret_signs_in_through_its_own_callback_as_whoever_the_dev_page_names()
    {
        var db = await DatabaseAsync();
        var collector = new ArmedCollector();
        ClaimsPrincipal? said = null;
        await using var app = await DevHostAsync(db, Google(collector, p => said = p));
        using var http = Client(app);

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        var picker = Picker(challenged);
        using var page = await http.GetAsync(picker.TrimStart('/'), Ct);
        var shown = await TextAsync(page);
        using var picked = await PickAsync(http, picker, shown, fields: [("email", "Ada@Example.com"), ("name", "Ada Lovelace"), ("claims", "hd=example.com")]);
        using var asked = await CalledBackFromPickerAsync(http, picked, "https://localhost/signin-google");
        using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("Sign in with Google", shown, StringComparison.Ordinal);
        Assert.Contains("default-src 'none'", page.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Contains(challenged.Headers.GetValues("Set-Cookie"), c => c.StartsWith(".AspNetCore.Correlation.", StringComparison.Ordinal)
            && c.Contains("samesite=lax", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(said);
        Assert.Equal("ada@example.com", said!.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.Equal("Ada@Example.com", said.FindFirstValue(ClaimTypes.Email));
        Assert.Equal("Ada Lovelace", said.FindFirstValue(ClaimTypes.Name));
        Assert.Equal("true", said.FindFirstValue("email_verified"));
        Assert.Equal("example.com", said.FindFirstValue("hd"));
        Assert.Equal("/", made.Headers.Location?.ToString());
        Assert.NotNull(await LoginHolderAsync(app, "Google", "ada@example.com"));
        Assert.Equal([new DevSignInTake("Google", null, null)], collector.Asked);
    }

    [Fact]
    public async Task An_identity_dev_signin_armed_signs_in_without_the_page_and_a_typed_one_is_offered_next_time()
    {
        var db = await DatabaseAsync();
        var collector = new ArmedCollector { Armed = new DevSignInArm("grace@example.com", "Google", null, null) };
        var logs = new Logs();
        await using var app = await DevHostAsync(db, Google(collector, also: s => s.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(logs)));
        using var http = Client(app);

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        using var answered = await http.GetAsync(Picker(challenged).TrimStart('/'), Ct);
        using var asked = await CalledBackFromPickerAsync(http, answered, "https://localhost/signin-google");
        using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
        using var again = Client(app);
        using var challengedAgain = await PostAsync(again, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        var pickerAgain = Picker(challengedAgain);
        var offered = await ShownAsync(again, pickerAgain);
        using var picked = await PickAsync(again, pickerAgain, offered, fields: [("choice", "account:0")]);
        using var signedIn = await CalledBackFromPickerAsync(again, picked, "https://localhost/signin-google");

        Assert.Null(collector.Armed);
        Assert.NotNull(await LoginHolderAsync(app, "Google", "grace@example.com"));
        // Their account holds the login now, so they're offered as an account, never again among those lately.
        Assert.Contains("<optgroup label=\"Accounts\"><option value=\"account:0\">grace (grace@example.com)</option>", offered, StringComparison.Ordinal);
        Assert.DoesNotContain("Lately", offered, StringComparison.Ordinal);
        Assert.Equal("/", signedIn.Headers.Location?.ToString());
        // Who signed in is the collector's and the page's to show, never the Host's log.
        Assert.Equal(2, logs.Entries.Count(e => e.Message == "Signed in with Google, through Levee's dev provider."));
        Assert.DoesNotContain(logs.Entries, e => e.Message.StartsWith("Signed in with", StringComparison.Ordinal) && e.Message.Contains("grace", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_apps_accounts_are_offered_after_a_restart_as_the_dev_provider_last_signed_them_in_and_one_with_no_record_by_its_subject()
    {
        var db = await DatabaseAsync();
        await using (var before = await DevHostAsync(db, Google(new ArmedCollector())))
        {
            using var http = Client(before);
            using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
            var picker = Picker(challenged);
            using var typed = await PickAsync(http, picker, await ShownAsync(http, picker), fields: [("email", "Ada@Acme.com"), ("name", "Ada Lovelace"), ("claims", "hd=acme.com")]);
            using var asked = await CalledBackFromPickerAsync(http, typed, "https://localhost/signin-google");
            using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
            using var scope = before.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var legacy = new IdentityUser();
            legacy.UserName = legacy.Id;
            Assert.True((await users.CreateAsync(legacy)).Succeeded);
            Assert.True((await users.AddLoginAsync(legacy, new UserLoginInfo("Google", "00u-legacy", "Google"))).Succeeded);
            // A record one of whose claims has no value replays none of it.
            var broken = new IdentityUser();
            broken.UserName = broken.Id;
            Assert.True((await users.CreateAsync(broken)).Succeeded);
            Assert.True((await users.AddLoginAsync(broken, new UserLoginInfo("Google", "00u-broken", "Google"))).Succeeded);
            var record = """{"Email":"bo@acme.com","Name":"Bo","Claims":[["hd",null]],"At":"2026-12-01T00:00:00Z"}""";
            await scope.ServiceProvider.GetRequiredService<LeveeUsersDb>().Database.ExecuteSqlInterpolatedAsync($"""
                insert into identity."AspNetUserTokens" ("UserId", "LoginProvider", "Name", "Value")
                values ({broken.Id}, {DevAccounts.Kept} || encode(sha256(convert_to('00u-broken', 'UTF8')), 'hex'), 'Google', {record})
                """, Ct);
        }
        ClaimsPrincipal? said = null;
        var collector = new ArmedCollector();
        await using var app = await DevHostAsync(db, Google(collector, p => said = p));
        var ada = await LoginHolderAsync(app, "Google", "ada@acme.com");

        using var browser = Client(app);
        using var challengedAgain = await PostAsync(browser, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        var pickerAgain = Picker(challengedAgain);
        var offered = await ShownAsync(browser, pickerAgain);
        using var chosen = await PickAsync(browser, pickerAgain, offered, fields: [("choice", "account:0")]);
        using var signedIn = await CalledBackFromPickerAsync(browser, chosen, "https://localhost/signin-google");
        var chosenSaid = said;
        collector.Armed = new DevSignInArm("ADA@acme.com", "Google", null, null);
        using var armedBrowser = Client(app);
        using var armedChallenge = await PostAsync(armedBrowser, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        using var answered = await armedBrowser.GetAsync(Picker(armedChallenge).TrimStart('/'), Ct);
        using var armedIn = await CalledBackFromPickerAsync(armedBrowser, answered, "https://localhost/signin-google");

        Assert.NotNull(ada);
        Assert.Contains("<option value=\"account:0\">Ada Lovelace (Ada@Acme.com, hd=acme.com)</option>", offered, StringComparison.Ordinal);
        Assert.Contains("<option value=\"account:1\">00u-broken</option>", offered, StringComparison.Ordinal);
        Assert.Contains("<option value=\"account:2\">00u-legacy</option>", offered, StringComparison.Ordinal);
        Assert.Equal("/", signedIn.Headers.Location?.ToString());
        Assert.Equal(("ada@acme.com", "acme.com"), (chosenSaid!.FindFirstValue(ClaimTypes.NameIdentifier), chosenSaid!.FindFirstValue("hd")));
        Assert.Equal("/", armedIn.Headers.Location?.ToString());
        Assert.Equal("acme.com", said!.FindFirstValue("hd"));
        Assert.Equal(ada, await LoginHolderAsync(app, "Google", "ada@acme.com"));
    }

    /// <summary>The people a Host's appsettings.Development.json declares, as configuration reads them.</summary>
    private static readonly Dictionary<string, string?> Declared = new()
    {
        [DevPeople.Setting + ":0:Email"] = "Ada@Acme.com",
        [DevPeople.Setting + ":0:Name"] = "Ada Lovelace",
        [DevPeople.Setting + ":0:Claims:hd"] = "acme.com",
        [DevPeople.Setting + ":1:Subject"] = "00u-kim",
        [DevPeople.Setting + ":1:Email"] = "kim@acme.com",
        [DevPeople.Setting + ":1:Claims:email_verified"] = "False",
    };

    [Fact]
    public async Task A_person_the_app_declares_is_offered_first_and_one_choice_signs_them_in_with_their_claims()
    {
        var db = await DatabaseAsync();
        ClaimsPrincipal? said = null;
        await using var app = await DevHostAsync(db, Google(new ArmedCollector(), p => said = p), settings: Declared);
        using var http = Client(app);

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        var picker = Picker(challenged);
        var shown = await ShownAsync(http, picker);
        using var picked = await PickAsync(http, picker, shown, fields: [("person", "1")]);
        using var asked = await CalledBackFromPickerAsync(http, picked, "https://localhost/signin-google");
        using var again = Client(app);
        using var challengedAgain = await PostAsync(again, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        var offeredAgain = await ShownAsync(again, Picker(challengedAgain));

        Assert.True(shown.IndexOf("Ada Lovelace", StringComparison.Ordinal) < shown.IndexOf("kim@acme.com (00u-kim)", StringComparison.Ordinal));
        Assert.Contains("Ada@Acme.com, hd=acme.com", shown, StringComparison.Ordinal);
        // A declared person's account is made at their first sign-in, never asked "new here?".
        Assert.Equal("/", asked.Headers.Location?.ToString());
        Assert.NotNull(await LoginHolderAsync(app, "Google", "00u-kim"));
        Assert.Equal("00u-kim", said!.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.Equal("kim@acme.com", said!.FindFirstValue(ClaimTypes.Email));
        // JSON's false, as configuration reads it, is the provider's false: Google's handler maps only a true.
        Assert.Null(said!.FindFirstValue("email_verified"));
        // One the page offers as declared isn't offered again among those lately.
        Assert.DoesNotContain("Lately", offeredAgain, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_arm_naming_a_declared_persons_email_signs_them_in_with_their_claims_and_one_naming_no_one_declared_as_itself()
    {
        var db = await DatabaseAsync();
        var collector = new ArmedCollector { Armed = new DevSignInArm("ada@acme.com", "Google", null, null) };
        ClaimsPrincipal? said = null;
        await using var app = await DevHostAsync(db, Google(collector, p => said = p), settings: Declared);
        using var http = Client(app);

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        using var answered = await http.GetAsync(Picker(challenged).TrimStart('/'), Ct);
        using var asked = await CalledBackFromPickerAsync(http, answered, "https://localhost/signin-google");
        var declared = said;
        collector.Armed = new DevSignInArm("grace@acme.com", "Google", null, null);
        using var other = Client(app);
        using var challengedOther = await PostAsync(other, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        using var answeredOther = await other.GetAsync(Picker(challengedOther).TrimStart('/'), Ct);
        using var askedOther = await CalledBackFromPickerAsync(other, answeredOther, "https://localhost/signin-google");

        Assert.Equal("ada@acme.com", declared!.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.Equal("Ada Lovelace", declared!.FindFirstValue(ClaimTypes.Name));
        Assert.Equal("acme.com", declared!.FindFirstValue("hd"));
        Assert.Equal("/", asked.Headers.Location?.ToString());
        Assert.Contains("No account here uses this Google login yet.", await TextAsync(askedOther), StringComparison.Ordinal);
        Assert.Equal("grace@acme.com", said!.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.Null(said!.FindFirstValue("hd"));
    }

    [Theory]
    [InlineData(":2:Name", "Ada", "Identity:Dev:People:2: Name who signs in: an email, or a subject.")]
    [InlineData(":0:Claims:sub", "someone-else", "Identity:Dev:People:0: sub is the provider's to say")]
    [InlineData(":2:Email", "ADA@acme.com", "Identity:Dev:People:2: its subject ada@acme.com is Identity:Dev:People:0's too")]
    public async Task A_declared_person_the_dev_provider_cant_sign_in_refuses_the_start(string setting, string value, string said)
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => DevHostAsync(db, Google(new ArmedCollector()),
            settings: new Dictionary<string, string?>(Declared) { [DevPeople.Setting + setting] = value }));

        Assert.Contains(said, refused.Message, StringComparison.Ordinal);
        Assert.Contains("\"People\": [ { \"Email\"", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_dev_page_fills_its_email_with_who_the_authorization_hints()
    {
        var db = await DatabaseAsync();
        await using var app = await DevHostAsync(db, Google(new ArmedCollector()));
        using var http = Client(app);
        var hinted = "/connect/authorize?client_id=web&response_type=code&login_hint=" + HttpUtility.UrlEncode("rod@d2.test");

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", hinted));
        var shown = await ShownAsync(http, Picker(challenged));

        Assert.Contains("name=email type=email autocomplete=off value=\"rod@d2.test\"", shown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_openid_connect_scheme_is_told_who_the_authorization_hints_as_google_is()
    {
        var db = await DatabaseAsync();
        await using var app = await DevHostAsync(db, services =>
        {
            services.Replace(ServiceDescriptor.Singleton<DevSignInCollector>(new ArmedCollector()));
            services.AddAuthentication().AddOpenIdConnect("acme-sso", "Acme's sign-on", oidc => (oidc.Authority, oidc.CallbackPath) = ("https://sso.acme.test/", "/signin-acme-sso"));
        });
        using var http = Client(app);
        var hinted = "/connect/authorize?client_id=web&response_type=code&login_hint=" + HttpUtility.UrlEncode("rod@d2.test");

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "acme-sso"), ("ReturnUrl", hinted));
        var shown = await ShownAsync(http, Picker(challenged));

        Assert.Contains("name=email type=email autocomplete=off value=\"rod@d2.test\"", shown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_picker_answers_only_its_own_browser_from_its_own_page_once()
    {
        var db = await DatabaseAsync();
        await using var app = await DevHostAsync(db, Google(new ArmedCollector()));
        using var http = Client(app);
        using var stranger = Client(app);

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        var picker = Picker(challenged);
        using var elsewhere = await stranger.GetAsync(picker.TrimStart('/'), Ct);
        var shown = await ShownAsync(http, picker);
        using var crossOrigin = await PickAsync(http, picker, shown, "https://evil.example", ("email", "ada@example.com"));
        // Same-site, so the binding cookie would ride it: only the origin and the token tell it from the page's own.
        using var sameSite = await PickAsync(http, picker, shown, "http://localhost:5999", ("email", "ada@example.com"));
        using var untokened = await PostPickAsync(http, picker, "null", ("email", "ada@example.com"));
        using var noOrigin = await PostPickAsync(http, picker, null, ("email", "ada@example.com"));
        using var otherChallenge = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        var otherPicker = Picker(otherChallenge);
        using var anotherPages = await PickAsync(http, picker, await ShownAsync(http, otherPicker), "null", ("email", "ada@example.com"));
        using var nobody = await PickAsync(http, picker, shown, fields: [("email", "")]);
        var problem = await TextAsync(nobody);
        using var reserved = await PickAsync(http, picker, shown, fields: [("email", "ada@example.com"), ("claims", "sub=someone-else")]);
        // Corrected on the form the refusal sent back, as a person would.
        using var picked = await PickAsync(http, picker, problem, fields: [("email", "ada@example.com")]);
        using var again = await PostPickAsync(http, picker, "null", (DevSignInPages.FormField, FormTokenOf(shown)!), ("email", "ada@example.com"));

        Assert.Equal(HttpStatusCode.BadRequest, elsewhere.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, crossOrigin.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, sameSite.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, untokened.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, noOrigin.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, anotherPages.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, nobody.StatusCode);
        Assert.Contains("Name who signs in", problem, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, reserved.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, picked.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
    }

    [Fact]
    public async Task A_redirect_to_the_dev_provider_that_isnt_a_challenge_levee_made_on_this_machines_name_is_refused()
    {
        var db = await DatabaseAsync();
        await using var app = await DevHostAsync(db, Google(new ArmedCollector()),
            map: a => a.MapGet("/to-provider", () => Results.Redirect(DevSignIn.Marker("Google", "authorize") + "?client_id=levee-dev&response_type=code")));
        using var http = Client(app);

        using var unmarked = await http.GetAsync("to-provider", Ct);
        var token = await FormTokenAsync(http, "Identity/Account/Login");
        using var rebound = new HttpRequestMessage(HttpMethod.Post, "Identity/Account/ExternalLogin")
        {
            Content = new FormUrlEncodedContent([KeyValuePair.Create("Provider", "Google"), KeyValuePair.Create("ReturnUrl", "/"), KeyValuePair.Create("__RequestVerificationToken", token)]),
        };
        // A name an attacker rebound to this machine's address, reaching the Host on its loopback listener.
        rebound.Headers.Host = "rebound.example";
        rebound.Headers.Add("Origin", "https://rebound.example");
        using var challenged = await http.SendAsync(rebound, Ct);

        Assert.Equal($"{PickerPath}/refused?why=Unmarked", unmarked.Headers.Location?.OriginalString);
        Assert.Equal($"{PickerPath}/refused?why=Host", challenged.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task An_openid_connect_scheme_added_at_start_is_called_back_with_its_issuer_as_the_app_wrote_it()
    {
        var db = await DatabaseAsync();
        const string issuer = "https://sso.acme.test/";
        ClaimsPrincipal? said = null;
        await using var app = await DevHostAsync(db, services =>
        {
            services.Replace(ServiceDescriptor.Singleton<DevSignInCollector>(new ArmedCollector()));
            services.AddAuthentication().AddOpenIdConnect("acme-sso", "Acme's sign-on", oidc =>
            {
                oidc.Authority = issuer;
                oidc.MapInboundClaims = false;
                oidc.TokenValidationParameters.IssuerValidator = (named, _, _) => named == issuer ? named
                    : throw new SecurityTokenInvalidIssuerException($"The token's issuer {named} isn't {issuer}.") { InvalidIssuer = named };
                oidc.CallbackPath = "/signin-acme-sso";
                oidc.Events.OnTicketReceived = context =>
                {
                    said = context.Principal;
                    return Task.CompletedTask;
                };
            });
        });
        using var http = Client(app);

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "acme-sso"), ("ReturnUrl", "/"));
        var picker = Picker(challenged);
        using var picked = await PickAsync(http, picker, await ShownAsync(http, picker), fields: [("subject", "00u-kim"), ("email", "kim@acme.test"), ("claims", "groups=admins\ngroups=staff")]);
        using var asked = await CalledBackFromPickerAsync(http, picked, "https://localhost/signin-acme-sso");

        Assert.NotNull(said);
        Assert.Equal("00u-kim", said!.FindFirstValue("sub"));
        Assert.Equal("kim@acme.test", said.FindFirstValue("email"));
        Assert.Equal(["admins", "staff"], said.FindAll("groups").Select(c => c.Value));
        Assert.Contains("No account here uses this Acme's sign-on login yet.", await TextAsync(asked), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_supplied_scheme_stood_in_binds_its_real_issuer_under_its_flow_and_reaches_no_network()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys) = (Provider(), SchemeName(), Keys());
        Supply(name, provider);
        var collector = new ArmedCollector();
        await using var app = await DevHostAsync(db, services =>
        {
            Reaching(keys, provider)(services);
            services.Replace(ServiceDescriptor.Singleton<DevSignInCollector>(collector));
            // What an app's own configuration of every OpenID Connect handler could set: the stand-in's flow holds over it.
            services.PostConfigureAll<OpenIdConnectOptions>(o =>
            {
                o.AuthenticationMethod = OpenIdConnectRedirectBehavior.FormPost;
                o.PushedAuthorizationBehavior = PushedAuthorizationBehavior.Require;
            });
        }, methods: Supplied);
        using var http = Client(app);

        using var challenged = await ChallengeAsync(http, name);
        var picker = Picker(challenged);
        var page = await ShownAsync(http, picker);
        using var picked = await PickAsync(http, picker, page, fields: [("email", "kim@tenant.test")]);
        using var asked = await CalledBackFromPickerAsync(http, picked, $"https://localhost/signin-external/{name}");
        using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));

        Assert.Contains(provider.Authority, page, StringComparison.Ordinal);
        Assert.Equal("/", made.Headers.Location?.ToString());
        Assert.Equal(provider.Authority, await BoundAsync(db, name));
        Assert.NotNull(await LoginHolderAsync(app, name, "kim@tenant.test"));
        Assert.DoesNotContain(ProviderNet.Reached, r => r.StartsWith(provider.Authority, StringComparison.Ordinal));
        Assert.Empty(provider.Secrets);
    }

    [Fact]
    public async Task An_apps_own_authentication_service_and_options_factories_still_answer_under_dev_as_registered_and_its_scheme_is_stood_in()
    {
        var db = await DatabaseAsync();
        var saw = new AppSaw();
        await using (var app = await DevHostAsync(db, GoogleOfTheApps(saw), before: services =>
        {
            services.AddSingleton(saw);
            services.AddSingleton<IAuthenticationService, AppAuthentication>();
            services.AddTransient(typeof(Microsoft.Extensions.Options.IOptionsFactory<>), typeof(AppOptionsFactory<>));
            services.AddTransient<Microsoft.Extensions.Options.IOptionsFactory<GoogleOptions>, GoogleOptionsFactory>();
        }))
        {
            using var http = Client(app);

            using var first = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
            using var second = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));

            Picker(first);
            Picker(second);
            Assert.Equal((2, 1, 0), (saw.Challenges, saw.Made, saw.Disposed));
            Assert.True(saw.Built.ContainsKey(typeof(AuthenticationOptions)));
            Assert.True(saw.ClosedGoogle);
        }
        Assert.Equal(1, saw.Disposed);
    }

    [Fact]
    public async Task An_apps_post_configuration_after_sign_in_that_points_a_stood_in_scheme_back_at_its_provider_refuses_the_start()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => DevHostAsync(db, Google(new ArmedCollector(), also: services =>
            services.PostConfigure<GoogleOptions>(GoogleDefaults.AuthenticationScheme, o => o.AuthorizationEndpoint = "https://accounts.google.com/o/oauth2/v2/auth"))));

        Assert.Contains("Levee's dev provider stands in for Google, and the GoogleOptions its handler is handed don't reach it alone", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: let the app's IOptionsFactory<GoogleOptions> run every IPostConfigureOptions<GoogleOptions>", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_scheme_the_setting_names_real_goes_to_its_provider_under_dev()
    {
        var db = await DatabaseAsync();
        await using var app = await DevHostAsync(db, services =>
        {
            services.Replace(ServiceDescriptor.Singleton<DevSignInCollector>(new ArmedCollector()));
            services.AddAuthentication().AddGoogle(google => (google.ClientId, google.ClientSecret) = ("real-client", "real-secret"));
        }, settings: new Dictionary<string, string?> { [DevSignInComposition.RealSetting + ":0"] = "Google" });
        using var http = Client(app);

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));

        Assert.StartsWith("https://accounts.google.com/", challenged.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal("real-client", HttpUtility.ParseQueryString(challenged.Headers.Location.Query)["client_id"]);
    }

    [Theory]
    [InlineData("local-web", "http://localhost:5001/signin-oidc", "form-action 'self' http://localhost:5001;")]
    [InlineData("local-web", "http://localhost:5002/signin-oidc", "form-action 'self';")]
    [InlineData("web", "http://localhost:5001/signin-oidc", "form-action 'self';")]
    [InlineData("web", Web, "form-action 'self';")]
    [InlineData("", "http://localhost:5001/signin-oidc", "form-action 'self';")]
    [InlineData("registered", "http://localhost:6103/signin-oidc", "form-action 'self';")]
    [InlineData("registered", "http://localhost:6104/signin-oidc", "form-action 'self';")]
    [InlineData("registered", "https://third.example/signed-in", "form-action 'self';")]
    [InlineData("app", AppRedirect, "form-action 'self' com.example.app:;")]
    [InlineData("app", "com.example.app:/elsewhere", "form-action 'self';")]
    [InlineData("linked-app", "https://notes.example.com/signed-in", "form-action 'self' https://notes.example.com;")]
    public async Task The_page_lets_its_form_reach_a_webs_registered_callback_on_this_machine_or_a_native_apps_registered_redirect(string client, string callback,
        string formAction)
    {
        var db = await DatabaseAsync();
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.WebClientAsync(source, "local-web", "local-web-secret", new Uri("http://localhost:5001/signin-oidc"),
                new Uri("http://localhost:5001/signout-callback-oidc"), Ct);
            await LeveeIdentitySetup.NativeClientAsync(source, "app", "The app", new Uri(AppRedirect), guests: false, Ct);
            await LeveeIdentitySetup.NativeClientAsync(source, "linked-app", "The linked app", new Uri("https://notes.example.com/signed-in"), guests: false, Ct);
        }
        await using var app = await DevHostAsync(db, Google(new ArmedCollector()));
        // A third party that registered itself with a callback on this machine, as written: no web, so no origin the form reaches.
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var registered = new OpenIddict.Abstractions.OpenIddictApplicationDescriptor
            {
                ClientId = "registered", ClientType = OpenIddict.Abstractions.OpenIddictConstants.ClientTypes.Public,
                ConsentType = OpenIddict.Abstractions.OpenIddictConstants.ConsentTypes.Explicit,
            };
            registered.RedirectUris.Add(new Uri("http://localhost:6103/signin-oidc"));
            registered.RedirectUris.Add(new Uri("https://third.example/signed-in"));
            registered.Permissions.UnionWith([OpenIddict.Abstractions.OpenIddictConstants.Permissions.Endpoints.Authorization,
                OpenIddict.Abstractions.OpenIddictConstants.Permissions.ResponseTypes.Code]);
            registered.Properties[ThirdParty.Property] = JsonSerializer.SerializeToElement(ThirdParty.Registered);
            await scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictApplicationManager>().CreateAsync(registered, Ct);
        }
        using var http = Client(app);
        var authorize = $"/connect/authorize?client_id={client}&response_type=code&redirect_uri={Uri.EscapeDataString(callback)}";

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", authorize));
        var picker = Picker(challenged);
        using var page = await http.GetAsync(picker.TrimStart('/'), Ct);
        // A form the page answers with a problem is the same page, its form sent the same way again.
        using var again = await PickAsync(http, picker, await page.Content.ReadAsStringAsync(Ct), fields: [("email", "not-an-email")]);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.BadRequest), (page.StatusCode, again.StatusCode));
        Assert.Contains(formAction, page.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Contains(formAction, again.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_returning_persons_sign_in_from_the_page_leads_only_where_its_form_may_reach_on_to_the_webs_callback()
    {
        const string callback = "http://localhost:5001/signin-oidc";
        var db = await DatabaseAsync();
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.WebClientAsync(source, "local-web", "local-web-secret", new Uri(callback), new Uri("http://localhost:5001/signout-callback-oidc"), Ct);
        }
        await using var app = await DevHostAsync(db, Google(new ArmedCollector()));
        // The person's first sign-in, which ends on the Host's own page that makes the account.
        using (var first = Client(app))
        {
            using var challenged = await PostAsync(first, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
            var picker = Picker(challenged);
            using var picked = await PickAsync(first, picker, await ShownAsync(first, picker), fields: [("email", "ada@example.com")]);
            using var asked = await CalledBackFromPickerAsync(first, picked, "https://localhost/signin-google");
            using var made = await PostAsync(first, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
            Assert.NotNull(await LoginHolderAsync(app, "Google", "ada@example.com"));
        }
        using var http = Client(app);
        var verifier = Base64UrlEncoder.Encode(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var authorize = $"/connect/authorize?client_id=local-web&response_type=code&scope=openid&redirect_uri={Uri.EscapeDataString(callback)}&state=s"
            + $"&code_challenge={Base64UrlEncoder.Encode(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier)))}&code_challenge_method=S256";

        // Returning: the same person, from the web's authorization, goes on through it to the web's callback with no page between.
        using var challengedAgain = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", authorize));
        var again = Picker(challengedAgain);
        using var page = await http.GetAsync(again.TrimStart('/'), Ct);
        var formAction = Regex.Match(page.Headers.GetValues("Content-Security-Policy").Single(), "form-action ([^;]+)").Groups[1].Value.Split(' ');
        using var sent = await PickAsync(http, again, await page.Content.ReadAsStringAsync(Ct), fields: [("email", "ada@example.com")]);
        var hops = new List<Uri>();
        for (var at = sent; at.StatusCode == HttpStatusCode.Redirect && hops.Count < 8;)
        {
            var next = new Uri(new Uri("https://localhost/"), at.Headers.Location!);
            hops.Add(next);
            if (next.Authority != "localhost")
            {
                break;
            }
            at = await http.GetAsync(next.PathAndQuery.TrimStart('/'), Ct);
        }

        // Each hop the form's post led to is one its policy allows, the Host's own and then the web's callback, as a browser holds them.
        Assert.Equal(callback, hops[^1].GetLeftPart(UriPartial.Path));
        Assert.NotNull(System.Web.HttpUtility.ParseQueryString(hops[^1].Query)["code"]);
        Assert.All(hops, hop => Assert.True(hop.GetLeftPart(UriPartial.Authority) == "https://localhost" || formAction.Contains(hop.GetLeftPart(UriPartial.Authority)),
            $"{hop} is outside form-action {string.Join(' ', formAction)}"));
        Assert.Equal(["'self'", "http://localhost:5001"], formAction);
    }

    [Fact]
    public async Task A_native_apps_sign_in_from_the_page_leads_only_where_its_form_may_reach_on_to_the_apps_redirect()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db, guests: false);
        await using var app = await DevHostAsync(db, Google(new ArmedCollector()));
        using (var first = Client(app))
        {
            using var challenged = await PostAsync(first, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
            var picker = Picker(challenged);
            using var picked = await PickAsync(first, picker, await ShownAsync(first, picker), fields: [("email", "ada@example.com")]);
            using var asked = await CalledBackFromPickerAsync(first, picked, "https://localhost/signin-google");
            using var made = await PostAsync(first, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
        }
        using var http = Client(app);
        var verifier = Base64UrlEncoder.Encode(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var authorize = $"/connect/authorize?client_id=app&response_type=code&scope=openid%20offline_access&redirect_uri={Uri.EscapeDataString(AppRedirect)}&state=s"
            + $"&code_challenge={Base64UrlEncoder.Encode(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier)))}&code_challenge_method=S256";

        using var challengedAgain = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", authorize));
        var again = Picker(challengedAgain);
        using var page = await http.GetAsync(again.TrimStart('/'), Ct);
        var formAction = Regex.Match(page.Headers.GetValues("Content-Security-Policy").Single(), "form-action ([^;]+)").Groups[1].Value.Split(' ');
        using var sent = await PickAsync(http, again, await page.Content.ReadAsStringAsync(Ct), fields: [("email", "ada@example.com")]);
        var hops = new List<Uri>();
        for (var at = sent; at.StatusCode == HttpStatusCode.Redirect && hops.Count < 8;)
        {
            var next = new Uri(new Uri("https://localhost/"), at.Headers.Location!);
            hops.Add(next);
            if (next.Authority != "localhost")
            {
                break;
            }
            at = await http.GetAsync(next.PathAndQuery.TrimStart('/'), Ct);
        }

        Assert.Equal(AppRedirect, hops[^1].GetLeftPart(UriPartial.Path));
        Assert.NotNull(System.Web.HttpUtility.ParseQueryString(hops[^1].Query)["code"]);
        Assert.All(hops, hop => Assert.True(hop.GetLeftPart(UriPartial.Authority) == "https://localhost" || formAction.Contains(hop.Scheme + ":"),
            $"{hop} is outside form-action {string.Join(' ', formAction)}"));
        Assert.Equal(["'self'", "com.example.app:"], formAction);
    }

    [Fact]
    public async Task A_scheme_mounted_under_a_base_is_picked_under_it()
    {
        var db = await DatabaseAsync();
        await using var app = await DevHostAsync(db, Google(new ArmedCollector()), pathBase: "/auth");
        using var http = Client(app);

        using var challenged = await PostAsync(http, "auth/Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        var picker = Picker(challenged, "/auth");
        using var picked = await PickAsync(http, picker, await ShownAsync(http, picker), fields: [("email", "ada@example.com")]);

        Assert.Equal("https://localhost/auth/signin-google", picked.Headers.Location!.GetLeftPart(UriPartial.Path));
    }

    [Fact]
    public async Task A_picker_the_Host_moves_is_where_it_moved_it()
    {
        var db = await DatabaseAsync();
        await using var app = await DevHostAsync(db, Google(new ArmedCollector()), pathBase: "/auth", identity: o => o.Paths.DevSignIn = "/local/who");
        using var http = Client(app);

        using var challenged = await PostAsync(http, "auth/Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        var picker = Picker(challenged, "/auth", "/local/who");
        using var picked = await PickAsync(http, picker, await ShownAsync(http, picker), fields: [("email", "ada@example.com")]);
        using var levees = await http.GetAsync("auth" + PickerPath + "/anything", Ct);

        Assert.Contains($"path={picker}", string.Join(';', challenged.Headers.GetValues("Set-Cookie")), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("https://localhost/auth/signin-google", picked.Headers.Location!.GetLeftPart(UriPartial.Path));
        Assert.Equal(HttpStatusCode.NotFound, levees.StatusCode);
    }

    [Fact]
    public async Task A_page_answering_where_the_picker_would_is_refused_only_where_the_picker_is_mapped()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => DevHostAsync(db, Google(new ArmedCollector()),
            identity: o => o.Paths.Pages.Login = PickerPath + "/login"));
        await using var deployed = await HostAsync(db, m => m.Passwords(), identity: o => o.Paths.Pages.Login = PickerPath + "/login");
        // The path itself, or one deeper, is never the picker's to answer.
        await using var beside = await DevHostAsync(db, Google(new ArmedCollector()), identity: o => (o.Paths.Pages.Login, o.Paths.Pages.Code) = (PickerPath, PickerPath + "/code/x"));

        Assert.Contains("o.Paths.DevSignIn (/dev/sign-in) meets o.Paths.Pages.Login (/dev/sign-in/login)", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_start_scheme_it_cant_stand_in_for_refuses_the_start_unless_the_setting_names_it_real()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => DevHostAsync(db, TestProviderAdded));
        await using var started = await DevHostAsync(db, TestProviderAdded, settings: new Dictionary<string, string?> { [DevSignInComposition.RealSetting + ":0"] = "Test" });

        Assert.Contains("Test's handler (TestProvider) is neither OAuth 2.0 nor OpenID Connect", refused.Message, StringComparison.Ordinal);
        Assert.Contains("\"Real\": [ \"Test\" ]", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Handed_the_collector_outside_development_the_host_refuses_to_start_and_unhanded_it_has_no_dev_page()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => HostAsync(db, m => m.Passwords().ExternalLogins(), identity: o => o.Variables = Handed));
        // A real scheme: without the collector nothing stands in, and external logins with none refuse the start.
        await using var plain = await HostAsync(db, m => m.Passwords().ExternalLogins(), environment: "Development",
            services: s => s.AddAuthentication().AddGoogle(google => (google.ClientId, google.ClientSecret) = ("real-client", "real-secret")));
        using var http = Client(plain);
        using var page = await http.GetAsync(PickerPath.TrimStart('/') + "/anything", Ct);

        Assert.Contains("outside Development", refused.Message, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
        Assert.Null(plain.Services.GetService<DevSignIn>());
    }
}

/// <summary>The dev provider's own judgments, with no Host: who a form names, which web a challenge is for, and which names are this machine's.</summary>
public sealed class DevSignInJudgments
{
    [Theory]
    [InlineData("/Identity/Account/ExternalLogin?handler=Callback&returnUrl=%2Fconnect%2Fauthorize%3Fclient_id%3Dconsole%26scope%3Dopenid", "console")]
    [InlineData("/auth/Identity/Account/ExternalLogin?handler=Callback&returnUrl=%2Fauth%2Fconnect%2Fauthorize%3Fclient_id%3Dadmin", "admin")]
    [InlineData("/Identity/Account/ExternalLogin?handler=Callback&returnUrl=%2F", null)]
    [InlineData("/Identity/Account/Logins?handler=Callback", null)]
    [InlineData(null, null)]
    public void A_challenges_web_is_the_client_of_the_authorize_request_it_returns_to(string? redirect, string? client) =>
        Assert.Equal(client, DevChallenges.WebClient(redirect, new LeveeIdentityPaths().Authorize));

    [Theory]
    [InlineData("http://localhost:5001/signin-oidc", "http://localhost:5001")]
    [InlineData("https://admin.localhost/signin-oidc", "https://admin.localhost")]
    [InlineData("http://127.0.0.1:5001/signin-oidc", "http://127.0.0.1:5001")]
    [InlineData("http://[::1]:5001/signin-oidc", null)]
    [InlineData("http://ada:secret@localhost:5001/signin-oidc", "http://localhost:5001")]
    [InlineData("https://acme.example/signin-oidc", null)]
    [InlineData("/signin-oidc", null)]
    [InlineData("javascript:alert(1)", null)]
    public void A_challenges_web_origin_is_its_authorize_requests_callback_on_this_machine(string callback, string? origin) =>
        Assert.Equal(origin, DevChallenges.WebOrigin(
            "/Identity/Account/ExternalLogin?handler=Callback&returnUrl=" + Uri.EscapeDataString("/connect/authorize?client_id=web&redirect_uri=" + Uri.EscapeDataString(callback)),
            new PathString(new LeveeIdentityPaths().Authorize)));

    [Fact]
    public void A_challenges_web_origin_is_read_from_the_authorize_request_where_its_mounted_never_a_page_whose_path_ends_alike() =>
        Assert.Equal("http://localhost:5001", DevChallenges.WebOrigin(
            "/auth/external/authorize?handler=Callback&returnUrl=" + Uri.EscapeDataString("/auth/authorize?client_id=web&redirect_uri=" + Uri.EscapeDataString("http://localhost:5001/signin-oidc")),
            new PathString("/auth/authorize")));

    [Theory]
    [InlineData("https://ada-dev.trycloudflare.com/auth/", "https://ada-dev.trycloudflare.com/auth/", true)]
    [InlineData("https://ada-dev.trycloudflare.com/auth/", "https://ada-dev.trycloudflare.com/auth", false)]
    [InlineData("https://ada-dev.trycloudflare.com/auth", "https://ada-dev.trycloudflare.com/auth/", false)]
    [InlineData("https://ada-dev.trycloudflare.com/auth/", "https://ada-dev.trycloudflare.com/auth//", false)]
    [InlineData("https://ada-dev.trycloudflare.com", "https://ada-dev.trycloudflare.com/", true)]
    public void A_public_urls_issuer_is_it_exactly_as_discovery_publishes_it(string served, string issuer, bool issues) =>
        Assert.Equal(issues, DevPublicUrl.Of(served)!.Issues(new Uri(issuer)));

    [Theory]
    [InlineData("com.example.app:/signed-in", "com.example.app:")]
    [InlineData("com.example.app://signed-in", "com.example.app:")]
    [InlineData("https://notes.example.com/signed-in", "https://notes.example.com")]
    [InlineData("https://ada:secret@notes.example.com:8443/signed-in", "https://notes.example.com:8443")]
    [InlineData("https://localhost:5001/signed-in", null)]
    [InlineData("https://127.0.0.1/signed-in", null)]
    [InlineData("https://[2001:db8::1]/signed-in", null)]
    [InlineData("http://notes.example.com/signed-in", null)]
    [InlineData("notes:/signed-in", null)]
    [InlineData("javascript:alert(1)", null)]
    public void A_native_apps_redirect_is_its_private_use_scheme_or_its_links_origin(string redirect, string? source) =>
        Assert.Equal(source, DevChallenges.NativeSource(new Uri(redirect)));

    [Fact]
    public void A_form_names_an_email_or_a_subject_its_own_claims_never_the_providers()
    {
        var (ada, _) = DevSignInPages.Typed(" Ada@Example.com ", "", "", "hd=example.com\n\nemail_verified=false");
        var (subject, _) = DevSignInPages.Typed(null, "00u-kim", null, null);

        Assert.Equal(("ada@example.com", "Ada@Example.com", "Ada"), (ada!.Subject, ada.Email, ada.Name));
        Assert.Equal([new("hd", "example.com"), new("email_verified", "false")], ada.Claims);
        Assert.Equal(("00u-kim", null, "00u-kim"), (subject!.Subject, subject.Email, subject.Name));
        Assert.Null(DevSignInPages.Typed(null, null, "Ada", null).Who);
        Assert.Null(DevSignInPages.Typed("ada", null, null, null).Who);
        Assert.Null(DevSignInPages.Typed("ada@example.com", null, null, "iss=https://elsewhere.example").Who);
        Assert.Null(DevSignInPages.Typed("ada@example.com", null, null, "no equals").Who);
        Assert.Null(DevSignInPages.Typed("ada@example.com", null, null, string.Join('\n', Enumerable.Range(0, DevSignIn.MostClaims + 1).Select(i => $"c{i}=v"))).Who);
    }

    [Theory]
    [InlineData("localhost", true)]
    [InlineData("site.localhost:5101", true)]
    [InlineData("127.0.0.1:5100", true)]
    [InlineData("[::1]:5100", true)]
    [InlineData("rebound.example", false)]
    [InlineData("localhost.example", false)]
    [InlineData("10.0.0.5", false)]
    public void Only_a_name_this_machine_answers_is_one_the_provider_answers(string host, bool local) =>
        Assert.Equal(local, DevSignIn.LocalHost(new HostString(host)));

    [Fact]
    public void An_arms_as_is_an_email_whose_subject_is_it_lower_cased_or_a_subject_alone()
    {
        Assert.Equal(("ada@example.com", "Ada@Example.com"), (DevIdentity.Of("Ada@Example.com").Subject, DevIdentity.Of("Ada@Example.com").Email));
        Assert.Equal(("00u-kim", null), (DevIdentity.Of("00u-kim").Subject, DevIdentity.Of("00u-kim").Email));
    }
}

/// <summary>What an app's own authentication service and options factories were asked for.</summary>
internal sealed class AppSaw
{
    public int Challenges;

    public int Made;

    public int Disposed;

    public bool ClosedGoogle;

    public System.Collections.Concurrent.ConcurrentDictionary<Type, bool> Built { get; } = new();
}

/// <summary>An app's own authentication service, one for the process: each call made by the framework's, from the request's services.</summary>
internal sealed class AppAuthentication : IAuthenticationService, IDisposable
{
    private readonly AppSaw _saw;

    public AppAuthentication(AppSaw saw)
    {
        _saw = saw;
        Interlocked.Increment(ref saw.Made);
    }

    private static AuthenticationService Framework(HttpContext context) => new(context.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>(),
        context.RequestServices.GetRequiredService<IAuthenticationHandlerProvider>(), context.RequestServices.GetRequiredService<IClaimsTransformation>(),
        context.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<AuthenticationOptions>>());

    public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) => Framework(context).AuthenticateAsync(context, scheme);

    public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
    {
        Interlocked.Increment(ref _saw.Challenges);
        return Framework(context).ChallengeAsync(context, scheme, properties);
    }

    public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Framework(context).ForbidAsync(context, scheme, properties);

    public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) =>
        Framework(context).SignInAsync(context, scheme, principal, properties);

    public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Framework(context).SignOutAsync(context, scheme, properties);

    public void Dispose() => Interlocked.Increment(ref _saw.Disposed);
}

internal sealed class AppOptionsFactory<[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] TOptions>(
    IEnumerable<Microsoft.Extensions.Options.IConfigureOptions<TOptions>> setups, IEnumerable<Microsoft.Extensions.Options.IPostConfigureOptions<TOptions>> posts,
    IEnumerable<Microsoft.Extensions.Options.IValidateOptions<TOptions>> validations, AppSaw saw)
    : Microsoft.Extensions.Options.OptionsFactory<TOptions>(setups, posts, validations)
    where TOptions : class
{
    protected override TOptions CreateInstance(string name)
    {
        saw.Built[typeof(TOptions)] = true;
        return base.CreateInstance(name);
    }
}

/// <summary>An app's factory for Google's options alone: registered closed, it answers for them over any open one.</summary>
internal sealed class GoogleOptionsFactory(IEnumerable<Microsoft.Extensions.Options.IConfigureOptions<GoogleOptions>> setups,
    IEnumerable<Microsoft.Extensions.Options.IPostConfigureOptions<GoogleOptions>> posts, IEnumerable<Microsoft.Extensions.Options.IValidateOptions<GoogleOptions>> validations,
    AppSaw saw) : Microsoft.Extensions.Options.OptionsFactory<GoogleOptions>(setups, posts, validations)
{
    protected override GoogleOptions CreateInstance(string name)
    {
        saw.ClosedGoogle = true;
        return base.CreateInstance(name);
    }
}
