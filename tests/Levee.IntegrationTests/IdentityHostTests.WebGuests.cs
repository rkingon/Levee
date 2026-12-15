using System.Net;
using System.Text.RegularExpressions;
using Levee.Identity;
using Levee.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Levee.IntegrationTests;

/// <summary>
/// A web's guest made server-to-server: started on the funnel's first write with no redirect, its token on that same request,
/// and merged into whoever signs in on its session, by the web asking the provider before it writes their cookie.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>
    /// The guest a web's first write made, its caller and the token its request forwarded: its form's key carried, and the form
    /// sent again where a browser holding a session that isn't live is answered with a reservation first.
    /// </summary>
    private static async Task<(string Caller, string Token)> StartAsync(HttpClient browser, string? from = null)
    {
        // The page that renders the form: its antiforgery cookie, which the form's key is tied to, and the token the form posts.
        var token = await browser.GetStringAsync("https://web.test/form", Ct);
        var key = Guid.CreateVersion7().ToString();
        async Task<HttpResponseMessage> SendStartAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://web.test/start")
            {
                Headers = { { "Idempotency-Key", key }, { "RequestVerificationToken", token } },
            };
            if (from is not null)
            {
                request.Headers.Add("X-Forwarded-For", from);
            }
            return await browser.SendAsync(request, Ct);
        }
        var started = await SendStartAsync();
        // Told to try again: a reservation written for its guest, or another form of the browser's starting the browser's guest.
        for (var tries = 0; tries < 20 && started.StatusCode == HttpStatusCode.ServiceUnavailable; tries++)
        {
            started.Dispose();
            await Task.Delay(50, Ct);
            started = await SendStartAsync();
        }
        using var _started = started;
        var body = await started.Content.ReadAsStringAsync(Ct);
        Assert.True(started.StatusCode == HttpStatusCode.OK, $"{started.StatusCode}: {body}");
        var at = body.IndexOf(':', StringComparison.Ordinal);
        return (body[..at], body[(at + 1)..]);
    }

    /// <summary>
    /// A sign-in by an emailed code from the web's own sign-in path, followed back to <paramref name="returnUrl"/>, or from the
    /// app's own page <paramref name="start"/> that challenges.
    /// </summary>
    private static async Task<HttpResponseMessage> WebCodeSignInAsync(HttpClient browser, string address, string returnUrl = "/caller", string? start = null)
    {
        using var login = await browser.GetAsync("https://web.test" + (start ?? LeveeSignIn.SignInPath + "?returnUrl=" + Uri.EscapeDataString(returnUrl)), Ct);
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
    public async Task A_web_starts_one_guest_per_browser_its_forms_at_once_included_and_browsing_starts_none()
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
        // One browser's two first writes at once, its page's antiforgery cookie theirs and no session cookie yet, are one guest: the
        // second is told to try again, and is it.
        using (await racing.GetAsync("https://web.test/form", Ct))
        {
        }
        var both = await Task.WhenAll(StartAsync(racing), StartAsync(racing));
        var kept = await racing.GetStringAsync("https://web.test/caller", Ct);

        Assert.Equal(0L, crawled);
        Assert.Equal(first, again);
        Assert.Equal(await SubjectAsync(host, both[0].Token), await SubjectAsync(host, both[1].Token));
        Assert.Equal(2L, await GuestRowsAsync(db, "web_client = 'funnel'"));
        Assert.Equal("Guest", kept);
    }

    [Fact]
    public async Task A_webs_guest_signs_out_here_alone_leaving_the_providers_own_sign_in()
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

        var token = await browser.GetStringAsync("https://web.test/form", Ct);
        using var signedOut = await browser.PostAsync("https://web.test" + LeveeSignIn.SignOutPath, new FormUrlEncodedContent(
            [KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("returnUrl", "/anyone")]), Ct);
        // The provider's own sign-in on this browser is untouched: a client asking is answered at once.
        using var provider = await Client(host).GetAsync(Authorization.New().Url, Ct);
        using var stillThere = await browser.GetAsync(Authorization.New().Url.Replace("state=s", "state=t", StringComparison.Ordinal), Ct);

        Assert.Equal(("https://web.test/anyone", "no one"), (signedOut.RequestMessage!.RequestUri!.ToString(), await signedOut.Content.ReadAsStringAsync(Ct)));
        Assert.DoesNotContain(sites.Visited, at => at.AbsolutePath.Contains("endsession", StringComparison.Ordinal));
        Assert.Equal(0L, await OwnerScalarAsync(db, $"select count(*) from identity.\"OpenIddictAuthorizations\" where \"Subject\" = '{guest}' and \"Status\" = 'valid'"));
        Assert.Equal("https://web.test/signin-oidc", stillThere.RequestMessage!.RequestUri!.GetLeftPart(UriPartial.Path));
    }

    [Fact]
    public async Task A_guest_the_provider_started_signs_out_here_alone_leaving_a_person_who_signed_in_at_the_provider_since()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, m => Guests(m.Passwords()));
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        var sites = new TwoSites(host, web);
        using var browser = new HttpClient(sites) { BaseAddress = new Uri("https://localhost/") };
        using var started = await browser.GetAsync("https://web.test" + LeveeSignIn.GuestPath + "?returnUrl=/me", Ct);
        var guest = await SubjectAsync(host, await started.Content.ReadAsStringAsync(Ct));
        await UserAsync(host, "lee@example.test", "Correct-horse-12");
        await PasswordAsync(browser, "lee@example.test", "Correct-horse-12", followed: true);

        var token = await browser.GetStringAsync("https://web.test/form", Ct);
        using var signedOut = await browser.PostAsync("https://web.test" + LeveeSignIn.SignOutPath, new FormUrlEncodedContent(
            [KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("returnUrl", "/anyone")]), Ct);
        using var stillThere = await browser.GetAsync(Authorization.New().Url.Replace("state=s", "state=t", StringComparison.Ordinal), Ct);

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
        start.Headers.Add("Idempotency-Key", Guid.CreateVersion7().ToString());
        start.Headers.Add("RequestVerificationToken", before);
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

    [GeneratedRegex("<a href=\"([^\"]+)\">Finish signing in</a>")]
    private static partial Regex FinishSigningIn();

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    public async Task A_merge_that_didnt_finish_is_finished_by_the_failure_pages_try_whether_or_not_the_guests_session_outlived_it(bool refreshDue, bool expired,
        bool fromTheApp)
    {
        var db = await DatabaseAsync();
        // Expiring, its tokens live seconds, on the clock both sites share: the web's challenge says when it began, which the provider checks.
        await using var host = await HostAsync(db, Guests, identity: expired ? o => o.AccessTokenLifetime = TimeSpan.FromSeconds(4) : null);
        var (web, _) = await WebAsync(host, recheck: refreshDue ? TimeSpan.Zero : TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        var (_, guestToken) = await StartAsync(browser);
        var guest = await SubjectAsync(host, guestToken);
        var address = Address();
        Outbox.FailingOnce[guest] = true;

        using var failed = await WebCodeSignInAsync(browser, address, start: fromTheApp ? "/join" : null);
        var page = await failed.Content.ReadAsStringAsync(Ct);
        // Not yet expired, the session is still the guest's while its merge is undecided.
        var meanwhile = refreshDue || expired ? null : await browser.GetStringAsync("https://web.test/caller", Ct);
        // Its token expired meanwhile, the provider still asking to be asked again: the session is kept, and the try starts from
        // the web's sign-in all the same.
        if (expired)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), Ct);
            using var refused = await browser.GetAsync("https://web.test/caller", Ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            // A form's post goes back to its page once the sign-in is finished, never to where it posted.
            using var form = new HttpRequestMessage(HttpMethod.Post, "https://web.test/checked") { Headers = { Referrer = new Uri("https://web.test/caller?tab=2") } };
            using var posted = await browser.SendAsync(form, Ct);
            Assert.Equal("/_levee/sign-in?returnUrl=%2Fcaller%3Ftab%3D2",
                System.Net.WebUtility.HtmlDecode(FinishSigningIn().Match(await posted.Content.ReadAsStringAsync(Ct)).Groups[1].Value));
        }
        using var tried = await browser.GetAsync("https://web.test" + System.Net.WebUtility.HtmlDecode(TryAgain().Match(page).Groups[1].Value), Ct);
        // Tried again at the app's own page, which the session can't reach just now: the page offers to finish the sign-in.
        using var retried = fromTheApp
            ? await browser.GetAsync("https://web.test" + System.Net.WebUtility.HtmlDecode(FinishSigningIn().Match(await tried.Content.ReadAsStringAsync(Ct)).Groups[1].Value), Ct)
            : null;
        // Asked to sign in afresh, the guest still bound to it.
        var at = (retried ?? tried).RequestMessage!.RequestUri!;
        Assert.Equal("/Identity/Account/Login", at.AbsolutePath);
        using var sent = await SendCodeAsync(browser, address, System.Web.HttpUtility.ParseQueryString(at.Query)["ReturnUrl"]!);
        using var signedIn = await VerifyAsync(browser, address);

        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        Assert.Equal(fromTheApp ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK, tried.StatusCode);
        // Nothing of the person's was written: the browser is still the guest until the merge is done.
        Assert.Equal(refreshDue || expired ? null : "Guest", meanwhile);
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
    public async Task A_webs_guest_whose_merge_the_apps_operation_refuses_is_kept_undecided_and_the_person_isnt_signed_in()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        var sites = new TwoSites(host, web);
        using var browser = new HttpClient(sites) { BaseAddress = new Uri("https://localhost/") };
        var (_, guestToken) = await StartAsync(browser);
        var guest = await SubjectAsync(host, guestToken);
        Outbox.RefusingWork[guest] = true;

        using var refused = await WebCodeSignInAsync(browser, Address());
        // The person's sign-in at the provider is theirs still, which another client shares: nothing the refusal revoked ended it.
        sites.Stop = at => at.AbsoluteUri.StartsWith(Web, StringComparison.Ordinal);
        using var another = await browser.GetAsync(Authorization.New().Url, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.StartsWith(Web, another.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal("Guest", await browser.GetStringAsync("https://web.test/caller", Ct));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(Client(host), "identity.whoami", new { }, await AccessAsync(browser))).Status);
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(guest, StringComparison.Ordinal));
        using var scope = host.Services.CreateScope();
        var row = await scope.ServiceProvider.GetRequiredService<GuestStore>().FindAsync(guest, Ct);
        Assert.Equal((true, null), (row!.Live, row.Member));
    }

    /// <summary>The provider's token endpoint failing a web's refresh, while <see cref="Down"/>, and nothing else.</summary>
    private sealed class RefreshesDown(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public bool Down { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Down && request.RequestUri!.AbsolutePath.EndsWith("/connect/token", StringComparison.Ordinal)
                && (await request.Content!.ReadAsStringAsync(cancellationToken)).Contains("grant_type=refresh_token", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            return await base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>
    /// A sign-in carrying one guest that comes back to a browser now holding another's session, kept though its refresh
    /// couldn't be made: that session is read as the browser sent it, offered no sign-in of the other's, and never written over.
    /// </summary>
    [Fact]
    public async Task A_sign_in_carrying_one_guest_comes_back_to_anothers_session_kept_unrefreshed_and_writes_nothing_over_it()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests, identity: o => o.AccessTokenLifetime = TimeSpan.FromSeconds(4));
        RefreshesDown? provider = null;
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel", backchannel: h => provider = new RefreshesDown(h));
        await using var _web = web;
        var sites = new TwoSites(host, web);
        using var browser = new HttpClient(sites) { BaseAddress = new Uri("https://localhost/") };
        var first = await SubjectAsync(host, (await StartAsync(browser)).Token);
        using var login = await browser.GetAsync("https://web.test" + LeveeSignIn.SignInPath + "?returnUrl=%2Fcaller", Ct);
        var back = System.Web.HttpUtility.ParseQueryString(login.RequestMessage!.RequestUri!.Query)["ReturnUrl"]!;
        // Another tab's guest, its session's cookies over the first's; the first gone meanwhile.
        using var tab = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        var second = await SubjectAsync(host, (await StartAsync(tab)).Token);
        foreach (var cookie in (await tab.GetStringAsync("https://web.test/cookie", Ct)).Split("; ").Where(c => c.StartsWith(".Levee.Session.", StringComparison.Ordinal)))
        {
            sites.Put(new Uri("https://web.test/"), cookie + "; path=/");
        }
        await OwnerAsync(db, $"delete from identity.levee_guests where subject = '{first}'");
        await Task.Delay(TimeSpan.FromSeconds(5), Ct);
        provider!.Down = true;

        using var refused = await browser.GetAsync("https://web.test/anyone", Ct);
        var address = Address();
        using var sent = await SendCodeAsync(browser, address, back);
        using var signedIn = await VerifyAsync(browser, address);
        provider.Down = false;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.DoesNotMatch(FinishSigningIn(), await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.BadRequest, signedIn.StatusCode);
        Assert.Equal(second, await SubjectAsync(host, await browser.GetStringAsync("https://web.test/anyone", Ct)));
    }

    /// <summary>
    /// A web's guest whose token expires while its merge is decided and in flight: another tab's request is refused, the
    /// provider asking to be asked again, and the session kept, so once the app refuses the merge the same guest goes on.
    /// </summary>
    [Fact]
    public async Task A_webs_guest_whose_token_expires_while_its_merge_is_undecided_keeps_its_session_and_goes_on_once_the_merge_is_refused()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel", services: s => s.AddSingleton<TimeProvider>(clock));
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        var (_, guestToken) = await StartAsync(browser);
        var guest = await SubjectAsync(host, guestToken);
        var gate = Outbox.Gated[guest] = new();
        HttpResponseMessage meanwhile;
        HttpResponseMessage refused;

        try
        {
            var signingIn = WebCodeSignInAsync(browser, Address());
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            clock.Advance(TimeSpan.FromMinutes(16));
            meanwhile = await browser.GetAsync("https://web.test/caller", Ct);
            Outbox.RefusingWork[guest] = true;
            gate.Released.SetResult();
            refused = await signingIn;
        }
        finally
        {
            gate.Released.TrySetResult();
            Outbox.Gated.TryRemove(guest, out _);
            Outbox.RefusingWork.TryRemove(guest, out _);
        }
        using var _meanwhile = meanwhile;
        using var _refused = refused;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, meanwhile.StatusCode);
        Assert.False(meanwhile.Headers.Contains("Set-Cookie"));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("Guest", await browser.GetStringAsync("https://web.test/caller", Ct));
        Assert.Equal(guest, await SubjectAsync(host, await AccessAsync(browser)));
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(guest, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_browser_holding_another_webs_guest_and_this_webs_moves_only_this_ones_into_the_person_who_signs_in_here()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        // Another web's guest, started in this browser through the provider: that web holds it.
        var other = await GuestAsync(Client(host));
        var otherGuest = await SubjectAsync(host, Access(other));
        var (_, guestToken) = await StartAsync(browser);
        var guest = await SubjectAsync(host, guestToken);

        using var signedIn = await WebCodeSignInAsync(browser, Address());

        var person = await SubjectAsync(host, await AccessAsync(browser));
        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{person}"]);
        // The other web's guest is that web's to move, at its own sign-in: it goes on as it was.
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(otherGuest + "->", StringComparison.Ordinal));
        Assert.True((await RefreshAsync(Client(host), other)).TryGetProperty("access_token", out _));
    }

    [Fact]
    public async Task A_browser_started_guest_signs_in_from_the_webs_own_sign_in_path_as_it_did_and_is_merged_into_the_person()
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
        var person = await SubjectAsync(host, await AccessAsync(browser));
        Assert.NotEqual(guest, person);
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{person}"]);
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

    [Fact]
    public async Task A_webs_guest_signing_in_by_a_mailbox_another_account_holds_spelled_otherwise_is_kept_and_merged_nowhere()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        var (final, medial) = Confusable();
        await PersonAsync(db, medial);
        var guest = await SubjectAsync(host, (await StartAsync(browser)).Token);

        using var refused = await WebCodeSignInAsync(browser, final);

        Assert.Equal("/Identity/Account/Code", refused.RequestMessage!.RequestUri!.AbsolutePath);
        Assert.Contains(NotHere, await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal("Guest", await browser.GetStringAsync("https://web.test/caller", Ct));
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(guest, StringComparison.Ordinal));
        Assert.NotNull(await FindAsync(host, guest));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_sign_in_started_with_no_one_that_comes_back_to_a_guest_another_tab_made_keeps_the_guest_and_its_try_merges_it(bool refreshDue)
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: refreshDue ? TimeSpan.Zero : TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        var address = Address();
        using var login = await browser.GetAsync("https://web.test" + LeveeSignIn.SignInPath + "?returnUrl=%2Fcaller", Ct);
        var back = System.Web.HttpUtility.ParseQueryString(login.RequestMessage!.RequestUri!.Query)["ReturnUrl"]!;

        // Another tab makes the visitor a guest while the sign-in is at the provider.
        var (_, token) = await StartAsync(browser);
        var guest = await SubjectAsync(host, token);
        using var sent = await SendCodeAsync(browser, address, back);
        using var refused = await VerifyAsync(browser, address);
        var page = await refused.Content.ReadAsStringAsync(Ct);
        // Read as the browser sent it, never refreshed: no renewal of the guest's cookie rides on the refusal.
        var renewed = refused.Headers.TryGetValues("Set-Cookie", out var set) && set.Any(c => c.StartsWith(".Levee.Session.", StringComparison.Ordinal));
        var kept = await SubjectAsync(host, await browser.GetStringAsync("https://web.test/anyone", Ct));
        using var retried = await browser.GetAsync("https://web.test" + WebUtility.HtmlDecode(TryAgain().Match(page).Groups[1].Value), Ct);
        // Asked to sign in afresh, the guest bound to it now.
        var at = retried.RequestMessage!.RequestUri!;
        using var resent = await SendCodeAsync(browser, address, System.Web.HttpUtility.ParseQueryString(at.Query)["ReturnUrl"]!);
        using var signedIn = await VerifyAsync(browser, address);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.False(renewed);
        // Still the guest, its token refreshed where one was due.
        Assert.Equal(guest, kept);
        Assert.Equal("/Identity/Account/Login", at.AbsolutePath);
        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
        var person = await SubjectAsync(host, await AccessAsync(browser));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{person}"]);
    }

    [Fact]
    public async Task A_page_whose_sign_in_comes_back_to_a_guest_made_meanwhile_keeps_it_and_the_persons_provider_session_for_every_other_client()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        var sites = new TwoSites(host, web);
        using var browser = new HttpClient(sites) { BaseAddress = new Uri("https://localhost/") };
        var address = Address();
        // Signed in at the provider already, for another of its clients.
        var authorization = Authorization.New();
        using var first = await browser.GetAsync(authorization.Url, Ct);
        sites.Stop = u => u.AbsolutePath == "/signin-oidc" && u.Query.Contains("state=s", StringComparison.Ordinal);
        using var sentFirst = await SendCodeAsync(browser, address, System.Web.HttpUtility.ParseQueryString(first.RequestMessage!.RequestUri!.Query)["ReturnUrl"]!);
        using var code = await VerifyAsync(browser, address);
        sites.Stop = null;
        var other = await RedeemAsync(browser, authorization, code);
        var person = await SubjectAsync(host, Access(other));
        string? guest = null;
        sites.Before = (u => u.Host == "web.test" && u.AbsolutePath == "/signin-oidc", async () => guest = await SubjectAsync(host, (await StartAsync(browser)).Token));
        while (sites.Visited.TryDequeue(out _))
        {
        }

        // The page asks for a sign-in, the provider answers at once from the session it has, and another tab made a guest meanwhile.
        using var refused = await browser.GetAsync("https://web.test/caller", Ct);
        var page = await refused.Content.ReadAsStringAsync(Ct);
        var askedNoOne = sites.Visited.All(u => u.AbsolutePath != "/Identity/Account/Login");
        var stillGuest = await browser.GetStringAsync("https://web.test/caller", Ct);
        var refreshed = await TokenAsync(browser, ("grant_type", "refresh_token"), ("refresh_token", other.GetProperty("refresh_token").GetString()!),
            ("client_id", "web"), ("client_secret", "web-secret"));
        var again = WebUtility.HtmlDecode(TryAgain().Match(page).Groups[1].Value);
        using var retried = await browser.GetAsync("https://web.test" + again, Ct);
        var at = retried.RequestMessage!.RequestUri!;
        using var sent = await SendCodeAsync(browser, address, System.Web.HttpUtility.ParseQueryString(at.Query)["ReturnUrl"]!);
        using var signedIn = await VerifyAsync(browser, address);

        Assert.True(askedNoOne, "The provider asked again: the sign-in didn't reuse the person's session there.");
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("Guest", stillGuest);
        // Nothing revoked: the session the person had at the provider still refreshes for its other client.
        Assert.True(refreshed.TryGetProperty("access_token", out _), refreshed.ToString());
        // The page answers the guest without asking for a sign-in, so its try is a sign-in to it, which carries the guest.
        Assert.Equal(LeveeSignIn.SignInPath + "?returnUrl=%2Fcaller", again);
        Assert.Equal("/Identity/Account/Login", at.AbsolutePath);
        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
        Assert.Equal(person, await SubjectAsync(host, await AccessAsync(browser)));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{person}"]);
    }

    [Fact]
    public async Task A_sign_in_started_with_no_one_leaves_a_lapsed_guests_merge_to_its_try()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.Zero, client: "funnel");
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        var (address, earlier) = (Address(), Address());
        // One tab begins a sign-in with no one here.
        using var login = await browser.GetAsync("https://web.test" + LeveeSignIn.SignInPath + "?returnUrl=%2Fcaller", Ct);
        var back = System.Web.HttpUtility.ParseQueryString(login.RequestMessage!.RequestUri!.Query)["ReturnUrl"]!;

        // Another makes a guest and signs it in, its merge not finishing, and the guest's session ends as it's next asked.
        var guest = await SubjectAsync(host, (await StartAsync(browser)).Token);
        Outbox.FailingOnce[guest] = true;
        using var unmerged = await WebCodeSignInAsync(browser, address);
        using var sent = await SendCodeAsync(browser, earlier, back);
        using var refused = await VerifyAsync(browser, earlier);
        var page = await refused.Content.ReadAsStringAsync(Ct);
        using var retried = await browser.GetAsync("https://web.test" + WebUtility.HtmlDecode(TryAgain().Match(page).Groups[1].Value), Ct);
        var at = retried.RequestMessage!.RequestUri!;
        using var resent = await SendCodeAsync(browser, address, System.Web.HttpUtility.ParseQueryString(at.Query)["ReturnUrl"]!);
        using var signedIn = await VerifyAsync(browser, address);

        Assert.Equal(HttpStatusCode.BadGateway, unmerged.StatusCode);
        // The earlier sign-in writes nothing: the merge still to finish is the one its try carries.
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("/Identity/Account/Login", at.AbsolutePath);
        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
        var person = await SubjectAsync(host, await AccessAsync(browser));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{person}"]);
    }
}
