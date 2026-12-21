using System.Net;
using System.Security.Claims;
using Levee.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

/// <summary>
/// The app's own sign-in page (<see cref="LeveeWebPaths.SignInAgain"/>): where a browser whose session ended is sent, page,
/// htmx and live page alike, back to where it was; the page itself and the paths beneath it, and Levee's sign-in it links to,
/// answering the cookie that's still read as ended.
/// </summary>
public sealed partial class SignInTests
{
    private const string AppsPage = "/again";

    /// <summary>A web whose own sign-in page is <see cref="AppsPage"/>: its GET, its post and a step beneath it say who's asking.</summary>
    private Task<WebApplication> AppsPageWebAsync(string? pathBase = null, Action<Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>? oidc = null,
        string page = AppsPage, bool firstPartyOnly = false) => WebAsync(
        recheck: TimeSpan.Zero,
        pathBase: pathBase,
        oidc: oidc,
        // After the fixture's paths, which name a sign-in of their own.
        services: s => s.PostConfigure<LeveeWebOptions>(o => (o.Paths.SignInAgain, o.Paths.SignIn) = (page, firstPartyOnly ? null : o.Paths.SignIn)),
        map: web =>
        {
            web.MapGet(page, (HttpContext http, string? returnUrl) => Results.Text($"{Who(http)} back to {returnUrl}"));
            web.MapPost(page, async (HttpContext http, string? step, CancellationToken ct) =>
            {
                Interlocked.Increment(ref _ran);
                return step switch
                {
                    "send" => await http.SendSignInCodeAsync("person@example.test", ct) is { IsSuccess: false } failed ? LeveeResults.Failure(failed.Error!) : Results.Ok(),
                    "code" => await SignInHandledAsync(http, ct),
                    _ => Results.Text($"posted as {Who(http)}"),
                };
            });
            web.MapPost(page + "/verify", async (HttpContext http, CancellationToken ct) =>
            {
                Interlocked.Increment(ref _ran);
                return await SignInHandledAsync(http, ct);
            });
            web.MapMethods(AppsPage + "/beneath", [HttpMethods.Get, HttpMethods.Post, HttpMethods.Put], (HttpContext http) =>
            {
                Interlocked.Increment(ref _ran);
                return Results.Text($"{http.Request.Method} beneath as {Who(http)}");
            });
        });

    /// <summary>An htmx post sent from <paramref name="page"/>, its <c>HX-Current-URL</c>.</summary>
    private async Task<HttpResponseMessage> SendFromStepAsync(string path, string? cookie, string page)
    {
        using var client = _web!.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://web.test" + path);
        if (Browsed(cookie).Header is { } header)
        {
            request.Headers.Add("Cookie", header);
        }
        request.Headers.Add("HX-Request", "true");
        request.Headers.Add("HX-Current-URL", page);
        return await client.SendAsync(request, Ct);
    }

    private static string Who(HttpContext http) =>
        http.User.Identity?.IsAuthenticated == true ? http.User.FindFirstValue("sub") ?? "someone" : "no one";

