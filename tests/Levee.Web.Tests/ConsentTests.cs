using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Levee.Client;
using Levee.Fixtures;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using WebSample.Contracts;

namespace Levee.Web.Tests;

/// <summary>
/// A user's consent, the web's side: begun by a form's POST, the browser bound to the attempt by a cookie sent only to the
/// callback's path, and the callback refused before anything is sent unless it's this browser's, then back to a local address.
/// </summary>
public sealed partial class ConsentTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Callback = "/things/callback";

    private readonly List<(string Operation, string Body)> _sent = [];
    private Func<string, HttpResponseMessage> _finish = _ => FakePlatform.Json("{}");
    private Error? _refuseBegin;
    private WebApplication? _web;
    private string _pathBase = "";
    private string? _accept;
    private int _begun;

    public async ValueTask DisposeAsync()
    {
        if (_web is not null)
        {
            await _web.DisposeAsync();
        }
    }

    /// <summary>
    /// The web, its refusal's page named unless <paramref name="page"/> is false; <paramref name="whole"/> composes it as an app
    /// does (AddLeveeWeb, MapLeveeWeb), whose antiforgery answers every post first. Its consents are <paramref name="map"/>'s,
    /// else the things' (its form at <c>/{tenant}/things</c>, a second form at <c>/{tenant}/install</c>, one whose begin binds a
    /// form's field at <c>/{tenant}/noted</c>) and the others' (its form at <c>/{tenant}/others</c>), each at its own callback.
    /// </summary>
    private async Task<HttpClient> WebAsync(string? pathBase = null, bool page = true, bool whole = false, bool askingForAToken = false,
        Action<WebApplication>? map = null, string? environment = null)
    {
        _pathBase = pathBase ?? "";
        var platform = new FakePlatform(request =>
        {
            var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            var operation = request.RequestUri!.AbsolutePath.Split('/')[^1];
            lock (_sent)
            {
                _sent.Add((operation, body));
            }
            if (operation != "things.connect")
            {
                return _finish(body);
            }
            if (_refuseBegin is { } refused)
            {
                return FakePlatform.Refused(refused);
            }
            var state = $"s-{Interlocked.Increment(ref _begun)}";
            return FakePlatform.Json(JsonSerializer.Serialize(new OAuthConsentRequest(new Uri($"https://auth.vendor.test/authorize?response_type=code&state={state}"), state,
                new Uri($"https://web.test{_pathBase}{Callback}"), "acme", DateTimeOffset.UtcNow.AddMinutes(10)), LeveeJson.Options));
        });
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = "Levee.Web.Tests.Consent", EnvironmentName = environment ?? (whole ? "Development" : null) });
        builder.WebHost.UseTestServer();
        builder.Services.AddAntiforgery();
        builder.Services.AddAuthentication(Who.Name).AddScheme<AuthenticationSchemeOptions, Who>(Who.Name, null);
        builder.Services.AddAuthorization();
        builder.Services.AddRazorComponents();
        if (whole)
        {
            builder.Services.AddAppSignIn();
            builder.Services.AddLeveeWeb(o => o.RunVite = false);
        }
        if (page)
        {
            builder.Services.Configure<LeveeWebOptions>(o =>
            {
                if (askingForAToken)
                {
                    o.Pages.ConsentRefused<RefusedAskingForAToken>();
                }
                else
                {
                    o.Pages.ConsentRefused<AppConsentRefused>();
                }
            });
        }
        builder.Services.AddLeveeClient(LeveeCatalog.Catalog, http => http.BaseAddress = new Uri("http://platform")).ConfigurePrimaryHttpMessageHandler(() => platform);
        _web = builder.Build();
        if (pathBase is not null)
        {
            _web.UsePathBase(pathBase);
        }
        _web.UseRouting();
        _web.UseAuthentication();
        _web.UseAuthorization();
        (map ?? Things)(_web);
        if (whole)
        {
            _web.MapLeveeWeb<AssetsApp>();
        }
        await _web.StartAsync(Ct);
        return _web.GetTestClient();
    }

    private static void Things(WebApplication web)
    {
        web.MapLeveeConsent<AppConsentForm>("/{tenant}/things", (string tenant, string? step) => new ConnectThing(step is null ? tenant : $"{tenant}.{step}"),
                Callback, callback => new ConsentThing(callback))
            .Form<OtherConsentForm>("/{tenant}/install", (string tenant) => new ConnectThing(tenant))
            .Form<AppConsentForm>("/{tenant}/noted", (string tenant, [FromForm] string note) => new ConnectThing($"{tenant}.{note}"));
        web.MapLeveeConsent<OtherConsentForm>("/{tenant}/others", (string tenant) => new ConnectThing(tenant), "/others/callback", callback => new ConsentThing(callback));
    }

    /// <summary>
    /// A GET as the browser sends it, as <paramref name="who"/> (no one for <c>-</c>), carrying <paramref name="cookies"/> (their
    /// attributes dropped).
    /// </summary>
    private Task<HttpResponseMessage> GetAsync(HttpClient web, string address, string[] cookies, string? who = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        Carrying(request, cookies, who);
        Accepting(request);
        return web.SendAsync(request, Ct);
    }

    private static void Carrying(HttpRequestMessage request, string[] cookies, string? who)
    {
        if (cookies.Length > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", cookies.Select(c => c.Split(';')[0])));
        }
        if (who is not null)
        {
            request.Headers.Add(Who.Header, who);
        }
    }

    private static string? SetCookie(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues("Set-Cookie", out var set) ? set.FirstOrDefault(c => c.Contains(name, StringComparison.Ordinal)) : null;

    [GeneratedRegex("""url=([^"]*)" """)]
    private static partial Regex Refresh();

    [GeneratedRegex("<form id=\"connect\" method=\"post\" action=\"([^\"]*)\"><input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"([^\"]*)\"")]
    private static partial Regex Connect();

    /// <summary>
    /// The form's page at <paramref name="form"/> as a browser that holds no antiforgery cookie reaches it, as <paramref name="who"/>:
    /// its same-site step taken, then the form's action, its token, and the antiforgery cookie the page gave it.
    /// </summary>
    private async Task<(string Action, string Token, string Antiforgery)> FormAsync(HttpClient web, string form = "/acme/things", string? who = null)
    {
        using var step = await GetAsync(web, $"{_pathBase}{form}", [], who);
        var again = System.Net.WebUtility.HtmlDecode(Refresh().Match(await step.Content.ReadAsStringAsync(Ct)).Groups[1].Value);
        using var page = await GetAsync(web, again, [SetCookie(step, "ConsentStep")!], who);
        var connect = Connect().Match(await page.Content.ReadAsStringAsync(Ct));
        Assert.True(connect.Success, await page.Content.ReadAsStringAsync(Ct));
        return (System.Net.WebUtility.HtmlDecode(connect.Groups[1].Value), System.Net.WebUtility.HtmlDecode(connect.Groups[2].Value), SetCookie(page, "Antiforgery")!);
    }

    /// <summary>
    /// The form's POST as the browser sends it, its token and antiforgery cookie the page's (none where <paramref name="token"/>
    /// is false), to <paramref name="returnUrl"/>'s address: the response, and the consent cookie it set.
    /// </summary>
    private async Task<(HttpResponseMessage Begun, string? Cookie)> BeginAsync(HttpClient web, string? returnUrl = "/acme/things", bool token = true,
        string form = "/acme/things", string? who = null, string? postedAs = null, Dictionary<string, string>? fields = null)
    {
        var (action, rendered, antiforgery) = await FormAsync(web, form, who);
        fields ??= [];
        if (token)
        {
            fields["__RequestVerificationToken"] = rendered;
        }
        var query = returnUrl is null ? "" : $"{(action.Contains('?', StringComparison.Ordinal) ? '&' : '?')}returnUrl={Uri.EscapeDataString(returnUrl)}";
        var request = new HttpRequestMessage(HttpMethod.Post, $"{action}{query}") { Content = new FormUrlEncodedContent(fields) };
        Carrying(request, [antiforgery], postedAs ?? who);
        Accepting(request);
        var begun = await web.SendAsync(request, Ct);
        return (begun, SetCookie(begun, ".Levee.Consent."));
    }

    private Task<HttpResponseMessage> CallbackAsync(HttpClient web, string? cookie, string query, string path = Callback) =>
        CallbackCarryingAsync(web, cookie is null ? [] : [cookie], query, path);

    /// <summary>The callback, sent with each of <paramref name="cookies"/> as the browser keeps them (their attributes dropped).</summary>
    private Task<HttpResponseMessage> CallbackCarryingAsync(HttpClient web, string[] cookies, string query, string path = Callback) =>
        GetAsync(web, $"{_pathBase}{path}?{query}", cookies);

    private void Accepting(HttpRequestMessage request)
    {
        if (_accept is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept", _accept);
        }
    }

    private static string NameOf(string? cookie) => cookie!.Split('=')[0];

    private List<string> Sent()
    {
        lock (_sent)
        {
            return [.. _sent.Select(s => s.Operation)];
        }
    }

    [Fact]
    public async Task A_begun_consent_sends_the_browser_to_the_vendor_bound_by_a_cookie_only_its_callback_is_sent()
    {
        var web = await WebAsync();

        var (begun, cookie) = await BeginAsync(web);

        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);
        Assert.Equal("https://auth.vendor.test/authorize?response_type=code&state=s-1", begun.Headers.Location!.AbsoluteUri);
        Assert.NotNull(cookie);
        Assert.Contains($"path={Callback}", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("s-1", cookie, StringComparison.Ordinal);
        Assert.Equal(["things.connect"], Sent());
    }

    [Fact]
    public async Task A_begin_by_another_method_or_without_the_forms_token_sends_nothing()
    {
        var web = await WebAsync();

        using var put = await web.PutAsync("/acme/things", new FormUrlEncodedContent([]), Ct);
        var (unforged, cookie) = await BeginAsync(web, token: false);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, put.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unforged.StatusCode);
        Assert.Null(cookie);
        Assert.Empty(Sent());
    }

    [Fact]
    public async Task The_callback_this_browser_began_is_finished_once_and_the_browser_sent_back()
    {
        var web = await WebAsync();
        var (_, cookie) = await BeginAsync(web);

        using var finished = await CallbackAsync(web, cookie, "code=c-1&state=s-1");

        Assert.Equal(HttpStatusCode.Redirect, finished.StatusCode);
        Assert.Equal("/acme/things", finished.Headers.Location!.OriginalString);
        Assert.Contains(finished.Headers.GetValues("Set-Cookie"), c => c.StartsWith($"{NameOf(cookie)}=;", StringComparison.Ordinal));
        Assert.Equal(["things.connect", "things.consent"], Sent());
        var callback = JsonDocument.Parse(_sent[^1].Body).RootElement.GetProperty("callback");
        Assert.Equal(("acme", "s-1", "c-1"), (callback.GetProperty("scope").GetString(), callback.GetProperty("state").GetString(), callback.GetProperty("code").GetString()));
    }

    [Theory]
    [InlineData("code=c-1&state=s-2")]
    [InlineData("code=c-1")]
    [InlineData("code=c-1&code=c-2&state=s-1")]
    [InlineData("code=c-1&error=access_denied&state=s-1")]
    [InlineData("state=s-1")]
    public async Task A_callback_this_browser_didnt_begin_or_malformed_sends_nothing_and_keeps_the_cookie(string query)
    {
        var web = await WebAsync();
        var (_, cookie) = await BeginAsync(web);

        using var refused = await CallbackAsync(web, cookie, query);
        using var noCookie = await CallbackAsync(web, null, "code=c-1&state=s-1");

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (refused.StatusCode, noCookie.StatusCode));
        Assert.False(refused.Headers.Contains("Set-Cookie"));
        Assert.Equal(["things.connect"], Sent());
    }

    [Fact]
    public async Task A_callback_on_another_providers_path_is_refused()
    {
        var web = await WebAsync();
        var (_, cookie) = await BeginAsync(web);

        using var elsewhere = await CallbackAsync(web, cookie, "code=c-1&state=s-1", "/others/callback");

        Assert.Equal(HttpStatusCode.BadRequest, elsewhere.StatusCode);
        Assert.Equal(["things.connect"], Sent());
    }

    [Fact]
    public async Task A_vendors_refusal_sends_the_browser_back_with_nothing_sent()
    {
        var web = await WebAsync();
        var (_, cookie) = await BeginAsync(web);

        using var declined = await CallbackAsync(web, cookie, "error=access_denied&state=s-1");

        Assert.Equal(HttpStatusCode.Redirect, declined.StatusCode);
        Assert.Equal("/acme/things", declined.Headers.Location!.OriginalString);
        Assert.Equal(["things.connect"], Sent());
    }

    [Theory]
    [InlineData("//evil.test/")]
    [InlineData("/\\evil.test/")]
    [InlineData("/\tevil.test/")]
    [InlineData("https://evil.test/")]
    [InlineData("~/things")]
    public async Task A_return_address_the_browser_reads_as_anothers_goes_home(string returnUrl)
    {
        var web = await WebAsync();
        var (_, cookie) = await BeginAsync(web, returnUrl);

        using var finished = await CallbackAsync(web, cookie, "code=c-1&state=s-1");

        Assert.Equal(HttpStatusCode.Redirect, finished.StatusCode);
        Assert.Equal("/", finished.Headers.Location!.OriginalString);
    }

    [Theory]
    [InlineData(LeveeErrors.ProviderCredentialUnavailable)]
    [InlineData(LeveeErrors.StoreUnavailable)]
    public async Task A_finish_the_ring_or_store_didnt_answer_keeps_the_cookie_for_the_same_link_and_its_retry_once_spent_ends_it(string code)
    {
        var web = await WebAsync();
        var (_, cookie) = await BeginAsync(web);
        _finish = _ => FakePlatform.Refused(Error.Unavailable(code, "The ring or the store didn't answer."));

        using var held = await CallbackAsync(web, cookie, "code=c-1&state=s-1");
        _finish = _ => FakePlatform.Refused(Error.NotFound(LeveeErrors.ProviderConsentUnknown, "No such attempt."));
        using var unknown = await CallbackAsync(web, cookie, "code=c-1&state=s-1");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, held.StatusCode);
        Assert.False(held.Headers.Contains("Set-Cookie"));
        // Whether its code was spent before the silence, the link can't tell: its retry answers unknown where it was.
        Assert.Contains("if it asks you to begin again, begin again", await held.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Contains(unknown.Headers.GetValues("Set-Cookie"), c => c.StartsWith($"{NameOf(cookie)}=;", StringComparison.Ordinal));
        Assert.Matches(new Regex("Begin again"), await unknown.Content.ReadAsStringAsync(Ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_consents_begun_in_one_browser_each_finish_with_their_own_cookie(bool firstFirst)
    {
        var web = await WebAsync();
        var (_, first) = await BeginAsync(web);
        var (_, second) = await BeginAsync(web);
        (string Cookie, string State)[] order = firstFirst ? [(first!, "s-1"), (second!, "s-2")] : [(second!, "s-2"), (first!, "s-1")];

        // The browser sends both: each is sent to the same callback path.
        using var earlier = await CallbackCarryingAsync(web, [first!, second!], $"code=c-{order[0].State}&state={order[0].State}");
        using var later = await CallbackAsync(web, order[1].Cookie, $"code=c-{order[1].State}&state={order[1].State}");

        Assert.NotEqual(NameOf(first), NameOf(second));
        Assert.Equal((HttpStatusCode.Redirect, HttpStatusCode.Redirect), (earlier.StatusCode, later.StatusCode));
        Assert.StartsWith($"{NameOf(order[0].Cookie)}=;", Assert.Single(earlier.Headers.GetValues("Set-Cookie")), StringComparison.Ordinal);
        Assert.StartsWith($"{NameOf(order[1].Cookie)}=;", Assert.Single(later.Headers.GetValues("Set-Cookie")), StringComparison.Ordinal);
        Assert.Equal(["things.connect", "things.connect", "things.consent", "things.consent"], Sent());
        Assert.Equal([order[0].State, order[1].State],
            _sent.Skip(2).Select(s => JsonDocument.Parse(s.Body).RootElement.GetProperty("callback").GetProperty("state").GetString()));
    }

    [Theory]
    [InlineData("/app/acme/things", "code=c-1&state=s-1", "/app/acme/things")]
    [InlineData("/app/acme/things", "error=access_denied&state=s-1", "/app/acme/things")]
    [InlineData("/application/things", "code=c-1&state=s-1", "/app/")]
    [InlineData("/app/../other", "code=c-1&state=s-1", "/app/")]
    [InlineData("/acme/things", "error=access_denied&state=s-1", "/app/")]
    [InlineData(null, "code=c-1&state=s-1", "/app/acme/things")]
    public async Task A_web_mounted_below_the_root_sends_the_browser_back_beneath_its_mount(string? returnUrl, string query, string back)
    {
        var web = await WebAsync("/app");
        var (_, cookie) = await BeginAsync(web, returnUrl);

        using var returned = await CallbackAsync(web, cookie, query);

        Assert.Equal(HttpStatusCode.Redirect, returned.StatusCode);
        Assert.Equal(back, returned.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_web_mounted_below_the_root_binds_its_callbacks_whole_path()
    {
        var web = await WebAsync("/app");
        var (_, cookie) = await BeginAsync(web);

        using var finished = await CallbackAsync(web, cookie, "code=c-1&state=s-1");

        Assert.Contains($"path=/app{Callback}", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Redirect, finished.StatusCode);
        Assert.Equal(["things.connect", "things.consent"], Sent());
    }
    [Theory]
    [InlineData(null)]
    [InlineData("/app")]
    public async Task The_form_is_the_apps_page_at_its_own_address_its_token_for_the_session_and_it_begins(string? pathBase)
    {
        var web = await WebAsync(pathBase);

        var (action, _, _) = await FormAsync(web);
        var (begun, cookie) = await BeginAsync(web, returnUrl: null);
        using var finished = await CallbackAsync(web, cookie, "code=c-1&state=s-1");

        Assert.Equal($"{pathBase}/acme/things", action);
        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);
        Assert.Equal($"{pathBase}/acme/things", finished.Headers.Location!.OriginalString);
        Assert.Equal(["things.connect", "things.consent"], Sent());
    }

    [Fact]
    public async Task The_form_asked_for_by_no_one_is_the_sessions_sign_in_and_a_begin_by_no_one_is_401_nothing_sent()
    {
        var web = await WebAsync();
        _accept = Browser;

        using var form = await GetAsync(web, "/acme/things", [], who: "-");
        var (anonymous, cookie) = await BeginAsync(web, postedAs: "-");

        Assert.Equal(HttpStatusCode.Redirect, form.StatusCode);
        Assert.Equal("/test-sign-in", form.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(("SignInRequired", "/acme/things", false), await PageAsync(anonymous));
        Assert.Null(cookie);
        Assert.Empty(Sent());
    }

    [Fact]
    public async Task A_form_rendered_for_one_person_begins_nothing_for_another()
    {
        var web = await WebAsync();
        _accept = Browser;

        var (switched, cookie) = await BeginAsync(web, who: "ada", postedAs: "bea");

        Assert.Equal(HttpStatusCode.BadRequest, switched.StatusCode);
        Assert.Equal(("FormExpired", "/acme/things", false), await PageAsync(switched));
        Assert.Null(cookie);
        Assert.Empty(Sent());
    }

    [Fact]
    public async Task A_form_that_no_longer_holds_is_refused_before_what_it_posts_is_bound()
    {
        var web = await WebAsync();
        _accept = Browser;

        // Neither the token nor the field the begin binds: the token is what's answered, and nothing of the begin ran.
        var (expired, _) = await BeginAsync(web, form: "/acme/noted", token: false);
        // The token, not the field: the binding's own 400, never the begin's refusal, and nothing sent.
        var (unbound, _) = await BeginAsync(web, form: "/acme/noted");
        var (noted, _) = await BeginAsync(web, form: "/acme/noted", fields: new() { ["note"] = "n" });

        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Equal(("FormExpired", "/acme/things", false), await PageAsync(expired));
        Assert.Equal(HttpStatusCode.BadRequest, unbound.StatusCode);
        Assert.DoesNotContain("id=\"refusal\"", await unbound.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, noted.StatusCode);
        Assert.Equal(["things.connect"], Sent());
        Assert.Contains("acme.n", _sent[0].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_browser_from_another_site_takes_one_same_site_step_and_its_antiforgery_cookie_is_never_replaced()
    {
        var web = await WebAsync();
        var (_, token, antiforgery) = await FormAsync(web);

        // Without its Strict cookie (the vendor's return): a step that sets nothing of antiforgery's.
        using var arrived = await GetAsync(web, "/acme/things", []);
        // With it (the step's own navigation): the form, minted from the cookie the browser holds.
        using var stepped = await GetAsync(web, $"/acme/things?{ConsentRoutes.StepMarker}=x", [antiforgery]);
        // A step that didn't hold (a forged link, a browser keeping no cookie): a link to take it, never a cookie minted.
        using var forged = await GetAsync(web, $"/acme/things?{ConsentRoutes.StepMarker}=x", []);
        var (begun, _) = await BeginAsync(web);

        Assert.Contains("http-equiv=\"refresh\"", await arrived.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Null(SetCookie(arrived, "Antiforgery"));
        Assert.Contains("samesite=strict", SetCookie(arrived, "ConsentStep"), StringComparison.OrdinalIgnoreCase);
        Assert.Matches(Connect(), await stepped.Content.ReadAsStringAsync(Ct));
        Assert.Null(SetCookie(stepped, "Antiforgery"));
        Assert.Contains("id=\"continue\"", await forged.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Null(SetCookie(forged, "Antiforgery"));
        Assert.NotEmpty(token);
        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);
    }

    /// <summary>
    /// A web whose own middleware mints an antiforgery token on every GET, before the consent's route runs: a browser from another
    /// site, without its Strict cookie, is still answered a step that replaces no cookie of antiforgery's, and the form it already
    /// holds still begins.
    /// </summary>
    [Fact]
    public async Task A_step_answered_where_the_webs_middleware_minted_early_replaces_no_antiforgery_cookie()
    {
        var web = await WebAsync(map: app =>
        {
            app.Use(async (http, next) =>
            {
                if (HttpMethods.IsGet(http.Request.Method))
                {
                    http.RequestServices.GetRequiredService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>().GetAndStoreTokens(http);
                }
                await next(http);
            });
            Things(app);
        });
        var (action, token, antiforgery) = await FormAsync(web);

        using var arrived = await GetAsync(web, "/acme/things", []);
        using var forged = await GetAsync(web, $"/acme/things?{ConsentRoutes.StepMarker}=x", []);
        // The form the browser already held, its token and cookie as they were before it arrived from another site.
        var request = new HttpRequestMessage(HttpMethod.Post, $"{action}?returnUrl={Uri.EscapeDataString("/acme/things")}")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }),
        };
        Carrying(request, [antiforgery], null);
        Accepting(request);
        using var begun = await web.SendAsync(request, Ct);

        Assert.Contains("http-equiv=\"refresh\"", await arrived.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Null(SetCookie(arrived, "Antiforgery"));
        Assert.Contains("id=\"continue\"", await forged.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Null(SetCookie(forged, "Antiforgery"));
        Assert.NotEmpty(token);
        Assert.NotEmpty(antiforgery);
        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);
    }

    /// <summary>
    /// A web whose own middleware mints an antiforgery token on every GET: the vendor's return (another site's navigation, without
    /// the Strict cookie), finished or declined, replaces no antiforgery cookie, so a form open in another tab still begins.
    /// </summary>
    [Theory]
    [InlineData("code=c-1&state=s-1")]
    [InlineData("error=access_denied&state=s-1")]
    public async Task The_vendors_return_where_the_webs_middleware_minted_early_keeps_another_tabs_form(string query)
    {
        var web = await WebAsync(map: app =>
        {
            app.Use(async (http, next) =>
            {
                if (HttpMethods.IsGet(http.Request.Method))
                {
                    http.RequestServices.GetRequiredService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>().GetAndStoreTokens(http);
                }
                await next(http);
            });
            Things(app);
        });
        var (action, token, antiforgery) = await FormAsync(web);
        var (_, attempt) = await BeginAsync(web, returnUrl: null);

        using var returned = await CallbackAsync(web, attempt, query);
        // The browser as it keeps what the return set: a cookie of antiforgery's there would replace the one the open form holds.
        var held = SetCookie(returned, "Antiforgery") ?? antiforgery;
        var request = new HttpRequestMessage(HttpMethod.Post, $"{action}?returnUrl={Uri.EscapeDataString("/acme/things")}")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }),
        };
        Carrying(request, [held], null);
        Accepting(request);
        using var begun = await web.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Redirect, returned.StatusCode);
        Assert.Null(SetCookie(returned, "Antiforgery"));
        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);
    }

    [Fact]
    public async Task The_apps_own_query_and_an_escaped_segment_go_through_the_form_the_begin_and_the_way_back()
    {
        var web = await WebAsync("/app");

        var (action, _, _) = await FormAsync(web, "/a%23b/things?step=2");
        var (begun, cookie) = await BeginAsync(web, returnUrl: null, form: "/a%23b/things?step=2");
        using var finished = await CallbackAsync(web, cookie, "code=c-1&state=s-1");

        Assert.Equal("/app/a%23b/things?step=2", action);
        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);
        Assert.Contains("\"a#b.2\"", _sent[0].Body, StringComparison.Ordinal);
        Assert.Equal("/app/a%23b/things?step=2", finished.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Two_forms_of_one_consent_finish_at_its_one_callback()
    {
        var web = await WebAsync();

        var (thing, thingCookie) = await BeginAsync(web, returnUrl: null);
        var (install, installCookie) = await BeginAsync(web, returnUrl: null, form: "/acme/install");
        using var installed = await CallbackAsync(web, installCookie, "code=c-2&state=s-2");
        using var connected = await CallbackAsync(web, thingCookie, "code=c-1&state=s-1");

        Assert.Equal((HttpStatusCode.Redirect, HttpStatusCode.Redirect), (thing.StatusCode, install.StatusCode));
        Assert.Equal("/acme/install", installed.Headers.Location!.OriginalString);
        Assert.Equal("/acme/things", connected.Headers.Location!.OriginalString);
        Assert.Equal(["things.connect", "things.connect", "things.consent", "things.consent"], Sent());
    }

    [Fact]
    public async Task A_begin_answered_with_another_callback_than_its_mappings_sets_nothing_and_sends_the_browser_nowhere()
    {
        var web = await WebAsync();
        _accept = Browser;

        // The others' consent answers at /others/callback; the vendor's redirect URI names /things/callback.
        var (begun, cookie) = await BeginAsync(web, returnUrl: null, form: "/acme/others");

        Assert.Equal(HttpStatusCode.InternalServerError, begun.StatusCode);
        Assert.Equal(("NotBegun", "/acme/others", false), await PageAsync(begun));
        Assert.Null(cookie);
        Assert.Null(begun.Headers.Location);
    }

    [Fact]
    public async Task A_convention_on_the_consent_holds_for_each_of_its_endpoints_its_later_forms_included()
    {
        var marker = new object();
        await WebAsync(map: web =>
        {
            var consent = web.MapLeveeConsent<AppConsentForm>("/{tenant}/things", (string tenant) => new ConnectThing(tenant), Callback, callback => new ConsentThing(callback));
            consent.WithMetadata(marker);
            consent.Form<OtherConsentForm>("/{tenant}/install", (string tenant) => new ConnectThing(tenant));
        });

        var endpoints = _web!.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        Assert.Equal(5, endpoints.Count(e => e.Metadata.Contains(marker)));
    }

    [Fact]
    public async Task A_begin_that_returns_no_consents_request_is_refused_as_it_maps()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAsync(map: web =>
            web.MapLeveeConsent<AppConsentForm>("/{tenant}/things", (string tenant) => new ConsentThing(null!), Callback, callback => new ConsentThing(callback))));

        Assert.Contains("The consent's begin at /{tenant}/things returns ConsentThing", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: return the connect operation from what the route binds", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/{vendor}/callback", null, "isn't a literal path")]
    [InlineData("/things/callback", "/things/callback", "Two consents map their callback at /things/callback")]
    public async Task A_callback_that_isnt_one_literal_path_of_its_own_is_refused_as_the_web_starts(string callback, string? again, string says)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAsync(map: web =>
        {
            web.MapLeveeConsent<AppConsentForm>("/{tenant}/things", (string tenant) => new ConnectThing(tenant), callback, c => new ConsentThing(c));
            if (again is not null)
            {
                // Another group's: the same path in the same routing table, all the same.
                web.MapGroup("").MapLeveeConsent<AppConsentForm>("/{tenant}/again", (string tenant) => new ConnectThing(tenant), again, c => new ConsentThing(c));
            }
        }));

        Assert.Contains(says, refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
    }

    private const string Browser = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8";

    /// <summary>The app's page, as its markup says it: why, the way back, whether the same address may finish yet, the trace.</summary>
    private static async Task<(string Refusal, string Back, bool Retryable)> PageAsync(HttpResponseMessage refused)
    {
        Assert.Equal("text/html", refused.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-referrer", refused.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("no-store", refused.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
        var page = await refused.Content.ReadAsStringAsync(Ct);
        // Nothing of the callback's address, nor what the platform said, is the page's to show.
        Assert.DoesNotContain("c-1", page, StringComparison.Ordinal);
        Assert.DoesNotContain("s-1", page, StringComparison.Ordinal);
        Assert.DoesNotContain("didn't answer", page, StringComparison.Ordinal);
        Assert.Matches("<code id=\"trace\">[0-9a-f]{32}</code>", page);
        return (Regex.Match(page, "<p id=\"refusal\">([^<]*)</p>").Groups[1].Value, System.Net.WebUtility.HtmlDecode(Regex.Match(page, "<a id=\"back\" href=\"([^\"]*)\"").Groups[1].Value),
            bool.Parse(Regex.Match(page, "<p id=\"retryable\">([^<]*)</p>").Groups[1].Value));
    }

    [Fact]
    public async Task A_web_that_maps_a_consent_without_naming_its_refusals_page_is_refused_as_it_starts()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAsync(page: false));

        Assert.Contains("MapLeveeConsent answers with the ConsentRefused page", refused.Message, StringComparison.Ordinal);
        Assert.Contains("@inherits LeveePage<ConsentRefusedState>", refused.Message, StringComparison.Ordinal);
        Assert.Contains("your page's type in place of YourConsentRefusedPage: builder.Services.AddLeveeWeb(o => o.Pages.ConsentRefused<YourConsentRefusedPage>())",
            refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_begins_form_that_no_longer_holds_is_the_apps_page_400_back_to_its_return_nothing_sent()
    {
        var web = await WebAsync();
        _accept = Browser;

        var (expired, cookie) = await BeginAsync(web, returnUrl: "/acme/things?tab=drive#connect", token: false);

        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Equal(("FormExpired", "/acme/things?tab=drive#connect", false), await PageAsync(expired));
        Assert.Null(cookie);
        Assert.Empty(Sent());
    }

    [Fact]
    public async Task In_a_whole_web_a_form_that_no_longer_holds_is_the_apps_page_not_the_webs_own_check()
    {
        var web = await WebAsync(whole: true);
        _accept = Browser;

        var (expired, _) = await BeginAsync(web, token: false);

        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Equal(("FormExpired", "/acme/things", false), await PageAsync(expired));
        Assert.Empty(Sent());

        var (begun, _) = await BeginAsync(web);
        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("/app")]
    public async Task A_callback_this_browser_didnt_begin_is_the_apps_page_400_back_to_the_mounts_root(string? pathBase)
    {
        var web = await WebAsync(pathBase);
        var (_, cookie) = await BeginAsync(web);
        _accept = Browser;

        using var noCookie = await CallbackAsync(web, null, "code=c-1&state=s-1");
        using var otherState = await CallbackAsync(web, cookie, "code=c-1&state=s-2");

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (noCookie.StatusCode, otherState.StatusCode));
        Assert.Equal(("NotThisBrowsers", $"{pathBase}/", false), await PageAsync(noCookie));
        Assert.Equal(("NotThisBrowsers", $"{pathBase}/", false), await PageAsync(otherState));
        Assert.Equal(["things.connect"], Sent());
    }

    [Theory]
    [InlineData(LeveeErrors.ProviderCredentialUnavailable)]
    [InlineData(LeveeErrors.StoreUnavailable)]
    public async Task A_finish_refused_is_the_apps_page_at_its_status_retryable_only_where_its_attempt_was_kept(string code)
    {
        var web = await WebAsync();
        var (_, cookie) = await BeginAsync(web);
        _accept = Browser;

        _finish = _ => FakePlatform.Refused(Error.Unavailable(code, "The ring or the store didn't answer."));
        using var held = await CallbackAsync(web, cookie, "code=c-1&state=s-1");
        _finish = _ => FakePlatform.Refused(Error.Unauthenticated("The session ended."));
        using var signedOut = await CallbackAsync(web, cookie, "code=c-1&state=s-1");
        var (_, again) = await BeginAsync(web);
        _finish = _ => FakePlatform.Refused(Error.NotFound(LeveeErrors.ProviderConsentUnknown, "No such attempt."));
        using var unknown = await CallbackAsync(web, again, "code=c-1&state=s-2");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, held.StatusCode);
        Assert.Equal(("NotFinished", "/acme/things", true), await PageAsync(held));
        Assert.False(held.Headers.Contains("Set-Cookie"));
        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
        Assert.Equal(("SignInRequired", "/acme/things", false), await PageAsync(signedOut));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(("NotFinished", "/acme/things", false), await PageAsync(unknown));
    }

    [Fact]
    public async Task A_begin_its_operation_refused_is_the_apps_page_at_the_codes_own_status()
    {
        var web = await WebAsync();
        _accept = Browser;

        // Never the same address again: the form is, at Back.
        _refuseBegin = Error.Unavailable(LeveeErrors.StoreUnavailable, "The store didn't answer.");
        var (unavailable, _) = await BeginAsync(web);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Equal(("NotBegun", "/acme/things", false), await PageAsync(unavailable));

        _refuseBegin = Error.Unavailable(LeveeErrors.QuotaExceeded, "The quota allows no more just now.");
        var (limited, limitedCookie) = await BeginAsync(web);
        _refuseBegin = Error.Unauthenticated("No one is signed in.");
        var (anonymous, _) = await BeginAsync(web);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(("NotBegun", "/acme/things", false), await PageAsync(limited));
        Assert.Null(limitedCookie);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(("SignInRequired", "/acme/things", false), await PageAsync(anonymous));
    }

    /// <summary>
    /// Why the begin's operation refused it, its code and message, on the page and in the plain text in Development alone: never
    /// in any other environment.
    /// </summary>
    [Theory]
    [InlineData("Development", true)]
    [InlineData("Production", false)]
    public async Task A_refused_begins_reason_is_shown_in_development_alone(string environment, bool shown)
    {
        var web = await WebAsync(environment: environment);
        _refuseBegin = Error.Forbidden(LeveeErrors.NotAMember, "The caller isn't a member of acme.");

        _accept = Browser;
        var (page, _) = await BeginAsync(web);
        _accept = null;
        var (text, _) = await BeginAsync(web);

        var reason = System.Net.WebUtility.HtmlDecode(Regex.Match(await page.Content.ReadAsStringAsync(Ct), "<code id=\"reason\">([^<]*)</code>").Groups[1].Value);
        var plain = await text.Content.ReadAsStringAsync(Ct);
        Assert.Equal(shown ? "scope.member: The caller isn't a member of acme." : "", reason);
        Assert.Equal(shown, plain.Contains("scope.member: The caller isn't a member of acme.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Browser, "text/html")]
    [InlineData("text/html", "text/html")]
    [InlineData(null, "text/plain")]
    [InlineData("*/*", "text/plain")]
    [InlineData("application/json", "text/plain")]
    [InlineData("text/html;q=0, */*", "text/plain")]
    public async Task Only_a_browser_asking_for_a_page_is_answered_with_one_a_scripts_caller_keeps_the_plain_text(string? accept, string answered)
    {
        var web = await WebAsync();
        _accept = accept;

        using var refused = await CallbackAsync(web, null, "code=c-1&state=s-1");

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(answered, refused.Content.Headers.ContentType?.MediaType);
        if (answered == "text/plain")
        {
            Assert.StartsWith("The connection didn't finish: this browser began no such consent, or it ended. Begin again. (trace ",
                await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_callbacks_page_keeps_the_browsers_antiforgery_cookie_as_it_was()
    {
        var web = await WebAsync(whole: true, askingForAToken: true);
        _accept = Browser;

        // From the vendor's site: the browser's Strict antiforgery cookie isn't sent, and the page mints none in its place.
        using var refused = await CallbackAsync(web, null, "code=c-1&state=s-1");

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("name=\"__RequestVerificationToken\"", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.False(refused.Headers.TryGetValues("Set-Cookie", out var set) && set.Any(c => c.StartsWith(".Levee.Antiforgery.", StringComparison.Ordinal)));
    }

    /// <summary>An app's refusal page in a layout whose form asks for the browser's token, as a header's "Try it first" would.</summary>
    private sealed class RefusedAskingForAToken : LeveePage<ConsentRefusedState>
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "form");
            builder.OpenComponent<AntiforgeryToken>(1);
            builder.CloseComponent();
            builder.CloseElement();
            builder.AddMarkupContent(2, $"""<a href="{System.Net.WebUtility.HtmlEncode(State.Back)}">Back</a>""");
        }
    }

    /// <summary>The browser's session: whoever <see cref="Header"/> names (<c>ada</c> where it names none), no one for <c>-</c>; challenged to <c>/test-sign-in</c>.</summary>
    private sealed class Who(Microsoft.Extensions.Options.IOptionsMonitor<AuthenticationSchemeOptions> options, Microsoft.Extensions.Logging.ILoggerFactory logger,
        System.Text.Encodings.Web.UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Name = "Who";
        public const string Header = "X-Who";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var who = Request.Headers[Header].FirstOrDefault() ?? "ada";
            return Task.FromResult(who == "-" ? AuthenticateResult.NoResult()
                : AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", who)], Scheme.Name, "sub", null)), Scheme.Name)));
        }

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.Redirect("/test-sign-in");
            return Task.CompletedTask;
        }
    }
}
