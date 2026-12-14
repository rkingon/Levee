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
    public async Task A_merge_of_the_webs_guest_begun_after_a_link_marked_its_replacement_finishes_that_replacement_and_moves_nothing()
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
        ends!.Armed = true;

        HttpResponseMessage replaced, merged;
        try
        {
            // The link's callback marked the web's guest and is held asking the provider to end it; a person's sign-in carrying the
            // same guest comes back meanwhile, the app refusing any move of it.
            Outbox.RefusingWork[guest] = true;
            var resuming = ReturnAsync(browser, link);
            await ends.Gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            var signingIn = WebCodeSignInAsync(browser, Address());
            await Task.Delay(500, Ct);
            ends.Gate.Released.SetResult();
            (replaced, merged) = (await resuming, await signingIn);
        }
        finally
        {
            ends.Gate.Released.TrySetResult();
            Outbox.RefusingWork.TryRemove(guest, out _);
        }
        using var _replaced = replaced;
        using var _merged = merged;

        // The replacement the browser asked for first is what happened: the guest's session ended for the link's, and no move of
        // it was ever sent, so no refusal could give it back to a browser that had replaced it.
        Assert.NotEqual(HttpStatusCode.BadGateway, replaced.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, merged.StatusCode);
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(guest, StringComparison.Ordinal));
        Assert.Equal(0L, await CountAsync(db, $"select count(*) from identity.levee_guest_moves where guest = '{guest}' and state <> 'pending'"));
        Assert.Equal(1L, await CountAsync(db, $"select count(*) from identity.levee_ended_sessions where subject = '{guest}' and replaced_by is not null"));
    }

    [Fact]
    public async Task A_web_guests_session_ends_whatever_move_of_it_is_under_way_its_replacement_waits_for_one_and_no_move_begins_over_it()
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
        // A move of a guest under way: its outright end goes on, never waiting; a replacement of it waits for the move.
        await BegunMoveAsync(host, decided, member);
        var replacedWhileMoving = await EndAsync(api, deciding.GetProperty("id_token").GetString()!, replacement: "incoming");
        var whileMoving = await EndAsync(api, deciding.GetProperty("id_token").GetString()!);
        var anotherClient = await EndAsync(api, elsewhere.GetProperty("id_token").GetString()!, client: "web");
        // A move carried by the session replaced begins over nothing: no work moves.
        var store = scope.ServiceProvider.GetRequiredService<GuestMoveStore>();
        var (id, secret) = GuestMoveStore.New();
        await store.RecordAsync(new GuestMove(id, subject, SessionOf(replaced), member, null, Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, "pwd", null,
            "local:/", System.Security.Cryptography.SHA256.HashData(secret), null, null, null, GuestMove.Pending, DateTimeOffset.UtcNow.AddHours(1)), Ct);
        var (_, carried) = await store.BeginAsync(id, scope.ServiceProvider.GetRequiredService<GuestMoves>().Promoter!, Caller.Person, null, Ct);

        Assert.Equal((HttpStatusCode.OK, "True"), first);
        Assert.Equal((HttpStatusCode.OK, "True"), again);
        // Only the successor recorded is let write over the browser's credential; an outright end is the session's end alone.
        Assert.Equal((HttpStatusCode.Conflict, "guest_ended"), competing);
        Assert.Equal((HttpStatusCode.OK, "True"), revokedAfter);
        Assert.Equal((HttpStatusCode.OK, "True"), outright);
        Assert.Equal((HttpStatusCode.Conflict, "guest_ended"), over);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "temporarily_unavailable"), replacedWhileMoving);
        Assert.Equal((HttpStatusCode.OK, "True"), whileMoving);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), anotherClient);
        Assert.Equal(Levee.Identity.Moved.Ended, carried);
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
            Assert.Equal(SessionEnd.Ended, await scope.ServiceProvider.GetRequiredService<GuestStore>().EndSessionAsync(guest, session, "another-tabs", Ct));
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
    public async Task A_guest_swapped_off_a_browser_ends_that_session_of_it_and_a_sign_in_it_carried_moves_nothing(bool byLink)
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
        var store = scope.ServiceProvider.GetRequiredService<GuestMoveStore>();
        var (id, secret) = GuestMoveStore.New();
        await store.RecordAsync(new GuestMove(id, subject, SessionOf(tokens), member, null, Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, "pwd", null,
            "local:/", System.Security.Cryptography.SHA256.HashData(secret), null, null, null, GuestMove.Pending, DateTimeOffset.UtcNow.AddHours(1)), Ct);
        var (_, carried) = await store.BeginAsync(id, scope.ServiceProvider.GetRequiredService<GuestMoves>().Promoter!, Caller.Person, null, Ct);

        Assert.Equal(HttpStatusCode.Redirect, swapped.StatusCode);
        Assert.Equal(1L, await CountAsync(db, $"select count(*) from identity.levee_ended_sessions where subject = '{subject}' and replaced_by is not null"));
        Assert.Equal(Levee.Identity.Moved.Ended, carried);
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

    /// <summary>
    /// A guest's sign-out, or its refresh token's revocation, never waits on a move of it under way: the session ends at once,
    /// and the move, begun before over the session, goes on to whatever its claim says.
    /// </summary>
    [Fact]
    public async Task A_guests_sign_out_or_revocation_while_its_move_is_under_way_ends_its_session_at_once()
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
        await BegunMoveAsync(app, subject, member);
        await BegunMoveAsync(app, nativeSubject, member);

        using var signedOut = await PostAsync(http, "Identity/Account/Logout", null, ("ReturnUrl", "/"));
        using var revoked = await native.PostAsync("connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["token"] = nativeTokens.GetProperty("refresh_token").GetString()!, ["token_type_hint"] = "refresh_token", ["client_id"] = "app",
        }), Ct);

        Assert.Equal(HttpStatusCode.Redirect, signedOut.StatusCode);
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        Assert.Equal(1L, await CountAsync(db, $"select count(*) from identity.levee_ended_sessions where subject = '{subject}'"));
        Assert.Equal(1L, await CountAsync(db, $"select count(*) from identity.levee_ended_sessions where subject = '{nativeSubject}'"));
        Assert.Equal(["moving"], await MovesAsync(app, subject));
    }

    /// <summary>
    /// A code sent and spent while a move of the browser's guest is under way is sent and spent: nothing waits on the move.
    /// The code's sign-in records its own move, whose last step asks to try again while the other's is under way and moves the
    /// guest once it's settled, with no second code.
    /// </summary>
    [Fact]
    public async Task A_code_sent_and_spent_while_the_guests_move_is_under_way_signs_in_once_that_move_settles_with_no_second_code()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        var other = await UserAsync(app, $"bea.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);
        var address = Address();
        var under = await BegunMoveAsync(app, subject, other);
        Outbox.RefusingWork[subject] = true;

        using var sent = await SendCodeAsync(http, address, For("web"));
        using var verified = await VerifyAsync(http, address);
        using var waiting = await MovedAsync(http, verified);
        using (var scope = app.Services.CreateScope())
        {
            Assert.Equal(Levee.Identity.Moved.Abandoned, await scope.ServiceProvider.GetRequiredService<GuestMoves>().SettleAsync(under, Ct));
        }
        Outbox.RefusingWork.TryRemove(subject, out _);
        using var finished = await http.GetAsync(At(verified).PathAndQuery.TrimStart('/'), Ct);

        Assert.Contains("couldn't be finished just now", await TextAsync(waiting), StringComparison.Ordinal);
        Assert.Single(Outbox.Codes[address]);
        Assert.Null(ClientError(finished));
        Assert.StartsWith(Web, finished.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{await AccountOfAsync(app, address)}"]);
        Assert.Equal(["abandoned", "done"], await MovesAsync(app, subject));
    }

    /// <summary>
    /// A password sign-up by a code while a move of the browser's guest is under way makes its account and sends its code:
    /// nothing waits on the move, and its code's sign-in moves the guest once that move is settled.
    /// </summary>
    [Fact]
    public async Task A_sign_up_while_the_guests_move_is_under_way_makes_its_account_and_sends_its_code()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        var other = await UserAsync(app, $"bea.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        var under = await BegunMoveAsync(app, subject, other);
        Outbox.RefusingWork[subject] = true;
        var signingUp = Address();

        using var registered = await PostAsync(http, "Identity/Account/Register", "Password", ("Name", signingUp), ("Password", "Correct-horse-41"), ("ReturnUrl", For("web")));
        using (var scope = app.Services.CreateScope())
        {
            Assert.Equal(Levee.Identity.Moved.Abandoned, await scope.ServiceProvider.GetRequiredService<GuestMoves>().SettleAsync(under, Ct));
        }
        Outbox.RefusingWork.TryRemove(subject, out _);
        using var signedIn = await MovedAsync(http, await VerifyAsync(http, signingUp));

        Assert.Equal(HttpStatusCode.Redirect, registered.StatusCode);
        Assert.Equal(1L, await CodesToAsync(db, signingUp));
        Assert.Null(ClientError(signedIn));
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{await AccountOfAsync(app, signingUp)}"]);
    }
}
