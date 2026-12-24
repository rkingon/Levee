using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Fixtures;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

using Levee.Testing;

namespace Levee.IntegrationTests;

/// <summary>
/// A user's consent begun by Levee and finished at its callback, as the app's own role keeps it, through a Host's mapping (an
/// app with no web) whose caller is the browser's own session: the attempt finished once, by the browser and the member that
/// began it, for a member's, the tenant's and an agent's connection, and the browser sent back to a local address alone.
/// </summary>
public sealed class OAuthConsentTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Callback = "/drive/callback";

    private static readonly Uri Site = new("https://app.test/");

    private readonly DirectoryInfo _ring = Directory.CreateTempSubdirectory("levee-ring-");
    private readonly SharedWire _api = new((_, _) => Task.FromResult(SharedWire.Json(HttpStatusCode.OK, """{"count":3}""")));
    private readonly SharedWire _tokens = new((_, _) => Task.FromResult(SharedWire.Token("a-1", "r-1")));
    private WebApplication? _app;
    private readonly string _tenant = $"t{Guid.CreateVersion7():N}";

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
        _api.Dispose();
        _tokens.Dispose();
        _ring.Delete(recursive: true);
    }

    /// <summary>
    /// The Host, its refusal's page named where <paramref name="page"/>, else Levee's plain text; antiforgery registered on its
    /// own where <paramref name="antiforgery"/>, else only as naming the page composes it.
    /// </summary>
    private async Task<WebApplication> HostAsync(bool page = false, bool antiforgery = true, Action<IServiceCollection>? more = null)
    {
        if (await postgres.CountAsync($"select count(*) from pg_class where relname = '{VendorLinksDb.Table}'") == 0)
        {
            await postgres.ExecuteAsync(VendorLinksDb.Sql);
        }
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<VendorLinksDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddScoped<IVendorLinks, EfVendorLinks>();
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<VendorLinksDb>();
        // The probes' context maps none of the roots the shared catalog's versioned operations edit, and none is sent here.
        builder.Services.RemoveAll<Microsoft.Extensions.Options.IValidateOptions<VersionedOperations>>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, ConsentAccess>();
        builder.Services.AddDataProtection().SetApplicationName("levee-consent-tests").PersistKeysToFileSystem(_ring);
        if (antiforgery)
        {
            builder.Services.AddAntiforgery();
        }
        if (page)
        {
            builder.Services.AddLeveeHostPages(o => o.ConsentRefused<AppConsentRefused>());
        }
        // The browser's own session: what a Host with Identity's pages signs a person in with, never a bearer token.
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
        builder.Services.AddAuthorization();
        builder.Services.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("consent_drive_authorization_code"), _tokens);
        builder.Services.AddSingleton(new ConsentDriveSettings(new Uri("https://auth.drive.test/oauth/authorize"), new Uri("https://auth.drive.test/oauth/token")));
        builder.Services.AddLeveeProvider<ConsentDriveApi>(http => http.BaseAddress = new Uri("https://drive.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _api)
            .AddLeveeAuthorizationCode<ConsentDriveSettings>(s => new AuthorizationCodeClient(s.AuthorizeUrl, s.TokenUrl, "app", "s3cret", new Uri(Site, Callback)),
                o => o.Scope = "files.read");
        more?.Invoke(builder.Services);
        var app = _app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/sign-in/{subject}", async (string subject, HttpContext http) =>
        {
            await http.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", subject), new Claim("tenant", _tenant)], "session")));
            return Results.Ok();
        });
        // The member's link and the tenant's install, two forms beginning one consent, finished at its one callback.
        (page
            ? app.MapLeveeConsent<AppConsentForm>("/{tenant}/links/{id:guid}", (string tenant, Guid id) => new ConnectConsentLink(id, tenant), Callback,
                callback => new FinishConsentLink(callback), CookieAuthenticationDefaults.AuthenticationScheme, Session)
            : app.MapLeveeConsent("/{tenant}/links/{id:guid}", (string tenant, Guid id) => new ConnectConsentLink(id, tenant), Callback,
                callback => new FinishConsentLink(callback), CookieAuthenticationDefaults.AuthenticationScheme, Session))
            .Form("/{tenant}/install/{id:guid}", (string tenant, Guid id) => new InstallConsentLink(id, tenant));
        await app.StartAsync(Ct);
        return app;
    }

    private static Principal? Session(ClaimsPrincipal signedIn) => new Member(signedIn.FindFirst("sub")!.Value, signedIn.FindFirst("tenant")!.Value);

    /// <summary>A browser: its cookie jar, signed in as <paramref name="subject"/>.</summary>
    private async Task<HttpClient> BrowserAsync(WebApplication app, string subject)
    {
        var browser = new HttpClient(new Jar(app.GetTestServer().CreateHandler())) { BaseAddress = Site };
        (await browser.GetAsync($"sign-in/{subject}", Ct)).EnsureSuccessStatusCode();
        return browser;
    }

    /// <summary>
    /// The form's page at <paramref name="path"/>, its same-site step taken where the browser holds no antiforgery cookie yet; then
    /// its POST, the token the page rendered: where the browser was sent.
    /// </summary>
    private static async Task<HttpResponseMessage> BeginAsync(HttpClient browser, string path)
    {
        var (action, token) = await FormAsync(browser, path);
        return await browser.PostAsync(action.TrimStart('/'), new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token)]), Ct);
    }

    /// <summary>The form's page as a browser reads it, one same-site step followed: its action and its token.</summary>
    private static async Task<(string Action, string Token)> FormAsync(HttpClient browser, string path)
    {
        var page = await browser.GetStringAsync(path, Ct);
        if (System.Text.RegularExpressions.Regex.Match(page, "url=([^\"]*)\"") is { Success: true } step)
        {
            page = await browser.GetStringAsync(WebUtility.HtmlDecode(step.Groups[1].Value).TrimStart('/'), Ct);
        }
        var form = System.Text.RegularExpressions.Regex.Match(page,
            "<form[^>]* action=\"([^\"]+)\"><input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"([^\"]+)\"");
        Assert.True(form.Success, page);
        return (WebUtility.HtmlDecode(form.Groups[1].Value), WebUtility.HtmlDecode(form.Groups[2].Value));
    }

    private static string StateOf(HttpResponseMessage begun) => Query(begun.Headers.Location!)["state"];

    private static Dictionary<string, string> Query(Uri uri) => uri.Query.TrimStart('?').Split('&')
        .Select(p => p.Split('=', 2)).ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1]));

    private int Exchanges => _tokens.Sent.Count(s => s.Body.StartsWith("grant_type=authorization_code", StringComparison.Ordinal));

    private Task<Result<T>> SendAsync<T>(IOperation<T> operation, Principal caller) =>
        _app!.Services.GetRequiredService<Dispatcher>().SendAsync(operation, caller, Ct);

    private static string Code() => $"code-{Guid.CreateVersion7():N}";

    [Fact]
    public async Task A_consent_begun_comes_back_through_the_callback_finished_once_and_its_grant_sent_with()
    {
        var app = await HostAsync();
        var ada = await BrowserAsync(app, $"ada@{_tenant}");
        var link = Guid.CreateVersion7();

        using var begun = await BeginAsync(ada, $"{_tenant}/links/{link}?returnUrl=%2F{_tenant}%2Flinks");
        var code = Code();
        using var finished = await ada.GetAsync($"{Callback.TrimStart('/')}?code={code}&state={Uri.EscapeDataString(StateOf(begun))}", Ct);
        using var replayed = await ada.GetAsync($"{Callback.TrimStart('/')}?code={code}&state={Uri.EscapeDataString(StateOf(begun))}", Ct);
        var direct = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, StateOf(begun), code)), new Member($"ada@{_tenant}", _tenant));
        var files = await SendAsync(new CountConsentLinkFiles(link, _tenant), new Member($"ada@{_tenant}", _tenant));

        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);
        var request = Query(begun.Headers.Location!);
        Assert.Equal(("code", "app", "https://app.test/drive/callback", "files.read", "S256"),
            (request["response_type"], request["client_id"], request["redirect_uri"], request["scope"], request["code_challenge_method"]));
        Assert.Equal(HttpStatusCode.Redirect, finished.StatusCode);
        Assert.Equal($"/{_tenant}/links", finished.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.BadRequest, replayed.StatusCode);
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, direct.Error?.Code);
        Assert.Equal(3, files.Value);
        Assert.Equal(1, Exchanges);
        var exchange = Query(new Uri($"https://form.test/?{_tokens.Sent.Single(s => s.Body.StartsWith("grant_type=authorization_code", StringComparison.Ordinal)).Body}"));
        Assert.Equal(request["code_challenge"], Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(exchange["code_verifier"])))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_'));
        Assert.Equal("https://app.test/drive/callback", exchange["redirect_uri"]);
    }

    [Fact]
    public async Task A_grant_store_a_test_fails_in_its_scope_fails_that_scopes_sends_alone_once_or_until_its_cleared_and_nothing_reaches_the_vendor()
    {
        GrantStoreFaults faults = null!;
        var app = await HostAsync(more: services => faults = services.AddLeveeGrantStoreFaults());
        var ada = await BrowserAsync(app, $"ada@{_tenant}");
        var link = Guid.CreateVersion7();
        using var begun = await BeginAsync(ada, $"{_tenant}/links/{link}");
        using var finished = await ada.GetAsync($"{Callback.TrimStart('/')}?code={Code()}&state={Uri.EscapeDataString(StateOf(begun))}", Ct);
        var member = new Member($"ada@{_tenant}", _tenant);
        Task<Result<int>> FilesAsync() => SendAsync(new CountConsentLinkFiles(link, _tenant), member);
        Assert.Equal(3, (await FilesAsync()).Value);
        var reached = _api.Sent.Count;

        var elsewhere = faults.Fail($"t{Guid.CreateVersion7():N}");
        var unfaulted = await FilesAsync();
        var once = faults.FailNext(_tenant, GrantStoreStep.Decision);
        var decided = await FilesAsync();
        var after = await FilesAsync();
        Result<int> handed;
        using (var handoff = faults.Fail(_tenant, GrantStoreStep.Handoff))
        {
            handed = await FilesAsync();
            Assert.True(handoff.Failed >= 1);
        }
        var cleared = await FilesAsync();

        Assert.Equal(3, unfaulted.Value);
        Assert.Equal(0, elsewhere.Failed);
        Assert.Equal(LeveeErrors.ProviderUnavailable, decided.Error?.Code);
        Assert.Equal(1, once.Failed);
        Assert.Equal(3, after.Value);
        Assert.Equal(LeveeErrors.ProviderUnavailable, handed.Error?.Code);
        Assert.Equal(3, cleared.Value);
        // The refused sends reached nothing: one request each for the three that went.
        Assert.Equal(reached + 3, _api.Sent.Count);
    }

    [Fact]
    public async Task A_Host_naming_its_refusal_page_alone_begins_from_its_components_form_and_finishes()
    {
        var app = await HostAsync(page: true, antiforgery: false);
        var ada = await BrowserAsync(app, $"ada@{_tenant}");
        var link = Guid.CreateVersion7();

        var (action, token) = await FormAsync(ada, $"{_tenant}/links/{link}");
        var page = await ada.GetStringAsync($"{_tenant}/links/{link}", Ct);
        using var begun = await ada.PostAsync(action.TrimStart('/'), new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token)]), Ct);
        using var finished = await ada.GetAsync($"{Callback.TrimStart('/')}?code={Code()}&state={Uri.EscapeDataString(StateOf(begun))}", Ct);

        Assert.Equal($"/{_tenant}/links/{link}", action);
        Assert.Contains("<p id=\"layout\">", page, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);
        Assert.StartsWith("https://auth.drive.test/oauth/authorize", begun.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, finished.StatusCode);
        Assert.Equal(1, Exchanges);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_consents_begun_in_one_browser_each_finish_once_in_either_order(bool firstFirst)
    {
        var app = await HostAsync();
        var ada = await BrowserAsync(app, $"ada@{_tenant}");
        using var first = await BeginAsync(ada, $"{_tenant}/links/{Guid.CreateVersion7()}");
        using var second = await BeginAsync(ada, $"{_tenant}/links/{Guid.CreateVersion7()}");
        var callbacks = new[] { first, second }.Select(b => $"{Callback.TrimStart('/')}?code={Code()}&state={Uri.EscapeDataString(StateOf(b))}").ToArray();
        if (!firstFirst)
        {
            Array.Reverse(callbacks);
        }

        using var earlier = await ada.GetAsync(callbacks[0], Ct);
        using var later = await ada.GetAsync(callbacks[1], Ct);
        using var earlierAgain = await ada.GetAsync(callbacks[0], Ct);
        using var laterAgain = await ada.GetAsync(callbacks[1], Ct);
        var firstDirect = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, StateOf(first), Code())), new Member($"ada@{_tenant}", _tenant));
        var secondDirect = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, StateOf(second), Code())), new Member($"ada@{_tenant}", _tenant));

        Assert.Equal((HttpStatusCode.Redirect, HttpStatusCode.Redirect), (earlier.StatusCode, later.StatusCode));
        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (earlierAgain.StatusCode, laterAgain.StatusCode));
        Assert.Equal((LeveeErrors.ProviderConsentUnknown, LeveeErrors.ProviderConsentUnknown), (firstDirect.Error?.Code, secondDirect.Error?.Code));
        Assert.Equal(2, Exchanges);
    }

    [Fact]
    public async Task Another_browsers_or_another_members_callback_finishes_nothing_and_leaves_the_attempt_for_its_member()
    {
        var app = await HostAsync();
        var ada = await BrowserAsync(app, $"ada@{_tenant}");
        var adaElsewhere = await BrowserAsync(app, $"ada@{_tenant}");
        var grace = await BrowserAsync(app, $"grace@{_tenant}");
        var link = Guid.CreateVersion7();
        using var begun = await BeginAsync(ada, $"{_tenant}/links/{link}");
        var state = Uri.EscapeDataString(StateOf(begun));

        using var otherBrowser = await adaElsewhere.GetAsync($"{Callback.TrimStart('/')}?code={Code()}&state={state}", Ct);
        using var gracesBrowser = await grace.GetAsync($"{Callback.TrimStart('/')}?code={Code()}&state={state}", Ct);
        var gracesCall = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, StateOf(begun), Code())), new Member($"grace@{_tenant}", _tenant));
        var anotherScope = await SendAsync(new FinishConsentLink(new OAuthConsentCallback($"{_tenant}x", StateOf(begun), Code())), new Member($"ada@{_tenant}x", $"{_tenant}x"));
        using var adas = await ada.GetAsync($"{Callback.TrimStart('/')}?code={Code()}&state={state}", Ct);

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (otherBrowser.StatusCode, gracesBrowser.StatusCode));
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, gracesCall.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, anotherScope.Error?.Code);
        Assert.Equal(HttpStatusCode.Redirect, adas.StatusCode);
        Assert.Equal(1, Exchanges);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_consent_refused_to_a_browser_is_the_Hosts_page_where_it_names_one_else_the_plain_text(bool page)
    {
        var app = await HostAsync(page);
        var ada = await BrowserAsync(app, $"ada@{_tenant}");
        ada.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        var link = Guid.CreateVersion7();

        using var expired = await ada.PostAsync($"{_tenant}/links/{link}?returnUrl=%2F{_tenant}%2Flinks", new FormUrlEncodedContent([]), Ct);
        using var begun = await BeginAsync(ada, $"{_tenant}/links/{link}?returnUrl=%2F{_tenant}%2Flinks");
        using var unknown = await ada.GetAsync($"{Callback.TrimStart('/')}?code={Code()}&state=not-{Guid.CreateVersion7():N}", Ct);
        // Grace, signed in on the browser that began Ada's: the attempt isn't hers to finish.
        (await ada.GetAsync($"sign-in/grace@{_tenant}", Ct)).EnsureSuccessStatusCode();
        using var notHers = await ada.GetAsync($"{Callback.TrimStart('/')}?code={Code()}&state={Uri.EscapeDataString(StateOf(begun))}", Ct);

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.NotFound), (expired.StatusCode, unknown.StatusCode, notHers.StatusCode));
        Assert.Equal(0, Exchanges);
        if (!page)
        {
            Assert.All([expired, unknown, notHers], r => Assert.Equal("text/plain", r.Content.Headers.ContentType?.MediaType));
            Assert.StartsWith(ConsentRoutesExpired, await expired.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
            return;
        }
        Assert.Equal(("FormExpired", $"/{_tenant}/links"), await PageAsync(expired));
        Assert.Equal(("NotThisBrowsers", "/"), await PageAsync(unknown));
        Assert.Equal(("NotFinished", $"/{_tenant}/links"), await PageAsync(notHers));
    }

    private const string ConsentRoutesExpired = "This form expired. Go back to the page it was on, reload it, and connect again.";

    private static async Task<(string Refusal, string Back)> PageAsync(HttpResponseMessage refused)
    {
        Assert.Equal("text/html", refused.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-referrer", refused.Headers.GetValues("Referrer-Policy").Single());
        var page = await refused.Content.ReadAsStringAsync(Ct);
        return (System.Text.RegularExpressions.Regex.Match(page, "<p id=\"refusal\">([^<]*)</p>").Groups[1].Value,
            WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(page, "<a id=\"back\" href=\"([^\"]*)\"").Groups[1].Value));
    }

    [Theory]
    [InlineData("%2F%2Fevil.test%2F")]
    [InlineData("%2F%5Cevil.test%2F")]
    [InlineData("%2F%09%2Fevil.test%2F")]
    [InlineData("https%3A%2F%2Fevil.test%2F")]
    public async Task A_return_address_the_browser_reads_as_anothers_sends_it_home(string returnUrl)
    {
        var app = await HostAsync();
        var ada = await BrowserAsync(app, $"ada@{_tenant}");
        using var begun = await BeginAsync(ada, $"{_tenant}/links/{Guid.CreateVersion7()}?returnUrl={returnUrl}");

        using var finished = await ada.GetAsync($"{Callback.TrimStart('/')}?code={Code()}&state={Uri.EscapeDataString(StateOf(begun))}", Ct);

        Assert.Equal(HttpStatusCode.Redirect, finished.StatusCode);
        Assert.Equal("/", finished.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_tenants_connection_is_begun_by_its_access_word_and_finished_by_the_one_who_began_it()
    {
        var app = await HostAsync();
        var install = Guid.CreateVersion7();
        var ada = new Member($"ada@{_tenant}", _tenant);
        var admin = new Member($"admin-ada@{_tenant}", _tenant);
        var otherAdmin = new Member($"admin-grace@{_tenant}", _tenant);

        var byMember = await SendAsync(new InstallConsentLink(install, _tenant), ada);
        var begun = await SendAsync(new InstallConsentLink(install, _tenant), admin);
        var byOtherAdmin = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, begun.Value.State, Code())), otherAdmin);
        var byAdmin = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, begun.Value.State, Code())), admin);
        var files = await SendAsync(new CountConsentLinkFiles(install, _tenant), ada);

        Assert.Equal("access.tenant", byMember.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, byOtherAdmin.Error?.Code);
        Assert.True(byAdmin.IsSuccess, byAdmin.Error?.Message);
        Assert.Equal(3, files.Value);
    }

    [Fact]
    public async Task A_holders_connection_is_begun_and_finished_by_that_holder_alone_and_not_once_its_row_is_anothers()
    {
        await HostAsync();
        var agent = new TenantAgent($"agent@{_tenant}", _tenant, "agent:1");
        var sibling = new TenantAgent($"agent@{_tenant}", _tenant, "agent:2");
        var (held, moved) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        var begun = await SendAsync(new ConnectConsentLink(held, _tenant), agent);
        var bySibling = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, begun.Value.State, Code())), sibling);
        var byHolder = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, begun.Value.State, Code())), agent);
        // A row given another holder in SQL, its grant the same: an attempt begun under the holder before finishes nothing.
        var other = await SendAsync(new ConnectConsentLink(moved, _tenant), agent);
        await postgres.ExecuteAsync($"update {VendorLinksDb.Table} set holder = 'agent:3' where id = '{moved}'");
        var afterMove = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, other.Value.State, Code())), agent);

        Assert.True(begun.IsSuccess, begun.Error?.Message);
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, bySibling.Error?.Code);
        Assert.True(byHolder.IsSuccess, byHolder.Error?.Message);
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, afterMove.Error?.Code);
        Assert.Equal(1, Exchanges);
    }

    [Fact]
    public async Task A_member_holding_an_agent_finishes_a_connection_no_one_holds_only_as_that_holder()
    {
        await HostAsync();
        var ada = new Member($"ada@{_tenant}", _tenant);
        var install = Guid.CreateVersion7();
        var admin = new Member($"admin-ada@{_tenant}", _tenant);

        var begun = await SendAsync(new InstallConsentLink(install, _tenant), admin);
        var asAgent = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, begun.Value.State, Code())), new TenantAgent(admin.Subject, _tenant, "agent:1"));
        var asAdmin = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, begun.Value.State, Code())), admin);

        Assert.Equal(LeveeErrors.ProviderConsentUnknown, asAgent.Error?.Code);
        Assert.True(asAdmin.IsSuccess, asAdmin.Error?.Message);
        Assert.Equal(3, (await SendAsync(new CountConsentLinkFiles(install, _tenant), ada)).Value);
    }

    [Fact]
    public async Task An_attempt_given_another_callers_holder_in_SQL_opens_no_verifier_for_that_holder()
    {
        await HostAsync();
        var admin = new Member($"admin-ada@{_tenant}", _tenant);

        var begun = await SendAsync(new InstallConsentLink(Guid.CreateVersion7(), _tenant), admin);
        // Its row, scope and member the same, so the lookup finds it: only the seal tells who began it holding what.
        await postgres.ExecuteAsync($"update levee_oauth_attempt set holder = 'agent:1' where scope = '{_tenant}'");
        var asAgent = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, begun.Value.State, Code())), new TenantAgent(admin.Subject, _tenant, "agent:1"));

        Assert.True(begun.IsSuccess, begun.Error?.Message);
        Assert.Equal(LeveeErrors.ProviderCredentialUnreadable, asAgent.Error?.Code);
        Assert.Equal(0, Exchanges);
    }

    [Fact]
    public async Task A_disconnect_or_a_later_begin_ends_the_attempt_before_it()
    {
        await HostAsync();
        var ada = new Member($"ada@{_tenant}", _tenant);
        var link = Guid.CreateVersion7();

        var first = await SendAsync(new ConnectConsentLink(link, _tenant), ada);
        var second = await SendAsync(new ConnectConsentLink(link, _tenant), ada);
        var superseded = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, first.Value.State, Code())), ada);
        Assert.True((await SendAsync(new DisconnectConsentLink(link, _tenant), ada)).IsSuccess);
        var disconnected = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, second.Value.State, Code())), ada);

        Assert.Equal(LeveeErrors.ProviderConsentUnknown, superseded.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, disconnected.Error?.Code);
        Assert.Equal(0, Exchanges);
    }

    [Fact]
    public async Task A_callback_for_an_attempt_a_begin_is_replacing_is_answered_at_once_and_the_begins_send_goes_on()
    {
        await HostAsync();
        var ada = new Member($"ada@{_tenant}", _tenant);
        var link = Guid.CreateVersion7();
        var first = await SendAsync(new ConnectConsentLink(link, _tenant), ada);
        var gate = (Begun: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), Go: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        BeginGates.Held[link] = gate;

        var again = SendAsync(new ConnectHeldVendorLink(link, _tenant), ada);
        await gate.Begun.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // Answered while the begin still holds its transaction: one that waited on it would hold the begin's send behind it.
        var finished = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, first.Value.State, Code())), ada);
        gate.Go.SetResult();
        var replaced = await again.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        BeginGates.Held.TryRemove(link, out _);
        var afterReplaced = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, first.Value.State, Code())), ada);

        Assert.Equal(LeveeErrors.StoreUnavailable, finished.Error?.Code);
        Assert.True(replaced.IsSuccess, replaced.Error?.Message);
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, afterReplaced.Error?.Code);
        Assert.Equal(0, Exchanges);
    }

    [Fact]
    public async Task A_callback_answered_while_a_begin_that_rolls_back_held_its_attempt_finishes_when_sent_again()
    {
        await HostAsync();
        var ada = new Member($"ada@{_tenant}", _tenant);
        var link = Guid.CreateVersion7();
        var first = await SendAsync(new ConnectConsentLink(link, _tenant), ada);
        var gate = (Begun: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), Go: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        BeginGates.Held[link] = gate;

        var again = SendAsync(new ConnectHeldVendorLink(link, _tenant), ada);
        await gate.Begun.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var whileHeld = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, first.Value.State, Code())), ada);
        gate.Go.SetException(new InvalidOperationException("The begin's handler fails after its begin, so its transaction rolls back."));
        var rolledBack = await again.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        BeginGates.Held.TryRemove(link, out _);
        var sentAgain = await SendAsync(new FinishConsentLink(new OAuthConsentCallback(_tenant, first.Value.State, Code())), ada);

        Assert.Equal(LeveeErrors.StoreUnavailable, whileHeld.Error?.Code);
        Assert.False(rolledBack.IsSuccess);
        Assert.True(sentAgain.IsSuccess, sentAgain.Error?.Message);
        Assert.Equal(1, Exchanges);
    }

    [Fact]
    public async Task The_apps_role_reaches_an_attempt_through_levees_writers_alone()
    {
        await HostAsync();
        await SendAsync(new ConnectConsentLink(Guid.CreateVersion7(), _tenant), new Member($"ada@{_tenant}", _tenant));

        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var read = new NpgsqlCommand("select count(*) from levee_oauth_attempt", app);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => read.ExecuteScalarAsync(Ct));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        Assert.Equal(1, await postgres.CountAsync($"select count(*) from levee_oauth_attempt where scope = '{_tenant}'"));
    }

    /// <summary>A browser's cookie jar, which the test server's handler doesn't keep.</summary>
    private sealed class Jar(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private readonly CookieContainer _jar = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_jar.GetCookieHeader(request.RequestUri!) is { Length: > 0 } cookies)
            {
                request.Headers.Add("Cookie", cookies);
            }
            var response = await base.SendAsync(request, cancellationToken);
            foreach (var set in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
            {
                _jar.SetCookies(request.RequestUri!, set);
            }
            return response;
        }
    }
}

internal sealed record ConsentDriveSettings(Uri AuthorizeUrl, Uri TokenUrl);
