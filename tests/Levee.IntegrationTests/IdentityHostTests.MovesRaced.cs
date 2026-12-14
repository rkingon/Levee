using System.Net;
using System.Text.Json;
using System.Web;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A move's last step raced by the rest of its browser, or answered where the browser never heard: another tab's sign-in, Allow,
/// Deny or sign-out, a lost answer sent again, a decision that changed since. Each settles as the move recorded it.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>The cookies <paramref name="answered"/> set, kept by the browser as if it had heard them.</summary>
    private static void Kept(HttpClient http, HttpResponseMessage answered)
    {
        Assert.True(Jars.TryGetValue(http, out var jar));
        foreach (var set in answered.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
        {
            jar.Put(http.BaseAddress!, set);
        }
    }

    /// <summary>Whether the browser's cookie signs it into the web without a page: a code, rather than the sign-in page.</summary>
    private static async Task<bool> SignsInAsync(HttpClient http)
    {
        using var answered = await http.GetAsync(Authorization.New().Url, Ct);
        return answered.StatusCode == HttpStatusCode.Redirect && answered.Headers.Location!.ToString().StartsWith(Web, StringComparison.Ordinal);
    }

    private static async Task<(string Id, string Email, string Password)> PersonAsync(WebApplication app, string name)
    {
        var (email, password) = ($"{name}.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        var id = await UserAsync(app, email, password);
        await ConfirmedAsync(app, id, email);
        return (id, email, password);
    }

    /// <summary>
    /// Two provider-page sign-ins carrying one guest: the first moves it, the second's Finish finds it gone and signs its person
    /// in alone. A sign-out the browser sent while it still held the guest's cookie ends both people's sign-ins.
    /// </summary>
    [Fact]
    public async Task A_sign_out_sent_holding_the_guest_ends_the_sign_in_its_moved_guest_finished_too()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        var ada = await PersonAsync(app, "ada");
        var bea = await PersonAsync(app, "bea");
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));

        using var first = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", ada.Email), ("Password", ada.Password), ("ReturnUrl", "/"));
        using var second = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", bea.Email), ("Password", bea.Password), ("ReturnUrl", "/"));
        using var moved = await http.GetAsync(At(first).PathAndQuery.TrimStart('/'), Ct);
        // The second's Finish answered after the browser sent its sign-out, with only the guest's cookie then.
        using var gone = await LostAsync(http, () => http.GetAsync(At(second).PathAndQuery.TrimStart('/'), Ct));
        using var beas = Client(app);
        Kept(beas, gone);
        var before = await SignsInAsync(beas);
        using var signedOut = await PostAsync(http, "Identity/Account/Logout", null, ("ReturnUrl", "/"));

        Assert.StartsWith(SignInPages.Finish + "?handler=Complete", moved.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal("/", gone.Headers.Location!.ToString());
        Assert.Equal([bea.Id], AppCookies(app, gone).Where(s => s is not null));
        Assert.True(before);
        Assert.Equal(HttpStatusCode.Redirect, signedOut.StatusCode);
        Assert.False(await SignsInAsync(beas));
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{ada.Id}"]);
    }

    /// <summary>
    /// A web's transfer refused for one person, its answer lost, and asked again once the web signed someone else in: that
    /// person's own move, merged on its own merits, never told the live guest is gone.
    /// </summary>
    [Fact]
    public async Task A_web_transfer_refused_for_one_person_and_asked_again_for_another_is_that_persons_own_move()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        using var api = Client(host);
        var (guest, guestToken) = await WebGuestTokenAsync(api, host);
        var since = Now();
        var ada = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var bea = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var transfer = NewTransfer();

        Outbox.RefusingWork[guest] = true;
        (HttpStatusCode, string) refused;
        try
        {
            refused = await MergeAsync(api, ada, guestToken, guest, transfer, since);
        }
        finally
        {
            Outbox.RefusingWork.TryRemove(guest, out _);
        }
        var again = await MergeAsync(api, bea, guestToken, guest, transfer, since);

        Assert.Equal((HttpStatusCode.Conflict, "guest_refused"), refused);
        Assert.Equal((HttpStatusCode.OK, "True"), again);
        Assert.Equal(["abandoned", "done"], await MovesAsync(host, guest));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{await SubjectAsync(host, bea)}"]);
    }

    /// <summary>A device's code, asked for by <paramref name="cli"/>, and the approval page a sign-in for it returns to.</summary>
    private static async Task<(JsonElement Asked, string Approval)> DeviceCodeAsync(HttpClient device, string cli)
    {
        var asked = await DeviceAsync(device, cli);
        return (asked, $"/{IdentityEndpoints.Verify}?user_code={Uri.EscapeDataString(asked.GetProperty("user_code").GetString()!)}");
    }

    private static async Task<string> DeviceClientAsync(Database db)
    {
        var cli = $"cli-{Guid.CreateVersion7():N}";
        await using var source = NpgsqlDataSource.Create(db.Owner);
        await LeveeIdentitySetup.DeviceClientAsync(source, cli, "Acme CLI", Ct);
        return cli;
    }

    /// <summary>The device's approval page answered: <paramref name="approve"/>, from the tab carrying <paramref name="move"/> or another.</summary>
    private static Task<HttpResponseMessage> ApproveAsync(HttpClient http, string page, string approval, string approve, string? move)
    {
        var form = new Dictionary<string, string>
        {
            ["user_code"] = HttpUtility.ParseQueryString(approval[approval.IndexOf('?', StringComparison.Ordinal)..])["user_code"]!, ["approve"] = approve,
            ["__RequestVerificationToken"] = Antiforgery().Match(page).Groups[1].Value,
        };
        if (move is not null)
        {
            form[GuestMoveFlow.Parameter] = move;
        }
        return http.PostAsync(IdentityEndpoints.Verify, new FormUrlEncodedContent(form), Ct);
    }

    /// <summary>
    /// A device allowed at the end of a sign-in carrying a guest, its move under way, and denied meanwhile from another tab: the
    /// Allow stands, the device waits for it rather than being refused, and is signed in as the person once the move is done.
    /// </summary>
    [Fact]
    public async Task A_device_denied_from_another_tab_while_its_allow_moves_the_guest_is_allowed()
    {
        var db = await DatabaseAsync();
        var cli = await DeviceClientAsync(db);
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        var ada = await PersonAsync(app, "ada");
        using var device = Client(app);
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        var (asked, approval) = await DeviceCodeAsync(device, cli);
        using var signedIn = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", ada.Email), ("Password", ada.Password), ("ReturnUrl", approval));
        var page = await http.GetStringAsync(At(signedIn).PathAndQuery.TrimStart('/'), Ct);
        var gate = Outbox.Gated[subject] = new();

        try
        {
            var allowing = ApproveAsync(http, page, approval, "yes", MoveOf(signedIn));
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            using var denied = await ApproveAsync(http, page, approval, "no", move: null);
            var pending = await PollAsync(device, cli, asked);
            gate.Released.SetResult();
            using var allowed = await allowing;

            Assert.Contains("This device was allowed already.", await TextAsync(denied), StringComparison.Ordinal);
            Assert.Equal("authorization_pending", pending.GetProperty("error").GetString());
            Assert.Equal(HttpStatusCode.Redirect, allowed.StatusCode);
        }
        finally
        {
            gate.Released.TrySetResult();
            Outbox.Gated.TryRemove(subject, out _);
        }
        var tokens = await PollAsync(device, cli, asked);

        Assert.Equal(ada.Id, await SubjectOfAsync(device, tokens));
        Assert.Equal(["done"], await MovesAsync(app, subject));
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{ada.Id}"]);
    }

    /// <summary>
    /// A device's Allow whose move couldn't be settled just now, settled by the sweep before the page is asked again: the guest's
    /// cookie no longer signs anyone in, and the approval page, named by its move, still answers and allows the device.
    /// </summary>
    [Fact]
    public async Task A_device_approval_asked_again_after_its_move_was_done_elsewhere_allows_the_device_without_a_sign_in()
    {
        var db = await DatabaseAsync();
        var cli = await DeviceClientAsync(db);
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        var ada = await PersonAsync(app, "ada");
        using var device = Client(app);
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        var (asked, approval) = await DeviceCodeAsync(device, cli);
        using var signedIn = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", ada.Email), ("Password", ada.Password), ("ReturnUrl", approval));
        var page = await http.GetStringAsync(At(signedIn).PathAndQuery.TrimStart('/'), Ct);
        Outbox.FailingOnce[subject] = true;

        using var unsettled = await ApproveAsync(http, page, approval, "yes", MoveOf(signedIn));
        await ResumedAsync(app);
        using var again = await http.GetAsync(At(signedIn).PathAndQuery.TrimStart('/'), Ct);
        var shown = await again.Content.ReadAsStringAsync(Ct);
        using var allowed = await ApproveAsync(http, shown, approval, "yes", MoveOf(signedIn));
        var tokens = await PollAsync(device, cli, asked);

        Assert.Contains("couldn't be finished just now", await TextAsync(unsettled), StringComparison.Ordinal);
        Assert.Equal(["done"], await MovesAsync(app, subject));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Contains("Acme CLI", shown, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, allowed.StatusCode);
        Assert.Equal(ada.Id, await SubjectOfAsync(device, tokens));
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{ada.Id}"]);
    }

    /// <summary>
    /// A consent allowed at the end of a sign-in carrying a guest, its answer lost: sent again after the app's decision turned
    /// against the client, it's the same Allow, its one grant, the decision not asked again; for another partition it's refused;
    /// and once that grant is revoked, sent again, it's refused and grants nothing.
    /// </summary>
    [Fact]
    public async Task A_consents_allow_sent_again_is_its_own_grant_as_admitted_and_never_another()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, methods: m =>
        {
            Guests(m.Passwords());
            Decided(m);
        });
        using var http = Connector(app);
        var ada = await PersonAsync(app, "ada");
        await MemberAsync(db, "acme", ada.Id, "owner");
        await MemberAsync(db, "globex", ada.Id, "owner");
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        var flow = Start();
        using var first = await http.GetAsync(flow.Authorize, Ct);
        var back = HttpUtility.ParseQueryString(At(first).Query)["ReturnUrl"]!;
        using var signedIn = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", ada.Email), ("Password", ada.Password), ("ReturnUrl", back));
        using var asked = await http.GetAsync(At(signedIn).PathAndQuery.TrimStart('/'), Ct);
        var form = new Dictionary<string, string>();
        // The consent page, as the browser reads it: once to answer, and again once that answer was lost (its form's token the
        // guest's, which no longer signs anyone in).
        async Task ReadAsync()
        {
            var page = await http.GetStringAsync(asked.Headers.Location!.ToString().TrimStart('/'), Ct);
            form = Hidden().Matches(page).ToDictionary(m => WebUtility.HtmlDecode(m.Groups[1].Value), m => WebUtility.HtmlDecode(m.Groups[2].Value));
            form["levee_decision"] = "allow";
        }
        Task<HttpResponseMessage> AllowAsync(string partition = "acme") =>
            http.PostAsync("connect/authorize", new FormUrlEncodedContent(new Dictionary<string, string>(form) { ["levee_partition"] = partition }), Ct);
        Task<object?> GrantsAsync(string status = "") => OwnerScalarAsync(db,
            $"select count(*) from identity.\"OpenIddictAuthorizations\" where \"Subject\" = '{ada.Id}' {(status.Length > 0 ? $"and \"Status\" = '{status}'" : "")}");

        await ReadAsync();
        using var lost = await LostAsync(http, () => AllowAsync());
        await ReadAsync();
        using var elsewhere = await AllowAsync("globex");
        var decisions = Staffing.Asked[ada.Id].Count;
        Staffing.RefusedClients[ClientId] = true;
        HttpResponseMessage replayed;
        try
        {
            replayed = await LostAsync(http, () => AllowAsync());
        }
        finally
        {
            Staffing.RefusedClients.TryRemove(ClientId, out _);
        }
        using var _replayed = replayed;
        var grantsThen = await GrantsAsync();
        await OwnerScalarAsync(db, $"update identity.\"OpenIddictAuthorizations\" set \"Status\" = 'revoked' where \"Subject\" = '{ada.Id}'");
        using var revoked = await AllowAsync();

        Assert.NotNull(Returned(lost)["code"]);
        Assert.Equal("access_denied", Returned(elsewhere)["error"]);
        Assert.True(Returned(replayed)["code"] is not null, replayed.Headers.Location!.ToString());
        Assert.Equal(decisions, Staffing.Asked[ada.Id].Count);
        Assert.Equal(1L, grantsThen);
        Assert.Equal("access_denied", Returned(revoked)["error"]);
        Assert.Equal((1L, 0L), (await GrantsAsync(), await GrantsAsync("valid")));
        Assert.Equal(["done"], await MovesAsync(app, subject));
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{ada.Id}"]);
    }

    /// <summary>
    /// The last step of one sign-in asked by two tabs, each reading its move not yet begun: the app's decision answered one way
    /// to the tab that begins the move and another to the one after; both codes carry the admission the move recorded.
    /// </summary>
    [Fact]
    public async Task Two_last_steps_of_one_move_decided_apart_both_deliver_the_admission_the_move_recorded()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m =>
        {
            Guests(m.Passwords());
            Decided(m);
        });
        var ada = await PersonAsync(app, "ada");
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        var authorization = Authorization.New(client: "funnel");
        using var signedIn = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", ada.Email), ("Password", ada.Password),
            ("ReturnUrl", "/" + authorization.Url));
        var last = At(signedIn).PathAndQuery.TrimStart('/');
        var gate = Staffing.Held[ada.Id] = new();

        HttpResponseMessage later, sooner;
        try
        {
            var deciding = http.GetAsync(last, Ct);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            sooner = await http.GetAsync(last, Ct);
            // The app counts them staff now, for whatever it decides next.
            Staffing.Staff[ada.Id] = true;
            gate.Released.SetResult();
            later = await deciding;
        }
        finally
        {
            gate.Released.TrySetResult();
            Staffing.Held.TryRemove(ada.Id, out _);
            Staffing.Staff.TryRemove(ada.Id, out _);
        }
        using var _sooner = sooner;
        using var _later = later;
        var first = await RedeemAsync(http, authorization, sooner);
        var second = await RedeemAsync(http, authorization, later);

        Assert.Equal(["done"], await MovesAsync(app, subject));
        Assert.Equal($"Person:{ada.Id}", await KindOfAsync(http, first));
        Assert.Equal($"Person:{ada.Id}", await KindOfAsync(http, second));
    }

    /// <summary>Who <paramref name="tokens"/> sign in as (<c>kind:subject</c>), or what was answered instead.</summary>
    private static async Task<string> KindOfAsync(HttpClient http, JsonElement tokens)
    {
        if (!tokens.TryGetProperty("access_token", out var access))
        {
            return tokens.ToString();
        }
        var (status, who) = await SendAsync(http, "identity.whoami", new { }, access.GetString());
        return status == HttpStatusCode.OK ? $"{who.GetProperty("kind").GetString()}:{who.GetProperty("subject").GetString()}" : status.ToString();
    }

    /// <summary>
    /// An external sign-in's callback answered after the guest its challenge began on was signed out (another tab): no one is
    /// signed in, nothing of the guest moves, and the person is asked to sign in again.
    /// </summary>
    [Fact]
    public async Task An_external_callback_after_the_guest_its_challenge_carried_signed_out_signs_no_one_in()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Guests(m.ExternalLogins()), services: TestProviderAdded);
        var key = Guid.NewGuid().ToString("N");
        using (var before = ExternalClient(app, key, "Ada"))
        {
            using var offered = await ExternalAsync(before);
            using var made = await PostAsync(before, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await offered.Content.ReadAsStringAsync(Ct))));
        }
        var account = await HolderOfAsync(app, key);
        using var http = ExternalClient(app, key, "Ada");
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        var token = await FormTokenAsync(http, "Identity/Account/Login");

        // The provider's answer still on its way back while another tab signs the guest out.
        using var challenged = await LostAsync(http, () => PostTokenAsync(http, token, "Identity/Account/ExternalLogin", null, ("Provider", "Test"), ("ReturnUrl", "/")));
        using var signedOut = await PostAsync(http, "Identity/Account/Logout", null, ("ReturnUrl", "/"));
        Kept(http, challenged);
        using var callback = await http.GetAsync(challenged.Headers.Location!.ToString().TrimStart('/'), Ct);

        Assert.NotNull(account);
        Assert.Equal(HttpStatusCode.Redirect, signedOut.StatusCode);
        Assert.Contains("holds another guest since you started signing in", await TextAsync(callback), StringComparison.Ordinal);
        Assert.DoesNotContain(AppCookies(app, callback), s => s is not null);
        Assert.Empty(await MovesAsync(app, subject));
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(subject + "->", StringComparison.Ordinal));
    }

    /// <summary>The web's backchannel, each refresh it sent kept: the refresh token and the session it named.</summary>
    private sealed class RefreshesSent(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public System.Collections.Concurrent.ConcurrentQueue<(string Token, string Session)> Sent { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/connect/token", StringComparison.Ordinal) && request.Content is { } content
                && HttpUtility.ParseQueryString(await content.ReadAsStringAsync(cancellationToken)) is { } form && form["grant_type"] == "refresh_token")
            {
                Sent.Enqueue((form["refresh_token"]!, form["levee_session"]!));
            }
            return await base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>
    /// A web over the provider's own session store whose clock runs ahead of the provider's signs its session out all the same:
    /// the sign-in ends with the write, its access token refused and its last refresh, answered alike before, refused after.
    /// </summary>
    [Fact]
    public async Task A_webs_sign_out_over_the_providers_store_from_a_clock_ahead_of_it_ends_the_sign_in()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        RefreshesSent? refreshes = null;
        var (web, _) = await WebAsync(host, recheck: TimeSpan.Zero, client: "funnel", backchannel: h => refreshes = new RefreshesSent(h),
            services: s => s.AddSingleton<TimeProvider>(new ShiftedTime { Shift = TimeSpan.FromSeconds(20) }));
        await using var _web = web;
        using var browser = new HttpClient(new TwoSites(host, web)) { BaseAddress = new Uri("https://localhost/") };
        using var api = Client(host);
        var guest = await StartedAsync(host, browser);
        var access = await AccessAsync(browser);
        var (refresh, session) = refreshes!.Sent.Last();
        Task<JsonElement> ReplayAsync() => TokenAsync(api, ("grant_type", "refresh_token"), ("refresh_token", refresh), ("client_id", "funnel"),
            ("client_secret", "funnel-secret"), ("levee_session", session));
        var alike = await ReplayAsync();

        using var left = await browser.PostAsync("https://web.test/leave?returnUrl=%2Fanyone", null, Ct);
        var replayed = await ReplayAsync();

        Assert.Equal(access, alike.GetProperty("access_token").GetString());
        Assert.Equal("no one", await left.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from identity.levee_ended_sessions where subject = '{guest}'"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(api, "identity.whoami", new { }, access)).Status);
        Assert.False(replayed.TryGetProperty("access_token", out _), replayed.ToString());
    }
}