    private async Task<HttpResponseMessage> SendWithAsync(string path, string? cookie, params (string Name, string Value)[] headers)
    {
        using var client = _web!.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://web.test" + path);
        if (Browsed(cookie).Header is { } header)
        {
            request.Headers.Add("Cookie", header);
        }
        foreach (var (name, value) in headers)
        {
            request.Headers.Add(name, value);
        }
        return await client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task An_ended_sessions_page_goes_to_the_apps_own_sign_in_page_under_the_path_base_which_answers_the_same_cookie_as_no_one()
    {
        _provider = _ => Task.FromResult(Refused());
        await AppsPageWebAsync(pathBase: "/app");
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using var ended = await WhileTimePassesAsync(SendAsync("/app/anyone?tab=2", cookie));
        // The same cookie at once, still read as ended: the page, and what it posts to itself, as no one; nothing else.
        using var page = await SendAsync(ended.Headers.Location!.OriginalString, cookie);
        using var posted = await SendAsync("/app" + AppsPage, cookie, method: HttpMethod.Post);
        using var beneath = await SendAsync("/app" + AppsPage + "/beneath", cookie, method: HttpMethod.Post);
        using var put = await SendAsync("/app/AGAIN/beneath", cookie, method: HttpMethod.Put);
        using var sibling = await SendAsync("/app" + AppsPage + "-x", cookie, method: HttpMethod.Post);
        using var prefixed = await SendAsync("/app" + AppsPage + "x/beneath", cookie, method: HttpMethod.Post);
        using var elsewhere = await SendAsync("/app/anyone", cookie, method: HttpMethod.Post);
        using var fromStep = await SendFromStepAsync("/app/anyone", cookie, "https://web.test/app/again/beneath");

        Assert.Equal(HttpStatusCode.Redirect, ended.StatusCode);
        Assert.Equal("/app/again?returnUrl=%2Fapp%2Fanyone%3Ftab%3D2", ended.Headers.Location!.OriginalString);
        Assert.Equal((HttpStatusCode.OK, "no one back to /app/anyone?tab=2"), (page.StatusCode, await page.Content.ReadAsStringAsync(Ct)));
        Assert.Equal((HttpStatusCode.OK, "posted as no one"), (posted.StatusCode, await posted.Content.ReadAsStringAsync(Ct)));
        // Its steps beneath it, any method, as no one; a path that only begins with its name is another, answered as ended.
        Assert.Equal((HttpStatusCode.OK, "POST beneath as no one"), (beneath.StatusCode, await beneath.Content.ReadAsStringAsync(Ct)));
        Assert.Equal((HttpStatusCode.OK, "PUT beneath as no one"), (put.StatusCode, await put.Content.ReadAsStringAsync(Ct)));
        // Where a request came from never admits it: only where it's sent.
        Assert.All(new[] { sibling, prefixed, elsewhere, fromStep }, r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
        Assert.Equal(3, _ran);
        Assert.All(new[] { ended, page, posted, beneath }, r => Assert.False(DeletesCredential(r)));
        Assert.Single(Asked);
    }

    [Fact]
    public async Task An_ended_sessions_htmx_live_stream_and_recheck_each_go_to_the_apps_own_sign_in_page()
    {
        _provider = _ => Task.FromResult(Refused());
        await AppsPageWebAsync(pathBase: "/app");
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using var fragment = await WhileTimePassesAsync(SendWithAsync("/app/anyone", cookie, ("HX-Request", "true"), ("HX-Current-URL", "https://web.test/app/orders?tab=2")));
        using var stream = await SendWithAsync("/app/anyone", cookie, ("Accept", "text/event-stream"));
        using var recheck = await SendWithAsync("/app/live/recheck", cookie);
        // The proxy names the default port the browser's page leaves out: the same origin still.
        using var proxied = await SendWithAsync("/app/anyone", cookie, ("HX-Request", "true"), ("HX-Current-URL", "https://web.test/app/orders?tab=2"), ("Host", "web.test:443"));

        Assert.Equal(HttpStatusCode.Unauthorized, fragment.StatusCode);
        Assert.All(new[] { fragment, proxied }, r => Assert.Equal("/app/again?returnUrl=%2Fapp%2Forders%3Ftab%3D2", r.Headers.GetValues("HX-Redirect").Single()));
        var told = await stream.Content.ReadAsStringAsync(Ct);
        Assert.Contains($"event: {LeveeSignIn.SignInEvent}", told, StringComparison.Ordinal);
        Assert.Contains("data: /app/again\n", told, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, recheck.StatusCode);
        Assert.Equal("/app/again", recheck.Headers.GetValues(LeveeSignIn.SignInHeader).Single());
        Assert.Equal(0, _ran);
    }

    [Fact]
    public async Task The_webs_sign_in_and_guest_start_the_apps_page_links_to_go_to_the_provider_from_the_ended_cookie_back_to_their_return()
    {
        _provider = _ => Task.FromResult(Refused());
        await AppsPageWebAsync(pathBase: "/app");
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        using (await WhileTimePassesAsync(SendAsync("/app/anyone", cookie)))
        {
        }

        using var signIn = await SendAsync("/app/sign-in?returnUrl=%2Fapp%2Fanyone%3Ftab%3D2", cookie);
        using var guest = await SendAsync("/app/guest?returnUrl=%2Fapp%2Fdrafts", cookie);

        var at = signIn.Headers.Location!;
        Assert.StartsWith("https://identity.test/connect/authorize", at.ToString(), StringComparison.Ordinal);
        Assert.StartsWith("https://identity.test/connect/authorize", guest.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Contains($"{LeveeSignIn.GuestParameter}=1", guest.Headers.Location!.Query, StringComparison.Ordinal);
        // The challenge goes back to the page the browser was on, never through the sign-in once more.
        Assert.Equal("/app/anyone?tab=2", Challenged(at)!.RedirectUri);
    }

    [Fact]
    public async Task A_sign_ins_same_site_step_goes_on_from_the_ended_cookie_and_an_htmx_request_to_the_sign_in_goes_to_the_apps_page()
    {
        _provider = _ => Task.FromResult(Refused());
        await AppsPageWebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        using (await WhileTimePassesAsync(SendAsync("/anyone", cookie)))
        {
        }
        using var first = await SendAsync("/account/fresh", cookie: null, browser: null);
        var (at, step) = await StepAsync(first);

        using var continued = await SendAsync(at, $"{step}; {cookie}", browser: null);
        using var fragment = await SendWithAsync("/sign-in?returnUrl=%2Fanyone", cookie, ("HX-Request", "true"), ("HX-Current-URL", "https://web.test/orders"));

        Assert.StartsWith("https://identity.test/connect/authorize", continued.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal("/fresh", Challenged(continued.Headers.Location!)!.RedirectUri);
        Assert.Equal(HttpStatusCode.Unauthorized, fragment.StatusCode);
        Assert.Equal("/again?returnUrl=%2Forders", fragment.Headers.GetValues("HX-Redirect").Single());
    }

    [Fact]
    public async Task A_session_whose_refresh_goes_unanswered_renders_the_apps_page_keeping_its_credential_and_refuses_elsewhere()
    {
        _provider = form => Task.FromResult(form.Contains("grant_type=refresh_token", StringComparison.Ordinal)
            ? Answered(HttpStatusCode.BadRequest, "temporarily_unavailable")
            : new HttpResponseMessage(HttpStatusCode.OK));
        await AppsPageWebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromMinutes(16));

        using var page = await WhileTimePassesAsync(SendAsync(AppsPage + "?returnUrl=%2Fanyone", cookie));
        using var step = await WhileTimePassesAsync(SendAsync(AppsPage + "/beneath", cookie));
        using var posted = await WhileTimePassesAsync(SendAsync(AppsPage, cookie, method: HttpMethod.Post));
        using var postedBeneath = await WhileTimePassesAsync(SendAsync(AppsPage + "/beneath", cookie, method: HttpMethod.Post));
        using var elsewhere = await WhileTimePassesAsync(SendAsync("/anyone", cookie));

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        // The page alone renders meanwhile; its steps wait for the session as everything else does.
        Assert.All(new[] { step, posted, postedBeneath, elsewhere }, r => Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode));
        Assert.All(new[] { page, step, posted, elsewhere }, r => Assert.False(DeletesCredential(r)));
    }

    [Fact]
    public async Task A_no_ones_htmx_refused_as_unauthenticated_goes_to_the_apps_own_page_as_the_ended_session_did()
    {
        _provider = _ => Task.FromResult(Refused());
        await AppsPageWebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using var ended = await WhileTimePassesAsync(SendAsync("/unauthenticated", cookie, htmx: true));
        _time.Advance(WebSessions.EndedFor);
        using var later = await SendAsync("/unauthenticated", cookie, htmx: true);
        using var anyone = await SendAsync("/unauthenticated", cookie: null, htmx: true);

        Assert.Equal("/again?returnUrl=%2F", ended.Headers.GetValues("HX-Redirect").Single());
        Assert.Equal("/again?returnUrl=%2F", later.Headers.GetValues("HX-Redirect").Single());
        Assert.Equal("/again?returnUrl=%2F", anyone.Headers.GetValues("HX-Redirect").Single());
    }

    [Fact]
    public async Task A_person_signs_in_first_party_from_the_apps_page_under_the_ended_cookie_and_the_webs_sign_in_sends_them_back_within_the_mount()
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        var steps = FirstPartySteps(() => { });
        // The ended session's refresh is refused; the person's, once signed in, answered.
        _provider = form => form.Contains("refresh_token=first-refresh", StringComparison.Ordinal) ? Task.FromResult(Refused())
            : form.Contains("grant_type=refresh_token", StringComparison.Ordinal) ? Task.FromResult(Tokens("person-access", "person-refresh", 900)) : steps(form);
        await AppsPageWebAsync(pathBase: "/app",
            oidc: o => o.Configuration!.AdditionalData["levee_challenge_endpoint"] = "https://identity.test/connect/challenge");
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        using (await WhileTimePassesAsync(SendAsync("/app/anyone", cookie)))
        {
        }
        var jar = new Jar();
        jar.Put(cookie);

        // The page's two steps, each posted to the page itself, under the cookie still read as ended.
        using var sent = await PostCancellableAsync($"/app{AppsPage}?step=send", jar.Header, Ct);
        jar.Apply(sent);
        using var signedIn = await PostCancellableAsync($"/app{AppsPage}?step=code", jar.Header, Ct);
        jar.Apply(signedIn);
        using var back = await SendAsync("/app/sign-in?returnUrl=%2Fapp%2Fanyone%3Ftab%3D2", jar.Header);
        using var outside = await SendAsync("/app/sign-in?returnUrl=%2Fother%2Fapp", jar.Header);
        using var me = await SendAsync("/app/anyone", jar.Header);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (sent.StatusCode, signedIn.StatusCode));
        Assert.Equal("signed-in", await _handled.Task.WaitAsync(Ct));
        Assert.Equal("/app/anyone?tab=2", back.Headers.Location!.OriginalString);
        Assert.Equal("/app/", outside.Headers.Location!.OriginalString);
        Assert.Equal("person-access", await me.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task An_ended_guests_transfer_still_to_be_answered_is_recovered_through_the_webs_sign_in_never_the_apps_page()
    {
        _provider = _ => Task.FromResult(Refused());
        await AppsPageWebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15), claims: [("levee_caller", "guest"), ("sid", "s1"), ("levee_web_guest", "web")]);
        await KeepTransferAsync(cookie);
        using (await WhileTimePassesAsync(SendAsync("/anyone", cookie)))
        {
        }

        using var guest = await SendAsync("/guest?returnUrl=%2Fdrafts", cookie);
        using var signIn = await SendAsync(guest.Headers.Location!.OriginalString, cookie);

        Assert.Equal("/sign-in?returnUrl=%2Fdrafts", guest.Headers.Location!.OriginalString);
        // The sign-in carries the guest's transfer, the very one kept.
        Assert.StartsWith("https://identity.test/connect/authorize", signIn.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(PendingTransfer, Challenged(signIn.Headers.Location!)!.Items[BoundTransferItem]);
    }

    [Fact]
    public async Task A_guests_sign_in_with_a_transfer_still_to_be_answered_and_its_refresh_unanswered_starts_from_the_webs_sign_in()
    {
        _provider = form => Task.FromResult(form.Contains("grant_type=refresh_token", StringComparison.Ordinal)
            ? Answered(HttpStatusCode.BadRequest, "temporarily_unavailable")
            : new HttpResponseMessage(HttpStatusCode.OK));
        await AppsPageWebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15), claims: [("levee_caller", "guest"), ("sid", "s1"), ("levee_web_guest", "web")]);
        await KeepTransferAsync(cookie);
        _time.Advance(TimeSpan.FromMinutes(16));

