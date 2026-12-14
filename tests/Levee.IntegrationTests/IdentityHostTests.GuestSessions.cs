using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Levee.Identity;
using Levee.Identity.Pages.Account;
using Levee.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Levee.IntegrationTests;

/// <summary>
/// A guest's session and its merge compete for one transition in the guest's turn: whatever replaces or discards the
/// browser's guest (another guest's link or handoff, a sign-out, a revocation, a web's link) ends its session there, refused
/// while a merge of it is decided and unresolved, and a merge is decided only while the session that carried it holds; so a
/// refused merge leaves the browser its guest whichever response arrives first.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>The web's backchannel, its first call to end a guest's session held at <see cref="Gate"/>.</summary>
    private sealed class EndsHeld(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public Outbox.Gate Gate { get; } = new();

        public bool Armed { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Armed && request.RequestUri!.AbsolutePath.EndsWith("/" + GuestMerges.EndPath, StringComparison.Ordinal))
            {
                Armed = false;
                Gate.Entered.SetResult();
                await Gate.Released.Task;
            }
            return await base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>The web's backchannel, its next refresh answered as if it arrived <see cref="By"/> later on the web's clock.</summary>
    private sealed class LateRefresh(HttpMessageHandler inner, FakeTimeProvider clock) : DelegatingHandler(inner)
    {
        public TimeSpan? By { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var refresh = request.RequestUri!.AbsolutePath.EndsWith("/connect/token", StringComparison.Ordinal)
                && (await request.Content!.ReadAsStringAsync(cancellationToken)).Contains("grant_type=refresh_token", StringComparison.Ordinal);
            var answer = await base.SendAsync(request, cancellationToken);
            if (refresh && By is { } by)
            {
                By = null;
                clock.Advance(by);
            }
            return answer;
        }
    }

    [Fact]
    public async Task A_webs_guest_whose_refresh_is_answered_after_its_token_expired_is_refused_once_and_goes_on_as_the_same_guest()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        LateRefresh? late = null;
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel", services: s => s.AddSingleton<TimeProvider>(clock),
            backchannel: h => late = new LateRefresh(h, clock));
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        var guest = await SubjectAsync(host, (await StartAsync(browser)).Token);
        clock.Advance(TimeSpan.FromMinutes(6));
        late!.By = TimeSpan.FromHours(2);

        using var refused = await browser.GetAsync("https://web.test/caller", Ct);
        var after = await browser.GetStringAsync("https://web.test/caller", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Equal("Guest", after);
        Assert.Equal(guest, await SubjectAsync(host, await AccessAsync(browser)));
    }

    /// <summary>The provider's end of a guest's session, as a web asks for it.</summary>
    private static async Task<(HttpStatusCode Status, string Answer)> EndAsync(HttpClient http, string idToken, string? replacement = null, string client = "funnel")
    {
        var form = new Dictionary<string, string> { ["client_id"] = client, ["client_secret"] = client + "-secret", ["id_token"] = idToken };
        if (replacement is not null)
        {
            form["replacement"] = replacement;
        }
        using var response = await http.PostAsync(GuestMerges.EndPath, new FormUrlEncodedContent(form), Ct);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return (response.StatusCode, body.TryGetProperty("error", out var error) ? error.GetString()! : body.GetProperty("ended").ToString());
    }

    private static string SessionOf(JsonElement tokens) => IdClaims(tokens).GetProperty(LeveeClaims.SessionId).GetString()!;

    [Fact]
    public async Task A_guests_link_taken_over_the_webs_guest_while_its_merge_is_decided_writes_nothing_and_the_refused_merge_leaves_the_browser_its_guest()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        EndsHeld? ends = null;
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel", backchannel: h => ends = new EndsHeld(h));
        await using var _web = web;
        using var linker = Client(host);
        await GuestAsync(linker);
        var link = await GuestLinkAsync(linker);
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        var guest = await SubjectAsync(host, (await StartAsync(browser)).Token);
        var gate = Outbox.Gated[guest] = new();
        ends!.Armed = true;

        try
        {
            // The link's callback holds its guest's tokens, about to write them over the web's guest; then that guest's merge is
            // decided, its send in flight.
            var resuming = ReturnAsync(browser, link);
            await ends.Gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            var signingIn = WebCodeSignInAsync(browser, Address());
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            ends.Gate.Released.SetResult();
            using var unresumed = await resuming;
            Assert.Equal(HttpStatusCode.BadGateway, unresumed.StatusCode);

            Outbox.RefusingWork[guest] = true;
            gate.Released.SetResult();
            using var refused = await signingIn;
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
        finally
        {
            ends.Gate.Released.TrySetResult();
            gate.Released.TrySetResult();
            Outbox.Gated.TryRemove(guest, out _);
            Outbox.RefusingWork.TryRemove(guest, out _);
        }

        Assert.Equal("Guest", await browser.GetStringAsync("https://web.test/caller", Ct));
        Assert.Equal(guest, await SubjectAsync(host, await AccessAsync(browser)));
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(guest, StringComparison.Ordinal));
        Assert.Equal(0L, await CountAsync(db, $"select count(*) from identity.levee_ended_sessions where subject = '{guest}'"));
    }

    [Fact]
    public async Task A_web_guests_session_ends_once_in_its_turn_a_replacement_of_it_goes_on_and_no_decision_it_carried_is_made_after()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, m => Guests(m.Passwords()));
        using var api = Client(host);
        var member = await UserAsync(host, $"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        var (_, replaced) = await WebGuestAsync(api);
        var (_, signedOut) = await WebGuestAsync(api);
        var (_, deciding) = await WebGuestAsync(api);
        var (_, elsewhere) = await WebGuestAsync(api, client: "funnel");
        var decided = await SubjectAsync(host, Access(deciding));
        var subject = await SubjectAsync(host, Access(replaced));
        using var scope = host.Services.CreateScope();
        var guests = scope.ServiceProvider.GetRequiredService<GuestStore>();

        var first = await EndAsync(api, replaced.GetProperty("id_token").GetString()!, replacement: "incoming");
        var again = await EndAsync(api, replaced.GetProperty("id_token").GetString()!, replacement: "incoming");
        var competing = await EndAsync(api, replaced.GetProperty("id_token").GetString()!, replacement: "competing");
        var revokedAfter = await EndAsync(api, replaced.GetProperty("id_token").GetString()!);
        var outright = await EndAsync(api, signedOut.GetProperty("id_token").GetString()!);
        var over = await EndAsync(api, signedOut.GetProperty("id_token").GetString()!, replacement: "incoming");
        GuestRow pending;
        await using (var turn = await guests.TurnAsync(decided, Ct))
        {
            pending = (await turn!.DecideAsync(member, "password:" + member, null, Ct)).Decided!;
        }
        var whilePending = await EndAsync(api, deciding.GetProperty("id_token").GetString()!);
        await using (var turn = await guests.TurnAsync(decided, Ct))
        {
            Assert.True(await turn!.UndecideAsync(pending, Ct));
        }
        var undone = await EndAsync(api, deciding.GetProperty("id_token").GetString()!);
        var anotherClient = await EndAsync(api, elsewhere.GetProperty("id_token").GetString()!, client: "web");
        (GuestRow? Decided, bool Here, bool Ended) carried;
        await using (var turn = await guests.TurnAsync(subject, Ct))
        {
            carried = await turn!.DecideAsync(member, "password:" + member, SessionOf(replaced), Ct);
        }

        Assert.Equal((HttpStatusCode.OK, "True"), first);
        Assert.Equal((HttpStatusCode.OK, "True"), again);
        // Only the successor recorded is let write over the browser's credential; an outright end is the session's end alone.
        Assert.Equal((HttpStatusCode.Conflict, "guest_ended"), competing);
        Assert.Equal((HttpStatusCode.OK, "True"), revokedAfter);
        Assert.Equal((HttpStatusCode.OK, "True"), outright);
        Assert.Equal((HttpStatusCode.Conflict, "guest_ended"), over);
        Assert.Equal((HttpStatusCode.Conflict, "guest_pending"), whilePending);
        Assert.Equal((HttpStatusCode.OK, "True"), undone);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), anotherClient);
        Assert.Equal((null, false, true), carried);
        Assert.Equal((true, null), ((await guests.FindAsync(subject, Ct))!.Live, (await guests.FindAsync(subject, Ct))!.Member));
        // Its tokens end with it: the web's refresh is refused, never a merge of it decided by them.
        Assert.Equal("invalid_grant", Error(await RefreshedAsync(api, replaced, "funnel")));
    }

    [Fact]
    public async Task A_gone_guests_session_is_replaced_only_by_the_successor_recorded_however_many_ask_at_once()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        using var api = Client(host);
        var (_, gone) = await WebGuestAsync(api);
        var subject = await SubjectAsync(host, Access(gone));
        await OwnerScalarAsync(db, $"update identity.levee_guests set promoted_at = now(), deleted_at = now() where subject = '{subject}'");
        var id = gone.GetProperty("id_token").GetString()!;

        var replays = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => EndAsync(Client(host), id, replacement: "incoming")));
        var competing = await EndAsync(api, id, replacement: "competing");
        var outright = await EndAsync(api, id);

        Assert.All(replays, r => Assert.Equal((HttpStatusCode.OK, "True"), r));
        Assert.Equal((HttpStatusCode.Conflict, "guest_ended"), competing);
        Assert.Equal((HttpStatusCode.OK, "True"), outright);
        Assert.Equal("incoming", await OwnerScalarAsync(db, $"select replaced_by from identity.levee_ended_sessions where subject = '{subject}'"));
    }

    /// <summary>The web's session cookie as the browser holds it, each of its chunks.</summary>
    private static async Task<string[]> SessionCookieAsync(HttpClient browser) =>
        [.. (await browser.GetStringAsync("https://web.test/cookie", Ct)).Split("; ").Where(c => c.StartsWith(".Levee.Session.", StringComparison.Ordinal)).Order()];

    [Fact]
    public async Task A_guests_link_whose_callback_names_another_successor_than_the_one_recorded_writes_nothing()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel");
        await using var _web = web;
        using var linker = Client(host);
        await GuestAsync(linker);
        var link = await GuestLinkAsync(linker, "/caller");
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        var (_, token) = await StartAsync(browser);
        // Another tab's link replaced the web's guest first, that successor recorded.
        string guest, session;
        using (var scope = host.Services.CreateScope())
        {
            var held = await scope.ServiceProvider.GetRequiredService<OpenIddict.Validation.OpenIddictValidationService>().ValidateAccessTokenAsync(token, Ct);
            (guest, session) = (held.FindFirst("sub")!.Value, held.FindFirst(LeveeClaims.SessionId)!.Value);
            await using var turn = await scope.ServiceProvider.GetRequiredService<GuestStore>().TurnAsync(guest, Ct);
            Assert.True(await turn!.EndSessionAsync(session, "another-tabs", Ct));
        }
        var before = await SessionCookieAsync(browser);

        using var resumed = await ReturnAsync(browser, link);

        Assert.Equal(HttpStatusCode.BadGateway, resumed.StatusCode);
        Assert.Equal(before, await SessionCookieAsync(browser));
        Assert.Equal(token, await AccessAsync(browser));
    }

    [Fact]
    public async Task The_providers_guest_reopening_its_own_link_past_the_webs_recheck_comes_back_as_itself_without_a_login()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        // Every request refreshes, so the link's way back meets the session it ended as a refused refresh.
        var (web, _) = await WebAsync(host, recheck: TimeSpan.Zero);
        await using var _web = web;
        var sites = new TwoSites(host, web);
        using var browser = new HttpClient(sites) { BaseAddress = new Uri("https://localhost/") };
        using var started = await browser.GetAsync("https://web.test" + LeveeSignIn.GuestPath + "?returnUrl=/me", Ct);
        var guest = await SubjectAsync(host, await started.Content.ReadAsStringAsync(Ct));
        var link = await GuestLinkAsync(browser, "/caller");
        sites.Visited.Clear();

        using var returned = await ReturnAsync(browser, link);

        Assert.Equal(("https://web.test/caller", "Guest"), (returned.RequestMessage!.RequestUri!.ToString(), await returned.Content.ReadAsStringAsync(Ct)));
        Assert.Contains(sites.Visited, v => v.AbsolutePath == "/connect/authorize" && v.Query.Contains("levee_guest=resume", StringComparison.Ordinal));
        Assert.DoesNotContain(sites.Visited, v => v.AbsolutePath == "/Identity/Account/Login");
        Assert.Equal(guest, await SubjectAsync(host, await AccessAsync(browser)));
    }

    [Fact]
    public async Task A_person_signing_in_over_the_providers_guest_whose_provider_cookie_lapsed_takes_its_work_and_a_refused_merge_keeps_it()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5));
        await using var _web = web;
        var sites = new TwoSites(host, web);
        using var browser = new HttpClient(sites) { BaseAddress = new Uri("https://localhost/") };
        using var started = await browser.GetAsync("https://web.test" + LeveeSignIn.GuestPath + "?returnUrl=/me", Ct);
        var guest = await SubjectAsync(host, await started.Content.ReadAsStringAsync(Ct));
        sites.Drop(new Uri("https://localhost/"));
        var address = Address();

        Outbox.RefusingWork[guest] = true;
        try
        {
            using var refused = await WebCodeSignInAsync(browser, address);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
        finally
        {
            Outbox.RefusingWork.TryRemove(guest, out _);
        }
        Assert.Equal("Guest", await browser.GetStringAsync("https://web.test/caller", Ct));
        Assert.Equal(guest, await SubjectAsync(host, await AccessAsync(browser)));
        using var signedIn = await WebCodeSignInAsync(browser, address);

        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
        var person = await SubjectAsync(host, await AccessAsync(browser));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{person}"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_sign_in_coming_back_to_the_providers_guest_held_since_writes_nothing_and_its_try_takes_the_guests_work(bool guestStart)
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5));
        await using var _web = web;
        var sites = new TwoSites(host, web);
        using var browser = new HttpClient(sites) { BaseAddress = new Uri("https://localhost/") };
        using var other = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        using var started = await other.GetAsync("https://web.test" + LeveeSignIn.GuestPath + "?returnUrl=/me", Ct);
        var guest = await SubjectAsync(host, await started.Content.ReadAsStringAsync(Ct));
        var held = await SessionCookieAsync(other);
        // The sign-in (a person's, or a guest's start) began with no one here; another tab's guest is the browser's by the time
        // it comes back.
        sites.Before = (at => at.AbsolutePath == "/signin-oidc", () =>
        {
            foreach (var chunk in held)
            {
                sites.Put(new Uri("https://web.test/"), chunk + "; path=/");
            }
            return Task.CompletedTask;
        });
        var address = Address();

        using var refused = guestStart
            ? await browser.GetAsync("https://web.test" + LeveeSignIn.GuestPath + "?returnUrl=/caller", Ct)
            : await WebCodeSignInAsync(browser, address);
        var unchanged = await SessionCookieAsync(browser);
        var again = TryAgain().Match(await refused.Content.ReadAsStringAsync(Ct)).Groups[1].Value;
        using var signedIn = await WebCodeSignInAsync(browser, address, start: System.Net.WebUtility.HtmlDecode(again));

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(held, unchanged);
        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
        var person = await SubjectAsync(host, await AccessAsync(browser));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{person}"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_guest_swapped_off_a_browser_ends_that_session_of_it_and_a_sign_in_it_carried_decides_nothing(bool byLink)
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        var member = await UserAsync(app, $"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        using var http = Client(app);
        var tokens = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, tokens);
        using var other = Client(app);
        string key;
        if (byLink)
        {
            await GuestAsync(other);
            key = await GuestLinkAsync(other);
        }
        else
        {
            key = (await ProofAsync(other, Access((await GuestGrantAsync(other)).Body))).Proof!;
        }

        using var swapped = byLink ? await ReturnAsync(http, key) : await HandoffAsync(http, NativeAuthorization(), key, go: true);
        using var scope = app.Services.CreateScope();
        (GuestRow? Decided, bool Here, bool Ended) carried;
        await using (var turn = await scope.ServiceProvider.GetRequiredService<GuestStore>().TurnAsync(subject, Ct))
        {
            carried = await turn!.DecideAsync(member, "password:" + member, SessionOf(tokens), Ct);
        }

        Assert.Equal(HttpStatusCode.Redirect, swapped.StatusCode);
        Assert.Equal(1L, await CountAsync(db, $"select count(*) from identity.levee_ended_sessions where subject = '{subject}' and replaced_by is not null"));
        Assert.Equal((null, false, true), carried);
        // The tokens a web took through that session end with it.
        Assert.Equal("invalid_grant", Error(await RefreshedAsync(http, tokens, "web")));
    }

    [Fact]
    public async Task A_guests_cookie_whose_session_ended_is_neither_renewed_nor_deleted()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await HostAsync(db, Guests, services: s => s.AddSingleton<TimeProvider>(clock));
        using var http = Client(app);
        var tokens = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, tokens);
        await OwnerAsync(db, $"insert into identity.levee_ended_sessions (session, subject, ended_at) values ('{SessionOf(tokens)}', '{subject}', now())");
        clock.Advance(TimeSpan.FromDays(20));

        using var page = await http.GetAsync("Identity/Account/Login", Ct);

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Empty(AppCookies(app, page));
    }

    [Fact]
    public async Task A_guests_sign_out_or_revocation_while_its_merge_is_decided_ends_nothing_and_goes_on_once_its_refused()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        var member = await UserAsync(app, $"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        using var http = Client(app);
        var tokens = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, tokens);
        using var native = Client(app);
        var nativeTokens = (await GuestGrantAsync(native)).Body;
        var nativeSubject = await SubjectOfAsync(native, nativeTokens);
        using var scope = app.Services.CreateScope();
        var guests = scope.ServiceProvider.GetRequiredService<GuestStore>();
        async Task<GuestRow> DecideAsync(string guest)
        {
            await using var turn = await guests.TurnAsync(guest, Ct);
            // A proof of its own each: a pending decision holds its proof from any other's.
            return (await turn!.DecideAsync(member, "email:" + Address(), null, Ct)).Decided!;
        }
        async Task UndoAsync(GuestRow decided)
        {
            await using var turn = await guests.TurnAsync(decided.Subject, Ct);
            Assert.True(await turn!.UndecideAsync(decided, Ct));
        }
        async Task<HttpResponseMessage> RevokeAsync() => await native.PostAsync("connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["token"] = nativeTokens.GetProperty("refresh_token").GetString()!, ["token_type_hint"] = "refresh_token", ["client_id"] = "app",
        }), Ct);

        // Read before: the sign-in page finishes a decided merge as it's shown.
        var token = await FormTokenAsync(http, "Identity/Account/Login");
        var browserDecided = await DecideAsync(subject);
        var nativeDecided = await DecideAsync(nativeSubject);
        using var keptOut = await PostTokenAsync(http, token, "Identity/Account/Logout", null, ("ReturnUrl", "/"));
        using var unrevoked = await RevokeAsync();
        await UndoAsync(browserDecided);
        await UndoAsync(nativeDecided);
        Assert.Contains("couldn't be signed out just now", await TextAsync(keptOut), StringComparison.Ordinal);
        Assert.All(AppCookies(app, keptOut), s => Assert.Equal(subject, s));
        Assert.NotEqual(HttpStatusCode.OK, unrevoked.StatusCode);
        Assert.Equal(nativeSubject, await SubjectOfAsync(native,
            await TokenAsync(native, ("grant_type", "refresh_token"), ("refresh_token", nativeTokens.GetProperty("refresh_token").GetString()!), ("client_id", "app"))));
        Assert.Equal(subject, await SubjectOfAsync(http, await GuestAsync(http)));

        using var signedOut = await PostAsync(http, "Identity/Account/Logout", null, ("ReturnUrl", "/"));

        Assert.Equal(HttpStatusCode.Redirect, signedOut.StatusCode);
        Assert.Equal(1L, await CountAsync(db, $"select count(*) from identity.levee_ended_sessions where subject = '{subject}'"));
    }

    /// <summary>
    /// A page that issues a code or spends one, past its first check of the browser's guest (the address's route read), finds the
    /// guest's merge decided since: it issues none, spends none and keeps the browser's flow, so once the merge is refused the
    /// code sent before still signs the guest in.
    /// </summary>
    [Theory]
    [InlineData("second factor")]
    [InlineData("verify")]
    public async Task A_code_page_whose_guests_merge_is_decided_after_its_first_check_leaves_the_code_sent_before_to_merge_it(string page)
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Routed(m.Guests(p => new KeepGuestWork(p.Partition, p.Member)).Passwords(secondFactor: page == "second factor")));
        var (email, password) = ($"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        var account = await UserAsync(app, email, password);
        await ConfirmedAsync(app, account, email);
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        var address = Address();
        using (var sent = await SendCodeAsync(http, address, For("web")))
        {
        }
        var first = Outbox.Last(address);
        var token = await FormTokenAsync(http, "Identity/Account/Login");
        var gated = page == "verify" ? address : email;
        var route = RoutedAddresses.Gated[gated] = new();
        using var scope = app.Services.CreateScope();
        var guests = scope.ServiceProvider.GetRequiredService<GuestStore>();
        GuestRow decided;

        try
        {
            var posting = page == "verify"
                ? VerifyAsync(http, address, first)
                : PostTokenAsync(http, token, "Identity/Account/Login", "Password", ("Name", email), ("Password", password), ("ReturnUrl", For("web")));
            await route.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            await using (var turn = await guests.TurnAsync(subject, Ct))
            {
                decided = (await turn!.DecideAsync(account, "password:" + account, null, Ct)).Decided!;
            }
            route.Released.SetResult();
            using var kept = await posting;
            Assert.Contains("couldn't be kept just now", await TextAsync(kept), StringComparison.Ordinal);
            Assert.False(WritesFlow(kept));
            Assert.Equal(0L, await CodesToAsync(db, email));
        }
        finally
        {
            route.Released.TrySetResult();
            RoutedAddresses.Gated.TryRemove(gated, out _);
        }
        await using (var turn = await guests.TurnAsync(subject, Ct))
        {
            Assert.True(await turn!.UndecideAsync(decided, Ct));
        }
        using var signedIn = await VerifyAsync(http, address, first);

        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{await AccountOfAsync(app, address)}"]);
    }

    /// <summary>
    /// A password sign-up by a code, past its account made, finds the browser's guest's merge decided since: it issues no code,
    /// discards the account it made and keeps the browser's flow, so once the merge is refused the code sent before signs the
    /// guest in.
    /// </summary>
    [Fact]
    public async Task A_sign_up_whose_guests_merge_is_decided_after_its_account_is_made_leaves_the_code_sent_before_to_merge_it()
    {
        var db = await DatabaseAsync();
        var lookups = new UserLookups();
        await using var app = await HostAsync(db, m => Guests(m.Passwords()), services: s => s.AddSingleton(lookups).AddScoped<UserManager<IdentityUser>, MadeUsers>());
        var account = await UserAsync(app, $"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        var address = Address();
        using (var sent = await SendCodeAsync(http, address, For("web")))
        {
        }
        var first = Outbox.Last(address);
        var signingUp = Address();
        using var scope = app.Services.CreateScope();
        var guests = scope.ServiceProvider.GetRequiredService<GuestStore>();
        lookups.Arm(MadeUsers.Made);
        GuestRow decided;

        try
        {
            var registering = PostAsync(http, "Identity/Account/Register", "Password", ("Name", signingUp), ("Password", "Correct-horse-41"), ("ReturnUrl", For("web")));
            await lookups.Gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            await using (var turn = await guests.TurnAsync(subject, Ct))
            {
                decided = (await turn!.DecideAsync(account, "password:" + account, null, Ct)).Decided!;
            }
            lookups.Gate.Released.SetResult();
            using var kept = await registering;
            Assert.Contains("couldn't be kept just now", await TextAsync(kept), StringComparison.Ordinal);
            Assert.False(WritesFlow(kept));
            Assert.Equal(0L, await CodesToAsync(db, signingUp));
        }
        finally
        {
            lookups.Gate.Released.TrySetResult();
        }
        await using (var turn = await guests.TurnAsync(subject, Ct))
        {
            Assert.True(await turn!.UndecideAsync(decided, Ct));
        }
        using var signedIn = await VerifyAsync(http, address, first);

        Assert.Equal(0L, await CountAsync(db, "select count(*) from identity.levee_registrations"));
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{await AccountOfAsync(app, address)}"]);
    }

    /// <summary>Identity's users, the step after an account is made held (<see cref="UserLookups"/>, armed with <see cref="Made"/>).</summary>
    private sealed class MadeUsers(UserLookups lookups, IUserStore<IdentityUser> store, Microsoft.Extensions.Options.IOptions<IdentityOptions> options,
        IPasswordHasher<IdentityUser> hasher, IEnumerable<IUserValidator<IdentityUser>> users, IEnumerable<IPasswordValidator<IdentityUser>> passwords,
        ILookupNormalizer normalizer, IdentityErrorDescriber errors, IServiceProvider services, Microsoft.Extensions.Logging.ILogger<UserManager<IdentityUser>> log)
        : UserManager<IdentityUser>(store, options, hasher, users, passwords, normalizer, errors, services, log)
    {
        public const string Made = "made";

        public override async Task<IdentityResult> CreateAsync(IdentityUser user, string password)
        {
            var made = await base.CreateAsync(user, password);
            await lookups.PassAsync(Made);
            return made;
        }
    }
}
