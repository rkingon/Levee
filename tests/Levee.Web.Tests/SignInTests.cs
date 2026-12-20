using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Levee.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.Net.Http.Headers;

namespace Levee.Web.Tests;

/// <summary>
/// A web's session as AddLeveeSignIn keeps it, against a provider faked at its token endpoint: when a token is refreshed, one
/// refresh shared, and a session that ends answered as signed out, never sent on as no one.
/// </summary>
public sealed partial class SignInTests : IAsyncDisposable
{
    [Fact]
    public void A_caller_is_named_by_a_signed_in_identity_never_one_that_isnt_ahead_of_it()
    {
        var unsigned = new ClaimsIdentity([new Claim(LeveeClaims.Caller, LeveeClaims.Of(Caller.Guest))]);
        var person = new ClaimsIdentity([new Claim(LeveeClaims.Caller, LeveeClaims.Of(Caller.Person))], "Cookies");

        Assert.Equal(Caller.Person, new ClaimsPrincipal([unsigned, person]).LeveeCaller());
        Assert.Null(new ClaimsPrincipal([unsigned]).LeveeCaller());
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-06T12:00:00Z", CultureInfo.InvariantCulture));
    private readonly List<string> _asked = [];

    /// <summary>What the provider was asked so far, copied under the lock its answers add under: a revocation goes on beside the request that began it.</summary>
    private string[] Asked
    {
        get
        {
            lock (_asked)
            {
                return [.. _asked];
            }
        }
    }
    private Func<string, Task<HttpResponseMessage>> _provider = _ => Task.FromResult(Tokens("next-access", "next-refresh", 900));
    private WebApplication? _web;
    private MemorySessions? _sessions;
    private string _pathBase = "";
    private int _ran;
    private readonly System.Collections.Concurrent.ConcurrentBag<string> _notes = [];

    public async ValueTask DisposeAsync()
    {
        if (_web is not null)
        {
            await _web.DisposeAsync();
        }
    }

    private static HttpResponseMessage Tokens(string access, string refresh, int seconds) => new(HttpStatusCode.OK)
    {
        Content = new StringContent($$"""{"access_token":"{{access}}","refresh_token":"{{refresh}}","expires_in":{{seconds}},"token_type":"Bearer"}""",
            Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Refused() => new(HttpStatusCode.BadRequest)
    {
        Content = new StringContent("""{"error":"invalid_grant","error_description":"The specified refresh token has already been redeemed."}""", Encoding.UTF8, "application/json"),
    };

    private sealed class Backchannel(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        // As over the wire: a request sent under a token already canceled never reaches the provider.
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            cancellationToken.IsCancellationRequested ? Task.FromCanceled<HttpResponseMessage>(cancellationToken) : answer(request, cancellationToken);
    }

    /// <summary>
    /// The provider, given the token its request was sent under, where a test's provider answers in its own time; unset, the
    /// answer is <see cref="_provider"/>'s, whose clock may jump past any deadline while it answers.
    /// </summary>
    private Func<string, CancellationToken, Task<HttpResponseMessage>>? _cancellableProvider;

    /// <summary>Held until it's set, the discovery document a web fetches the first time: a provider slow to answer it.</summary>
    private TaskCompletionSource? _discoveryHeld;

    private async Task<WebApplication> WebAsync(string environment = "Production", TimeSpan? recheck = null, bool discovery = false, string? signInPath = null,
        string? pathBase = null, string provider = "https://identity.test/", Action<OpenIdConnectOptions>? oidc = null, bool development = false,
        Action<IServiceCollection>? services = null, string application = "Levee.Web.Tests.SignIn", Action<WebApplication>? map = null, bool declares = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment, ApplicationName = application });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:Authority"] = discovery ? "http://identity.test/" : "https://identity.test/",
            ["Identity:ClientId"] = "web",
            ["Identity:ClientSecret"] = "web-secret",
        });
        builder.Services.AddSingleton<TimeProvider>(_time);
        builder.Services.AddSingleton<IWebSessionStore>(_sessions = new MemorySessions(_time));
        // The antiforgery cookie a guest start's key is tied to; not checked here, as a web's own UseAntiforgery would.
        builder.Services.AddAntiforgery();
        builder.Services.AddAntiforgery();
        services?.Invoke(builder.Services);
        builder.Services.AddAppSignIn(signInPath);
        builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration, o =>
        {
            o.Recheck = recheck ?? TimeSpan.FromMinutes(5);
            o.ProviderRevokesRotatedTokens = declares;
        });
        builder.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
        {
            o.Backchannel = new HttpClient(new Backchannel(AnswerAsync));
            if (!discovery)
            {
                o.Configuration = new OpenIdConnectConfiguration
                {
                    Issuer = "https://identity.test/",
                    AuthorizationEndpoint = provider + "connect/authorize",
                    TokenEndpoint = provider + "connect/token",
                    RevocationEndpoint = provider + "connect/revoke",
                    EndSessionEndpoint = provider + "connect/endsession",
                };
                o.Configuration.SigningKeys.Add(Signing);
                // Levee.Identity's own endpoints, as its discovery names them.
                o.Configuration.AdditionalData["levee_guest_merge_endpoint"] = provider + "connect/guest/merge";
                o.Configuration.AdditionalData["levee_guest_end_endpoint"] = provider + "connect/guest/end";
            }
            oidc?.Invoke(o);
        });
        if (development)
        {
            builder.Services.AddAuthentication().AddLeveeDevelopmentSignIn(new DevelopmentSignInField("sub", "Subject"));
        }
        builder.Services.AddAuthorization();
        var web = builder.Build();
        _pathBase = pathBase ?? "";
        if (pathBase is not null)
        {
            web.UsePathBase(pathBase);
            web.UseRouting();
        }
        web.UseAuthentication();
        web.UseAuthorization();
        web.MapLeveeSignIn();
        web.MapGet("/anyone", async (HttpContext http) =>
        {
            Interlocked.Increment(ref _ran);
            return Results.Text(http.User.Identity?.IsAuthenticated == true ? await http.GetTokenAsync("access_token") ?? "" : "no one");
        });
        web.MapPost("/anyone", () =>
        {
            Interlocked.Increment(ref _ran);
            return Results.Text("posted");
        });
        // An app's own start: a form whose post carries what the person agreed to on the way, kept in the challenge's state.
        web.MapGet("/log-in", () => Results.Text("the app's sign-in page"));
        web.MapGet("/account/checkout", () => Results.Challenge(new AuthenticationProperties { RedirectUri = "/paid" }, [OpenIdConnectDefaults.AuthenticationScheme]));
        // An app's own start asking the provider for a fresh sign-in, within a minute, and a scope of its own.
        web.MapGet("/account/fresh", () =>
        {
            var properties = new OpenIdConnectChallengeProperties
            {
                RedirectUri = "/fresh", Prompt = "login", MaxAge = TimeSpan.FromMinutes(1), Scope = ["openid", "reports"],
            };
            return Results.Challenge(properties, [OpenIdConnectDefaults.AuthenticationScheme]);
        });
        web.MapPost("/as-guest", () => LeveeSignIn.SignInAsGuest("/drafts"));
        web.MapMethods("/log-in", [HttpMethods.Post, HttpMethods.Head], () =>
        {
            var properties = new AuthenticationProperties { RedirectUri = "/welcome" };
            properties.Items["app.consents"] = "terms,privacy";
            return Results.Challenge(properties, [OpenIdConnectDefaults.AuthenticationScheme]);
        });
        web.MapGet("/unauthenticated", () => LeveeResults.Failure(Error.Unauthenticated("Sign in to see this.")));
        // A funnel's first write, and the token the same request forwards as the scaffold's ForwardCredentials reads it.
        web.MapPost("/start", async (HttpContext http, CancellationToken ct) =>
        {
            var started = await http.SignInAsGuestAsync(ct);
            if (!started.IsSuccess)
            {
                return LeveeResults.Failure(started.Error!);
            }
            var token = http.User.Identity?.IsAuthenticated == true ? await http.GetTokenAsync("access_token") : null;
            // The funnel's first write, as its caller.
            _notes.Add(http.User.FindFirstValue("sub") ?? "");
            return Results.Text($"{started.Value}:{token}");
        });
        // The app's own decision after its own check: this caller isn't one it signs in.
        web.MapPost("/leave", (string? returnUrl) => LeveeSignIn.SignOut(returnUrl));
        web.MapGet("/me", (HttpContext http) => Results.Text(http.User.FindFirstValue("sub") ?? "")).RequireAuthorization();
        web.MapGet("/caller", (HttpContext http) => Results.Text(http.User.LeveeCaller()?.ToString() ?? "none"));
        // A block, so it's the Delegate overload: an expression body would bind RequestDelegate and drop its result.
        web.MapGet("/expires", async (HttpContext http) =>
        {
            var expires = await http.GetTokenAsync("expires_at");
            return Results.Text(expires ?? "");
        });
        map?.Invoke(web);
        await web.StartAsync(Ct);
        return _web = web;
    }

    /// <summary>Whether the provider's discovery names its challenge endpoint: a 0.19 Host's does, a 0.18 Host's doesn't.</summary>
    private volatile bool _challengeDiscovered;

    private int _discoveries;

    private async Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri!.AbsolutePath.EndsWith("/.well-known/openid-configuration", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref _discoveries);
            if (_discoveryHeld is { } held)
            {
                await held.Task;
            }
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"issuer":"http://identity.test/","authorization_endpoint":"http://identity.test/connect/authorize","token_endpoint":"http://identity.test/connect/token","jwks_uri":"http://identity.test/.well-known/jwks","levee_guest_merge_endpoint":"http://identity.test/connect/guest/merge","levee_guest_end_endpoint":"http://identity.test/connect/guest/end"}""".Replace("}", _challengeDiscovered ? ""","levee_challenge_endpoint":"http://identity.test/connect/challenge"}""" : "}", StringComparison.Ordinal),
                    Encoding.UTF8, "application/json"),
            };
        }
        if (request.RequestUri.AbsolutePath.EndsWith("/jwks", StringComparison.Ordinal))
        {
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"keys":[]}""", Encoding.UTF8, "application/json") };
        }
        var form = await request.Content!.ReadAsStringAsync(Ct);
        lock (_asked)
        {
            _asked.Add(form);
        }
        return _cancellableProvider is { } cancellable ? await cancellable(form, ct) : await _provider(form);
    }

    /// <summary>The session the provider would have issued: an access token, a refresh token, its expiry, as of now.</summary>
    private async Task<string> SessionAsync(TimeSpan lifetime, string? refresh = "first-refresh", params (string, string)[] claims)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var now = _time.GetUtcNow();
        var properties = new AuthenticationProperties();
        LeveeSignIn.Begin(properties, now, scope.ServiceProvider.GetRequiredService<LeveeSignInOptions>());
        properties.StoreTokens([
            new AuthenticationToken { Name = "access_token", Value = "first-access" },
            .. refresh is null ? Array.Empty<AuthenticationToken>() : [new AuthenticationToken { Name = "refresh_token", Value = refresh }],
            new AuthenticationToken { Name = "expires_at", Value = now.Add(lifetime).ToString("o", CultureInfo.InvariantCulture) },
        ]);
        var identity = new ClaimsIdentity([new Claim("sub", "ada"), .. claims.Select(c => new Claim(c.Item1, c.Item2))], "test", "sub", null);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), properties);
        return string.Join("; ", SetCookieHeaderValue.ParseList([.. http.Response.Headers.SetCookie.OfType<string>()]).Select(c => $"{c.Name}={c.Value}"));
    }

    /// <summary>
    /// A request with <paramref name="cookie"/>; a guest start (<c>POST /start</c>) carries its form's key, <paramref name="guestKey"/>,
    /// else a fresh one as a newly rendered form's, or none at all with <c>""</c>, and the browser's antiforgery cookie
    /// (<paramref name="browser"/>, none with null).
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(string path, string? cookie, bool htmx = false, HttpMethod? method = null, string? guestKey = null,
        string? browser = "the-browsers")
    {
        using var client = _web!.GetTestClient();
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, "https://web.test" + path);
        var (header, requestToken) = Browsed(cookie, browser);
        if (header is not null)
        {
            request.Headers.Add("Cookie", header);
        }
        if (requestToken is not null && path.StartsWith("/start", StringComparison.Ordinal))
        {
            request.Headers.Add("RequestVerificationToken", requestToken);
        }
        if (path.StartsWith("/start", StringComparison.Ordinal) && (guestKey ?? Guid.CreateVersion7(_time.GetUtcNow()).ToString()) is { Length: > 0 } key)
        {
            request.Headers.Add("Idempotency-Key", key);
        }
        if (htmx)
        {
            request.Headers.Add("HX-Request", "true");
        }
        return await client.SendAsync(request, Ct);
    }

    private readonly Dictionary<string, (string Cookie, string Request)> _browsers = [];

    /// <summary>
    /// A request's cookies as a browser sends them: its antiforgery cookie, as the page that rendered its form set it, unless the
    /// request names its own (<c>{name}=label</c>): each browser a test names holds a real one, and its form posts that cookie's token.
    /// </summary>
    private (string? Header, string? RequestToken) Browsed(string? cookie, string? browser = "the-browsers")
    {
        var antiforgery = _web!.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Antiforgery.AntiforgeryOptions>>().Value.Cookie.Name!;
        var pattern = System.Text.RegularExpressions.Regex.Escape(antiforgery) + "=([^;]+)";
        var named = cookie is not null && System.Text.RegularExpressions.Regex.Match(cookie, pattern) is { Success: true } match ? match.Groups[1].Value : browser;
        if (named is null)
        {
            return (cookie, null);
        }
        var (cookieToken, requestToken) = BrowserTokens(named);
        var others = cookie is null ? null : System.Text.RegularExpressions.Regex.Replace(cookie, pattern + "(; )?", "").TrimEnd(' ', ';');
        return (others is { Length: > 0 } ? $"{others}; {antiforgery}={cookieToken}" : $"{antiforgery}={cookieToken}", requestToken);
    }

    /// <summary>The antiforgery cookie a browser a test names holds, and the token its anonymous forms post with it.</summary>
    private (string Cookie, string Request) BrowserTokens(string browser)
    {
        if (!_browsers.TryGetValue(browser, out var tokens))
        {
            var http = new DefaultHttpContext { RequestServices = _web!.Services };
            var issued = _web.Services.GetRequiredService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>().GetAndStoreTokens(http);
            _browsers[browser] = tokens = (issued.CookieToken!, issued.RequestToken!);
        }
        return tokens;
    }

    /// <summary>Lets a refused refresh's second ask, a moment later on the web's clock, go ahead.</summary>
    private async Task<T> WhileTimePassesAsync<T>(Task<T> sent)
    {
        while (!sent.IsCompleted)
        {
            _time.Advance(TimeSpan.FromMilliseconds(50));
            await Task.Delay(5, Ct);
        }
        return await sent;
    }

    [Theory]
    [InlineData(15 * 60, 60)]
    [InlineData(60, 15)]
    [InlineData(4 * 60, 60)]
    [InlineData(0, 60)]
    public void Near_its_expiry_is_the_last_quarter_of_a_tokens_life_at_most_its_last_minute(int lifetime, int margin) =>
        Assert.Equal(TimeSpan.FromSeconds(margin), LeveeSignIn.NearExpiry(TimeSpan.FromSeconds(lifetime)));

    [Fact]
    public async Task A_one_minute_token_is_refreshed_near_its_expiry_not_on_every_request()
    {
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(1));

        _time.Advance(TimeSpan.FromSeconds(10));
        var early = await (await SendAsync("/anyone", cookie)).Content.ReadAsStringAsync(Ct);
        _time.Advance(TimeSpan.FromSeconds(40));
        var late = await (await SendAsync("/anyone", cookie)).Content.ReadAsStringAsync(Ct);

        Assert.Equal(("first-access", "next-access"), (early, late));
        Assert.Single(Asked);
    }

    [Fact]
    public async Task Requests_at_once_share_one_refresh()
    {
        var gate = new TaskCompletionSource();
        _provider = async _ =>
        {
            await gate.Task;
            return Tokens("next-access", "next-refresh", 900);
        };
        await WebAsync(recheck: TimeSpan.Zero);
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        // Each read of the session held until five have read it, so the requests ask to refresh one generation at once.
        var (arrived, read) = (0, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        _sessions!.AfterRead = _ =>
        {
            var at = Interlocked.Increment(ref arrived);
            if (at == 5)
            {
                read.SetResult();
            }
            return at <= 5 ? read.Task : Task.CompletedTask;
        };

        var sent = Enumerable.Range(0, 5).Select(_ => SendAsync("/anyone", cookie, htmx: true)).ToArray();
        await read.Task.WaitAsync(Ct);
        gate.SetResult();
        var answers = await Task.WhenAll(sent);

        Assert.All(await Task.WhenAll(answers.Select(a => a.Content.ReadAsStringAsync(Ct))), t => Assert.Equal("next-access", t));
        // Its refresh token presented once. A request that read the session only after the refresh published it has the next
        // generation, which a Recheck of zero rightly refreshes in turn.
        Assert.Single(Asked, a => a.Contains("refresh_token=first-refresh", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_refused_refresh_ends_the_session_and_nothing_runs_as_no_one_even_sent_with_it_since()
    {
        _provider = _ => Task.FromResult(Refused());
        await WebAsync(recheck: TimeSpan.Zero);
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using var fragment = await WhileTimePassesAsync(SendAsync("/anyone", cookie, htmx: true));
        using var page = await SendAsync("/anyone?tab=2", cookie);
        using var posted = await SendAsync("/anyone", cookie, method: HttpMethod.Post);

        Assert.Equal(0, _ran);
        Assert.Equal(HttpStatusCode.Unauthorized, fragment.StatusCode);
        Assert.Equal("/sign-in?returnUrl=%2F", fragment.Headers.GetValues("HX-Redirect").Single());
        Assert.Equal(LeveeErrors.Unauthenticated, JsonDocument.Parse(await fragment.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.StartsWith("https://identity.test/connect/authorize", page.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, posted.StatusCode);
        // Asked once: no refresh token is presented twice to a provider that may not answer it alike.
        Assert.Single(Asked);
    }

    [Fact]
    public async Task An_apps_own_endpoint_at_the_sign_out_path_on_a_method_levee_doesnt_map_there_never_runs_as_no_one()
    {
        _provider = _ => Task.FromResult(Refused());
        await WebAsync(recheck: TimeSpan.Zero, map: web => web.MapPut("/sign-out", () =>
        {
            Interlocked.Increment(ref _ran);
            return Results.Ok();
        }));
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using var ended = await WhileTimePassesAsync(SendAsync("/anyone", cookie, htmx: true));
        using var put = await SendAsync("/sign-out", cookie, method: HttpMethod.Put);

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), (ended.StatusCode, put.StatusCode));
        Assert.Equal(0, _ran);
    }

    [Fact]
    public async Task A_refresh_answered_after_the_session_ended_ends_it()
    {
        _provider = _ =>
        {
            _time.Advance(TimeSpan.FromDays(15));
            return Task.FromResult(Tokens("next-access", "next-refresh", 900));
        };
        await WebAsync(recheck: TimeSpan.Zero);
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using var answer = await SendAsync("/anyone", cookie, htmx: true);

        Assert.Equal((HttpStatusCode.Unauthorized, 0), (answer.StatusCode, _ran));
    }

    [Fact]
    public async Task A_token_answered_later_than_its_life_is_never_forwarded_and_its_refresh_token_is_kept_for_the_next_request()
    {
        // Issued for thirty seconds, delivered thirty-five seconds after it was asked for, within its claim; the next refresh
        // answered in time.
        _provider = form =>
        {
            if (form.Contains("refresh_token=first-refresh", StringComparison.Ordinal))
            {
                _time.Advance(TimeSpan.FromSeconds(35));
                return Task.FromResult(Tokens("late-access", "next-refresh", 30));
            }
            return Task.FromResult(form.Contains("refresh_token=next-refresh", StringComparison.Ordinal) ? Tokens("next-access", "last-refresh", 900) : Refused());
        };
        await WebAsync(recheck: TimeSpan.Zero);
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using var answer = await SendAsync("/anyone", cookie, htmx: true);
        var ran = _ran;
        // The browser's cookie as it was: the successor is the store's.
        Assert.False(answer.Headers.Contains("Set-Cookie"));
        using var next = await SendAsync("/anyone", cookie);

        Assert.Equal((HttpStatusCode.ServiceUnavailable, 0), (answer.StatusCode, ran));
        Assert.Equal(LeveeErrors.SessionUnavailable, JsonDocument.Parse(await answer.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("code").GetString());
        Assert.Equal("next-access", await next.Content.ReadAsStringAsync(Ct));
        Assert.Contains("refresh_token=next-refresh", Asked[^1], StringComparison.Ordinal);
    }

    /// <summary>The session's cookie as a response wrote it, as the browser would send it next.</summary>
    private static string Kept(HttpResponseMessage response) =>
        string.Join("; ", SetCookieHeaderValue.ParseList([.. response.Headers.GetValues("Set-Cookie")])
            .Where(c => c.Name.Value!.StartsWith(".Levee.Session.", StringComparison.Ordinal) && c.Value.Length > 0).Select(c => $"{c.Name}={c.Value}"));

    // The web's own credentials refused (a secret rolled on one replica first) is a refresh the web couldn't make, as the
    // provider asking to be asked again is: neither decided anything of the session.
    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "temporarily_unavailable")]
    [InlineData(HttpStatusCode.Unauthorized, "invalid_client")]
    public async Task A_provider_that_cant_be_asked_holds_the_session_while_its_token_does_and_past_it_refuses_the_request_and_keeps_the_session(
        HttpStatusCode status, string error)
    {
        var down = true;
        _provider = _ => Task.FromResult(down
            ? new HttpResponseMessage(status)
            {
                Content = new StringContent($$"""{"error":"{{error}}"}""", Encoding.UTF8, "application/json"),
            }
            : Tokens("next-access", "next-refresh", 900));
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(1));
        _time.Advance(TimeSpan.FromSeconds(50));

        using var held = await SendAsync("/anyone", cookie, htmx: true);
        _time.Advance(TimeSpan.FromSeconds(15));
        using var fragment = await SendAsync("/anyone", cookie, htmx: true);
        using var page = await SendAsync("/anyone?tab=2", cookie);
        using var recheck = await SendAsync(AppSignIn.LiveRecheck + "?token=elsewhere", cookie);
        using var client = _web!.GetTestClient();
        using var opening = new HttpRequestMessage(HttpMethod.Get, "https://web.test/anyone") { Headers = { { "Cookie", cookie }, { "Accept", "text/event-stream" } } };
        using var stream = await client.SendAsync(opening, Ct);
        // The web's sign-in goes on as no one, the cookie kept, so a sign-in carrying a guest's merge can start from it.
        using var signIn = await SendAsync(AppSignIn.SignIn, cookie);
        using var postedThere = await SendAsync(AppSignIn.SignIn, cookie, method: HttpMethod.Post);
        down = false;
        using var back = await SendAsync("/anyone", cookie, htmx: true);

        Assert.Equal("first-access", await held.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, fragment.StatusCode);
        Assert.False(fragment.Headers.Contains("HX-Redirect"));
        Assert.Equal(LeveeErrors.SessionUnavailable, JsonDocument.Parse(await fragment.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, page.StatusCode);
        Assert.Contains("href=\"/anyone?tab=2\">Try again</a>", await page.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, recheck.StatusCode);
        Assert.Equal(0, recheck.Content.Headers.ContentLength);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, ""), (stream.StatusCode, await stream.Content.ReadAsStringAsync(Ct)));
        Assert.False(recheck.Headers.Contains(LeveeSignIn.SignInHeader));
        // The cookie is the session's still: nothing cleared it, and the same cookie refreshes once the provider answers.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, postedThere.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
        Assert.StartsWith("https://identity.test/connect/authorize", signIn.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.All(new[] { fragment, page, recheck, stream, postedThere }, r => Assert.False(r.Headers.Contains("Set-Cookie")));
        Assert.DoesNotContain(signIn.Headers.TryGetValues("Set-Cookie", out var set) ? set : [], c => c.StartsWith(cookie.Split('=')[0] + "=;", StringComparison.Ordinal));
        Assert.Equal("next-access", await back.Content.ReadAsStringAsync(Ct));
        Assert.Equal(2, _ran);
    }

    [Fact]
    public async Task A_provider_that_cant_be_asked_past_the_sessions_own_end_ends_it()
    {
        _provider = _ =>
        {
            _time.Advance(TimeSpan.FromDays(15));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        };
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(1));
        _time.Advance(TimeSpan.FromSeconds(50));

        using var answer = await SendAsync("/anyone", cookie, htmx: true);

        Assert.Equal((HttpStatusCode.Unauthorized, 0), (answer.StatusCode, _ran));
    }

    [Fact]
    public async Task A_refresh_is_published_with_its_own_expiry_and_the_next_request_carries_it_with_the_same_cookie()
    {
        var asks = 0;
        _provider = _ => Task.FromResult(Tokens($"access-{Interlocked.Increment(ref asks)}", $"refresh-{asks}", 600));
        await WebAsync(recheck: TimeSpan.FromMinutes(1));
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromSeconds(61));
        var answeredAt = _time.GetUtcNow();

        using var refreshing = await SendAsync("/anyone", cookie);
        var first = await refreshing.Content.ReadAsStringAsync(Ct);
        _time.Advance(TimeSpan.FromSeconds(5));
        var expires = await (await SendAsync("/expires", cookie)).Content.ReadAsStringAsync(Ct);
        _time.Advance(TimeSpan.FromSeconds(60));
        var later = await (await SendAsync("/anyone", cookie)).Content.ReadAsStringAsync(Ct);

        Assert.Equal("access-1", first);
        Assert.False(refreshing.Headers.Contains("Set-Cookie"));
        // Five seconds on, the published refresh's expiry, as of when it was asked for.
        Assert.Equal(answeredAt.AddSeconds(600), DateTimeOffset.Parse(expires, CultureInfo.InvariantCulture));
        Assert.Equal("access-2", later);
        Assert.Contains("refresh_token=refresh-1", Asked[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_cookie_that_no_longer_holds_is_answered_as_signed_out_and_no_cookie_is_no_one()
    {
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        // Past the session's end, its record not yet swept.
        _time.Advance(TimeSpan.FromDays(14) + TimeSpan.FromHours(1));

        using var fragment = await SendAsync("/anyone", cookie, htmx: true);
        using var posted = await SendAsync("/anyone", cookie, method: HttpMethod.Post);
        Assert.Equal(0, _ran);
        using var anyone = await SendAsync("/anyone", cookie: null, htmx: true);

        Assert.Equal(HttpStatusCode.Unauthorized, fragment.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, posted.StatusCode);
        Assert.Equal("no one", await anyone.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Development_signs_in_against_an_http_provider_and_production_refuses_one()
    {
        await WebAsync("Development", discovery: true);
        using var challenged = await SendAsync("/me", cookie: null);
        await _web!.DisposeAsync();
        _web = null;
        await WebAsync("Production", discovery: true);

        Assert.Equal(HttpStatusCode.Redirect, challenged.StatusCode);
        Assert.StartsWith("http://identity.test/connect/authorize", challenged.Headers.Location!.ToString(), StringComparison.Ordinal);
        var refused = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => SendAsync("/me", cookie: null));
        Assert.Contains("HTTPS", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_web_reads_its_callers_kind_from_its_cookie_a_person_staff_or_a_guest_and_nothing_else()
    {
        await WebAsync();

        string[] kinds = [.. await Task.WhenAll(new (string, string)[][] { [("levee_caller", "person")], [("levee_caller", "guest")], [("levee_caller", "staff")], [("levee_caller", "client")], [] }
            .Select(async claims => await (await SendAsync("/caller", await SessionAsync(TimeSpan.FromMinutes(15), "r", claims))).Content.ReadAsStringAsync(Ct)))];

        Assert.Equal(["Person", "Guest", "Staff", "none", "none"], kinds);
        Assert.Equal("none", await (await SendAsync("/caller", cookie: null)).Content.ReadAsStringAsync(Ct));
    }

    [Theory]
    [InlineData("/", true)]
    [InlineData("/notes?tab=2", true)]
    [InlineData("//evil.test", false)]
    [InlineData("/\\evil.test", false)]
    [InlineData("https://evil.test/", false)]
    [InlineData("/notes\r\nLocation: https://evil.test/", false)]
    [InlineData("notes", false)]
    public void A_return_url_is_a_path_of_the_webs_own(string url, bool local) => Assert.Equal(local, LeveeSignIn.IsLocal(url));

    /// <summary>Where the OpenID Connect challenge <paramref name="challenge"/> sends the browser once it's signed in, read from its state.</summary>
    private string? ComesBackTo(HttpResponseMessage challenge)
    {
        var state = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(challenge.Headers.Location!.Query)["state"].ToString();
        var oidc = _web!.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);
        return oidc.StateDataFormat.Unprotect(state)?.RedirectUri;
    }

    public static TheoryData<string> Elsewhere { get; } = new("/\t/evil.test", "~/notes", "//evil.test", "/\\evil.test", "https://evil.test/", "notes");

    [Theory]
    [MemberData(nameof(Elsewhere))]
    public async Task A_return_address_that_isnt_the_webs_own_is_its_root_on_every_path_that_takes_one_never_refused(string returnUrl)
    {
        _provider = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var person = await LeveeWebSession.CookieAsync(_web!.Services, "the-callers-token", ("sub", "ada"), ("levee_caller", "person"));
        var asked = Uri.EscapeDataString(returnUrl);

        using var signIn = await SendAsync($"{AppSignIn.SignIn}?returnUrl={asked}", cookie: null);
        using var signedIn = await SendAsync($"{AppSignIn.SignIn}?returnUrl={asked}", person);
        using var guest = await SendAsync($"{AppSignIn.Guest}?returnUrl={asked}", cookie: null);
        using var guestSignedIn = await SendAsync($"{AppSignIn.Guest}?returnUrl={asked}", person);
        using var signOut = await SendAsync($"/leave?returnUrl={asked}", cookie: null, method: HttpMethod.Post);

        Assert.Equal("/", ComesBackTo(signIn));
        Assert.Equal("/", signedIn.Headers.Location!.ToString());
        Assert.Equal("/", ComesBackTo(guest));
        Assert.Equal("/", guestSignedIn.Headers.Location!.ToString());
        Assert.Equal("/", signOut.Headers.Location!.ToString());
        Assert.All(new[] { signIn, signedIn, guest, guestSignedIn, signOut }, r => Assert.Equal(HttpStatusCode.Redirect, r.StatusCode));
    }

    [Fact]
    public async Task A_guest_link_starts_a_guest_for_no_one_and_leaves_someone_signed_in_who_they_are()
    {
        await WebAsync();
        var cookie = await LeveeWebSession.CookieAsync(_web!.Services, "the-callers-token", ("sub", "ada"), ("levee_caller", "person"));

        using var stranger = await SendAsync(AppSignIn.Guest + "?returnUrl=%2Fnotes%3Ftab%3D2", cookie: null);
        using var signedIn = await SendAsync(AppSignIn.Guest + "?returnUrl=%2Fnotes", cookie);
        using var elsewhere = await SendAsync(AppSignIn.Guest + "?returnUrl=%2F%5Cevil.test", cookie: null);

        Assert.Equal(HttpStatusCode.Redirect, stranger.StatusCode);
        Assert.Contains("levee_guest=1", stranger.Headers.Location!.Query, StringComparison.Ordinal);
        Assert.Equal(("/notes", HttpStatusCode.Redirect), (signedIn.Headers.Location!.ToString(), signedIn.StatusCode));
        Assert.Equal("/", ComesBackTo(elsewhere));
    }

    [Fact]
    public async Task A_retired_address_of_levees_own_answers_nothing()
    {
        await WebAsync();
        var guest = await LeveeWebSession.CookieAsync(_web!.Services, "the-guests-token", ("sub", "g1"), ("levee_caller", "guest"));

        using var takeBack = await SendAsync("/_levee/guest?returnUrl=%2Fdrafts&resume=1", guest);
        using var signOut = await SendAsync("/_levee/sign-out", guest);

        Assert.Equal(HttpStatusCode.NotFound, takeBack.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, signOut.StatusCode);
    }

    [Fact]
    public async Task A_tests_session_is_the_webs_own_cookie_forwarding_its_token_however_large()
    {
        await WebAsync();
        var large = new string('x', 6000);

        var cookie = await LeveeWebSession.CookieAsync(_web!.Services, "the-callers-token", ("sub", "ada"), ("note", large));
        using var answer = await SendAsync("/anyone", cookie);

        Assert.Contains("C2=", cookie, StringComparison.Ordinal);
        Assert.Equal("the-callers-token", await answer.Content.ReadAsStringAsync(Ct));
        Assert.Empty(Asked);
        await Assert.ThrowsAsync<ArgumentException>(() => LeveeWebSession.CookieAsync(_web.Services, "t", ("levee_caller", "person")));
    }

    /// <summary>A sign-in started from <paramref name="path"/>: the provider's state, and the cookies the challenge set for its callback.</summary>
    private async Task<(string State, string Cookies)> ChallengedAsync(string path, string? referer = null, HttpMethod? method = null, string? cookie = null,
        string? host = null, string? browser = "the-browsers")
    {
        cookie = Browsed(cookie, browser).Header;
        using var client = _web!.GetTestClient();
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, "https://web.test" + path);
        if (host is not null)
        {
            // The browser's own Host, the default port named: TestServer would infer it without.
            request.Headers.Host = host;
        }
        if (referer is not null)
        {
            request.Headers.Referrer = new Uri(referer);
        }
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }
        using var challenged = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Redirect, challenged.StatusCode);
        var state = System.Web.HttpUtility.ParseQueryString(challenged.Headers.Location!.Query)["state"]!;
        var cookies = SetCookieHeaderValue.ParseList([.. challenged.Headers.GetValues("Set-Cookie")]).Select(c => $"{c.Name}={c.Value}");
        return (state, string.Join("; ", cookies));
    }

    /// <summary>The provider's answer as the browser brings it back: a redirect's query (response_mode=query).</summary>
    private Task<HttpResponseMessage> CallbackAsync(string? cookies, params (string Key, string Value)[] answer) =>
        CallbackAsync(cookies, posted: false, answer);

    private async Task<HttpResponseMessage> CallbackAsync(string? cookies, bool posted, params (string Key, string Value)[] answer)
    {
        using var client = _web!.GetTestClient();
        var fields = answer.Select(f => KeyValuePair.Create(f.Key, (string?)f.Value));
        using var request = posted
            ? new HttpRequestMessage(HttpMethod.Post, $"https://web.test{_pathBase}/signin-oidc") { Content = new FormUrlEncodedContent(fields!) }
            : new HttpRequestMessage(HttpMethod.Get, $"https://web.test{_pathBase}/signin-oidc" + QueryString.Create(fields));
        if (cookies is not null)
        {
            request.Headers.Add("Cookie", cookies);
        }
        return await client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task A_sign_in_the_provider_refuses_or_cant_finish_is_a_page_to_start_again_from_not_a_500()
    {
        await WebAsync();
        var refusedAt = await ChallengedAsync("/me?tab=2");
        var outageAt = await ChallengedAsync("/me");
        var failingAt = await ChallengedAsync("/me");
        var proxiedAt = await ChallengedAsync("/me");
        var guestAt = await ChallengedAsync(AppSignIn.Guest + "?returnUrl=%2Fdrafts");
        _provider = form => form.Contains("code=down", StringComparison.Ordinal)
            ? throw new HttpRequestException("The provider can't be reached.")
            : Task.FromResult(form.Contains("code=proxied", StringComparison.Ordinal)
                // A proxy's own page in front of the provider: nothing OAuth can read.
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("<html>Service Unavailable</html>", Encoding.UTF8, "text/html") }
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Content = new StringContent("""{"error":"temporarily_unavailable"}""", Encoding.UTF8, "application/json"),
                });

        using var refused = await CallbackAsync(refusedAt.Cookies, ("error", "access_denied"), ("state", refusedAt.State));
        using var stateless = await CallbackAsync(cookies: null, ("error", "access_denied"));
        // A provider that still posts its answer (form_post) is read the same.
        using var posted = await CallbackAsync(refusedAt.Cookies, posted: true, ("error", "access_denied"), ("state", refusedAt.State));
        using var unreachable = await CallbackAsync(outageAt.Cookies, ("code", "down"), ("state", outageAt.State));
        using var failing = await CallbackAsync(failingAt.Cookies, ("code", "fails"), ("state", failingAt.State));
        using var proxied = await CallbackAsync(proxiedAt.Cookies, ("code", "proxied"), ("state", proxiedAt.State));
        using var guest = await CallbackAsync(guestAt.Cookies, ("error", "access_denied"), ("state", guestAt.State));

        // The provider's refusal, and a callback that brought no state back, are the callback's; the provider failing is the provider's.
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, stateless.StatusCode);
        Assert.Contains("href=\"/me?tab=2\"", await posted.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadGateway, unreachable.StatusCode);
        Assert.Equal(HttpStatusCode.BadGateway, failing.StatusCode);
        Assert.Equal(HttpStatusCode.BadGateway, proxied.StatusCode);
        var page = await refused.Content.ReadAsStringAsync(Ct);
        Assert.Equal("text/html", refused.Content.Headers.ContentType!.MediaType);
        // A page that asked for a sign-in is asked for again.
        Assert.Contains("href=\"/me?tab=2\"", page, StringComparison.Ordinal);
        Assert.Contains("Trace id: <code>", page, StringComparison.Ordinal);
        Assert.Contains("href=\"/sign-in?returnUrl=%2F\"", await stateless.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        // A guest's start is started again as one.
        Assert.Contains("href=\"/guest?returnUrl=%2Fdrafts\"", await guest.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_own_sign_in_that_doesnt_finish_is_started_again_from_the_page_its_form_was_on()
    {
        await WebAsync();
        var form = "https://web.test/log-in?draft=7";
        var formAt = await ChallengedAsync("/log-in", form, HttpMethod.Post);
        var portAt = await ChallengedAsync("/log-in", form, HttpMethod.Post, host: "web.test:443");
        var headAt = await ChallengedAsync("/log-in", form, HttpMethod.Head);
        var otherPortAt = await ChallengedAsync("/log-in", "https://web.test:8443/log-in?draft=7", HttpMethod.Post);
        var elsewhereAt = await ChallengedAsync("/log-in", "https://elsewhere.test/log-in?draft=7", HttpMethod.Post);
        var unsaidAt = await ChallengedAsync("/log-in", method: HttpMethod.Post);
        var headUnsaidAt = await ChallengedAsync("/log-in", method: HttpMethod.Head);
        var ownAt = await ChallengedAsync(AppSignIn.SignIn + "?returnUrl=%2Fdrafts");
        var guestAt = await ChallengedAsync("/as-guest", form, HttpMethod.Post);

        async Task<string> RefusedAsync((string State, string Cookies) at)
        {
            using var refused = await CallbackAsync(at.Cookies, ("error", "access_denied"), ("state", at.State));
            return await refused.Content.ReadAsStringAsync(Ct);
        }

        // Back to the app's page, so the person passes through what it asks there (a consent, a draft) again: its form's page,
        // the port the browser named or not, a HEAD's too, since only a GET is what a link makes again.
        foreach (var at in new[] { formAt, portAt, headAt })
        {
            Assert.Contains("href=\"/log-in?draft=7\"", await RefusedAsync(at), StringComparison.Ordinal);
        }
        using var again = await SendAsync("/log-in?draft=7", cookie: null);
        Assert.Equal("the app's sign-in page", await again.Content.ReadAsStringAsync(Ct));
        // Another origin's page, or none said: a sign-in to where the app's start was going.
        foreach (var at in new[] { otherPortAt, elsewhereAt, unsaidAt, headUnsaidAt })
        {
            Assert.Contains("href=\"/sign-in?returnUrl=%2Fwelcome\"", await RefusedAsync(at), StringComparison.Ordinal);
        }
        // Levee's own start is made again as it was, and a guest's from an app's route as a guest's.
        Assert.Contains("href=\"/sign-in?returnUrl=%2Fdrafts\"", await RefusedAsync(ownAt), StringComparison.Ordinal);
        Assert.Contains("href=\"/guest?returnUrl=%2Fdrafts\"", await RefusedAsync(guestAt), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sign_in_a_sessions_end_started_and_that_doesnt_finish_is_started_again_as_a_sign_in_not_its_page()
    {
        _provider = _ => Task.FromResult(Refused());
        await WebAsync(recheck: TimeSpan.Zero);
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        var endedAt = await WhileTimePassesAsync(ChallengedAsync("/anyone?tab=2", cookie: cookie));
        using var refused = await CallbackAsync(endedAt.Cookies, ("error", "access_denied"), ("state", endedAt.State));

        // Its page would answer the person as no one, the session's cookie already cleared.
        Assert.Contains("href=\"/sign-in?returnUrl=%2Fanyone%3Ftab%3D2\"", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_provider_is_asked_to_answer_with_a_redirect_never_a_page_that_posts_itself()
    {
        await WebAsync();

        using var challenged = await SendAsync("/me", cookie: null);

        // The code flow's own default, a redirect's query: asked for by asking for no other, form_post least of all.
        Assert.Null(System.Web.HttpUtility.ParseQueryString(challenged.Headers.Location!.Query)["response_mode"]);
    }

    [Fact]
    public async Task The_apps_sign_in_path_is_where_levee_sends_a_browser_under_its_path_base()
    {
        _provider = _ => Task.FromResult(Refused());
        await WebAsync(recheck: TimeSpan.Zero, signInPath: "/login", pathBase: "/app");
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        var startedAt = await ChallengedAsync("/app/login?returnUrl=%2Fapp%2Fdrafts");

        using var fragment = await WhileTimePassesAsync(SendAsync("/app/anyone", cookie, htmx: true));
        using var recheck = await SendAsync("/app" + AppSignIn.LiveRecheck, cookie);
        using var levees = await SendAsync("/app/_levee/sign-in", cookie: null);
        using var failed = await CallbackAsync(startedAt.Cookies, ("error", "access_denied"), ("state", startedAt.State));
        using var stateless = await CallbackAsync(cookies: null, ("error", "access_denied"));
        using var unauthenticated = await SendAsync("/app/unauthenticated", cookie: null, htmx: true);

        Assert.Equal("/app/login?returnUrl=%2Fapp%2F", fragment.Headers.GetValues("HX-Redirect").Single());
        Assert.Equal("/app/login", recheck.Headers.GetValues("Levee-Sign-In").Single());
        Assert.Equal(HttpStatusCode.NotFound, levees.StatusCode);
        // Levee's own start is made again as it was; one that can't be told is a sign-in at the app's path.
        Assert.Contains("href=\"/app/login?returnUrl=%2Fapp%2Fdrafts\"", await failed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Contains("href=\"/app/login?returnUrl=%2Fapp%2F\"", await stateless.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal("/app/login?returnUrl=%2Fapp%2F", unauthenticated.Headers.GetValues("HX-Redirect").Single());
    }

    [Theory]
    [InlineData("")]
    [InlineData("login")]
    [InlineData("//evil.test")]
    [InlineData("/login?next=1")]
    [InlineData("/login/")]
    [InlineData("/")]
    [InlineData("/account/{id}")]
    [InlineData("/account/../login")]
    [InlineData("/account//login")]
    [InlineData("/log%69n")]
    [InlineData("/login#top")]
    public async Task A_sign_in_path_that_isnt_a_path_of_the_webs_own_is_refused_as_the_web_composes(string path)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAsync(signInPath: path));

        Assert.StartsWith($"LeveeWebPaths.SignIn is '{path}', which isn't a literal path of the web's own: ", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: name a path of the app's where the web composes, builder.Services.AddLeveeWeb(o => o.Paths.SignIn = \"/<your-path>\").",
            refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_own_start_beneath_its_sign_in_path_is_started_again_as_its_own()
    {
        await WebAsync(signInPath: "/account", pathBase: "/app");
        var at = await ChallengedAsync("/app/account/checkout?cart=3");

        using var refused = await CallbackAsync(at.Cookies, ("error", "access_denied"), ("state", at.State));

        Assert.Contains("href=\"/app/account/checkout?cart=3\"", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }
}
