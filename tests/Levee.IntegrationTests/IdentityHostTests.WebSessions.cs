using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Levee.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Levee.IntegrationTests;

/// <summary>
/// A web's sessions kept by its provider, behind a credential cookie per session: every update to a session is conditional on
/// the session the request read, so a response the browser receives last, whatever it was for, can neither put back nor take
/// away the session the browser holds since.
/// </summary>
public sealed partial class IdentityHostTests
{
    public enum Late
    {
        SignOut,
        EndpointSignOut,
        GuardEnd,
        Renewal,
        LateRenewal,
    }

    /// <summary>The Cookie header the browser sends the web now, its session's credential with it.</summary>
    private static async Task<string> CookieHeaderAsync(HttpClient browser) => await browser.GetStringAsync("https://web.test/cookie", Ct);

    /// <summary>A request sent with the browser's cookies as they were, its response kept from the browser until <see cref="Deliver"/>.</summary>
    private static async Task<HttpResponseMessage> HeldAsync(WebApplication web, HttpMethod method, string path, string cookies, HttpContent? content = null,
        bool htmx = false)
    {
        using var client = web.GetTestClient();
        var request = new HttpRequestMessage(method, "https://web.test" + path) { Content = content };
        request.Headers.Add("Cookie", cookies);
        if (htmx)
        {
            request.Headers.Add("HX-Request", "true");
        }
        return await client.SendAsync(request, Ct);
    }

    /// <summary>A held response reaching the browser at last: every cookie it sets or deletes, applied as a browser applies them.</summary>
    private static void Deliver(TwoSites sites, HttpResponseMessage response)
    {
        foreach (var set in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
        {
            sites.Put(new Uri("https://web.test/"), set);
        }
    }

    /// <summary>
    /// The browser's guest started by the funnel's first write, its form's key carried; a browser holding a session that isn't
    /// live (signed out, ended) is answered once with a reservation, and the form sent again starts the guest in it.
    /// </summary>
    private async Task<string> StartedAsync(WebApplication host, HttpClient browser)
    {
        // The page that renders the form: its antiforgery cookie, which the form's key is tied to.
        using (await browser.GetAsync("https://web.test/form", Ct))
        {
        }
        var key = Guid.CreateVersion7().ToString();
        async Task<HttpResponseMessage> StartAsync()
        {
            // As htmx, so a refusal's body names its code.
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://web.test/start") { Headers = { { "Idempotency-Key", key }, { "HX-Request", "true" } } };
            return await browser.SendAsync(request, Ct);
        }
        var started = await StartAsync();
        if (started.StatusCode == HttpStatusCode.ServiceUnavailable && started.Headers.TryGetValues("Set-Cookie", out var reserved)
            && reserved.Any(c => c.StartsWith(".Levee.Session.", StringComparison.Ordinal)))
        {
            started.Dispose();
            started = await StartAsync();
        }
        using var _started = started;
        var body = await started.Content.ReadAsStringAsync(Ct);
        Assert.True(started.StatusCode == HttpStatusCode.OK, $"{started.StatusCode}: {body}");
        return await SubjectAsync(host, body[(body.IndexOf(':', StringComparison.Ordinal) + 1)..]);
    }

    [Theory]
    [InlineData(Late.SignOut)]
    [InlineData(Late.EndpointSignOut)]
    [InlineData(Late.GuardEnd)]
    [InlineData(Late.Renewal)]
    [InlineData(Late.LateRenewal)]
    public async Task A_response_for_a_guests_session_delivered_after_the_browser_began_another_takes_nothing_from_it(Late late)
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        LateRefresh? answers = null;
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel", services: s => s.AddSingleton<TimeProvider>(clock),
            backchannel: h => answers = new LateRefresh(h, clock));
        await using var _web = web;
        var sites = new TwoSites(host, web);
        using var browser = new HttpClient(sites) { BaseAddress = new Uri("https://localhost/") };
        var first = await StartedAsync(host, browser);
        var form = await browser.GetStringAsync("https://web.test/form", Ct);
        var asFirst = await CookieHeaderAsync(browser);