        using var signIn = await WhileTimePassesAsync(SendAsync("/sign-in?returnUrl=%2Fdrafts", cookie));

        Assert.StartsWith("https://identity.test/connect/authorize", signIn.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(PendingTransfer, Challenged(signIn.Headers.Location!)!.Items[BoundTransferItem]);
        Assert.False(DeletesCredential(signIn));
    }

    [Fact]
    public async Task A_fragment_of_the_apps_own_page_refused_as_no_one_leaves_the_browser_on_the_page_and_its_return()
    {
        _provider = _ => Task.FromResult(Refused());
        await AppsPageWebAsync(pathBase: "/app");
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        using (await WhileTimePassesAsync(SendAsync("/app/anyone", cookie)))
        {
        }
        const string onPage = "https://web.test/app/again?returnUrl=%2Fapp%2Forders";

        // The page's own region, as it loads under the ended cookie, then as no one past the moment it's read as ended.
        using var ended = await SendWithAsync("/app/anyone", cookie, ("HX-Request", "true"), ("HX-Current-URL", onPage));
        _time.Advance(WebSessions.EndedFor);
        // As a proxy forwards it, the default port named.
        using var refused = await SendWithAsync("/app/unauthenticated", cookie, ("HX-Request", "true"), ("HX-Current-URL", onPage), ("Host", "web.test:443"));
        using var otherMount = await SendWithAsync("/app/unauthenticated", cookie, ("HX-Request", "true"), ("HX-Current-URL", "https://web.test/App/again"));
        using var elsewhere = await SendWithAsync("/app/unauthenticated", cookie, ("HX-Request", "true"), ("HX-Current-URL", "https://web.test/app/orders"));
        using var step = await SendWithAsync("/app/unauthenticated", cookie, ("HX-Request", "true"), ("HX-Current-URL", "https://web.test/app/Again/verify?flow=f1"));
        using var sibling = await SendWithAsync("/app/unauthenticated", cookie, ("HX-Request", "true"), ("HX-Current-URL", "https://web.test/app/again-x"));

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), (ended.StatusCode, refused.StatusCode));
        Assert.All(new[] { ended, refused, step }, r => Assert.False(r.Headers.Contains("HX-Redirect") || r.Headers.Contains("HX-Refresh")));
        Assert.Equal("/app/again?returnUrl=%2Fapp%2Fagain-x", sibling.Headers.GetValues("HX-Redirect").Single());
        Assert.Equal("/app/again?returnUrl=%2Fapp%2Forders", elsewhere.Headers.GetValues("HX-Redirect").Single());
        Assert.True(otherMount.Headers.Contains("HX-Redirect"));
        Assert.Equal(0, _ran);
    }

    [Theory]
    [InlineData("/again", "/app/again/verify", true)]
    [InlineData("/again", "/app/AGAIN", true)]
    [InlineData("/again", "/app/again-x", false)]
    [InlineData("/again", "/app/orders", false)]
    [InlineData(null, "/app/again/verify", false)]
    public async Task A_page_on_the_apps_own_sign_in_page_or_a_step_beneath_it_names_the_page_in_its_head_for_its_live_regions(string? page, string path, bool named)
    {
        await WebAsync(environment: "Development", pathBase: "/app", services: s => s.AddHttpContextAccessor().PostConfigure<LeveeWebOptions>(o => o.Paths.SignInAgain = page),
            map: web =>
            {
                foreach (var each in new[] { "/again", "/again/verify", "/again-x", "/orders" })
                {
                    web.MapGet(each, () => new Microsoft.AspNetCore.Http.HttpResults.RazorComponentResult<ViteAssets>());
                }
            });

        using var head = await SendAsync(path, cookie: null);
        var rendered = await head.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        if (named)
        {
            Assert.Contains("""<meta name="levee-sign-in-again" content="/app/again" data-base="/app/" />""", rendered, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("levee-sign-in-again", rendered, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_fragment_of_a_page_of_levees_beneath_the_apps_own_page_refused_as_no_one_goes_to_sign_in_as_any_other_does()
    {
        await WebAsync(recheck: TimeSpan.Zero, services: s => s.PostConfigure<LeveeWebOptions>(o => (o.Paths.SignInAgain, o.Paths.SignOut) = (AppsPage, AppsPage + "/sign-out")));

        using var fromSignOut = await SendWithAsync("/unauthenticated", cookie: null, ("HX-Request", "true"), ("HX-Current-URL", "https://web.test/again/sign-out/"));
        using var fromStep = await SendWithAsync("/unauthenticated", cookie: null, ("HX-Request", "true"), ("HX-Current-URL", "https://web.test/again/verify"));

        Assert.Equal("/again?returnUrl=%2Fagain%2Fsign-out%2F", fromSignOut.Headers.GetValues("HX-Redirect").Single());
        Assert.False(fromStep.Headers.Contains("HX-Redirect"));
    }

    [Theory]
    [InlineData("GET", "/again", true, true)]
    [InlineData("GET", "/again/verify", true, true)]
    [InlineData("GET", "/again/sign-in", false, false)]
    [InlineData("GET", "/again/Sign-Out/", false, false)]
    // The app's own endpoint at a path of Levee's page, by another method: routing chooses the app's for the request; a page there is Levee's.
    [InlineData("POST", "/again/sign-in", true, false)]
    public async Task A_path_levee_answers_beneath_the_apps_own_page_is_levees_as_mapped_never_a_step_of_the_page(string method, string path, bool step, bool page)
    {
        // Levee's sign-in in a group at the page, at none of the paths it's named at; the provider's callback beneath it, which its handler answers before routing.
        await using var web = await ComposedAsync(o =>
            {
                AppSignIn.Use(o);
                o.Paths.SignInAgain = "/again";
            }, map: false,
            apps: app =>
            {
                // As the guard reads it, routing done: for this request, and for a fragment's from the page.
                app.Use(async (HttpContext http, RequestDelegate _) =>
                {
                    http.Request.Headers["HX-Current-URL"] = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.Path}";
                    await http.Response.WriteAsync($"{SessionGuard.AtSignInAgain(http.Request, LeveeWebPaths.Of(http.RequestServices))} {SessionGuard.OnSignInAgain(http.Request)}");
                });
                app.MapGroup("/again").MapLeveeSignIn();
                app.MapMethods("/again/{**step}", [HttpMethods.Get], () => "the app's");
                app.MapPost("/again/sign-in", () => "the app's");
            },
            services: s => s.Configure<Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>(
                Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectDefaults.AuthenticationScheme, o => o.CallbackPath = "/again/callback"));

        using var client = web.GetTestClient();
        using var read = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path), Ct);

        Assert.Equal($"{step} {page}", await read.Content.ReadAsStringAsync(Ct));
        // The callback, which the provider's handler answers before this runs, at that path alone: a slash on it is the app's.
        foreach (var (callback, beneath) in new[] { ("/again/callback", false), ("/again/callback/", true) })
        {
            var http = new DefaultHttpContext { RequestServices = web.Services };
            (http.Request.Scheme, http.Request.Host, http.Request.Path) = ("https", new HostString("web.test"), callback);
            http.Request.Headers["HX-Current-URL"] = $"https://web.test{callback}";
            Assert.Equal((beneath, beneath), (SessionGuard.AtSignInAgain(http.Request, LeveeWebPaths.Of(web.Services)), SessionGuard.OnSignInAgain(http.Request)));
        }
    }

    [Fact]
    public async Task A_page_of_levees_held_to_a_host_beneath_the_apps_own_page_is_levees_on_that_host_alone()
    {
        await using var web = await ComposedAsync(o =>
            {
                AppSignIn.Use(o);
                o.Paths.SignInAgain = "/again";
            }, map: false,
            apps: app =>
            {
                app.Use(async (HttpContext http, RequestDelegate _) =>
                {
                    http.Request.Headers["HX-Current-URL"] = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.Path}";
                    await http.Response.WriteAsync($"{SessionGuard.AtSignInAgain(http.Request, LeveeWebPaths.Of(http.RequestServices))} {SessionGuard.OnSignInAgain(http.Request)}");
                });
                app.MapGroup("/again").RequireHost("staff.example").MapLeveeSignIn();
                app.MapGet("/again/{**step}", () => "the app's");
            });

        using var client = web.GetTestClient();
        using var onPublic = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://public.example/again/sign-out"), Ct);
        using var onStaff = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://staff.example/again/sign-out"), Ct);

        Assert.Equal("True True", await onPublic.Content.ReadAsStringAsync(Ct));
        Assert.Equal("False False", await onStaff.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public void An_htmx_request_with_no_host_goes_back_to_the_webs_root()
    {
        var http = new DefaultHttpContext();
        http.Request.Scheme = "https";
        http.Request.PathBase = "/app";
        http.Request.Headers["HX-Current-URL"] = "https://web.test/app/orders";

        Assert.Equal("/app/", SessionGuard.Page(http.Request));
    }

    [Fact]
    public async Task A_fragment_of_the_apps_own_page_the_platform_refuses_for_someone_signed_in_reloads_it_as_ever()
    {
        await AppsPageWebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using var refused = await SendWithAsync("/unauthenticated", cookie, ("HX-Request", "true"), ("HX-Current-URL", "https://web.test/again?returnUrl=%2Forders"));

        Assert.Equal("true", refused.Headers.GetValues("HX-Refresh").Single());
    }

    [Fact]
    public async Task An_apps_own_page_at_a_path_beyond_ascii_is_sent_to_escaped_and_answered_as_its_own()
    {
        _provider = _ => Task.FromResult(Refused());
        await AppsPageWebAsync(pathBase: "/app", page: "/connexion-équipe");
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using var ended = await WhileTimePassesAsync(SendAsync("/app/anyone?tab=2", cookie));
        using var page = await SendAsync(ended.Headers.Location!.OriginalString, cookie);

        Assert.Equal("/app/connexion-%C3%A9quipe?returnUrl=%2Fapp%2Fanyone%3Ftab%3D2", ended.Headers.Location!.OriginalString);
        Assert.Equal((HttpStatusCode.OK, "no one back to /app/anyone?tab=2"), (page.StatusCode, await page.Content.ReadAsStringAsync(Ct)));
    }

    [Fact]
    public async Task A_guest_signs_in_first_party_on_the_apps_own_page_and_what_it_made_is_merged_into_the_person()
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        var merged = false;
        var guests = Guests;
        var steps = FirstPartySteps(() => { });
        _provider = form => form.Contains("grant_type=urn%3Alevee%3Aparams%3Aoauth%3Agrant-type%3Aguest", StringComparison.Ordinal) ? guests(form)
            : form.Contains("person_token=", StringComparison.Ordinal) ? Merged(() => Volatile.Write(ref merged, true))
            : form.Contains("grant_type=refresh_token", StringComparison.Ordinal) ? Task.FromResult(Tokens("person-access", "person-refresh", 900))
            : steps(form);
        await AppsPageWebAsync(oidc: o => o.Configuration!.AdditionalData["levee_challenge_endpoint"] = "https://identity.test/connect/challenge");
        var jar = new Jar();
        jar.Put(Browser);
        string guestToken;
        using (var started = await SendAsync("/start", Browser, htmx: true, method: HttpMethod.Post))
        {
            jar.Apply(started);
            guestToken = System.Text.Json.JsonDocument.Parse(Assert.Single(started.Headers.GetValues("HX-Trigger"))).RootElement
                .GetProperty("levee:antiforgery").GetProperty("token").GetString()!;
        }

        using var page = await SendAsync(AppsPage + "?returnUrl=%2Fdrafts", jar.Header);
        using var sent = await PostCancellableAsync(AppsPage + "?step=send", jar.Header, Ct, guestToken);
        jar.Apply(sent);
        using var signedIn = await PostCancellableAsync(AppsPage + "?step=code", jar.Header, Ct, guestToken);
        jar.Apply(signedIn);

        Assert.Equal("g1 back to /drafts", await page.Content.ReadAsStringAsync(Ct));
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (sent.StatusCode, signedIn.StatusCode));
        Assert.Equal("signed-in", await _handled.Task.WaitAsync(Ct));
        Assert.True(Volatile.Read(ref merged));
        Assert.Equal("Person", await CallerAsync(jar.Header));
    }

    [Theory]
    [InlineData("log-in")]
    [InlineData("//evil.test")]
    [InlineData("/log-in?step=1")]
    [InlineData("/log-in/")]
    [InlineData("/")]
    [InlineData("/log-in/{step}")]
    public async Task An_apps_sign_in_page_that_isnt_a_path_of_the_webs_own_is_refused_as_the_web_composes(string path)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAsync(services: s => s.Configure<LeveeWebOptions>(o => o.Paths.SignInAgain = path)));

        Assert.StartsWith($"LeveeWebPaths.SignInAgain is '{path}', which isn't a literal path of the web's own: ", refused.Message, StringComparison.Ordinal);
        Assert.Contains("o.Paths.SignInAgain = \"/<your-path>\"", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/sign-in", "LeveeWebPaths.SignIn")]
    [InlineData("/SIGN-OUT", "LeveeWebPaths.SignOut")]
    [InlineData("/sign-in/continue", "LeveeWebPaths.Continue")]
    [InlineData("/guest", "LeveeWebPaths.Guest")]
    [InlineData("/signin-oidc", "OpenID Connect's /signin-oidc")]
    public async Task An_apps_sign_in_page_at_a_path_levee_answers_is_refused_as_the_web_maps_its_sign_in(string path, string theirs)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAsync(services: s => s.Configure<LeveeWebOptions>(o => o.Paths.SignInAgain = path)));

        Assert.StartsWith($"LeveeWebPaths.SignInAgain answers {path}, which {theirs} answers too", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: move it", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A sign-in carrying the guest session <paramref name="cookie"/> names, kept as a challenge keeps it and not yet answered.</summary>
    private async Task KeepTransferAsync(string cookie)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookie;
        var sessions = WebSessions.Of(http);
        await sessions.LoadAsync(http);
        Assert.NotNull(await sessions.KeepReferenceAsync(http, new MergeReference("ada", "s1", PendingTransfer, _time.GetUtcNow().AddHours(1))));
    }

    private const string PendingTransfer = "pending-transfer-00";

    private const string BoundTransferItem = "levee.merge_transfer";

    /// <summary>What a challenge sent to the provider holds in its protected state: where it goes back to, what it's bound to.</summary>
    private Microsoft.AspNetCore.Authentication.AuthenticationProperties? Challenged(Uri authorize)
    {
        var state = System.Web.HttpUtility.ParseQueryString(authorize.Query)["state"]!;
        var oidc = _web!.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>>()
            .Get(Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectDefaults.AuthenticationScheme);
        return oidc.StateDataFormat.Unprotect(state);
    }
}
