using System.Net;
using System.Text.Json;
using Levee.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace Levee.IntegrationTests;

/// <summary>
/// A web's session over the Host's provider, as Levee.Web keeps it: its tokens refreshed as it goes on, one refresh however
/// many requests and replicas ask at once, revoked as it signs out, and a guest's started by a link.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>
    /// A web, at https://web.test, signing in against the Host at https://localhost through its test server; webs given the
    /// same <paramref name="keys"/> are replicas of one, reading each other's cookies and sharing nothing else.
    /// </summary>
    private static async Task<(WebApplication Web, Counter Ran)> WebAsync(WebApplication host, TimeSpan recheck, DirectoryInfo? keys = null, string client = "web",
        Func<HttpMessageHandler, HttpMessageHandler>? backchannel = null, Action<IServiceCollection>? services = null, Action<WebApplication>? map = null,
        string authority = "https://localhost/", Action<WebApplication>? front = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production", ApplicationName = "Levee.IntegrationTests.Web" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:Authority"] = authority,
            ["Identity:ClientId"] = client,
            ["Identity:ClientSecret"] = client + "-secret",
        });
        if (keys is not null)
        {
            builder.Services.AddDataProtection().PersistKeysToFileSystem(keys);
        }
        builder.Services.AddAntiforgery();
        builder.Services.AddAppSignIn();
        builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration, o => o.Recheck = recheck);
        builder.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
            o.BackchannelHttpHandler = (backchannel ?? (h => h))(host.GetTestServer().CreateHandler()));
        services?.Invoke(builder.Services);
        builder.Services.AddAuthorization();
        var ran = new Counter();
        var web = builder.Build();
        front?.Invoke(web);
        // The visitor's address as a proxy in front of the web names it.
        var forwarded = new Microsoft.AspNetCore.Builder.ForwardedHeadersOptions { ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor };
        forwarded.KnownIPNetworks.Clear();
        forwarded.KnownProxies.Clear();
        web.UseForwardedHeaders(forwarded);
        web.UseAuthentication();
        web.UseAuthorization();
        web.MapLeveeSignIn();
        web.MapGet("/me", async (HttpContext http, CancellationToken ct) => Results.Text(await http.GetTokenAsync("access_token") ?? "")).RequireAuthorization();
        // What anyone may see: a session that ended here never reaches it as no one.
        web.MapGet("/anyone", async (HttpContext http) =>
        {
            ran.Add();
            return Results.Text(http.User.Identity?.IsAuthenticated == true ? await http.GetTokenAsync("access_token") ?? "" : "no one");
        });
        web.MapGet("/caller", (HttpContext http) => Results.Text(http.User.LeveeCaller()?.ToString() ?? "no one")).RequireAuthorization();
        web.MapGet("/cookie", (HttpContext http) => Results.Text(http.Request.Headers.Cookie.ToString()));
        // An app's own sign-in, its page challenging whoever isn't a person yet.
        web.MapGet("/join", (HttpContext http) => http.User.LeveeCaller() == Caller.Person
            ? Results.LocalRedirect("/caller")
            : Results.Challenge(new AuthenticationProperties { RedirectUri = "/join" }, [OpenIdConnectDefaults.AuthenticationScheme]));
        web.MapGet("/form", (HttpContext http, IAntiforgery antiforgery) => Results.Text(antiforgery.GetAndStoreTokens(http).RequestToken!));
        // A funnel's first write: the visitor made a guest, and the token this same request forwards, as the scaffold's
        // ForwardCredentials reads it.
        web.MapPost("/start", async (HttpContext http, CancellationToken ct) =>
        {
            var started = await http.SignInAsGuestAsync(ct);
            if (!started.IsSuccess)
            {
                return LeveeResults.Failure(started.Error!);
            }
            var token = http.User.Identity?.IsAuthenticated == true ? await http.GetTokenAsync("access_token") : null;
            return Results.Text($"{started.Value}:{token}");
        });
        web.MapPost("/checked", async (HttpContext http, IAntiforgery antiforgery) =>
            await antiforgery.IsRequestValidAsync(http) ? Results.Text("held") : Results.BadRequest());
        web.MapPost("/leave", (string? returnUrl) => LeveeSignIn.SignOut(returnUrl));
        map?.Invoke(web);
        await web.StartAsync(Ct);
        return (web, ran);
    }

    private sealed class Counter
    {
        private int _count;

        public int Count => _count;

        public void Add() => Interlocked.Increment(ref _count);
    }

    [System.Text.RegularExpressions.GeneratedRegex("<form name=\"form\" method=\"post\" action=\"([^\"]+)\">(.*?)</form>", System.Text.RegularExpressions.RegexOptions.Singleline)]
    private static partial System.Text.RegularExpressions.Regex FormPost();

    [System.Text.RegularExpressions.GeneratedRegex("<input type=\"hidden\" name=\"([^\"]+)\" value=\"([^\"]*)\"")]
    private static partial System.Text.RegularExpressions.Regex Field();

    [System.Text.RegularExpressions.GeneratedRegex("<meta http-equiv=\"refresh\" content=\"0;url=([^\"]+)\"")]
    private static partial System.Text.RegularExpressions.Regex Refresh();

    /// <summary>A browser across the two sites: each request to the server its host names, one cookie jar, redirects followed.</summary>
    private sealed class TwoSites(HttpMessageHandler sites) : DelegatingHandler(new Cookies(sites))
    {
        public TwoSites(WebApplication host, WebApplication web) : this(new Router(host, web))
        {
        }

        /// <summary>Every address a redirect sent the browser to, as a browser's history and every log between would keep it.</summary>
        public System.Collections.Concurrent.ConcurrentQueue<Uri> Visited { get; } = new();

        /// <summary>Run once before the browser follows a redirect to the address it's asked about: another tab's request, say.</summary>
        public (Func<Uri, bool> At, Func<Task> Run)? Before { get; set; }

        /// <summary>A redirect the browser answers with rather than follows: another client's code, its own to redeem.</summary>
        public Func<Uri, bool>? Stop { get; set; }

        /// <summary>A cookie the browser holds for <paramref name="site"/>, as another tab's response would have set it.</summary>
        public void Put(Uri site, string cookie) => ((Cookies)InnerHandler!).Put(site, cookie);

        /// <summary>Every cookie the browser holds for <paramref name="site"/> lapsed (the provider's session cookie, say).</summary>
        public void Drop(Uri site) => ((Cookies)InnerHandler!).Drop(site);

        /// <summary>The web's replica the browser's next requests land on, its cookies the same.</summary>
        public WebApplication Web
        {
            set => ((Router)((Cookies)InnerHandler!).InnerHandler!).Web = new(value.GetTestServer().CreateHandler());
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // The request each answer is to, its body kept: a 307 sends that one again.
            var (sent, body) = (request, request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken));
            var response = await base.SendAsync(request, cancellationToken);
            for (var hops = 0; hops < 10; hops++)
            {
                if (response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect
                    && response.Headers.Location is { } location)
                {
                    var next = location.IsAbsoluteUri ? location : new Uri(response.RequestMessage?.RequestUri ?? sent.RequestUri!, location);
                    if (Stop?.Invoke(next) == true)
                    {
                        return response;
                    }
                    Visited.Enqueue(next);
                    var again = response.StatusCode == HttpStatusCode.TemporaryRedirect;
                    response.Dispose();
                    if (Before is { } before && before.At(next))
                    {
                        Before = null;
                        await before.Run();
                    }
                    var follow = new HttpRequestMessage(again ? sent.Method : HttpMethod.Get, next);
                    if (again)
                    {
                        // A 307 sends the same request again, its method, headers and body kept, as a browser does.
                        foreach (var header in sent.Headers.Where(h => h.Key != "Cookie"))
                        {
                            follow.Headers.TryAddWithoutValidation(header.Key, header.Value);
                        }
                        if (body is not null)
                        {
                            follow.Content = new ByteArrayContent(body);
                            foreach (var header in sent.Content!.Headers)
                            {
                                follow.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                            }
                        }
                    }
                    else
                    {
                        body = null;
                    }
                    sent = follow;
                    response = await base.SendAsync(follow, cancellationToken);
                    continue;
                }
                // The provider's answer as a form the page posts back at once (response_mode=form_post), as a browser's script does.
                var html = response.Content.Headers.ContentType?.MediaType == "text/html" ? await response.Content.ReadAsStringAsync(cancellationToken) : "";
                // A page that refreshes to another address at once (a sign-in's same-site step), as a browser follows it.
                if (Refresh().Match(html) is { Success: true } refresh)
                {
                    var at = new Uri(response.RequestMessage?.RequestUri ?? sent.RequestUri!, WebUtility.HtmlDecode(refresh.Groups[1].Value));
                    Visited.Enqueue(at);
                    response.Dispose();
                    (sent, body) = (new HttpRequestMessage(HttpMethod.Get, at), null);
                    response = await base.SendAsync(sent, cancellationToken);
                    continue;
                }
                if (FormPost().Match(html) is not { Success: true } form)
                {
                    return response;
                }
                var fields = Field().Matches(form.Groups[2].Value).Select(m => KeyValuePair.Create(m.Groups[1].Value, WebUtility.HtmlDecode(m.Groups[2].Value)));
                response.Dispose();
                var posted = new FormUrlEncodedContent(fields);
                (sent, body) = (new HttpRequestMessage(HttpMethod.Post, WebUtility.HtmlDecode(form.Groups[1].Value)) { Content = posted },
                    await posted.ReadAsByteArrayAsync(cancellationToken));
                response = await base.SendAsync(sent, cancellationToken);
            }
            return response;
        }

        private sealed class Router(WebApplication host, WebApplication web) : HttpMessageHandler
        {
            private readonly HttpMessageInvoker _host = new(host.GetTestServer().CreateHandler());

            public HttpMessageInvoker Web { get; set; } = new(web.GetTestServer().CreateHandler());

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                (request.RequestUri!.Host == "web.test" ? Web : _host).SendAsync(request, cancellationToken);
        }
    }

    private static async Task<string> AccessAsync(HttpClient browser) => await browser.GetStringAsync("https://web.test/me", Ct);

    /// <summary>A request to a web carrying the session's cookie as the browser had it, redirects not followed.</summary>
    private static async Task<HttpResponseMessage> WithCookieAsync(WebApplication web, string path, string? cookie, bool htmx = false)
    {
        using var client = web.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://web.test" + path);
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }
        if (htmx)
        {
            request.Headers.Add("HX-Request", "true");
            request.Headers.Add("HX-Current-URL", "https://web.test/notes?tab=2");
        }
        return await client.SendAsync(request, Ct);
    }

    /// <summary>
    /// A guest's session, its cookie as the browser holds it, started on a replica that doesn't refresh it yet, and the key
    /// ring the replicas that read it share.
    /// </summary>
    private async Task<(string Cookie, DirectoryInfo Keys)> SessionAsync(WebApplication host)
    {
        var keys = Directory.CreateDirectory(Path.Combine(_keys, $"web-{Guid.CreateVersion7():N}"));
        var (start, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), keys);
        await using var _start = start;
        using var browser = new HttpClient(new TwoSites(host, start));
        await browser.GetAsync("https://web.test" + AppSignIn.Guest + "?returnUrl=/me", Ct);
        return (await browser.GetStringAsync("https://web.test/cookie", Ct), keys);
    }

    /// <summary>Counts the refreshes the Host's token endpoint is asked for.</summary>
    private static Action<IServiceCollection> CountRefreshes(Counter refreshes) => services => services.AddOpenIddict().AddServer(o =>
        o.AddEventHandler<OpenIddictServerEvents.HandleTokenRequestContext>(handler => handler.UseInlineHandler(context =>
        {
            if (context.Request.IsRefreshTokenGrantType())
            {
                refreshes.Add();
            }
            return ValueTask.CompletedTask;
        })));

    /// <summary>
    /// Holds each of the first <paramref name="reads"/> reads of the web's session, once the Host has answered it, until all have
    /// read: requests asking to refresh one generation at once. One that read only after the refresh published the next
    /// generation would rightly refresh that in turn under a Recheck of zero.
    /// </summary>
    private sealed class ReadTogether(HttpMessageHandler inner, int reads) : DelegatingHandler(inner)
    {
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _arrived;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var answer = await base.SendAsync(request, cancellationToken);
            if (request.RequestUri!.AbsolutePath.EndsWith(new Levee.Identity.LeveeIdentityPaths().WebSession, StringComparison.Ordinal))
            {
                var at = Interlocked.Increment(ref _arrived);
                if (at == reads)
                {
                    _all.SetResult();
                }
                if (at <= reads)
                {
                    await _all.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
                }
            }
            return answer;
        }
    }

    /// <summary>
    /// Holds each of the first two refreshes as the Host has authenticated their client, before it reads their refresh token,
    /// until both are there: two replicas presenting one refresh token at the same instant. <paramref name="arrived"/> counts them,
    /// <paramref name="redeemed"/> the refreshes the Host redeems.
    /// </summary>
    private static Action<IServiceCollection> AtTheSameInstant(Counter arrived, Counter redeemed) => services =>
    {
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        services.AddOpenIddict().AddServer(o =>
        {
            o.AddEventHandler<OpenIddictServerEvents.ProcessAuthenticationContext>(handler => handler
                .UseInlineHandler(async context =>
                {
                    if (context.EndpointType != OpenIddictServerEndpointType.Token || context.Request?.IsRefreshTokenGrantType() != true)
                    {
                        return;
                    }
                    arrived.Add();
                    if (arrived.Count >= 2)
                    {
                        both.TrySetResult();
                    }
                    await both.Task.WaitAsync(TimeSpan.FromSeconds(10));
                })
                .SetOrder(Levee.Identity.WebRefreshes.Answered.Descriptor.Order - 1));
            o.AddEventHandler<OpenIddictServerEvents.ProcessSignInContext>(handler => handler
                .UseInlineHandler(context =>
                {
                    if (context.EndpointType == OpenIddictServerEndpointType.Token && context.Request.IsRefreshTokenGrantType())
                    {
                        redeemed.Add();
                    }
                    return ValueTask.CompletedTask;
                }));
        });
    };

    [Fact]
    public async Task A_webs_session_refreshes_its_token_and_revokes_it_as_it_signs_out()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.Zero);
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web));
        using var api = Client(host);

        using var started = await browser.GetAsync("https://web.test" + AppSignIn.Guest + "?returnUrl=/me", Ct);
        var first = await AccessAsync(browser);
        var second = await AccessAsync(browser);
        var who = await SendAsync(api, "identity.whoami", new { }, second);
        var token = await browser.GetStringAsync("https://web.test/form", Ct);
        using var signOut = new HttpRequestMessage(HttpMethod.Post, "https://web.test" + AppSignIn.SignOut)
        {
            Content = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("returnUrl", "/anyone")]),
        };
        using var signedOut = await browser.SendAsync(signOut, Ct);
        using var after = await browser.GetAsync("https://web.test/me", Ct);

        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.NotEqual(first, second);
        Assert.Equal("Visitor", who.Body.GetProperty("kind").GetString());
        // The sign-out was posted with its antiforgery token: the provider ends its session without asking again, and the
        // browser is back where it asked, signed out.
        Assert.Equal("https://web.test/anyone", signedOut.RequestMessage!.RequestUri!.ToString());
        Assert.Equal("no one", await signedOut.Content.ReadAsStringAsync(Ct));
        // The session's authorization is revoked at the provider, so no refresh of it holds; its access token lives out its lifetime.
        var subject = who.Body.GetProperty("subject").GetString();
        Assert.Equal(0L, await OwnerScalarAsync(db, $"select count(*) from identity.\"OpenIddictAuthorizations\" where \"Subject\" = '{subject}' and \"Status\" = 'valid'"));
        Assert.NotEqual("https://web.test/me", after.RequestMessage!.RequestUri!.ToString());
    }

    [Fact]
    public async Task Requests_at_once_share_one_refresh_and_each_sends_its_token()
    {
        var db = await DatabaseAsync();
        var refreshes = new Counter();
        await using var host = await HostAsync(db, Guests, services: CountRefreshes(refreshes));
        var (cookie, keys) = await SessionAsync(host);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.Zero, keys, backchannel: h => new ReadTogether(h, reads: 4));
        await using var _web = web;
        var before = refreshes.Count;

        // A page's fragments, each with the cookie the page came with, reading one generation of the session at once.
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => WithCookieAsync(web, "/anyone", cookie, htmx: true)));
        var tokens = await Task.WhenAll(answers.Select(a => a.Content.ReadAsStringAsync(Ct)));
        // The same cookie after: the session as the refresh published it, refreshed from there.
        using var later = await WithCookieAsync(web, "/anyone", cookie, htmx: true);

        Assert.All(answers.Append(later), a => Assert.Equal(HttpStatusCode.OK, a.StatusCode));
        Assert.Single(tokens.Distinct());
        Assert.NotEqual("no one", tokens[0]);
        Assert.Equal(2, refreshes.Count - before);
        Assert.NotEqual(tokens[0], await later.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(Client(host), "identity.whoami", new { }, tokens[0])).Status);
    }

    [Fact]
    public async Task Two_replicas_refreshing_one_session_at_the_same_instant_are_answered_one_redemption_and_both_keep_it()
    {
        var db = await DatabaseAsync();
        var (arrived, redeemed) = (new Counter(), new Counter());
        await using var host = await HostAsync(db, Guests, services: AtTheSameInstant(arrived, redeemed));
        var (cookie, keys) = await SessionAsync(host);
        var (first, _) = await WebAsync(host, recheck: TimeSpan.Zero, keys);
        var (other, _) = await WebAsync(host, recheck: TimeSpan.Zero, keys);
        await using var _first = first;
        await using var _other = other;

        var answers = await Task.WhenAll(WithCookieAsync(first, "/anyone", cookie, htmx: true), WithCookieAsync(other, "/anyone", cookie, htmx: true));
        var tokens = await Task.WhenAll(answers.Select(a => a.Content.ReadAsStringAsync(Ct)));

        // Both presented the refresh token; the Host redeemed it once and answered the other the same, in the session's turn.
        Assert.Equal((2, 1), (arrived.Count, redeemed.Count));
        Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a.StatusCode));
        Assert.Single(tokens.Distinct());
        using var api = Client(host);
        Assert.NotEqual("no one", tokens[0]);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(api, "identity.whoami", new { }, tokens[0])).Status);
        // The browser's cookie, unchanged, refreshes again on any replica with what was published.
        var (next, _) = await WebAsync(host, recheck: TimeSpan.Zero, keys);
        await using var _next = next;
        using var again = await WithCookieAsync(next, "/anyone", cookie, htmx: true);
        var token = await again.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(token, tokens);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(api, "identity.whoami", new { }, token)).Status);
        Assert.All(answers.Append(again), a => Assert.False(a.Headers.Contains("Set-Cookie")));
        var subject = (await SendAsync(api, "identity.whoami", new { }, tokens[0])).Body.GetProperty("subject").GetString();
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from identity.\"OpenIddictAuthorizations\" where \"Subject\" = '{subject}' and \"Status\" = 'valid'"));
    }

    [Fact]
    public async Task A_refused_refresh_ends_the_session_and_its_request_never_goes_on_as_no_one()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (cookie, keys) = await SessionAsync(host);
        var (web, ran) = await WebAsync(host, recheck: TimeSpan.Zero, keys);
        await using var _web = web;
        // The session ended at the provider (signed out elsewhere): its authorization revoked.
        await OwnerScalarAsync(db, "update identity.\"OpenIddictAuthorizations\" set \"Status\" = 'revoked'");

        using var fragment = await WithCookieAsync(web, "/anyone", cookie, htmx: true);
        using var page = await WithCookieAsync(web, "/anyone", cookie);
        // Where htmx sends the browser, its cookie cleared: the provider's sign-in, then back to the fragment's page.
        using var signIn = await WithCookieAsync(web, fragment.Headers.GetValues("HX-Redirect").Single(), cookie: null);

        Assert.Equal(0, ran.Count);
        Assert.Equal(HttpStatusCode.Unauthorized, fragment.StatusCode);
        Assert.Equal("/sign-in?returnUrl=%2Fnotes%3Ftab%3D2", fragment.Headers.GetValues("HX-Redirect").Single());
        Assert.False(fragment.Headers.Contains("HX-Refresh"));
        // A browser presenting nothing takes the sign-in's one step of the web's own first.
        Assert.Contains("/sign-in/continue?state=", await signIn.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(LeveeErrors.Unauthenticated, JsonDocument.Parse(await fragment.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("code").GetString());
        // Ended in the store, its credential kept: what the sign-in it's sent to moves on from.
        Assert.False(fragment.Headers.Contains("Set-Cookie"));
        // A page is sent to sign in again, and back to itself.
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.StartsWith("https://localhost/connect/authorize", page.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_web_tells_a_guest_from_a_person_from_its_own_cookie()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, m => Guests(m.Passwords()));
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5));
        await using var _web = web;
        await UserAsync(host, "dee@example.test", "Correct-horse-9");
        using var guest = new HttpClient(new TwoSites(host, web));
        using var person = new HttpClient(new TwoSites(host, web));

        using var started = await guest.GetAsync("https://web.test" + AppSignIn.Guest + "?returnUrl=/caller", Ct);
        // Signing in is the provider's page, then back.
        using var login = await person.GetAsync("https://web.test/caller", Ct);
        var page = await login.Content.ReadAsStringAsync(Ct);
        var at = login.RequestMessage!.RequestUri!;
        using var signedIn = await person.PostAsync(new Uri(at, at.AbsolutePath + "?handler=Password"), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Name"] = "dee@example.test",
            ["Password"] = "Correct-horse-9",
            ["ReturnUrl"] = System.Web.HttpUtility.ParseQueryString(at.Query)["ReturnUrl"]!,
            ["__RequestVerificationToken"] = Antiforgery().Match(page).Groups[1].Value,
        }), Ct);

        Assert.Equal("Guest", await started.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_guest_is_started_by_a_link_back_to_a_path_of_the_webs_own_or_to_its_root()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5));
        await using var _web = web;
        using var client = web.GetTestClient();

        // A browser that hasn't a cookie of the web's yet: each start takes the same-site step first, then goes on.
        async Task<HttpResponseMessage> StartAsync(string returnUrl)
        {
            using var step = await client.GetAsync("https://web.test" + AppSignIn.Guest + "?returnUrl=" + returnUrl, Ct);
            Assert.Equal(HttpStatusCode.OK, step.StatusCode);
            var at = WebUtility.HtmlDecode(Refresh().Match(await step.Content.ReadAsStringAsync(Ct)).Groups[1].Value);
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://web.test" + at);
            request.Headers.Add("Cookie", string.Join("; ", step.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
            return await client.SendAsync(request, Ct);
        }
        using var started = await StartAsync("/me");
        using var elsewhere = await StartAsync("https%3A%2F%2Fevil.test%2F");
        using var protocolRelative = await StartAsync("%2F%2Fevil.test");

        Assert.Equal(HttpStatusCode.Redirect, started.StatusCode);
        Assert.Contains("levee_guest=1", started.Headers.Location!.Query, StringComparison.Ordinal);
        // A return address that isn't the web's own starts the guest all the same, back to the web's root.
        var state = web.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme).StateDataFormat;
        foreach (var refused in new[] { elsewhere, protocolRelative })
        {
            Assert.Contains("levee_guest=1", refused.Headers.Location!.Query, StringComparison.Ordinal);
            Assert.Equal("/", state.Unprotect(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(refused.Headers.Location.Query)["state"])?.RedirectUri);
        }
    }

    [Fact]
    public async Task A_webs_sign_in_hinted_who_is_expected_asks_the_provider_with_that_hint_through_its_same_site_step()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Codes);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5));
        await using var _web = web;
        using var client = web.GetTestClient();

        async Task<HttpResponseMessage> SignInAsync(string query)
        {
            using var step = await client.GetAsync("https://web.test" + AppSignIn.SignIn + "?returnUrl=/me" + query, Ct);
            Assert.Equal(HttpStatusCode.OK, step.StatusCode);
            var at = WebUtility.HtmlDecode(Refresh().Match(await step.Content.ReadAsStringAsync(Ct)).Groups[1].Value);
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://web.test" + at);
            request.Headers.Add("Cookie", string.Join("; ", step.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
            return await client.SendAsync(request, Ct);
        }
        using var hinted = await SignInAsync("&loginHint=" + WebUtility.UrlEncode("rod@d2.test"));
        using var unhinted = await SignInAsync("");
        using var unprintable = await SignInAsync("&loginHint=" + WebUtility.UrlEncode("rod@d2.test\nX"));

        Assert.StartsWith("https://localhost/connect/authorize", hinted.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal("rod@d2.test", Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(hinted.Headers.Location.Query)["login_hint"].ToString());
        Assert.False(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(unhinted.Headers.Location!.Query).ContainsKey("login_hint"));
        Assert.False(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(unprintable.Headers.Location!.Query).ContainsKey("login_hint"));
    }

    [Fact]
    public async Task A_sign_out_another_site_posts_is_refused()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5));
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web));
        await browser.GetAsync("https://web.test" + AppSignIn.Guest + "?returnUrl=/me", Ct);

        using var forged = await browser.PostAsync("https://web.test" + AppSignIn.SignOut, new FormUrlEncodedContent([]), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.NotEqual("", await AccessAsync(browser));
    }
}