        // The first guest's request, answered by the web and held on its way back to the browser.
        HttpResponseMessage held;
        switch (late)
        {
            case Late.SignOut:
                held = await HeldAsync(web, HttpMethod.Post, LeveeSignIn.SignOutPath, asFirst,
                    new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", form), KeyValuePair.Create("returnUrl", "/anyone")]));
                Assert.Equal(HttpStatusCode.Redirect, held.StatusCode);
                break;
            case Late.EndpointSignOut:
                held = await HeldAsync(web, HttpMethod.Post, "/leave?returnUrl=%2Fanyone", asFirst);
                Assert.Equal(HttpStatusCode.Redirect, held.StatusCode);
                break;
            case Late.GuardEnd:
                // Its session ended at the provider: the next refresh is refused, and the guard ends it on the web.
                await OwnerScalarAsync(db, $"update identity.\"OpenIddictAuthorizations\" set \"Status\" = 'revoked' where \"Subject\" = '{first}'");
                clock.Advance(TimeSpan.FromMinutes(6));
                held = await HeldAsync(web, HttpMethod.Get, "/anyone", asFirst, htmx: true);
                Assert.Equal(HttpStatusCode.Unauthorized, held.StatusCode);
                break;
            case Late.Renewal:
                clock.Advance(TimeSpan.FromMinutes(6));
                held = await HeldAsync(web, HttpMethod.Get, "/anyone", asFirst, htmx: true);
                Assert.Equal(HttpStatusCode.OK, held.StatusCode);
                break;
            default:
                clock.Advance(TimeSpan.FromMinutes(6));
                answers!.By = TimeSpan.FromHours(2);
                held = await HeldAsync(web, HttpMethod.Get, "/anyone", asFirst, htmx: true);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, held.StatusCode);
                break;
        }
        using var _held = held;
        if (late is Late.Renewal or Late.LateRenewal)
        {
            // The browser signs the first guest out meanwhile.
            using var left = await browser.PostAsync("https://web.test/leave?returnUrl=%2Fanyone", null, Ct);
        }
        if (late == Late.GuardEnd)
        {
            // A request sent under the ended session is answered as ended a moment longer; the browser goes on as no one after.
            clock.Advance(WebSessions.EndedFor);
        }
        // The browser starts another guest, its only credential.
        var second = await StartedAsync(host, browser);
        Deliver(sites, held);

        Assert.NotEqual(first, second);
        Assert.Equal(second, await SubjectAsync(host, await AccessAsync(browser)));
        // The second guest's person sign-in, its merge refused by the app: the browser keeps the second guest.
        Outbox.RefusingWork[second] = true;
        try
        {
            using var refused = await WebCodeSignInAsync(browser, Address());
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
        finally
        {
            Outbox.RefusingWork.TryRemove(second, out _);
        }
        Deliver(sites, held);
        Assert.Equal("Guest", await browser.GetStringAsync("https://web.test/caller", Ct));
        Assert.Equal(second, await SubjectAsync(host, await AccessAsync(browser)));
    }

    [Fact]
    public async Task A_person_signs_in_through_the_provider_from_a_browser_whose_sessions_record_was_swept()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        _ = await StartedAsync(host, browser);
        // Swept, as a session a day past its end is: the browser's credential names nothing.
        await OwnerScalarAsync(db, "with swept as (delete from identity.levee_web_sessions where client_id = 'funnel' returning 1) select count(*) from swept");

        using var signedIn = await WebCodeSignInAsync(browser, Address());

