using System.Net;
using System.Text.Json;
using Levee.Identity;
using Levee.Identity.Pages.Account;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A web's guest moved once, by its merge: refused by the app's operation, or failing, the guest is as it was (its tokens, its
/// work), settled by the claim alone whoever asks; and a return address held to what the browser reads as this site's.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>A web the app's decision admits only members and invitees to.</summary>
    private static async Task MembersWebAsync(Database db)
    {
        await using var source = NpgsqlDataSource.Create(db.Owner);
        await LeveeIdentitySetup.WebClientAsync(source, "members", "members-secret", new Uri(Web), new Uri("https://members.test/signout-callback-oidc"), Ct);
    }

    /// <summary>The authorization request a sign-in for <paramref name="client"/> goes back to, as the provider's challenge carries it.</summary>
    private static string For(string client) => "/" + Authorization.New(client: client).Url;

    private static async Task<string> SubjectOfAsync(HttpClient http, JsonElement tokens) =>
        (await SendAsync(http, "identity.whoami", new { }, Access(tokens))).Body.GetProperty("subject").GetString()!;

    /// <summary>
    /// The web's guest as it was: its first access token still the guest's, its refresh token refreshing, its partition written,
    /// nothing decided for it, and no credential of its own; its security stamp <paramref name="stamp"/>, where one was taken before.
    /// </summary>
    private static async Task StillTheGuestAsync(WebApplication app, HttpClient http, JsonElement tokens, string subject, string? stamp = null)
    {
        var who = await SendAsync(http, "identity.whoami", new { }, Access(tokens));
        var refreshed = await RefreshedAsync(http, tokens, "funnel");
        var wrote = await SendAsync(http, "identity.guest_write", new { scope = subject }, Access(tokens));

        Assert.Equal((HttpStatusCode.OK, "Visitor", subject), (who.Status, who.Body.GetProperty("kind").GetString(), who.Body.GetProperty("subject").GetString()));
        Assert.True(refreshed.TryGetProperty("access_token", out _), refreshed.ToString());
        Assert.Equal(HttpStatusCode.OK, wrote.Status);
        Assert.Empty(await LoginsAsync(app, subject));
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(subject + "->", StringComparison.Ordinal));
        using var scope = app.Services.CreateScope();
        var row = (await scope.ServiceProvider.GetRequiredService<GuestStore>().FindAsync(subject, Ct))!;
        Assert.Equal((true, null, null, null), (row.Live, row.Member, row.Proof, row.DecidedAt));
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var guest = (await users.FindByIdAsync(subject))!;
        Assert.Null(guest.PasswordHash);
        Assert.Empty(await users.GetPasskeysAsync(guest));
        if (stamp is not null)
        {
            Assert.Equal(stamp, guest.SecurityStamp);
        }
    }

    private static async Task<string> StampAsync(WebApplication app, string subject)
    {
        using var scope = app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByIdAsync(subject))!.SecurityStamp!;
    }

    /// <summary>
    /// The sweep settles a move its browser never asked about again: done once the app takes it; refused on a later send, with
    /// nothing of it committed (it's one transaction), its claim burned, so the guest is as it was and no send after it runs.
    /// </summary>
    [Fact]
    public async Task A_move_left_under_way_is_settled_by_the_sweep_done_or_abandoned_by_its_claim()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var api = Client(app);
        var since = Now();
        var person = Access(await CodeSignInAsync(Client(app), Address(), client: "funnel"));
        var account = await SubjectAsync(app, person);
        var (takenGuest, takenToken) = await WebGuestTokenAsync(api, app);
        var (refusedGuest, refusedToken) = await WebGuestAsync(api) is var (_, body) ? (await SubjectOfAsync(api, body), body) : default;
        (Outbox.FailingOnce[takenGuest], Outbox.FailingOnce[refusedGuest], Outbox.RefusingWork[refusedGuest]) = (true, true, true);

        var first = await MergeAsync(api, person, takenToken, takenGuest, NewTransfer(), since);
        var second = await MergeAsync(api, person, Access(refusedToken), refusedGuest, NewTransfer(), since);
        await ResumedAsync(app);
        Outbox.RefusingWork.TryRemove(refusedGuest, out _);
        await ResumedAsync(app);

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "temporarily_unavailable"), first);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "temporarily_unavailable"), second);
        Assert.Equal(["done"], await MovesAsync(app, takenGuest));
        Assert.Equal(1, Outbox.Promotions[$"{takenGuest}->{account}"]);
        Assert.Equal(["abandoned"], await MovesAsync(app, refusedGuest));
        await StillTheGuestAsync(app, api, refusedToken, refusedGuest);
    }

    /// <summary>A guest's move is one transaction, so a refusal is known to have left nothing: its operation acting outside is refused at start.</summary>
    [Fact]
    public async Task A_guests_operation_that_acts_outside_the_platform_is_refused_as_the_Host_starts()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HostAsync(db, m => Codes(m.Passwords().Guests(p => new KeepGuestWorkOutside(p.Partition, p.Member)))));

        Assert.Contains("never Effects.External", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The subjects the application cookies <paramref name="response"/> writes name.</summary>
    private static IEnumerable<string?> AppCookies(WebApplication app, HttpResponseMessage response)
    {
        var options = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var subject = app.Services.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.UserIdClaimType;
        return (response.Headers.TryGetValues("Set-Cookie", out var set) ? set : [])
            .Where(c => c.StartsWith(options.Cookie.Name + "=", StringComparison.Ordinal))
            .Select(c => options.TicketDataFormat.Unprotect(Uri.UnescapeDataString(c[(options.Cookie.Name!.Length + 1)..].Split(';')[0]))?.Principal
                .FindFirst(subject)?.Value);
    }


    /// <summary>The sweep's settling of every move under way, as if it ran once they had settled.</summary>
    private static async Task ResumedAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        await IdentitySweep.ResumeAsync(scope.ServiceProvider, DateTimeOffset.UtcNow + SignInCaller.Settle + TimeSpan.FromMinutes(1), Ct);
    }

    private static async Task<GuestRow> RowAsync(WebApplication app, string subject)
    {
        using var scope = app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<GuestStore>().FindAsync(subject, Ct))!;
    }

    /// <summary>
    /// A move whose operation committed, and whose Host stopped before Identity settled it, is done for every finisher after,
    /// whatever its own send is answered (an admission that reads what the first made refusing it): the claim is the receipt.
    /// </summary>
    [Fact]
    public async Task A_move_whose_operation_committed_is_done_whatever_a_later_send_is_answered()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Guests(m.Passwords()), services: s => s.AddScoped<IAdmission, AdmitsNoGuestWork>());
        var account = await UserAsync(app, $"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        using var scope = app.Services.CreateScope();
        var (store, moves, dispatcher) = (scope.ServiceProvider.GetRequiredService<GuestMoveStore>(), scope.ServiceProvider.GetRequiredService<GuestMoves>(),
            scope.ServiceProvider.GetRequiredService<Dispatcher>());
        var id = GuestMoveStore.Keyed("test", Guid.NewGuid().ToString("N"));
        await store.RecordAsync(new GuestMove(id, subject, Guid.NewGuid().ToString("N"), account, "web", null, GuestMove.Pending, DateTimeOffset.UtcNow.AddHours(1)), Ct);
        var (begun, refusedToBegin) = await store.BeginAsync(id, moves.Promoter!, Ct);
        var first = await dispatcher.SendOnceAsync(new KeepGuestWork(subject, account), SignInCaller.Principal, subject, GuestMoves.Once(id), Ct, alone: true);
        Outbox.NotAdmitting[subject] = true;

        var settled = await moves.SettleAsync(begun!, Ct);
        Outbox.NotAdmitting.TryRemove(subject, out _);

        Assert.Null(refusedToBegin);
        Assert.IsType<OnceSent.Done>(first);
        Assert.Equal(Levee.Identity.Moved.Done, settled);
        Assert.Equal(["done"], await MovesAsync(app, subject));
        Assert.False((await RowAsync(app, subject)).Live);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
    }

    /// <summary>
    /// While a move of a guest is under way its tokens wait: its refresh is answered not yet (its grant kept), its access token
    /// refused, so nothing it sends lands between its work moving and its tokens ending; nor does its cookie make anyone's
    /// token. Abandoned, the guest goes on as it was.
    /// </summary>
    [Fact]
    public async Task A_guests_refresh_and_tokens_wait_while_its_move_is_under_way_and_hold_once_its_abandoned()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var api = Client(app);
        var since = Now();
        var person = Access(await CodeSignInAsync(Client(app), Address(), client: "funnel"));
        var (_, body) = await WebGuestAsync(api);
        var subject = await SubjectOfAsync(api, body);
        var gate = Outbox.Gated[subject] = new();
        try
        {
            var merging = MergeAsync(api, person, Access(body), subject, NewTransfer(), since);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

            var waiting = await RefreshedAsync(api, body, "funnel");
            var refused = await SendAsync(api, "identity.whoami", new { }, Access(body));
            Outbox.RefusingWork[subject] = true;
            gate.Released.SetResult();
            var abandoned = await merging;

            Assert.Equal("temporarily_unavailable", Error(waiting));
            Assert.Equal(HttpStatusCode.Unauthorized, refused.Status);
            Assert.Equal((HttpStatusCode.Conflict, "guest_refused"), abandoned);
        }
        finally
        {
            gate.Released.TrySetResult();
            Outbox.Gated.TryRemove(subject, out _);
            Outbox.RefusingWork.TryRemove(subject, out _);
        }
        await StillTheGuestAsync(app, api, body, subject);
    }

    [Theory]
    [InlineData("/\t/evil.example")]
    [InlineData("/\u0001x")]
    [InlineData("/\n/evil.example")]
    [InlineData("~/path")]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    public async Task The_external_login_pages_send_a_return_address_the_browser_reads_as_elsewhere_home(string returnUrl)
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: TestProviderAdded);
        using var http = Client(app);

        using var confirm = await http.GetAsync("Identity/Account/ExternalLogin?handler=Confirm&returnUrl=" + Uri.EscapeDataString(returnUrl), Ct);
        using var confirmed = await PostAsync(http, "Identity/Account/ExternalLogin", "Confirm", ("ReturnUrl", returnUrl));
        using var declined = await PostAsync(http, "Identity/Account/ExternalLogin", "Decline", ("ReturnUrl", returnUrl));

        Assert.All([confirm, confirmed, declined], r => Assert.Equal((HttpStatusCode.Redirect, "/"), (r.StatusCode, r.Headers.Location?.ToString())));
    }

    [Theory]
    [InlineData("/", "/")]
    [InlineData("/a/b?c=d#e", "/a/b?c=d#e")]
    [InlineData("/\t/evil.example", "/")]
    [InlineData("/x\u007F", "/")]
    [InlineData("/x\u0085", "/")]
    [InlineData("/\r\n", "/")]
    [InlineData("//evil.example", "/")]
    [InlineData("/\\evil.example", "/")]
    [InlineData("~/path", "/")]
    [InlineData("https://evil.example/", "/")]
    [InlineData("", "/")]
    [InlineData(null, "/")]
    public void A_return_address_is_root_relative_and_one_ASP_NET_takes_as_local(string? returnUrl, string local)
    {
        var kept = Levee.Identity.Addresses.Local(returnUrl);

        Assert.Equal(local, kept);
        Assert.True(new Microsoft.AspNetCore.Mvc.Routing.UrlHelper(new Microsoft.AspNetCore.Mvc.ActionContext(new DefaultHttpContext(), new(), new())).IsLocalUrl(kept));
    }

    [Fact]
    public async Task A_pending_logins_return_address_kept_by_an_earlier_check_goes_home()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: TestProviderAdded);
        using var http = Client(app);
        // The cookie as a release whose check admitted a tab wrote it.
        var written = new DefaultHttpContext { RequestServices = app.Services };
        Assert.True(new PendingLogin("Test", "k", "Test", null, Guid.NewGuid(), "/\t/evil.example").Keep(written));
        var cookie = written.Response.Headers.SetCookie.ToString().Split(';')[0];
        var token = await FormTokenAsync(http, "Identity/Account/Login");
        using var request = new HttpRequestMessage(HttpMethod.Post, "Identity/Account/ExternalLogin?handler=Decline")
        {
            Content = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token)]),
        };
        request.Headers.Add("Origin", "https://localhost");
        request.Headers.Add("Cookie", cookie);

        using var declined = await http.SendAsync(request, Ct);

        Assert.Equal((HttpStatusCode.Redirect, "/"), (declined.StatusCode, declined.Headers.Location?.ToString()));
    }
}
