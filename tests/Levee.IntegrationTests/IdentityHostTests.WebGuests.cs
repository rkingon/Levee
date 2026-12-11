using System.Net;
using System.Text.RegularExpressions;
using Levee.Identity;
using Levee.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.IntegrationTests;

/// <summary>
/// A web's guest made server-to-server: started on the funnel's first write with no redirect, its token on that same request,
/// and merged into whoever signs in on its session, by the web asking the provider before it writes their cookie.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>The guest a web's first write made, its caller and the token its request forwarded.</summary>
    private static async Task<(string Caller, string Token)> StartAsync(HttpClient browser, string? from = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://web.test/start");
        if (from is not null)
        {
            request.Headers.Add("X-Forwarded-For", from);
        }
        using var started = await browser.SendAsync(request, Ct);
        var body = await started.Content.ReadAsStringAsync(Ct);
        Assert.True(started.StatusCode == HttpStatusCode.OK, $"{started.StatusCode}: {body}");
        var at = body.IndexOf(':', StringComparison.Ordinal);
        return (body[..at], body[(at + 1)..]);
    }

    /// <summary>A sign-in by an emailed code from the web's own sign-in path, followed back to <paramref name="returnUrl"/>.</summary>
    private static async Task<HttpResponseMessage> WebCodeSignInAsync(HttpClient browser, string address, string returnUrl = "/caller")
    {
        using var login = await browser.GetAsync("https://web.test" + LeveeSignIn.SignInPath + "?returnUrl=" + Uri.EscapeDataString(returnUrl), Ct);
        var at = login.RequestMessage!.RequestUri!;
        Assert.Equal("/Identity/Account/Login", at.AbsolutePath);
        var back = System.Web.HttpUtility.ParseQueryString(at.Query)["ReturnUrl"]!;
        using var sent = await SendCodeAsync(browser, address, back);
        return await VerifyAsync(browser, address);
    }

    [Fact]
    public async Task A_webs_guest_is_made_on_its_first_write_with_no_redirect_and_merged_into_the_person_who_signs_in()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        using var api = Client(host);

        using var browsed = await browser.GetAsync("https://web.test/anyone", Ct);
        var (caller, token) = await StartAsync(browser);
        var who = await SendAsync(api, "identity.whoami", new { }, token);
        var guest = who.Body.GetProperty("subject").GetString()!;
        using var signedIn = await WebCodeSignInAsync(browser, Address());

        Assert.Equal("no one", await browsed.Content.ReadAsStringAsync(Ct));
        Assert.Equal(("Guest", "Visitor"), (caller, who.Body.GetProperty("kind").GetString()));
        Assert.Equal(("https://web.test/caller", "Person"), (signedIn.RequestMessage!.RequestUri!.ToString(), await signedIn.Content.ReadAsStringAsync(Ct)));
        var person = (await SendAsync(api, "identity.whoami", new { }, await AccessAsync(browser))).Body.GetProperty("subject").GetString()!;
        Assert.NotEqual(guest, person);
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{person}"]);
        Assert.Null(await FindAsync(host, guest));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(api, "identity.whoami", new { }, token)).Status);
    }

    [GeneratedRegex("<a href=\"([^\"]+)\">Try again</a>")]
    private static partial Regex TryAgain();

    /// <summary>The web's merge, its answer lost once: before the provider got it, or after it committed.</summary>
    private sealed class LosingMerge(HttpMessageHandler inner, bool afterCommit) : DelegatingHandler(inner)
    {
        private int _armed = 1;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/connect/guest/merge", StringComparison.Ordinal) && Interlocked.Exchange(ref _armed, 0) == 1)
            {
                if (afterCommit)
                {
                    using var _ = await base.SendAsync(request, cancellationToken);
                }
                throw new HttpRequestException("The merge's answer was lost.");
            }
            return await base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>Every line a host logged, to find what must never be in one.</summary>
    private sealed class Lines : ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> All { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Line(All);

        public void Dispose()
        {
        }

        private sealed class Line(System.Collections.Concurrent.ConcurrentQueue<string> all) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                all.Enqueue(formatter(state, exception) + exception);
        }
    }

    private async Task<string> SubjectAsync(WebApplication host, string token) =>
        (await SendAsync(Client(host), "identity.whoami", new { }, token)).Body.GetProperty("subject").GetString()!;

    [Fact]
    public async Task No_token_of_a_webs_guest_or_its_person_lands_in_an_address_or_a_log()
    {
        var db = await DatabaseAsync();
        var lines = new Lines();
        await using var host = await HostAsync(db, Guests, services: s => s.AddSingleton<ILoggerProvider>(lines));
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel", services: s => s.AddSingleton<ILoggerProvider>(lines));
        await using var _web = web;
        var sites = new TwoSites(host, web);
        using var browser = new HttpClient(sites) { BaseAddress = new Uri("https://localhost/") };

        var (_, guestToken) = await StartAsync(browser);
        using var signedIn = await WebCodeSignInAsync(browser, Address());
        var person = await AccessAsync(browser);

        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
        foreach (var token in new[] { guestToken, person })
        {
            Assert.DoesNotContain(sites.Visited, at => at.ToString().Contains(token, StringComparison.Ordinal));
            Assert.DoesNotContain(lines.All, line => line.Contains(token, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_webs_guest_signing_into_an_account_that_was_there_is_merged_into_it_and_a_signed_in_browser_is_asked_to_sign_in_afresh()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, m => Guests(m.Passwords()));
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        var address = Address();
        string existing;
        using (var before = Client(host))
        {
            existing = await SubjectAsync(host, Access(await CodeSignInAsync(before, address)));
        }
        // Someone else signed in on this browser at the provider already: a shared computer.
        var other = await UserAsync(host, "lee@example.test", "Correct-horse-11");
        await PasswordAsync(browser, "lee@example.test", "Correct-horse-11", followed: true);

        var (_, guestToken) = await StartAsync(browser);
        var guest = await SubjectAsync(host, guestToken);
        // Asked to sign in, never signed straight back in as who the provider had.
        using var signedIn = await WebCodeSignInAsync(browser, address);

        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
        Assert.Equal(existing, await SubjectAsync(host, await AccessAsync(browser)));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{existing}"]);
        Assert.False(Outbox.Promotions.ContainsKey($"{guest}->{other}"));
    }

    [Fact]
    public async Task A_web_starts_one_guest_per_browser_once_it_holds_a_cookie_and_browsing_starts_none()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        using var crawler = new HttpClient(new TwoSites(host, web));
        using var browser = new HttpClient(new TwoSites(host, web));
        using var racing = new HttpClient(new TwoSites(host, web));

        foreach (var page in new[] { "/anyone", "/form", "/cookie", "/anyone?tab=2" })
        {
            using var _ = await crawler.GetAsync("https://web.test" + page, Ct);
        }
        var crawled = await GuestRowsAsync(db, "true");
        var first = await StartAsync(browser);
        var again = await StartAsync(browser);
        // One browser's two first writes at once, with no cookie yet, are two visitors: two guests, and the browser keeps one.
        var both = await Task.WhenAll(StartAsync(racing), StartAsync(racing));
        var kept = await racing.GetStringAsync("https://web.test/caller", Ct);

        Assert.Equal(0L, crawled);
        Assert.Equal(first, again);
        Assert.NotEqual(both[0].Token, both[1].Token);
        Assert.Equal(3L, await GuestRowsAsync(db, "web_client = 'funnel'"));
        Assert.Equal("Guest", kept);
    }

    [Fact]
    public async Task A_webs_guest_has_no_link_back_and_signs_out_here_alone_leaving_the_providers_own_sign_in()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, m => Guests(m.Passwords()));
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        var sites = new TwoSites(host, web);
        using var browser = new HttpClient(sites) { BaseAddress = new Uri("https://localhost/") };
        await UserAsync(host, "kai@example.test", "Correct-horse-12");
        await PasswordAsync(browser, "kai@example.test", "Correct-horse-12", followed: true);
        var (_, guestToken) = await StartAsync(browser);
        var guest = await SubjectAsync(host, guestToken);

        using var link = await browser.GetAsync("https://web.test" + LeveeSignIn.GuestLinkPath + "?returnUrl=%2F", Ct);
        var token = await browser.GetStringAsync("https://web.test/form", Ct);
        using var signedOut = await browser.PostAsync("https://web.test" + LeveeSignIn.SignOutPath, new FormUrlEncodedContent(
            [KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("returnUrl", "/anyone")]), Ct);
        // The provider's own sign-in on this browser is untouched: a client asking is answered at once.
        using var provider = await Client(host).GetAsync(Authorization.New().Url, Ct);
        using var stillThere = await browser.GetAsync(Authorization.New().Url.Replace("state=s", "state=t", StringComparison.Ordinal), Ct);

        Assert.Equal(HttpStatusCode.Conflict, link.StatusCode);
        Assert.Equal(("https://web.test/anyone", "no one"), (signedOut.RequestMessage!.RequestUri!.ToString(), await signedOut.Content.ReadAsStringAsync(Ct)));
        Assert.DoesNotContain(sites.Visited, at => at.AbsolutePath.Contains("endsession", StringComparison.Ordinal));
        Assert.Equal(0L, await OwnerScalarAsync(db, $"select count(*) from identity.\"OpenIddictAuthorizations\" where \"Subject\" = '{guest}' and \"Status\" = 'valid'"));
        Assert.Equal("https://web.test/signin-oidc", stillThere.RequestMessage!.RequestUri!.GetLeftPart(UriPartial.Path));
    }

    [Fact]
    public async Task A_page_that_started_a_guest_posts_again_with_the_antiforgery_token_of_who_it_is_now()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web));
        var before = await browser.GetStringAsync("https://web.test/form", Ct);

        using var start = new HttpRequestMessage(HttpMethod.Post, "https://web.test/start");
        start.Headers.Add("HX-Request", "true");
        using var started = await browser.SendAsync(start, Ct);
        var rotated = Regex.Match(started.Headers.GetValues("HX-Trigger").Single(), "\"token\":\"([^\"]+)\"").Groups[1].Value;

        async Task<HttpStatusCode> PostAsync(string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://web.test/checked");
            request.Headers.Add("RequestVerificationToken", token);
            using var answered = await browser.SendAsync(request, Ct);
            return answered.StatusCode;
        }
        Assert.Equal(HttpStatusCode.OK, await PostAsync(rotated));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(before));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_merge_that_didnt_finish_is_finished_by_the_failure_pages_try_whether_or_not_the_guests_session_outlived_it(bool refreshDue)
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: refreshDue ? TimeSpan.Zero : TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        var (_, guestToken) = await StartAsync(browser);
        var guest = await SubjectAsync(host, guestToken);
        var address = Address();
        Outbox.FailingOnce[guest] = true;

        using var failed = await WebCodeSignInAsync(browser, address);
        var page = await failed.Content.ReadAsStringAsync(Ct);
        // Its own refresh refused once the merge was decided, a session due one ends as it's asked; one that isn't is still the guest.
        var meanwhile = refreshDue ? null : await browser.GetStringAsync("https://web.test/caller", Ct);
        using var retried = await browser.GetAsync("https://web.test" + System.Net.WebUtility.HtmlDecode(TryAgain().Match(page).Groups[1].Value), Ct);
        // Asked to sign in afresh, the guest still bound to it.
        var at = retried.RequestMessage!.RequestUri!;
        Assert.Equal("/Identity/Account/Login", at.AbsolutePath);
        using var sent = await SendCodeAsync(browser, address, System.Web.HttpUtility.ParseQueryString(at.Query)["ReturnUrl"]!);
        using var signedIn = await VerifyAsync(browser, address);

        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        // Nothing of the person's was written: the browser is still the guest until the merge is done.
        Assert.Equal(refreshDue ? null : "Guest", meanwhile);
        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
        var person = await SubjectAsync(host, await AccessAsync(browser));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{person}"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_merges_lost_answer_is_tried_again_on_any_replica_and_its_work_sent_once(bool afterCommit)
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var keys = Directory.CreateDirectory(Path.Combine(_keys, $"web-{Guid.CreateVersion7():N}"));
        var (first, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), keys, client: "funnel", backchannel: h => new LosingMerge(h, afterCommit));
        var (other, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), keys, client: "funnel");
        await using var _first = first;
        await using var _other = other;
        var sites = new TwoSites(host, first);
        using var browser = new HttpClient(sites) { BaseAddress = new Uri("https://localhost/") };
        var (_, guestToken) = await StartAsync(browser);
        var guest = await SubjectAsync(host, guestToken);
        var address = Address();

        using var lost = await WebCodeSignInAsync(browser, address);
        sites.Web = other;
        using var signedIn = await WebCodeSignInAsync(browser, address);

        Assert.Equal(HttpStatusCode.BadGateway, lost.StatusCode);
        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
        var person = await SubjectAsync(host, await AccessAsync(browser));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{person}"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_sign_in_whose_guest_was_signed_out_or_replaced_meanwhile_writes_nothing_and_leaves_the_browser_as_it_is(bool replaced)
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        var (_, firstToken) = await StartAsync(browser);
        var guest = await SubjectAsync(host, firstToken);
        var address = Address();
        using var login = await browser.GetAsync("https://web.test" + LeveeSignIn.SignInPath + "?returnUrl=%2Fcaller", Ct);
        var back = System.Web.HttpUtility.ParseQueryString(login.RequestMessage!.RequestUri!.Query)["ReturnUrl"]!;

        // Another tab signs the guest out, and perhaps starts another.
        var token = await browser.GetStringAsync("https://web.test/form", Ct);
        using (var _ = await browser.PostAsync("https://web.test" + LeveeSignIn.SignOutPath, new FormUrlEncodedContent(
            [KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("returnUrl", "/anyone")]), Ct))
        {
        }
        var replacement = replaced ? (await StartAsync(browser)).Token : null;
        using var sent = await SendCodeAsync(browser, address, back);
        using var signedIn = await VerifyAsync(browser, address);

        Assert.Equal(HttpStatusCode.BadRequest, signedIn.StatusCode);
        Assert.Equal(replacement ?? "no one", await browser.GetStringAsync("https://web.test/anyone", Ct));
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(guest, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_web_that_admits_only_members_refuses_a_first_time_person_carrying_a_guest_and_the_guest_is_kept()
    {
        var db = await DatabaseAsync();
        await using (var source = Npgsql.NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.WebClientAsync(source, "members", "members-secret", new Uri(Web), new Uri("https://web.test/signout-callback-oidc"), guests: true, Ct);
        }
        await using var host = await HostAsync(db, m => { Guests(m); Decided(m); });
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "members");
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        var (_, guestToken) = await StartAsync(browser);
        var guest = await SubjectAsync(host, guestToken);

        using var refused = await WebCodeSignInAsync(browser, Address());

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("Guest", await browser.GetStringAsync("https://web.test/caller", Ct));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(Client(host), "identity.whoami", new { }, await AccessAsync(browser))).Status);
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(guest, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_browser_holding_a_guest_at_the_provider_and_a_webs_guest_keeps_both_in_the_person_who_signs_in()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        // Another web's guest, started in this browser by a link: the provider's cookie holds it.
        using (var _ = await browser.GetAsync(Authorization.New("&levee_guest=1").Url, Ct))
        {
        }
        var (_, guestToken) = await StartAsync(browser);
        var guest = await SubjectAsync(host, guestToken);

        using var signedIn = await WebCodeSignInAsync(browser, Address());

        var person = await SubjectAsync(host, await AccessAsync(browser));
        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, Outbox.Promotions[$"{person}->{person}"]);
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{person}"]);
    }

    [Fact]
    public async Task A_browser_started_guest_signs_in_from_the_webs_own_sign_in_path_as_it_did_and_keeps_its_subject()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        using var started = await browser.GetAsync("https://web.test" + LeveeSignIn.GuestPath + "?returnUrl=/me", Ct);
        var guest = await SubjectAsync(host, await started.Content.ReadAsStringAsync(Ct));

        using var signedIn = await WebCodeSignInAsync(browser, Address());

        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
        Assert.Equal(guest, await SubjectAsync(host, await AccessAsync(browser)));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{guest}"]);
    }

    [Fact]
    public async Task An_endpoint_signs_its_person_out_at_the_provider_too_and_the_browser_comes_back()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        using var signedIn = await WebCodeSignInAsync(browser, Address());
        var person = await SubjectAsync(host, await AccessAsync(browser));

        using var left = await browser.PostAsync("https://web.test/leave?returnUrl=%2Fanyone", null, Ct);
        using var again = await browser.GetAsync(Authorization.New(client: "funnel").Url, Ct);

        Assert.Equal(("https://web.test/anyone", "no one"), (left.RequestMessage!.RequestUri!.ToString(), await left.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(0L, await OwnerScalarAsync(db, $"select count(*) from identity.\"OpenIddictAuthorizations\" where \"Subject\" = '{person}' and \"Status\" = 'valid'"));
        // The provider's session ended too: the next sign-in asks who it is.
        Assert.Equal("/Identity/Account/Login", again.RequestMessage!.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task Levees_own_sign_out_still_signs_out_whatever_return_it_was_posted_and_comes_back_to_the_webs_root()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        using var signedIn = await WebCodeSignInAsync(browser, Address());
        var token = await browser.GetStringAsync("https://web.test/form", Ct);

        using var signedOut = await browser.PostAsync("https://web.test" + LeveeSignIn.SignOutPath, new FormUrlEncodedContent(
            [KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("returnUrl", "https://evil.test/")]), Ct);

        Assert.Equal("https://web.test/", signedOut.RequestMessage!.RequestUri!.ToString());
        Assert.Equal("no one", await browser.GetStringAsync("https://web.test/anyone", Ct));
    }
}