        Assert.Equal(("https://web.test/caller", "Person"), (signedIn.RequestMessage!.RequestUri!.ToString(), await signedIn.Content.ReadAsStringAsync(Ct)));
    }

    [Fact]
    public async Task Two_sign_outs_of_one_guest_the_second_delivered_after_the_next_guest_began_leave_it_the_browsers()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        var sites = new TwoSites(host, web);
        using var browser = new HttpClient(sites) { BaseAddress = new Uri("https://localhost/") };
        var first = await StartedAsync(host, browser);
        var asFirst = await CookieHeaderAsync(browser);

        // Two tabs sign the first guest out; the first's answer reaches the browser, which starts the next guest.
        using var one = await HeldAsync(web, HttpMethod.Post, "/leave?returnUrl=%2Fanyone", asFirst);
        Deliver(sites, one);
        var second = await StartedAsync(host, browser);
        // The second tab's sign-out, sent with the first guest's cookie, answered and delivered last.
        using var two = await HeldAsync(web, HttpMethod.Post, "/leave?returnUrl=%2Fanyone", asFirst);
        Deliver(sites, two);

        Assert.Equal("/anyone", two.Headers.Location!.ToString());
        Assert.Equal(second, await SubjectAsync(host, await AccessAsync(browser)));
        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task A_webs_replicas_share_its_sessions_and_a_sign_out_on_one_ends_it_on_every_one()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var keys = Directory.CreateDirectory(Path.Combine(_keys, $"web-{Guid.CreateVersion7():N}"));
        var (one, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), keys, client: "funnel");
        var (other, _) = await WebAsync(host, recheck: TimeSpan.Zero, keys, client: "funnel");
        await using var _one = one;
        await using var _other = other;
        var sites = new TwoSites(host, one);
        using var browser = new HttpClient(sites) { BaseAddress = new Uri("https://localhost/") };
        var guest = await StartedAsync(host, browser);
        var credential = await CookieHeaderAsync(browser);

        sites.Web = other;
        var refreshed = await AccessAsync(browser);
        var asOther = await SubjectAsync(host, refreshed);
        sites.Web = one;
        // The refresh the other replica made, read here, with the cookie as it was.
        var asOne = await AccessAsync(browser);
        var unchanged = await CookieHeaderAsync(browser);
        sites.Web = other;
        using var left = await browser.PostAsync("https://web.test/leave?returnUrl=%2Fanyone", null, Ct);
        sites.Web = one;

        Assert.Equal(guest, asOther);
        Assert.Equal(refreshed, asOne);
        Assert.Equal(credential, unchanged);
        Assert.Equal("no one", await browser.GetStringAsync("https://web.test/anyone", Ct));
    }

    /// <summary>A session as 0.14 kept it, whole in the web's cookie, made from the session the store keeps for <paramref name="cookies"/>.</summary>
    private static async Task<string> EarlierCookieAsync(WebApplication web, string cookies)
    {
        await using var scope = web.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookies;
        var ticket = (await WebSessions.Of(http).LoadAsync(http)).Ticket!;
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var written = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        written.Request.Scheme = "https";
        options.CookieManager.AppendResponseCookie(written, options.Cookie.Name!, options.TicketDataFormat.Protect(
            new AuthenticationTicket(ticket.Principal, ticket.Properties, CookieAuthenticationDefaults.AuthenticationScheme)), options.Cookie.Build(written));
        return string.Join("; ", Microsoft.Net.Http.Headers.SetCookieHeaderValue.ParseList([.. written.Response.Headers.SetCookie.OfType<string>()])
            .Select(c => $"{c.Name}={c.Value}"));
    }

    /// <summary>An earlier release's cookie as it renewed it: the same session, the cookie's own expiry written again.</summary>
    private static async Task<string> RenewedEarlierAsync(WebApplication web, string earlier)
    {
        await using var scope = web.Services.CreateAsyncScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var read = new DefaultHttpContext();
        read.Request.Headers.Cookie = earlier;
        var ticket = options.TicketDataFormat.Unprotect(options.CookieManager.GetRequestCookie(read, options.Cookie.Name!))!;
        ticket.Properties.ExpiresUtc = ticket.Properties.ExpiresUtc!.Value.AddSeconds(7);
        var written = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        written.Request.Scheme = "https";
        options.CookieManager.AppendResponseCookie(written, options.Cookie.Name!, options.TicketDataFormat.Protect(ticket), options.Cookie.Build(written));
        return string.Join("; ", Microsoft.Net.Http.Headers.SetCookieHeaderValue.ParseList([.. written.Response.Headers.SetCookie.OfType<string>()])
            .Select(c => $"{c.Name}={c.Value}"));
    }

    [Fact]
    public async Task An_earlier_releases_session_moves_into_the_store_once_and_is_no_ones_once_it_moved_on()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        string earlier;
        using (var maker = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") })
        {
            await StartedAsync(host, maker);
            earlier = await EarlierCookieAsync(web, await CookieHeaderAsync(maker));
        }
        using var importing = await HeldAsync(web, HttpMethod.Get, "/me", earlier);
        var guest = await SubjectAsync(host, await importing.Content.ReadAsStringAsync(Ct));
        Assert.Contains("no-store", importing.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        // The same session as 0.14 renewed it, its cookie's expiry rewritten: the one record still.
        using var renewed = await HeldAsync(web, HttpMethod.Get, "/me", await RenewedEarlierAsync(web, earlier));
        Assert.Equal(guest, await SubjectAsync(host, await renewed.Content.ReadAsStringAsync(Ct)));

        // Requests at once carrying it: one session in the store, each answered as it, the earlier cookie deleted.
        var at = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => HeldAsync(web, HttpMethod.Get, "/me", earlier)));
        var subjects = await Task.WhenAll(at.Select(async a => await SubjectAsync(host, await a.Content.ReadAsStringAsync(Ct))));
        Assert.All(subjects, s => Assert.Equal(guest, s));
        Assert.All(at, a => Assert.Contains(a.Headers.GetValues("Set-Cookie"), c => c.StartsWith(".Levee.Session.", StringComparison.Ordinal)));
        Assert.All(at, a => Assert.Contains(a.Headers.GetValues("Set-Cookie"), c => c.StartsWith(".Levee.SignIn.", StringComparison.Ordinal) && c.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase)));
        // The session the earlier cookie was made from, the form key its guest was made under, and the one it moved into.
        Assert.Equal(3L, await OwnerScalarAsync(db, "select count(*) from identity.levee_web_sessions where client_id = 'funnel'"));

        // The browser that moved goes on as the stored session, signs it out and starts another guest; the earlier cookie,
        // replayed from anywhere since, is that session's no more.
        var sites = new TwoSites(host, web);
        using var browser = new HttpClient(sites) { BaseAddress = new Uri("https://localhost/") };
        foreach (var cookie in earlier.Split("; "))
        {
            sites.Put(new Uri("https://web.test/"), cookie + "; path=/");
        }
        Assert.Equal(guest, await SubjectAsync(host, await AccessAsync(browser)));
        using var left = await browser.PostAsync("https://web.test/leave?returnUrl=%2Fanyone", null, Ct);
        var next = await StartedAsync(host, browser);
        using var replayed = await HeldAsync(web, HttpMethod.Get, "/anyone", earlier, htmx: true);

        Assert.NotEqual(guest, next);
        Assert.Equal(next, await SubjectAsync(host, await AccessAsync(browser)));
        // No one's now: kept only as what a sign-in from it would move on from.
        Assert.Equal("no one", await replayed.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>The provider's session store as a web reaches it: its client's secret, a key, and what it reads or writes.</summary>
    private static async Task<(HttpStatusCode Status, JsonElement Body)> StoreAsync(HttpClient http, string path, string client, string secret,
        params (string Key, string Value)[] fields)
    {
        var form = new Dictionary<string, string> { ["client_id"] = client, ["client_secret"] = secret };
        foreach (var (key, value) in fields)
        {
            form[key] = value;
        }
        using var response = await http.PostAsync(path, new FormUrlEncodedContent(form), Ct);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    /// <summary>
    /// A replica just started knows no web's secret yet, so each read checks it beside the session it read: many at once, over
    /// a few connections taken in turn by each other, each answered whole with its own session.
    /// </summary>
    [Fact]
    public async Task A_new_replicas_first_session_reads_at_once_over_a_small_pool_are_each_answered_whole()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, settings: IdentityCeiling(3));
        using var http = Client(host);
        var key = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(System.Security.Cryptography.SHA256.HashData("browser"u8));
        var expires = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var made = await StoreAsync(http, "connect/web/session/write", "web", "web-secret",
            ("key", key), ("expected", ""), ("version", "version-one-xxxxxxx"), ("state", Convert.ToBase64String("sealed"u8)), ("expires", expires));
        Assert.True(made.Body.GetProperty("written").GetBoolean());

        for (var replicas = 0; replicas < 4; replicas++)
        {
            await using var replica = await HostAsync(db, settings: IdentityCeiling(3));
            var reads = await Task.WhenAll(Enumerable.Range(0, 16).Select(async _ =>
            {
                using var client = Client(replica);
                using var response = await client.PostAsync("connect/web/session", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = "web", ["client_secret"] = "web-secret", ["key"] = key,
                }), Ct);
                return (response.StatusCode, Body: await response.Content.ReadAsStringAsync(Ct));
            }));

            Assert.All(reads, r => Assert.True(r.StatusCode == HttpStatusCode.OK && r.Body.Contains("version-one-xxxxxxx", StringComparison.Ordinal), $"{r.StatusCode}: {r.Body}"));
        }
    }

    [Fact]
    public async Task The_providers_session_store_writes_only_over_the_version_read_keeps_each_webs_own_and_takes_a_rotated_secret_at_once_on_every_replica()
    {
        var db = await DatabaseAsync();
        // No guests: every web's sessions are kept, guests or not.
        await using var host = await HostAsync(db);
        await using var replica = await HostAsync(db);
        using var http = Client(host);
        var key = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(System.Security.Cryptography.SHA256.HashData("browser"u8));
        var expires = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        (string, string)[] Write(string? expected, string version) =>
            [("key", key), ("expected", expected ?? ""), ("version", version), ("state", Convert.ToBase64String("sealed"u8)), ("expires", expires)];

        var made = await StoreAsync(http, "connect/web/session/write", "web", "web-secret", Write(null, "version-one-xxxxxxx"));
        var again = await StoreAsync(http, "connect/web/session/write", "web", "web-secret", Write(null, "version-two-xxxxxxx"));
        var stale = await StoreAsync(http, "connect/web/session/write", "web", "web-secret", Write("version-old-xxxxxxx", "version-two-xxxxxxx"));
        var over = await StoreAsync(http, "connect/web/session/write", "web", "web-secret", Write("version-one-xxxxxxx", "version-two-xxxxxxx"));
        var read = await StoreAsync(Client(replica), "connect/web/session", "web", "web-secret", ("key", key));
        var anothers = await StoreAsync(http, "connect/web/session", "funnel", "funnel-secret", ("key", key));
        var wrong = await StoreAsync(http, "connect/web/session", "web", "not-the-secret", ("key", key));

        Assert.Equal((HttpStatusCode.OK, true), (made.Status, made.Body.GetProperty("written").GetBoolean()));
        Assert.False(again.Body.GetProperty("written").GetBoolean());
        Assert.False(stale.Body.GetProperty("written").GetBoolean());
        Assert.True(over.Body.GetProperty("written").GetBoolean());
        Assert.Equal("version-two-xxxxxxx", read.Body.GetProperty("record").GetProperty("version").GetString());
        Assert.Equal(JsonValueKind.Null, anothers.Body.GetProperty("record").ValueKind);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.Status);

        // Rotated by the Tool: both replicas, each having taken the old secret, refuse it at once and take the new.
        await using (var source = Npgsql.NpgsqlDataSource.Create(db.Owner))
        {
            await Levee.Identity.LeveeIdentitySetup.WebClientAsync(source, "web", "web-rotated", new Uri(Web), new Uri("https://web.test/signout-callback-oidc"), Ct);
        }
        foreach (var at in new[] { http, Client(replica) })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await StoreAsync(at, "connect/web/session", "web", "web-secret", ("key", key))).Status);
            Assert.Equal("version-two-xxxxxxx", (await StoreAsync(at, "connect/web/session", "web", "web-rotated", ("key", key))).Body.GetProperty("record").GetProperty("version").GetString());
        }

        // Read again with the secret just checked: the client's registration and the session, one statement.
        IReadOnlyList<string> statements;
        using (var root = Traced.Root())
        using (var heard = new StatementsHeard(root.TraceId))
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "connect/web/session")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["client_id"] = "web", ["client_secret"] = "web-rotated", ["key"] = key }),
            };
            request.Headers.Add("traceparent", root.Id);
            using var warm = await http.SendAsync(request, Ct);
            Assert.Equal("version-two-xxxxxxx", (await warm.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("record").GetProperty("version").GetString());
            statements = heard.Statements;
        }
        var statement = Assert.Single(statements);
        Assert.Contains("OpenIddictApplications", statement, StringComparison.Ordinal);
        Assert.Contains("levee_web_sessions", statement, StringComparison.Ordinal);
        // A key that isn't one: refused as the client first, then as the request.
        Assert.Equal(HttpStatusCode.Unauthorized, (await StoreAsync(http, "connect/web/session", "web", "web-secret", ("key", "short"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await StoreAsync(http, "connect/web/session", "web", "web-rotated", ("key", "short"))).Status);
        // A client no longer confidential, its secret checked a moment ago, reads nothing.
        await OwnerAsync(db, "update identity.\"OpenIddictApplications\" set \"ClientType\" = 'public' where \"ClientId\" = 'web'");
        Assert.Equal(HttpStatusCode.Unauthorized, (await StoreAsync(http, "connect/web/session", "web", "web-rotated", ("key", key))).Status);
    }

    /// <summary>The SQL Npgsql traced in <paramref name="trace"/>: a request's, its traceparent the test's own.</summary>
    private sealed class StatementsHeard : IDisposable
    {
        private readonly System.Diagnostics.ActivityListener _listener;
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _heard = new();

        public StatementsHeard(System.Diagnostics.ActivityTraceId trace)
        {
            _listener = new()
            {
                // ASP.NET Core's too, so a request's span carries the test's trace into what it runs.
                ShouldListenTo = source => source.Name is "Npgsql" or "Microsoft.AspNetCore",
                Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = a =>
                {
                    if (a.Source.Name == "Npgsql" && a.TraceId == trace)
                    {
                        _heard.Enqueue(string.Join("\n", a.TagObjects.Select(t => $"{t.Value}")));
                    }
                },
            };
            System.Diagnostics.ActivitySource.AddActivityListener(_listener);
        }

        public IReadOnlyList<string> Statements => [.. _heard];

        public void Dispose() => _listener.Dispose();
    }

    private static async Task<JsonElement> RefreshAsync(HttpClient http, string refresh, string session) =>
        await TokenAsync(http, ("grant_type", "refresh_token"), ("refresh_token", refresh), ("client_id", "funnel"), ("client_secret", "funnel-secret"),
            ("levee_session", session));

    [Fact]
    public async Task A_webs_refresh_token_presented_again_for_its_session_is_answered_alike_and_one_two_refreshes_behind_moves_nothing()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        using var api = Client(host);
        var (_, guest) = await WebGuestAsync(api);
        var session = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(System.Security.Cryptography.SHA256.HashData("a browser"u8));
        var first = guest.GetProperty("refresh_token").GetString()!;

        var answered = await RefreshAsync(api, first, session);
        // Its answer lost, say: the same refresh token, from any replica, gets the same answer, and the session lives on.
        var again = await RefreshAsync(api, first, session);
        var second = answered.GetProperty("refresh_token").GetString()!;
        var third = (await RefreshAsync(api, second, session)).GetProperty("refresh_token").GetString()!;
        var fourth = (await RefreshAsync(api, third, session)).GetProperty("refresh_token").GetString()!;
        // A request with the first, delayed past two refreshes since: answered that the session moved, nothing redeemed or revoked.
        var late = await RefreshAsync(api, first, session);
        var after = await RefreshAsync(api, fourth, session);

        Assert.Equal(answered.GetProperty("access_token").GetString(), again.GetProperty("access_token").GetString());
        Assert.Equal(second, again.GetProperty("refresh_token").GetString());
        Assert.True(again.GetProperty("expires_in").GetInt64() <= answered.GetProperty("expires_in").GetInt64());
        Assert.Equal("levee_session_moved", late.GetProperty("error").GetString());
        Assert.True(after.TryGetProperty("access_token", out _), after.ToString());
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(api, "identity.whoami", new { }, after.GetProperty("access_token").GetString())).Status);
    }

    [Fact]
    public async Task A_person_sign_in_begun_before_a_sign_out_and_delivered_after_the_next_guest_began_writes_nothing_over_it()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        var sites = new TwoSites(host, web);
        using var browser = new HttpClient(sites) { BaseAddress = new Uri("https://localhost/") };
        var first = await StartedAsync(host, browser);
        var address = Address();
        // A person's sign-in from the first guest, held at its way back to the web.
        using var login = await browser.GetAsync("https://web.test" + LeveeSignIn.SignInPath + "?returnUrl=%2Fcaller", Ct);
        using var sent = await SendCodeAsync(browser, address, System.Web.HttpUtility.ParseQueryString(login.RequestMessage!.RequestUri!.Query)["ReturnUrl"]!);
        sites.Stop = at => at.AbsolutePath == "/signin-oidc";
        using var verified = await VerifyAsync(browser, address);
        sites.Stop = null;
        var callback = verified.Headers.Location!;

        // Meanwhile the browser signs the first guest out and starts another.
        using var left = await browser.PostAsync("https://web.test/leave?returnUrl=%2Fanyone", null, Ct);
        var second = await StartedAsync(host, browser);
        using var late = await browser.GetAsync(callback, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode);
        Assert.NotEqual(first, second);
        Assert.Equal("Guest", await browser.GetStringAsync("https://web.test/caller", Ct));
        Assert.Equal(second, await SubjectAsync(host, await AccessAsync(browser)));
        Outbox.RefusingWork[second] = true;
        try
        {
            using var refused = await WebCodeSignInAsync(browser, Address());
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
        finally
        {
            Outbox.RefusingWork.TryRemove(second, out _);
        }
        Assert.Equal(second, await SubjectAsync(host, await AccessAsync(browser)));
    }

    [Fact]
    public async Task A_page_whose_session_ended_is_sent_to_sign_in_and_comes_back_signed_in_to_it()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.Zero, client: "funnel");
        await using var _web = web;
        var sites = new TwoSites(host, web);
        using var browser = new HttpClient(sites) { BaseAddress = new Uri("https://localhost/") };
        var address = Address();
        using var signedIn = await WebCodeSignInAsync(browser, address);
        var person = await SubjectAsync(host, await AccessAsync(browser));
        // The session ended at the provider: the web's next refresh is refused.
        await OwnerScalarAsync(db, $"update identity.\"OpenIddictAuthorizations\" set \"Status\" = 'revoked' where \"Subject\" = '{person}'");

        using var page = await browser.GetAsync("https://web.test/caller", Ct);
        var at = page.RequestMessage!.RequestUri!;
        using var back = at.AbsolutePath == "/Identity/Account/Login"
            ? await SignInAgainAsync(browser, address, System.Web.HttpUtility.ParseQueryString(at.Query)["ReturnUrl"]!)
            : page;

        Assert.Equal("https://web.test/caller", back.RequestMessage!.RequestUri!.ToString());
        Assert.Equal("Person", await back.Content.ReadAsStringAsync(Ct));
        Assert.Equal(person, await SubjectAsync(host, await AccessAsync(browser)));
    }

    private static async Task<HttpResponseMessage> SignInAgainAsync(HttpClient browser, string address, string returnUrl)
    {
        using var sent = await SendCodeAsync(browser, address, returnUrl);
        return await VerifyAsync(browser, address);
    }

    [Fact]
    public async Task A_public_clients_refresh_token_is_never_answered_again_as_a_webs_session_is()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, Guests);
        using var native = Client(app);
        var (_, guest) = await GuestGrantAsync(native);
        var refresh = guest.GetProperty("refresh_token").GetString()!;
        var session = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(System.Security.Cryptography.SHA256.HashData("an app"u8));

        var once = await TokenAsync(native, ("grant_type", "refresh_token"), ("refresh_token", refresh), ("client_id", "app"), ("levee_session", session));
        var twice = await TokenAsync(native, ("grant_type", "refresh_token"), ("refresh_token", refresh), ("client_id", "app"), ("levee_session", session));

        Assert.True(once.TryGetProperty("refresh_token", out var first), once.ToString());
        // Redeemed again within OpenIddict's own window, as any client's is: issued anew, never the recorded answer.
        Assert.NotEqual(first.GetString(), twice.TryGetProperty("refresh_token", out var second) ? second.GetString() : null);
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from identity.levee_web_refreshes"));
    }
}
