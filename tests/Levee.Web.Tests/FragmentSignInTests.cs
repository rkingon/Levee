using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Levee.Client;
using Levee.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.Net.Http.Headers;
using WebSample.Contracts;

namespace Levee.Web.Tests;

/// <summary>
/// A fragment is held by the web's sign-in as a page is: with a session it's sent as the signed-in caller, fetched or pushed
/// over a live page's stream; a session that ends sends the browser to sign in again and back, never on as no one; with
/// none it's sent as no one, as an anonymous page is.
/// </summary>
public sealed class FragmentSignInTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Following = "event: following\ndata:\n\n";

    private const string Note = """data: {"id":"5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10","text":"Ship it","createdAt":"2026-11-29T09:00:00Z"}""" + "\n\n";

    private static readonly SseEvent Notes = new("notes");

    private static readonly FragmentUrl List = FragmentUrl.FromRoute(typeof(HeldNotes), "/{tenant}/notes/held", FragmentMethod.Get, "acme");

    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-06T12:00:00Z", CultureInfo.InvariantCulture));
    private readonly List<string> _asked = [];
    private Func<HttpResponseMessage> _provider = () => Tokens("next-access", "next-refresh");
    private static readonly FragmentUrl Slow = FragmentUrl.FromRoute(typeof(HeldNotes), "/{tenant}/notes/held", FragmentMethod.Get, "slow");

    private readonly FakePlatform _platform;
    private WebApplication? _web;

    /// <summary>Time that passes on the web's clock as a live request is authenticated, before its stream reads its deadline: once.</summary>
    private TimeSpan _asItOpens;

    /// <summary>Time that passes as the stream's subscription opens, after it read its deadline: once.</summary>
    private TimeSpan _asItFollows;

    /// <summary>How long the slow fragment's load takes on the web's clock, and whether it's then refused as unavailable.</summary>
    private TimeSpan _slow = TimeSpan.FromSeconds(3);
    private bool _slowFails;

    /// <summary>Whether the platform refuses every call as no one, as one that doesn't accept the token the web forwards does.</summary>
    private bool _refusesTheToken;

    /// <summary>Whether the platform's authentication refuses every call by its status alone, as a resource-marked /ops does no one.</summary>
    private bool _challenges;

    private readonly CapturedLogs _logs = new();

    /// <summary>What a live request's response is written through, in place of its own.</summary>
    private Func<Stream, Stream>? _body;

    /// <summary>The subscription's answers in turn, the last for every one after; one that ends at once by default.</summary>
    private readonly Queue<Func<HttpResponseMessage>> _events = new();

    public FragmentSignInTests()
    {
        _platform = new(r =>
        {
            if (r.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal))
            {
                _time.Advance(Once(ref _asItFollows));
                return _events.Count > 1 ? _events.Dequeue()() : _events.TryPeek(out var events) ? events() : FakePlatform.Events(Following + Note);
            }
            if (_challenges)
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new ByteArrayContent([]) };
            }
            if (_refusesTheToken)
            {
                return FakePlatform.Refused(Error.Unauthenticated("The credential presented isn't one the platform accepts."));
            }
            if (r.Content!.ReadAsStringAsync().GetAwaiter().GetResult().Contains("slow", StringComparison.Ordinal))
            {
                _time.Advance(_slow);
                if (_slowFails)
                {
                    return FakePlatform.Refused(Error.Unavailable(LeveeErrors.ProviderUnavailable, "The notes' store is out of reach."));
                }
            }
            return FakePlatform.Json("""[{"id":"5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10","text":"Ship it","createdAt":"2026-11-29T09:00:00Z"}]""");
        });
    }

    private static TimeSpan Once(ref TimeSpan by)
    {
        var once = by;
        by = TimeSpan.Zero;
        return once;
    }

    public async ValueTask DisposeAsync()
    {
        if (_web is not null)
        {
            await _web.DisposeAsync();
        }
    }

    private static HttpResponseMessage Tokens(string access, string refresh) => new(HttpStatusCode.OK)
    {
        Content = new StringContent($$"""{"access_token":"{{access}}","refresh_token":"{{refresh}}","expires_in":900,"token_type":"Bearer"}""", Encoding.UTF8, "application/json"),
    };

    /// <summary>The scaffold's ForwardCredentials: the session's access token, for a caller who signed in.</summary>
    private sealed class ForwardCredentials(IHttpContextAccessor accessor) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (accessor.HttpContext is { User.Identity.IsAuthenticated: true } http && await http.GetTokenAsync("access_token") is { Length: > 0 } token)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }
            return await base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class Provider(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }

    private async Task WebAsync(string? pathBase = null, TimeSpan? recheck = null, Action<LeveeWebOptions>? live = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", ApplicationName = "Levee.Web.Tests.FragmentSignIn" });
        builder.WebHost.UseTestServer();
        builder.Logging.AddProvider(_logs);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:Authority"] = "https://identity.test/",
            ["Identity:ClientId"] = "web",
            ["Identity:ClientSecret"] = "web-secret",
        });
        builder.Services.AddSingleton<TimeProvider>(_time);
        builder.Services.AddSingleton<IWebSessionStore>(new MemorySessions(_time));
        builder.Services.AddAppSignIn();
        builder.Services.AddLeveeWeb(o =>
        {
            o.RunVite = false;
            live?.Invoke(o);
        });
        // Refreshed near its expiry alone unless a test says otherwise, so a test says when.
        builder.Services.AddAppSignIn();
        builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration, o =>
        {
            o.Recheck = recheck ?? TimeSpan.FromHours(1);
            o.ProviderRevokesRotatedTokens = true;
        });
        builder.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
        {
            o.Backchannel = new HttpClient(new Provider(async request =>
            {
                var form = await request.Content!.ReadAsStringAsync(Ct);
                lock (_asked)
                {
                    _asked.Add(form);
                }
                return _provider();
            }));
            o.Configuration = new OpenIdConnectConfiguration
            {
                Issuer = "https://identity.test/",
                AuthorizationEndpoint = "https://identity.test/connect/authorize",
                TokenEndpoint = "https://identity.test/connect/token",
            };
        });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(s => new LeveeClient(
            new HttpClient(new ForwardCredentials(s.GetRequiredService<IHttpContextAccessor>()) { InnerHandler = _platform }) { BaseAddress = new Uri("http://platform") },
            LeveeCatalog.Catalog, new LeveeClientOptions { Retries = 0 }));
        var web = builder.Build();
        if (pathBase is not null)
        {
            web.UsePathBase(pathBase);
        }
        web.UseAuthentication();
        web.UseAuthorization();
        web.Use((http, next) =>
        {
            if (http.Request.Path.StartsWithSegments("/live", StringComparison.Ordinal))
            {
                _time.Advance(Once(ref _asItOpens));
                if (_body is not null)
                {
                    http.Response.Body = _body(http.Response.Body);
                }
            }
            return next(http);
        });
        web.MapLeveeSignIn();
        web.MapGet("/live", (LeveeClient platform) => platform.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)));
        web.MapGet("/live/two", (LeveeClient platform) => platform.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List), LiveEvent.Push(new SseEvent("slow"), Slow)));
        web.MapGet("/live/each", (LeveeClient platform) => platform.Live(new WatchNotes("acme"), _ => LiveEvent.Push(Notes, List)));
        web.MapGet("/live/feed", (LeveeClient platform) => platform.Live(new WatchNotes("acme"), note => LiveEvent.Html(Notes, $"<p>{note.Text}</p>")));
        // A later authentication in the same request, by a handler of its own, reads the cookie as it came.
        web.MapGet("/again", async (HttpContext http) =>
        {
            await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            var handlers = new AuthenticationHandlerProvider(http.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>());
            var again = await (await handlers.GetHandlerAsync(http, CookieAuthenticationDefaults.AuthenticationScheme))!.AuthenticateAsync();
            return $"{again.Properties?.GetTokenValue("access_token")} expires {again.Properties?.GetTokenValue("expires_at") ?? "unsaid"}";
        });
        web.MapLeveeWeb<HeldApp>();
        await web.StartAsync(Ct);
        _web = web;
    }

    private Task<string> SessionAsync() => LeveeWebSession.CookieAsync(_web!.Services, "the-callers-token", ("sub", "ada"), ("levee_caller", "person"));

    /// <summary>A session as the provider issued it, refreshable: a fifteen-minute access token and a refresh token.</summary>
    private async Task<string> RefreshableAsync(string? access = "first-access", bool expires = true, bool inSeconds = false)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var now = _time.GetUtcNow();
        var properties = new AuthenticationProperties();
        var options = scope.ServiceProvider.GetRequiredService<LeveeSignInOptions>();
        if (inSeconds)
        {
            // As 0.11.0 began a session.
            properties.Items["levee.refreshed"] = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            properties.Items["levee.session_ends"] = (now + options.SessionLifetime).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            LeveeSignIn.Begin(properties, now, options);
        }
        properties.StoreTokens([
            .. access is null ? Array.Empty<AuthenticationToken>() : [new AuthenticationToken { Name = "access_token", Value = access }],
            new AuthenticationToken { Name = "refresh_token", Value = "first-refresh" },
            .. expires ? [new AuthenticationToken { Name = "expires_at", Value = now.AddMinutes(15).ToString("o", CultureInfo.InvariantCulture) }] : Array.Empty<AuthenticationToken>(),
        ]);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "ada")], "test", "sub", null)), properties);
        return Cookies(http.Response.Headers.SetCookie);
    }

    private static string Cookies(IEnumerable<string?> setCookie) =>
        string.Join("; ", SetCookieHeaderValue.ParseList([.. setCookie.OfType<string>()]).Where(c => c.Value.Length > 0).Select(c => $"{c.Name}={c.Value}"));

    /// <summary>Whether a response clears the session's cookie.</summary>
    private static bool Clears(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var set)
        && SetCookieHeaderValue.ParseList([.. set]).Any(c => (c.Name.Value!.StartsWith(".Levee.Session.", StringComparison.Ordinal) || c.Name.Value!.StartsWith(".Levee.SignIn.", StringComparison.Ordinal))
            && c.Expires < DateTimeOffset.UtcNow);

    private enum As
    {
        Page,
        Htmx,
        Stream,
    }

    private async Task<HttpResponseMessage> SendAsync(string path, string? cookie, As kind = As.Htmx, string? page = null,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://web.test" + path);
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }
        if (kind == As.Htmx)
        {
            request.Headers.Add("HX-Request", "true");
            request.Headers.Add("HX-Current-URL", page ?? "https://web.test/acme/notes?tab=2");
        }
        if (kind == As.Stream)
        {
            request.Headers.Accept.ParseAdd("text/event-stream");
        }
        return await _web!.GetTestClient().SendAsync(request, completion, Ct);
    }

    private IEnumerable<string?> Bearers(string path) =>
        _platform.Sent.Where(r => r.RequestUri!.AbsolutePath == path).Select(r => r.Headers.Authorization?.Parameter);

    /// <summary>Time passed, on the web's clock, to <paramref name="left"/> before the session's fifteen-minute token is due a refresh.</summary>
    private void Until(TimeSpan left) => _time.Advance(TimeSpan.FromMinutes(14) - left);

    [Fact]
    public async Task A_fragment_with_a_session_is_sent_as_the_signed_in_caller()
    {
        await WebAsync();

        using var fragment = await SendAsync("/acme/notes/held", await SessionAsync());

        Assert.Equal(HttpStatusCode.OK, fragment.StatusCode);
        Assert.Equal("<ul><li>Ship it</li></ul>", await fragment.Content.ReadAsStringAsync(Ct));
        Assert.Equal(["the-callers-token"], Bearers("/ops/notes.list"));
    }

    [Fact]
    public async Task A_fragment_with_no_session_is_sent_as_no_one_as_an_anonymous_page_is()
    {
        await WebAsync();

        using var fragment = await SendAsync("/acme/notes/held", cookie: null);

        Assert.Equal(HttpStatusCode.OK, fragment.StatusCode);
        Assert.Equal([null], Bearers("/ops/notes.list"));
    }

    [Theory]
    [InlineData(null, "/sign-in?returnUrl=%2Facme%2Fnotes%3Ftab%3D2")]
    [InlineData("/log-in", "/log-in?returnUrl=%2Facme%2Fnotes%3Ftab%3D2")]
    public async Task A_fragment_with_no_session_the_platform_challenges_by_its_status_alone_goes_to_sign_in_and_back(string? page, string to)
    {
        await WebAsync(live: o => o.Paths.SignInAgain = page);
        _challenges = true;

        using var fragment = await SendAsync("/acme/notes/held", cookie: null);

        Assert.Equal(HttpStatusCode.Unauthorized, fragment.StatusCode);
        Assert.Equal(to, fragment.Headers.GetValues("HX-Redirect").Single());
    }

    [Fact]
    public async Task A_fragment_whose_session_ended_sends_the_browser_to_sign_in_again_and_back_to_its_page_not_on_as_no_one()
    {
        await WebAsync();
        var cookie = await SessionAsync();
        // Past its refresh, with no refresh token to make it: the session can't go on.
        _time.Advance(TimeSpan.FromMinutes(59));

        using var fragment = await SendAsync("/acme/notes/held", cookie);
        using var elsewhere = await SendAsync("/acme/notes/held", cookie, page: "https://evil.test/acme/notes");
        using var insecure = await SendAsync("/acme/notes/held", cookie, page: "http://web.test/acme/notes");

        Assert.Equal(HttpStatusCode.Unauthorized, fragment.StatusCode);
        Assert.Equal("/sign-in?returnUrl=%2Facme%2Fnotes%3Ftab%3D2", fragment.Headers.GetValues("HX-Redirect").Single());
        // Both, and htmx would reload the page it just left, as no one.
        Assert.False(fragment.Headers.Contains("HX-Refresh"));
        Assert.True(Clears(fragment));
        Assert.Equal("/sign-in?returnUrl=%2F", elsewhere.Headers.GetValues("HX-Redirect").Single());
        Assert.Equal("/sign-in?returnUrl=%2F", insecure.Headers.GetValues("HX-Redirect").Single());
        Assert.Empty(_platform.Sent);
    }

    /// <summary>
    /// A platform that refuses the token the web forwards, whoever is signed in (one whose bearer validation trusts another
    /// issuer): the page loads again once for the session's own sign-in to take over, and refused again as it loads, it's shown
    /// the failure and the operator is told the fix, rather than loaded again without end.
    /// </summary>
    [Fact]
    public async Task A_fragment_the_platform_refuses_again_right_after_the_page_reloaded_isnt_reloaded_again()
    {
        await WebAsync("/app");
        var cookie = await SessionAsync();
        _refusesTheToken = true;

        using var first = await SendAsync("/app/acme/notes/held", cookie);
        var reloaded = first.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(".Levee.Reloaded.", StringComparison.Ordinal));
        using var again = await SendAsync("/app/acme/notes/held", $"{cookie}; {reloaded.Split(';')[0]}");

        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);
        Assert.Equal("true", first.Headers.GetValues("HX-Refresh").Single());
        Assert.Contains("path=/app;", reloaded, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("max-age=10", reloaded, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        Assert.False(again.Headers.Contains("HX-Refresh"));
        Assert.False(again.Headers.Contains("HX-Redirect"));
        Assert.Equal("application/problem+json", again.Content.Headers.ContentType?.MediaType);
        var logged = Assert.Single(_logs.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("again", StringComparison.Ordinal));
        Assert.Contains("Fix:", logged.Message, StringComparison.Ordinal);
        Assert.Contains("unauthenticated", logged.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Under_a_path_base_the_sign_in_and_its_way_back_are_the_webs()
    {
        await WebAsync("/app");
        var cookie = await SessionAsync();
        _time.Advance(TimeSpan.FromMinutes(59));

        using var fragment = await SendAsync("/app/acme/notes/held", cookie, page: "https://web.test/app/acme/notes");

        Assert.Equal("/app/sign-in?returnUrl=%2Fapp%2Facme%2Fnotes", fragment.Headers.GetValues("HX-Redirect").Single());
    }

    [Fact]
    public async Task Sign_in_again_challenges_the_provider_back_to_the_page_and_someone_signed_in_goes_straight_back()
    {
        await WebAsync();

        // A browser that sent no antiforgery cookie takes one step of the web's own first; the challenge goes on from there.
        using var signedOut = await ContinuedAsync(await SendAsync("/sign-in?returnUrl=%2Facme%2Fnotes%3Ftab%3D2", cookie: null, As.Page));
        using var signedIn = await SendAsync("/sign-in?returnUrl=%2Facme%2Fnotes", await SessionAsync(), As.Page);
        using var elsewhere = await ContinuedAsync(await SendAsync("/sign-in?returnUrl=https%3A%2F%2Fevil.test", cookie: null, As.Page));

        Assert.Equal(HttpStatusCode.Redirect, signedOut.StatusCode);
        Assert.StartsWith("https://identity.test/connect/authorize", signedOut.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal("/acme/notes", signedIn.Headers.Location!.ToString());
        Assert.StartsWith("https://identity.test/connect/authorize", elsewhere.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    /// <summary>The same-site step a sign-in answered taken, as the browser's refresh to its address does, its cookie with it.</summary>
    private async Task<HttpResponseMessage> ContinuedAsync(HttpResponseMessage step)
    {
        using (step)
        {
            Assert.Equal(HttpStatusCode.OK, step.StatusCode);
            var page = await step.Content.ReadAsStringAsync(Ct);
            var at = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(page, "content=\"0;url=([^\"]+)\"").Groups[1].Value);
            Assert.StartsWith("/sign-in/continue?state=", at, StringComparison.Ordinal);
            return await SendAsync(at, string.Join("; ", step.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])), As.Page);
        }
    }

    [Fact]
    public async Task A_session_that_holds_no_access_token_or_is_refreshed_to_none_is_ended_never_sent_as_no_one()
    {
        await WebAsync();
        using var none = await SendAsync("/acme/notes/held", await RefreshableAsync(access: null));
        _provider = () => new(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"","expires_in":900}""", Encoding.UTF8, "application/json") };
        var cookie = await RefreshableAsync();
        Until(TimeSpan.Zero);

        using var refreshedToNone = await SendAsync("/acme/notes/held", cookie);

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), (none.StatusCode, refreshedToNone.StatusCode));
        Assert.Single(_asked);
        Assert.Empty(_platform.Sent);
    }

    [Fact]
    public async Task A_pushed_fragment_is_sent_as_the_signed_in_caller()
    {
        await WebAsync();

        using var stream = await SendAsync("/live", await SessionAsync(), As.Stream);
        var body = await stream.Content.ReadAsStringAsync(Ct);

        Assert.Contains("event: notes\ndata: <ul><li>Ship it</li></ul>", body, StringComparison.Ordinal);
        Assert.Equal(["the-callers-token"], Bearers("/ops/notes.watch/events"));
        Assert.Equal(["the-callers-token"], Bearers("/ops/notes.list"));
    }

    public enum Deadline
    {
        /// <summary>The token near its expiry, the sign-in's recheck never sooner.</summary>
        TokensRefresh,

        /// <summary>The sign-in's recheck since the session's last refresh, the token still ten minutes from its expiry.</summary>
        Recheck,

        /// <summary>The sign-in's recheck, for a token whose expiry no one said, which each request refreshes.</summary>
        RecheckWithNoExpiry,
    }

    public enum Crossed
    {
        /// <summary>Between the request's authentication and the stream reading its deadline.</summary>
        AsItOpens,

        /// <summary>After the stream read its deadline, as its subscription opens.</summary>
        AsItFollows,
    }

    /// <summary>A web and a session whose stream, opened now, is due its refresh in a second's time, and how long until it's past.</summary>
    private async Task<(string Cookie, TimeSpan Past)> DueAsync(Deadline deadline)
    {
        switch (deadline)
        {
            case Deadline.TokensRefresh:
                await WebAsync(recheck: TimeSpan.MaxValue);
                var cookie = await RefreshableAsync();
                Until(TimeSpan.FromSeconds(1));
                return (cookie, TimeSpan.FromSeconds(2));
            case Deadline.Recheck:
                await WebAsync(recheck: TimeSpan.FromMinutes(5));
                cookie = await RefreshableAsync();
                _time.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
                return (cookie, TimeSpan.FromSeconds(2));
            default:
                _provider = () => new(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"next-access","refresh_token":"next-refresh"}""", Encoding.UTF8, "application/json") };
                await WebAsync(recheck: TimeSpan.FromMinutes(5));
                // Refreshed as the stream opens, its recheck counted from there.
                return (await RefreshableAsync(expires: false), TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        }
    }

    [Theory]
    [InlineData(Deadline.TokensRefresh, Crossed.AsItOpens)]
    [InlineData(Deadline.TokensRefresh, Crossed.AsItFollows)]
    [InlineData(Deadline.Recheck, Crossed.AsItOpens)]
    [InlineData(Deadline.Recheck, Crossed.AsItFollows)]
    [InlineData(Deadline.RecheckWithNoExpiry, Crossed.AsItOpens)]
    [InlineData(Deadline.RecheckWithNoExpiry, Crossed.AsItFollows)]
    public async Task A_stream_pushes_nothing_past_its_tokens_refresh_and_opened_again_is_refreshed_and_pushes_with_the_new_token(Deadline deadline, Crossed crossed)
    {
        var (cookie, past) = await DueAsync(deadline);
        if (crossed == Crossed.AsItOpens)
        {
            _asItOpens = past;
        }
        else
        {
            _asItFollows = past;
        }

        using var due = await SendAsync("/live", cookie, As.Stream);
        var ended = await due.Content.ReadAsStringAsync(Ct);
        using var reopened = await SendAsync("/live?levee-reopened=1", cookie, As.Stream);
        var pushed = await reopened.Content.ReadAsStringAsync(Ct);

        // Ended to be opened again, not closed for good: the browser opens it again itself.
        Assert.DoesNotContain("event: notes", ended, StringComparison.Ordinal);
        Assert.DoesNotContain("levee:closed", ended, StringComparison.Ordinal);
        Assert.Contains("event: notes", pushed, StringComparison.Ordinal);
        Assert.Equal(["next-access"], Bearers("/ops/notes.list"));
        // A token whose expiry no one said was refreshed as the first stream opened too.
        Assert.Equal(deadline == Deadline.RecheckWithNoExpiry ? 2 : 1, _asked.Count);
        Assert.Contains("refresh_token=first-refresh", _asked[0], StringComparison.Ordinal);
        // The second refresh presents what the first published.
        Assert.All(_asked.Skip(1), asked => Assert.Contains("refresh_token=next-refresh", asked, StringComparison.Ordinal));

        // The refresh token the reopened stream published is the one the session spends next, with the same cookie.
        _time.Advance(TimeSpan.FromMinutes(15));
        using var next = await SendAsync("/acme/notes/held", cookie);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        Assert.Contains("refresh_token=next-refresh", _asked[^1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Deadline.TokensRefresh, false)]
    [InlineData(Deadline.TokensRefresh, true)]
    [InlineData(Deadline.Recheck, false)]
    [InlineData(Deadline.Recheck, true)]
    [InlineData(Deadline.RecheckWithNoExpiry, false)]
    [InlineData(Deadline.RecheckWithNoExpiry, true)]
    public async Task A_burst_whose_later_render_crosses_the_tokens_refresh_sends_none_of_it(Deadline deadline, bool refused)
    {
        var (cookie, past) = await DueAsync(deadline);
        (_slow, _slowFails) = (past, refused);

        var body = await (await SendAsync("/live/two", cookie, As.Stream)).Content.ReadAsStringAsync(Ct);

        // The first rendered in time and the second past it, loaded or refused: the stream ends to be opened again, sending neither.
        Assert.Equal(2, Bearers("/ops/notes.list").Count());
        Assert.DoesNotContain("event: notes", body, StringComparison.Ordinal);
        Assert.DoesNotContain("event: slow", body, StringComparison.Ordinal);
        Assert.DoesNotContain("levee:closed", body, StringComparison.Ordinal);
        Assert.DoesNotContain(LeveeEvents.Completed, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_the_provider_cant_refresh_pushes_with_its_token_until_that_tokens_expiry()
    {
        await WebAsync(recheck: TimeSpan.FromMinutes(5));
        var cookie = await RefreshableAsync();
        _time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        _provider = () => new(HttpStatusCode.ServiceUnavailable);

        var held = await (await SendAsync("/live", cookie, As.Stream)).Content.ReadAsStringAsync(Ct);
        // Ten minutes on, as the next stream follows: past the token's expiry.
        _asItFollows = TimeSpan.FromMinutes(10);
        var expired = await (await SendAsync("/live?levee-reopened=1", cookie, As.Stream)).Content.ReadAsStringAsync(Ct);

        Assert.Contains("event: notes", held, StringComparison.Ordinal);
        Assert.DoesNotContain("event: notes", expired, StringComparison.Ordinal);
        Assert.Equal(["first-access"], Bearers("/ops/notes.list"));
    }

    /// <summary>
    /// Opened again and refused as no one, though the session goes on: tried again while the token's time may be why (it ran
    /// out sooner than the session reckoned, the provider couldn't be asked to refresh it, or it expired as the stream opened).
    /// </summary>
    [Theory]
    [InlineData("not refreshed")]
    [InlineData("unasked")]
    [InlineData("expired on its way")]
    public async Task A_stream_opened_again_and_refused_as_no_one_is_tried_again_while_its_tokens_time_may_be_why(string token)
    {
        await WebAsync(recheck: TimeSpan.FromMinutes(5));
        var cookie = await RefreshableAsync();
        _events.Enqueue(() => FakePlatform.Refused(Error.Unauthenticated("Sign in first.")));
        _events.Enqueue(() => FakePlatform.Events(Following + Note));
        if (token != "not refreshed")
        {
            _time.Advance(TimeSpan.FromMinutes(6));
        }
        if (token == "unasked")
        {
            _provider = () => new(HttpStatusCode.ServiceUnavailable);
        }
        _asItFollows = token == "expired on its way" ? TimeSpan.FromMinutes(16) : TimeSpan.Zero;

        using var refused = await SendAsync("/live/feed?levee-reopened=1", cookie, As.Stream);
        _time.Advance(TimeSpan.FromMinutes(6));
        _provider = () => Tokens("next-access", "next-refresh");
        var again = await (await SendAsync("/live/feed?levee-reopened=1", cookie, As.Stream)).Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Contains("<p>Ship it</p>", again, StringComparison.Ordinal);
    }

    /// <summary>The platform knows the caller no more, though the session still refreshes: the page is told, never left trying.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    // Another tab's request refreshed the session first, as it may every time: the stream's own never does.
    [InlineData(true, true)]
    public async Task A_stream_opened_again_and_refused_as_no_one_with_a_refreshed_token_closes_for_good(bool expires, bool elsewhere)
    {
        if (!expires)
        {
            _provider = () => new(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"next-access","refresh_token":"next-refresh"}""", Encoding.UTF8, "application/json") };
        }
        await WebAsync(recheck: TimeSpan.FromMinutes(5));
        var cookie = await RefreshableAsync();
        _events.Enqueue(() => FakePlatform.Refused(Error.Unauthenticated("Sign in first.")));

        using var before = await SendAsync("/live/feed?levee-reopened=1", cookie, As.Stream);
        _time.Advance(TimeSpan.FromMinutes(6));
        if (elsewhere)
        {
            using var another = await SendAsync("/again", cookie, As.Page);
            _time.Advance(TimeSpan.FromSeconds(1));
        }
        using var refreshed = await SendAsync("/live/feed?levee-reopened=1", cookie, As.Stream);

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.OK), (before.StatusCode, refreshed.StatusCode));
        Assert.Single(_asked);
        Assert.Contains("event: levee:closed", await refreshed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    /// <summary>
    /// A recheck shorter than the time a refresh's answer is shared, and a provider that keeps the refresh token, saying none
    /// or the same one back: the stream opened past it is refreshed anew, not handed the answer from a recheck ago, which
    /// would leave it nothing to push.
    /// </summary>
    [Theory]
    [InlineData("""{"access_token":"next-access","expires_in":900}""")]
    [InlineData("""{"access_token":"next-access","refresh_token":"first-refresh","expires_in":900}""")]
    public async Task A_stream_opened_a_recheck_after_the_last_refresh_is_refreshed_anew_and_pushes(string answer)
    {
        _provider = () => new(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        await WebAsync(recheck: TimeSpan.FromSeconds(5));
        var cookie = await RefreshableAsync();
        _time.Advance(TimeSpan.FromSeconds(5));
        using var refreshed = await SendAsync("/acme/notes/held", cookie);
        _time.Advance(TimeSpan.FromSeconds(5));

        var body = await (await SendAsync("/live", cookie, As.Stream)).Content.ReadAsStringAsync(Ct);

        Assert.Contains("event: notes", body, StringComparison.Ordinal);
        Assert.Equal(2, _asked.Count);
    }

    /// <summary>
    /// Refreshed between seconds and opened again on the second its recheck would be due had the instant been cut to it: the
    /// cookie, the shared answer and the stream's deadline count the same instant, so the stream isn't due, and pushes.
    /// </summary>
    [Theory]
    [InlineData("""{"access_token":"next-access","expires_in":900}""")]
    [InlineData("""{"access_token":"next-access","refresh_token":"first-refresh","expires_in":900}""")]
    public async Task A_stream_opened_short_of_a_recheck_after_a_refresh_between_seconds_pushes(string answer)
    {
        _provider = () => new(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        await WebAsync(recheck: TimeSpan.FromSeconds(5));
        var cookie = await RefreshableAsync();
        _time.Advance(TimeSpan.FromMilliseconds(5750));
        using var refreshed = await SendAsync("/acme/notes/held", cookie);
        _time.Advance(TimeSpan.FromMilliseconds(4250));

        var body = await (await SendAsync("/live?levee-reopened=1", cookie, As.Stream)).Content.ReadAsStringAsync(Ct);

        Assert.Contains("event: notes", body, StringComparison.Ordinal);
        Assert.Single(_asked);
    }

    /// <summary>A cookie 0.11.0 wrote, its instants in Unix seconds alone, is read as it says: not yet due, then due.</summary>
    [Fact]
    public async Task A_session_whose_cookie_holds_its_instants_in_seconds_is_refreshed_as_it_says()
    {
        await WebAsync(recheck: TimeSpan.FromSeconds(5));
        var cookie = await RefreshableAsync(inSeconds: true);
        _time.Advance(TimeSpan.FromSeconds(4));
        using var held = await SendAsync("/acme/notes/held", cookie);
        var unasked = _asked.Count;
        _time.Advance(TimeSpan.FromSeconds(1));
        using var due = await SendAsync("/acme/notes/held", cookie);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (held.StatusCode, due.StatusCode));
        Assert.Equal((0, 1), (unasked, _asked.Count));
        Assert.Equal(["first-access", "next-access"], Bearers("/ops/notes.list"));
    }

    /// <summary>
    /// The browser's recheck answered as the same person, from a session holding another token, says who it is, not which
    /// token the stream pushes with: past the sign-in's recheck it pushes nothing, though it's open and something changed.
    /// </summary>
    [Fact]
    public async Task A_stream_the_browser_says_is_still_its_callers_pushes_nothing_past_the_sign_ins_recheck_and_opened_again_pushes_with_the_new_token()
    {
        await WebAsync(recheck: TimeSpan.FromMinutes(5), live: o => (o.LiveCoalesce, o.LiveRecheck, o.LiveKeepAlive) = (TimeSpan.Zero, TimeSpan.FromMinutes(3), TimeSpan.FromHours(1)));
        var cookie = await RefreshableAsync();
        var another = await RefreshableAsync(access: "another-access");
        var held = new System.IO.Pipelines.Pipe();
        _events.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(held.Reader.AsStream()) { Headers = { ContentType = new("text/event-stream") } } });
        _events.Enqueue(() => FakePlatform.Events(Following + Note));
        async Task ChangeAsync() => await held.Writer.WriteAsync(Encoding.UTF8.GetBytes(Note), Ct);
        await held.Writer.WriteAsync(Encoding.UTF8.GetBytes(Following), Ct);

        using var stream = await SendAsync("/live", cookie, As.Stream, completion: HttpCompletionOption.ResponseHeadersRead);
        await using var body = await stream.Content.ReadAsStreamAsync(Ct);
        var said = new StringBuilder();
        await ReadAsync(body, said, s => Pushes(s) == 1);
        // Each move of the clock followed by a change, which wakes the stream: it reads the clock before it reads the change.
        _time.Advance(TimeSpan.FromMinutes(3));
        await ChangeAsync();
        await ReadAsync(body, said, s => s.Contains("event: levee:recheck", StringComparison.Ordinal) && Pushes(s) == 2);
        var token = System.Text.RegularExpressions.Regex.Match(said.ToString(), @"event: levee:recheck\ndata: /live/recheck\?token=([\w-]+)\n").Groups[1].Value;
        using var answered = await SendAsync($"{AppSignIn.LiveRecheck}?token={token}", another, As.Page);
        await ChangeAsync();
        await ReadAsync(body, said, s => Pushes(s) == 3);
        _time.Advance(TimeSpan.FromMinutes(2));
        await ChangeAsync();
        // To its end, or a push past the recheck, which would be the stream holding a token it shouldn't.
        await ReadAsync(body, said, s => Pushes(s) > 3);
        await held.Writer.CompleteAsync();
        var reopened = await (await SendAsync("/live?levee-reopened=1", cookie, As.Stream)).Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Equal(3, Pushes(said.ToString()));
        Assert.DoesNotContain("levee:closed", said.ToString(), StringComparison.Ordinal);
        Assert.Contains("event: notes", reopened, StringComparison.Ordinal);
        Assert.Equal(["first-access", "first-access", "first-access", "next-access"], Bearers("/ops/notes.list"));
        Assert.Contains("refresh_token=first-refresh", Assert.Single(_asked), StringComparison.Ordinal);
    }

    private static int Pushes(string said) => System.Text.RegularExpressions.Regex.Count(said, "event: notes\n");

    /// <summary>What the stream says, read until <paramref name="holds"/> does, or to its end.</summary>
    private static async Task ReadAsync(Stream body, StringBuilder said, Func<string, bool> holds)
    {
        var buffer = new byte[4096];
        while (!holds(said.ToString()))
        {
            var read = await body.ReadAsync(buffer, Ct);
            if (read == 0)
            {
                return;
            }
            said.Append(Encoding.UTF8.GetString(buffer, 0, read));
        }
    }

    [Fact]
    public async Task A_push_made_as_it_streams_is_held_to_the_token_too_and_html_it_makes_isnt()
    {
        await WebAsync();
        var cookie = await RefreshableAsync();
        Until(TimeSpan.FromSeconds(1));
        _asItFollows = TimeSpan.FromSeconds(2);
        var each = await (await SendAsync("/live/each", cookie, As.Stream)).Content.ReadAsStringAsync(Ct);
        cookie = await RefreshableAsync();
        Until(TimeSpan.FromSeconds(1));
        _asItFollows = TimeSpan.FromSeconds(2);
        var feed = await (await SendAsync("/live/feed", cookie, As.Stream)).Content.ReadAsStringAsync(Ct);

        Assert.DoesNotContain("event: notes", each, StringComparison.Ordinal);
        Assert.Contains("event: notes\ndata: <p>Ship it</p>", feed, StringComparison.Ordinal);
        Assert.Empty(Bearers("/ops/notes.list"));
        Assert.Empty(_asked);
    }

    /// <summary>
    /// A stream whose callback made a push, then nothing: it ends as its token is due a refresh, for the browser to open it
    /// again, not at its next push, however long that is.
    /// </summary>
    [Fact]
    public async Task An_idle_stream_whose_callback_pushed_ends_as_its_token_is_due_a_refresh()
    {
        await WebAsync(recheck: TimeSpan.FromMinutes(5), live: o => (o.LiveCoalesce, o.LiveRecheck, o.LiveKeepAlive) = (TimeSpan.Zero, TimeSpan.FromDays(1), TimeSpan.FromHours(1)));
        var cookie = await RefreshableAsync();
        var held = new System.IO.Pipelines.Pipe();
        _events.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(held.Reader.AsStream()) { Headers = { ContentType = new("text/event-stream") } } });
        await held.Writer.WriteAsync(Encoding.UTF8.GetBytes(Following + Note), Ct);

        using var stream = await SendAsync("/live/each", cookie, As.Stream, completion: HttpCompletionOption.ResponseHeadersRead);
        await using var body = await stream.Content.ReadAsStreamAsync(Ct);
        var said = new StringBuilder();
        await ReadAsync(body, said, s => Pushes(s) == 1);
        var pushed = said.Length;
        // Its end, or a keep-alive an hour on, which would be the stream held open past the token.
        var rest = ReadAsync(body, said, s => s.IndexOf("levee:keepalive", pushed, StringComparison.Ordinal) >= 0);
        for (var waited = 0; !rest.IsCompleted; waited += 20)
        {
            Assert.True(waited < 5_000, "It didn't end.");
            _time.Advance(TimeSpan.FromMinutes(6));
            await Task.Delay(20, Ct);
        }
        await rest;
        await held.Writer.CompleteAsync();

        Assert.DoesNotContain("levee:keepalive", said.ToString()[pushed..], StringComparison.Ordinal);
        Assert.DoesNotContain("levee:closed", said.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A burst rendered in time, its first push's write held up by the browser past the token's refresh: the stream ends
    /// there, its next push not sent.
    /// </summary>
    [Fact]
    public async Task A_push_whose_turn_comes_past_the_tokens_refresh_is_not_sent_though_it_rendered_in_time()
    {
        var (cookie, past) = await DueAsync(Deadline.TokensRefresh);
        _slow = TimeSpan.Zero;
        var paused = new Paused("event: notes");
        _body = response => paused.Over(response);

        var streaming = SendAsync("/live/two", cookie, As.Stream);
        await paused.Reached.WaitAsync(Ct);
        _time.Advance(past);
        paused.Release();
        var body = await (await streaming).Content.ReadAsStringAsync(Ct);

        Assert.Equal(2, Bearers("/ops/notes.list").Count());
        Assert.Contains("event: notes", body, StringComparison.Ordinal);
        Assert.DoesNotContain("event: slow", body, StringComparison.Ordinal);
        Assert.DoesNotContain("levee:closed", body, StringComparison.Ordinal);
        Assert.DoesNotContain(LeveeEvents.Completed, body, StringComparison.Ordinal);
    }

    /// <summary>A response that holds the first write saying <paramref name="awaited"/> until it's released, as a browser slow to read does.</summary>
    private sealed class Paused(string awaited)
    {
        private readonly string _awaited = awaited;
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Reached => _reached.Task;

        public void Release() => _released.TrySetResult();

        public Stream Over(Stream response) => new Writes(this, response);

        private sealed class Writes(Paused paused, Stream response) : Stream
        {
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() => response.Flush();
            public override Task FlushAsync(CancellationToken cancellationToken) => response.FlushAsync(cancellationToken);
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                await response.WriteAsync(buffer, cancellationToken);
                if (Encoding.UTF8.GetString(buffer.Span).Contains(paused._awaited, StringComparison.Ordinal) && paused._reached.TrySetResult())
                {
                    await response.FlushAsync(cancellationToken);
                    await paused._released.Task.WaitAsync(cancellationToken);
                }
            }
        }
    }

    [Fact]
    public async Task A_token_whose_expiry_no_one_said_is_refreshed_as_the_stream_opens_and_pushes_with_the_new_token()
    {
        _provider = () => new(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"next-access","refresh_token":"next-refresh"}""", Encoding.UTF8, "application/json") };
        await WebAsync();

        using var stream = await SendAsync("/live", await RefreshableAsync(expires: false), As.Stream);

        Assert.Contains("event: notes", await stream.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(["next-access"], Bearers("/ops/notes.list"));
    }

    [Fact]
    public async Task A_token_refreshed_with_no_expiry_said_keeps_none_of_the_expiry_of_the_token_it_replaced()
    {
        _provider = () => new(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"next-access","refresh_token":"next-refresh"}""", Encoding.UTF8, "application/json") };
        await WebAsync();
        var cookie = await RefreshableAsync();
        _time.Advance(TimeSpan.FromMinutes(16));

        using var stream = await SendAsync("/live", cookie, As.Stream);

        // Held to the recheck, not ended at once by the expired token's time.
        Assert.Contains("event: notes", await stream.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(["next-access"], Bearers("/ops/notes.list"));
        // Nor does a later authentication of a request take it back from the cookie as it came.
        var again = await (await SendAsync("/again", cookie, As.Page)).Content.ReadAsStringAsync(Ct);
        Assert.Equal("next-access expires unsaid", again);
    }

    [Fact]
    public async Task A_token_whose_expiry_no_one_said_pushes_nothing_rendered_past_the_sessions_end()
    {
        _provider = () => new(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"next-access","refresh_token":"next-refresh"}""", Encoding.UTF8, "application/json") };
        await WebAsync();
        var cookie = await RefreshableAsync(expires: false);
        _time.Advance(new LeveeSignInOptions().SessionLifetime - TimeSpan.FromSeconds(1));

        var body = await (await SendAsync("/live/two", cookie, As.Stream)).Content.ReadAsStringAsync(Ct);

        // The second render outlasts the session: the stream ends sending neither, as a token due a refresh does.
        Assert.Equal(2, Bearers("/ops/notes.list").Count());
        Assert.DoesNotContain("event: notes", body, StringComparison.Ordinal);
        Assert.DoesNotContain("event: slow", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stream_opened_on_an_ended_session_tells_its_page_to_sign_in_again()
    {
        await WebAsync();
        var cookie = await SessionAsync();
        _time.Advance(TimeSpan.FromMinutes(59));

        using var stream = await SendAsync("/live", cookie, As.Stream);

        Assert.Equal(HttpStatusCode.OK, stream.StatusCode);
        Assert.Equal("text/event-stream", stream.Content.Headers.ContentType!.MediaType);
        Assert.Equal("event: levee:sign-in\ndata: /sign-in\n\n", await stream.Content.ReadAsStringAsync(Ct));
        Assert.True(Clears(stream));
        Assert.Empty(_platform.Sent);
    }

    [Fact]
    public async Task A_recheck_whose_session_ended_tells_the_browser_to_sign_in_again_on_any_replica()
    {
        await WebAsync();
        var cookie = await SessionAsync();
        _time.Advance(TimeSpan.FromMinutes(59));

        // A token this replica never asked: the stream it's for is held by another.
        using var recheck = await SendAsync(AppSignIn.LiveRecheck + "?token=elsewhere", cookie, As.Page);
        using var signedIn = await SendAsync(AppSignIn.LiveRecheck + "?token=elsewhere", await SessionAsync(), As.Page);

        Assert.Equal(HttpStatusCode.Unauthorized, recheck.StatusCode);
        Assert.Equal("/sign-in", recheck.Headers.GetValues("Levee-Sign-In").Single());
        // Said to the runtime with no body, so an app's status pages leave it as it is.
        Assert.Equal(0, recheck.Content.Headers.ContentLength);
        Assert.True(Clears(recheck));
        Assert.Equal(HttpStatusCode.NoContent, signedIn.StatusCode);
    }
}

/// <summary>The root every page renders in; these tests read fragments alone.</summary>
public sealed class HeldApp : ComponentBase;

/// <summary>A fragment as a web writes one, sending through the client as the request's caller.</summary>
[Fragment("/{tenant}/notes/held")]
public sealed class HeldNotes : Fragment<IReadOnlyList<NoteView>>
{
    [Inject] public LeveeClient Platform { get; set; } = null!;

    [Parameter] public string Tenant { get; set; } = "";

    protected override Task<Result<IReadOnlyList<NoteView>>> LoadAsync(CancellationToken ct) => Platform.SendAsync(new ListNotes(Tenant), ct);

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.OpenElement(0, "ul");
        foreach (var note in Data)
        {
            builder.OpenElement(1, "li");
            builder.AddContent(2, note.Text);
            builder.CloseElement();
        }
        builder.CloseElement();
    }
}
