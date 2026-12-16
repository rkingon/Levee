using System.Collections.Concurrent;
using System.Net;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Fixtures;
using Levee.Generated;
using Levee.Http;
using Levee.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A user's consent begun and finished in a Host with no web, mounted under <c>/app</c>, for the browser signed in on the
/// provider's pages: its session read by <see cref="LeveeIdentitySession.Scheme"/>, the begin's form rendered on a page that
/// requires it, and the operations' own bearer default left as it is.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string Mount = "/app";

    private const string ConsentPassword = "Correct-horse-61";

    private sealed record ConsentHost(WebApplication App, Database Db, SharedWire Tokens, LevelledLogs Logs, ConcurrentQueue<Principal> Callers, string Tenant, DirectoryInfo Ring) : IAsyncDisposable
    {
        public int Exchanges => Tokens.Sent.Count(s => s.Body.StartsWith("grant_type=authorization_code", StringComparison.Ordinal));

        public async Task<long> AttemptsAsync() => (long)(await OwnerScalarAsync(Db, $"select count(*) from levee_oauth_attempt where scope = '{Tenant}'"))!;

        public async ValueTask DisposeAsync()
        {
            await App.DisposeAsync();
            Tokens.Dispose();
            Ring.Delete(recursive: true);
        }
    }

    /// <summary>
    /// The Host, its consent's refusal answered with the app's page where <paramref name="page"/>, else Levee's plain text; its
    /// begin's form a component where <paramref name="component"/>, its antiforgery then only what naming the page composes.
    /// </summary>
    private async Task<ConsentHost> ConsentHostAsync(bool page = false, bool component = false)
    {
        var db = await DatabaseAsync();
        await OwnerScalarAsync(db, VendorLinksDb.Sql + PostgresFixture.Held<VendorLinksDb>());
        var ring = Directory.CreateTempSubdirectory("levee-ring-");
        var tokens = new SharedWire((_, _) => Task.FromResult(SharedWire.Token("a-1", "r-1")));
        var logs = new LevelledLogs();
        var callers = new ConcurrentQueue<Principal>();
        var tenant = $"t{Guid.CreateVersion7():N}";
        // The app's own mapping: the person LeveeSignIn.Principal makes of the session, a member of the one tenant here.
        Principal? Caller(System.Security.Claims.ClaimsPrincipal user)
        {
            if (LeveeSignIn.Principal(user) is not Person person)
            {
                return null;
            }
            callers.Enqueue(person);
            return new Member(person.Subject, tenant);
        }
        var app = await HostAsync(db, pathBase: Mount,
            context: s =>
            {
                s.AddDbContext<VendorLinksDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
                s.AddLeveePostgres<VendorLinksDb>();
                s.RemoveAll<Microsoft.Extensions.Options.IValidateOptions<VersionedOperations>>();
                s.AddScoped<IVendorLinks, EfVendorLinks>();
            },
            services: s =>
            {
                s.RemoveAll<IAccessPolicy>();
                s.AddSingleton<IAccessPolicy, ConsentOrIdentityAccess>();
                s.AddSingleton<ILoggerProvider>(logs);
                if (!component)
                {
                    s.AddAntiforgery();
                }
                if (page || component)
                {
                    s.AddLeveeHostPages(o => o.ConsentRefused<AppConsentRefused>());
                }
                s.AddDataProtection().SetApplicationName("levee-identity-consent-tests").PersistKeysToFileSystem(ring);
                s.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("consent_drive_authorization_code"), tokens);
                s.AddSingleton(new ConsentDriveSettings(new Uri("https://auth.drive.test/oauth/authorize"), new Uri("https://auth.drive.test/oauth/token")));
                s.AddLeveeProvider<ConsentDriveApi>(http => http.BaseAddress = new Uri("https://drive.test/"), o => o.RetryDelay = TimeSpan.Zero)
                    .AddLeveeAuthorizationCode<ConsentDriveSettings>(c => new AuthorizationCodeClient(c.AuthorizeUrl, c.TokenUrl, "app", "s3cret", new Uri($"https://localhost{Mount}/drive/callback")),
                        o => o.Scope = "files.read");
            },
            map: app =>
            {
                var formPage = component
                    ? app.MapGet("/{tenant}/links/{id:guid}", (string tenant, Guid id, HttpContext http) =>
                        new RazorComponentResult<AppConsentForm>(new { Action = $"{http.Request.PathBase}/{tenant}/links/{id}/connect" }))
                    : app.MapGet("/{tenant}/links/{id:guid}", (string tenant, Guid id, HttpContext http, IAntiforgery antiforgery) =>
                    {
                        var token = antiforgery.GetAndStoreTokens(http);
                        var action = HtmlEncoder.Default.Encode($"{http.Request.PathBase}/{tenant}/links/{id}/connect");
                        return Results.Content($"""<form method="post" action="{action}"><input type="hidden" name="{token.FormFieldName}" value="{token.RequestToken}"></form>""", "text/html");
                    });
                formPage.RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = LeveeIdentitySession.Scheme });
                app.MapPost("/{tenant}/links/{id:guid}/connect", (string tenant, Guid id, HttpContext http) =>
                    LeveeConsent.Begin(new ConnectConsentLink(id, tenant), $"{http.Request.PathBase}/{tenant}/links/{id}", LeveeIdentitySession.Scheme, Caller));
                app.MapLeveeConsent("/drive/callback", callback => new FinishConsentLink(callback), LeveeIdentitySession.Scheme, Caller);
                // A begin that binds the form: ASP.NET's own check runs first, for the default scheme's no one, unless it's left to the begin.
                app.UseAntiforgery();
                app.MapPost("/form-bound/connect", ([FromForm] string tenant, [FromForm] Guid id, HttpContext http) =>
                    LeveeConsent.Begin(new ConnectConsentLink(id, tenant), $"{http.Request.PathBase}/{tenant}/links/{id}", LeveeIdentitySession.Scheme, Caller));
                app.MapPost("/form-bound/left/connect", ([FromForm] string tenant, [FromForm] Guid id, HttpContext http) =>
                    LeveeConsent.Begin(new ConnectConsentLink(id, tenant), $"{http.Request.PathBase}/{tenant}/links/{id}", LeveeIdentitySession.Scheme, Caller))
                    .DisableAntiforgery();
            });
        return new(app, db, tokens, logs, callers, tenant, ring);
    }

    /// <summary>A person with a password, signed in on the provider's page under the mount, in a browser of their own.</summary>
    private static async Task<(HttpClient Browser, string Subject)> ConsentSignedInAsync(ConsentHost host, HttpClient? browser = null)
    {
        var email = Address();
        var subject = await UserAsync(host.App, email, ConsentPassword);
        browser ??= Client(host.App);
        await PasswordSignInAsync(browser, email);
        return (browser, subject);
    }

    private static async Task PasswordSignInAsync(HttpClient browser, string email)
    {
        var login = await browser.GetStringAsync($"{Mount.TrimStart('/')}/Identity/Account/Login", Ct);
        using var signedIn = await browser.PostAsync($"{Mount.TrimStart('/')}/Identity/Account/Login?handler=Password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Name"] = email, ["Password"] = ConsentPassword, ["ReturnUrl"] = Mount + "/", ["__RequestVerificationToken"] = Antiforgery().Match(login).Groups[1].Value,
        }), Ct);
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
    }

    /// <summary>The Host's page with the begin's form: where it posts, and the token it carries.</summary>
    private static async Task<(string Action, string Token)> ConsentFormAsync(HttpClient browser, ConsentHost host, Guid link)
    {
        using var page = await browser.GetAsync($"{Mount.TrimStart('/')}/{host.Tenant}/links/{link}", Ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var form = ConsentForm().Match(await page.Content.ReadAsStringAsync(Ct));
        return (form.Groups[1].Value, form.Groups[2].Value);
    }

    private static Task<HttpResponseMessage> PostConsentAsync(HttpClient browser, string action, string token) =>
        browser.PostAsync(action, new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token)]), Ct);

    private static string Begun(HttpResponseMessage begun) =>
        System.Web.HttpUtility.ParseQueryString(begun.Headers.Location!.Query)["state"]!;

    [GeneratedRegex("<form method=\"post\" action=\"([^\"]+)\"><input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex ConsentForm();

    [Fact]
    public async Task A_consent_in_a_Host_is_begun_from_its_own_page_as_the_signed_in_person_and_comes_back_beneath_the_mount()
    {
        await using var host = await ConsentHostAsync();
        var (browser, subject) = await ConsentSignedInAsync(host);
        var link = Guid.CreateVersion7();

        var (action, token) = await ConsentFormAsync(browser, host, link);
        Assert.Equal($"{Mount}/{host.Tenant}/links/{link}/connect", action);
        using var begun = await PostConsentAsync(browser, action, token);
        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);
        var authorize = System.Web.HttpUtility.ParseQueryString(begun.Headers.Location!.Query);
        Assert.StartsWith("https://auth.drive.test/oauth/authorize", begun.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.Equal($"https://localhost{Mount}/drive/callback", authorize["redirect_uri"]);

        using var back = await browser.GetAsync($"{new Uri(authorize["redirect_uri"]!).AbsolutePath.TrimStart('/')}?code=code-{Guid.CreateVersion7():N}&state={Uri.EscapeDataString(Begun(begun))}", Ct);
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        Assert.Equal($"{Mount}/{host.Tenant}/links/{link}", back.Headers.Location!.OriginalString);
        Assert.Equal(1, host.Exchanges);
        // The person the app's generated mapping made, from the session in a token's claims: the cookie's own sign-in among them.
        var person = Assert.IsType<Person>(host.Callers.Last());
        Assert.Equal(subject, person.Subject);
        Assert.False(string.IsNullOrEmpty(person.SessionId));
        Assert.All(host.Callers, c => Assert.Equal(person, c));
    }

    [Fact]
    public async Task A_Hosts_consent_form_rendered_by_a_component_for_the_session_begins_and_finishes_beneath_the_mount()
    {
        await using var host = await ConsentHostAsync(component: true);
        var (browser, subject) = await ConsentSignedInAsync(host);
        var link = Guid.CreateVersion7();

        var (action, token) = await ConsentFormAsync(browser, host, link);
        using var begun = await PostConsentAsync(browser, action, token);
        using var back = await browser.GetAsync($"{Mount.TrimStart('/')}/drive/callback?code=code-{Guid.CreateVersion7():N}&state={Uri.EscapeDataString(Begun(begun))}", Ct);

        Assert.Equal($"{Mount}/{host.Tenant}/links/{link}/connect", action);
        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        Assert.Equal($"{Mount}/{host.Tenant}/links/{link}", back.Headers.Location!.OriginalString);
        Assert.Equal(1, host.Exchanges);
        Assert.Equal(subject, host.Callers.Last().Subject);
    }

    [Fact]
    public async Task A_Hosts_consent_page_sends_no_one_signed_in_to_the_mounted_sign_in_page_and_its_begin_answers_them_401()
    {
        await using var host = await ConsentHostAsync();
        var browser = Client(host.App);
        var link = Guid.CreateVersion7();

        using var page = await browser.GetAsync($"{Mount.TrimStart('/')}/{host.Tenant}/links/{link}", Ct);
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.StartsWith($"{Mount}/Identity/Account/Login", At(page).AbsolutePath, StringComparison.Ordinal);

        // A token as a page renders it for no one, posted with no session: no one to act for, nothing begun.
        var anonymous = await FormTokenAsync(browser, $"{Mount.TrimStart('/')}/Identity/Account/Login");
        using var begun = await PostConsentAsync(browser, $"{Mount}/{host.Tenant}/links/{link}/connect", anonymous);
        Assert.Equal(HttpStatusCode.Unauthorized, begun.StatusCode);
        Assert.DoesNotContain(begun.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : [], c => c.Contains("Levee.Consent", StringComparison.Ordinal));
        Assert.Equal(0, await host.AttemptsAsync());

        // A bearer token is no browser's session: the begin reads the session alone.
        using var bearer = new HttpRequestMessage(HttpMethod.Post, $"{Mount}/{host.Tenant}/links/{link}/connect")
        {
            Content = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", anonymous)]),
        };
        bearer.Headers.Authorization = new("Bearer", "not-a-session");
        using var refused = await browser.SendAsync(bearer, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await browser.GetAsync($"{Mount.TrimStart('/')}/{host.Tenant}/links/{link}/connect", Ct)).StatusCode);
        Assert.Equal(0, await host.AttemptsAsync());
    }

    [Fact]
    public async Task A_consent_form_rendered_for_someone_else_than_the_session_is_refused_as_expired_logged_and_nothing_begun()
    {
        await using var host = await ConsentHostAsync();
        var browser = Client(host.App);
        var link = Guid.CreateVersion7();
        // Rendered before signing in, then posted after: the token is no one's, the begin acts for the person.
        var beforeSignIn = await FormTokenAsync(browser, $"{Mount.TrimStart('/')}/Identity/Account/Login");
        await ConsentSignedInAsync(host, browser);

        using var stale = await PostConsentAsync(browser, $"{Mount}/{host.Tenant}/links/{link}/connect", beforeSignIn);
        Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
        Assert.StartsWith("This form expired. Go back to the page it was on, reload it, and connect again.", await stale.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.DoesNotContain(stale.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : [], c => c.Contains("Levee.Consent", StringComparison.Ordinal));
        var logged = Assert.Single(host.Logs.Entries, e => e.Category == "Levee.Consent");
        Assert.Equal(LogLevel.Warning, logged.Level);
        Assert.Contains($"{Mount}/{host.Tenant}/links/{link}/connect", logged.Message, StringComparison.Ordinal);
        Assert.Contains("LeveeIdentitySession.Scheme", logged.Message, StringComparison.Ordinal);

        // Rendered for one person, posted once another signed in in the same browser: theirs, not the session's.
        var (action, ada) = await ConsentFormAsync(browser, host, link);
        await ConsentSignedInAsync(host, browser);
        using var other = await PostConsentAsync(browser, action, ada);
        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
        Assert.Equal(2, host.Logs.Entries.Count(e => e.Category == "Levee.Consent"));
        Assert.Equal(0, await host.AttemptsAsync());
        Assert.Equal(0, host.Exchanges);

        // The page read again: its token is the session's, and it begins.
        var (_, fresh) = await ConsentFormAsync(browser, host, link);
        using var begun = await PostConsentAsync(browser, action, fresh);
        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);
    }

    [Fact]
    public async Task A_Hosts_consent_refused_to_a_browser_is_the_apps_page_beneath_the_mount()
    {
        await using var host = await ConsentHostAsync(page: true);
        var browser = Client(host.App);
        browser.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        var link = Guid.CreateVersion7();
        var anonymous = await FormTokenAsync(browser, $"{Mount.TrimStart('/')}/Identity/Account/Login");

        using var signedOut = await PostConsentAsync(browser, $"{Mount}/{host.Tenant}/links/{link}/connect", anonymous);
        await ConsentSignedInAsync(host, browser);
        using var expired = await PostConsentAsync(browser, $"{Mount}/{host.Tenant}/links/{link}/connect", anonymous);
        using var unknown = await browser.GetAsync($"{Mount.TrimStart('/')}/drive/callback?code=code-1&state=not-begun", Ct);

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (signedOut.StatusCode, expired.StatusCode, unknown.StatusCode));
        Assert.Equal(("SignInRequired", $"{Mount}/{host.Tenant}/links/{link}"), await ConsentPageAsync(signedOut));
        Assert.Equal(("FormExpired", $"{Mount}/{host.Tenant}/links/{link}"), await ConsentPageAsync(expired));
        Assert.Equal(("NotThisBrowsers", $"{Mount}/"), await ConsentPageAsync(unknown));
        Assert.Equal(0, await host.AttemptsAsync());
    }

    /// <summary>The app's page for a consent's refusal, as its markup says it: why, and the way back.</summary>
    private static async Task<(string Refusal, string Back)> ConsentPageAsync(HttpResponseMessage refused)
    {
        Assert.Equal("text/html", refused.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-referrer", refused.Headers.GetValues("Referrer-Policy").Single());
        var page = await refused.Content.ReadAsStringAsync(Ct);
        return (Regex.Match(page, "<p id=\"refusal\">([^<]*)</p>").Groups[1].Value, WebUtility.HtmlDecode(Regex.Match(page, "<a id=\"back\" href=\"([^\"]*)\"").Groups[1].Value));
    }

    [Fact]
    public async Task A_form_bound_begin_is_left_to_the_begins_own_check_for_the_session()
    {
        await using var host = await ConsentHostAsync();
        var (browser, _) = await ConsentSignedInAsync(host);
        var link = Guid.CreateVersion7();
        var (_, token) = await ConsentFormAsync(browser, host, link);
        FormUrlEncodedContent Form() => new([KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("tenant", host.Tenant), KeyValuePair.Create("id", link.ToString())]);

        using var checkedTwice = await browser.PostAsync($"{Mount}/form-bound/connect", Form(), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, checkedTwice.StatusCode);
        Assert.Equal(0, await host.AttemptsAsync());

        using var begun = await browser.PostAsync($"{Mount}/form-bound/left/connect", Form(), Ct);
        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);
        Assert.Equal(1, await host.AttemptsAsync());
    }

    [Fact]
    public async Task A_consent_begun_by_one_person_is_finished_by_no_one_else_signed_in_in_the_same_browser()
    {
        await using var host = await ConsentHostAsync();
        var (browser, _) = await ConsentSignedInAsync(host);
        var (action, token) = await ConsentFormAsync(browser, host, Guid.CreateVersion7());
        using var begun = await PostConsentAsync(browser, action, token);
        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);

        await ConsentSignedInAsync(host, browser);
        using var back = await browser.GetAsync($"{Mount.TrimStart('/')}/drive/callback?code=code-{Guid.CreateVersion7():N}&state={Uri.EscapeDataString(Begun(begun))}", Ct);
        Assert.NotEqual(HttpStatusCode.Redirect, back.StatusCode);
        Assert.Equal(0, host.Exchanges);
    }

    [Fact]
    public async Task A_session_that_no_longer_holds_begins_and_finishes_nothing()
    {
        await using var host = await ConsentHostAsync();

        // Locked out, its stamp as it was.
        var (locked, lockedSubject) = await ConsentSignedInAsync(host);
        var (action, token) = await ConsentFormAsync(locked, host, Guid.CreateVersion7());
        using (var scope = host.App.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var user = (await users.FindByIdAsync(lockedSubject))!;
            var stamp = await users.GetSecurityStampAsync(user);
            await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddHours(1));
            Assert.Equal(stamp, await users.GetSecurityStampAsync(user));
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostConsentAsync(locked, action, token)).StatusCode);

        // Its stamp changed (a password reset, a sign-out everywhere).
        var (stamped, stampedSubject) = await ConsentSignedInAsync(host);
        (action, token) = await ConsentFormAsync(stamped, host, Guid.CreateVersion7());
        using (var scope = host.App.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            await users.UpdateSecurityStampAsync((await users.FindByIdAsync(stampedSubject))!);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostConsentAsync(stamped, action, token)).StatusCode);

        // A guest's account, live or merged away and not yet deleted, is no person here.
        foreach (var guest in new[] { "null", "now()" })
        {
            var (browser, subject) = await ConsentSignedInAsync(host);
            (action, token) = await ConsentFormAsync(browser, host, Guid.CreateVersion7());
            await OwnerScalarAsync(host.Db, $"insert into identity.levee_guests (subject, deleted_at) values ('{subject}', {guest})");
            Assert.Equal(HttpStatusCode.Unauthorized, (await PostConsentAsync(browser, action, token)).StatusCode);
        }
        Assert.Equal(0, await host.AttemptsAsync());

        // Begun, then its sign-in ended before the vendor sent it back: the callback finishes nothing.
        var (ending, endingSubject) = await ConsentSignedInAsync(host);
        (action, token) = await ConsentFormAsync(ending, host, Guid.CreateVersion7());
        using var begun = await PostConsentAsync(ending, action, token);
        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);
        var session = Assert.IsType<Person>(host.Callers.Last()).SessionId!;
        await OwnerScalarAsync(host.Db, $"insert into identity.levee_ended_sessions (session, subject, ended_at) values ('{session}', '{endingSubject}', now())");
        using var back = await ending.GetAsync($"{Mount.TrimStart('/')}/drive/callback?code=code-{Guid.CreateVersion7():N}&state={Uri.EscapeDataString(Begun(begun))}", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, back.StatusCode);
        Assert.Equal(0, host.Exchanges);

        // The session reads nowhere else: the operations' surface still takes its bearer tokens alone.
        var (signedIn, _) = await ConsentSignedInAsync(host);
        using var whoami = await signedIn.PostAsync($"{Mount}/ops/identity.whoami", System.Net.Http.Json.JsonContent.Create(new { }), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, whoami.StatusCode);
    }
}

/// <summary>The consent probes' members in their tenant, and every other caller as the Identity Host's tests admit it.</summary>
[Refuses("access.tenant", "access.denied")]
internal sealed class ConsentOrIdentityAccess : IAccessPolicy
{
    private readonly ConsentAccess _consent = new();
    private readonly IdentityAccess _identity = new();

    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        request.Principal is Member ? _consent.AuthorizeAsync(request, ct) : _identity.AuthorizeAsync(request, ct);

    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) => _identity.ListsAsync(principal, operation, ct);
}
