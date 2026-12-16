using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Levee.Client;
using Levee.Fixtures;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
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
    /// does (AddLeveeWeb, MapLeveeWeb), whose antiforgery answers every post first.
    /// </summary>
    private async Task<HttpClient> WebAsync(string? pathBase = null, bool page = true, bool whole = false, bool askingForAToken = false)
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
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = "Levee.Web.Tests.Consent", EnvironmentName = whole ? "Development" : null });
        builder.WebHost.UseTestServer();
        builder.Services.AddAntiforgery();
        if (whole)
        {
            builder.Services.AddAppSignIn();
            builder.Services.AddLeveeWeb(o => o.RunVite = false);
        }
        if (page)
        {
            builder.Services.AddRazorComponents();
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
            _web.UseRouting();
        }
        _web.MapGet("/form", (HttpContext http, IAntiforgery antiforgery) => Results.Text(antiforgery.GetAndStoreTokens(http).RequestToken!));
        // The begin checks the form's token itself, so a web's own check is left to it.
        _web.MapPost("/{tenant}/things/connect", (string tenant, string? returnUrl) => LeveeConsent.Begin(new ConnectThing(tenant), returnUrl)).DisableAntiforgery();
        _web.MapPost("/{tenant}/unmarked/connect", (string tenant, string? returnUrl) => LeveeConsent.Begin(new ConnectThing(tenant), returnUrl));
        _web.MapGet("/{tenant}/things/connect", (string tenant) => LeveeConsent.Begin(new ConnectThing(tenant)));
        _web.MapLeveeConsent(Callback, callback => new ConsentThing(callback));
        _web.MapLeveeConsent("/others/callback", callback => new ConsentThing(callback));
        if (whole)
        {
            _web.MapLeveeWeb<AssetsApp>();
        }
        await _web.StartAsync(Ct);
        return _web.GetTestClient();
    }

    /// <summary>The form's POST, its antiforgery token and cookie as the browser sends them: the response, and the consent cookie it set.</summary>
    private async Task<(HttpResponseMessage Begun, string? Cookie)> BeginAsync(HttpClient web, string? returnUrl = "/acme/things", bool token = true, string begin = "/acme/things/connect")
    {
        using var form = await web.GetAsync($"{_pathBase}/form", Ct);
        var antiforgery = form.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        var fields = new Dictionary<string, string>();
        if (token)
        {
            fields["__RequestVerificationToken"] = await form.Content.ReadAsStringAsync(Ct);
        }
        if (returnUrl is not null)
        {
            fields["returnUrl"] = returnUrl;
        }
        var query = returnUrl is null ? "" : $"?returnUrl={Uri.EscapeDataString(returnUrl)}";
        var request = new HttpRequestMessage(HttpMethod.Post, $"{_pathBase}{begin}{query}") { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Cookie", antiforgery);
        Accepting(request);
        var begun = await web.SendAsync(request, Ct);
        var cookie = begun.Headers.TryGetValues("Set-Cookie", out var set) ? set.FirstOrDefault(c => c.StartsWith(".Levee.Consent.", StringComparison.Ordinal)) : null;
        return (begun, cookie);
    }

    private Task<HttpResponseMessage> CallbackAsync(HttpClient web, string? cookie, string query, string path = Callback) =>
        CallbackCarryingAsync(web, cookie is null ? [] : [cookie], query, path);

    /// <summary>The callback, sent with each of <paramref name="cookies"/> as the browser keeps them (their attributes dropped).</summary>
    private Task<HttpResponseMessage> CallbackCarryingAsync(HttpClient web, string[] cookies, string query, string path = Callback)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"{_pathBase}{path}?{query}");
        if (cookies.Length > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", cookies.Select(c => c.Split(';')[0])));
        }
        Accepting(request);
        return web.SendAsync(request, Ct);
    }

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
    public async Task A_begin_by_a_get_or_without_the_forms_token_sends_nothing()
    {
        var web = await WebAsync();

        using var got = await web.GetAsync("/acme/things/connect", Ct);
        var (unforged, cookie) = await BeginAsync(web, token: false);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, got.StatusCode);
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
    public async Task A_finish_held_up_before_anything_was_spent_keeps_the_cookie_for_the_same_link_and_any_other_refusal_ends_it(string code)
    {
        var web = await WebAsync();
        var (_, cookie) = await BeginAsync(web);
        _finish = _ => FakePlatform.Refused(Error.Unavailable(code, "The ring or the store didn't answer."));

        using var held = await CallbackAsync(web, cookie, "code=c-1&state=s-1");
        _finish = _ => FakePlatform.Refused(Error.NotFound(LeveeErrors.ProviderConsentUnknown, "No such attempt."));
        using var unknown = await CallbackAsync(web, cookie, "code=c-1&state=s-1");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, held.StatusCode);
        Assert.False(held.Headers.Contains("Set-Cookie"));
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
    [InlineData(null, "code=c-1&state=s-1", "/app/")]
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
        Assert.Contains("your page's type in place of <YourConsentRefusedPage>: builder.Services.AddLeveeWeb(o => o.Pages.ConsentRefused<<YourConsentRefusedPage>>())",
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
    public async Task In_a_whole_web_a_begin_left_its_own_token_check_answers_a_form_that_no_longer_holds_with_the_apps_page()
    {
        var web = await WebAsync(whole: true);
        _accept = Browser;

        var (expired, _) = await BeginAsync(web, token: false);
        // Unmarked, the web's own check answers first: refused all the same, but not on the consent's page.
        var (unmarked, _) = await BeginAsync(web, token: false, begin: "/acme/unmarked/connect");

        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Equal(("FormExpired", "/acme/things", false), await PageAsync(expired));
        Assert.Equal(HttpStatusCode.BadRequest, unmarked.StatusCode);
        Assert.DoesNotContain("id=\"refusal\"", await unmarked.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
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
}
