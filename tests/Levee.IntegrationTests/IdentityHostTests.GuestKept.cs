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
/// A sign-in carrying a guest that its provisioning or the app's decision for its client refuses, or that fails, leaves the
/// guest as it was (its cookie, its tokens, its work), the guest merged only once the sign-in is admitted; and a return
/// address held to what the browser reads as this site's.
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
    /// The guest as it was: its first access token still the guest's, its refresh token refreshing, its partition written,
    /// the browser's cookie still the guest's, nothing decided for it, and no credential of its own; its security stamp
    /// <paramref name="stamp"/>, where one was taken before.
    /// </summary>
    private static async Task StillTheGuestAsync(WebApplication app, HttpClient http, JsonElement tokens, string subject, string? stamp = null)
    {
        var who = await SendAsync(http, "identity.whoami", new { }, Access(tokens));
        var refreshed = await RefreshedAsync(http, tokens, "web");
        var wrote = await SendAsync(http, "identity.guest_write", new { scope = subject }, Access(tokens));
        var resumed = await SubjectOfAsync(http, await GuestAsync(http));

        Assert.Equal((HttpStatusCode.OK, "Visitor", subject), (who.Status, who.Body.GetProperty("kind").GetString(), who.Body.GetProperty("subject").GetString()));
        Assert.True(refreshed.TryGetProperty("access_token", out _), refreshed.ToString());
        Assert.Equal(HttpStatusCode.OK, wrote.Status);
        Assert.Equal(subject, resumed);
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

    [Fact]
    public async Task A_guests_external_sign_in_a_client_refuses_keeps_the_guest_and_merges_it_once_admitted()
    {
        var db = await DatabaseAsync();
        await MembersWebAsync(db);
        await using var app = await HostAsync(db, m =>
        {
            Guests(m.ExternalLogins());
            Decided(m);
        }, services: TestProviderAdded);
        var key = Guid.NewGuid().ToString("N");
        using var http = ExternalClient(app, key, "Ada");
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);

        // Its first: the login's own account made, and the web only members sign into refusing a person with no standing.
        using var asked = await ExternalAsync(http, For("members"));
        using var first = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
        var account = await HolderOfAsync(app, key);
        await StillTheGuestAsync(app, http, guest, subject);
        // Then into that account, the decision unanswered just now.
        Staffing.FailingClients["members"] = true;
        using var unanswered = await ExternalAsync(http, For("members"));
        await StillTheGuestAsync(app, http, guest, subject);
        // As OpenIddict takes it too: a trailing slash, a dot segment.
        using var refused = await ExternalAsync(http, For("members").Replace("/connect/authorize?", "/connect/./authorize/?", StringComparison.Ordinal));
        await StillTheGuestAsync(app, http, guest, subject);
        using var admitted = await ExternalAsync(http, For("web"));

        Assert.Contains(LoginModel.Unadmitted, await TextAsync(first), StringComparison.Ordinal);
        Assert.NotNull(account);
        Assert.NotEqual(subject, account);
        Assert.Contains("couldn't be finished just now", await TextAsync(unanswered), StringComparison.Ordinal);
        Assert.Contains(LoginModel.Unadmitted, await TextAsync(refused), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, admitted.StatusCode);
        Assert.StartsWith("/connect/authorize?client_id=web", admitted.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
        Assert.Equal(account, await HolderOfAsync(app, key));
    }

    [Fact]
    public async Task A_guests_external_sign_in_whose_provisioning_is_refused_keeps_the_guest_and_the_sweep_provisions_only_the_logins_account()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, key) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, m => Provisioning(m.Guests(p => new KeepGuestWork(p.Partition, p.Member))), services: Reaching(keys, provider));
        await FoundedAsync(app, partition);
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);
        // The provider answered an address outside the domains its tenant has verified.
        ProvisionedSchemes.Outside[partition] = true;

        var first = await SignInWithAsync(http, provider, name, key);
        var account = (await HolderOfAsync(app, name, key))!;
        await StillTheGuestAsync(app, http, guest, subject);
        // Into that account now, its provisioning still refused.
        var again = await SignInWithAsync(http, provider, name, key);
        await StillTheGuestAsync(app, http, guest, subject);
        ProvisionedSchemes.Outside.TryRemove(partition, out _);
        await OwnerAsync(db, $"update identity.levee_provisionings set attached_at = now() - interval '10 minutes' where subject = '{account}'");
        await SweepAsync(app);
        await StillTheGuestAsync(app, http, guest, subject);
        var merged = await SignInWithAsync(http, provider, name, key);

        Assert.Contains(LoginModel.Unadmitted, first.Page, StringComparison.Ordinal);
        Assert.Contains(LoginModel.Unadmitted, again.Page, StringComparison.Ordinal);
        Assert.NotEqual(subject, account);
        Assert.Equal(1, Effects(partition, account));
        Assert.Equal(0, Effects(partition, subject));
        Assert.Equal("/", merged.Location);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
        Assert.Equal((true, false), await RecordAsync(db, account, name));
    }

    [Fact]
    public async Task A_password_sign_in_a_client_refuses_keeps_the_guest_it_carried()
    {
        var db = await DatabaseAsync();
        await MembersWebAsync(db);
        await using var app = await HostAsync(db, m =>
        {
            Guests(m.Passwords());
            Decided(m);
        });
        var (email, password) = ($"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        var account = await UserAsync(app, email, password);
        await ConfirmedAsync(app, account, email);
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);

        using var refused = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", email), ("Password", password), ("ReturnUrl", For("members")));
        await StillTheGuestAsync(app, http, guest, subject);
        using var admitted = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", email), ("Password", password), ("ReturnUrl", For("web")));

        Assert.Contains(LoginModel.Unadmitted, await TextAsync(refused), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, admitted.StatusCode);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
    }

    [Fact]
    public async Task A_sign_in_for_a_client_not_registered_or_past_the_pages_followed_keeps_the_guest_with_no_decision_declared()
    {
        var db = await DatabaseAsync();
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.WebClientAsync(source, "removed", "removed-secret", new Uri(Web), new Uri("https://removed.test/signout-callback-oidc"), Ct);
        }
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        var (email, password) = ($"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        var account = await UserAsync(app, email, password);
        await ConfirmedAsync(app, account, email);
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);
        var stamp = await StampAsync(app, subject);
        // A sign-in for it begun, the Host reading the client (into OpenIddict's cache); then the Tool removes it.
        using var other = Client(app);
        using var asked = await other.GetAsync(Authorization.New(client: "removed").Url, Ct);
        await OwnerAsync(db, "delete from identity.\"OpenIddictApplications\" where \"ClientId\" = 'removed'");

        using var removed = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", email), ("Password", password), ("ReturnUrl", For("removed")));
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        using var deep = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", email), ("Password", password),
            ("ReturnUrl", Through(4, For("web"))));
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        using var admitted = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", email), ("Password", password), ("ReturnUrl", For("web")));

        Assert.Equal("/Identity/Account/Login", At(asked).AbsolutePath);
        Assert.Contains(LoginModel.Unadmitted, await TextAsync(removed), StringComparison.Ordinal);
        Assert.Contains(LoginModel.Unadmitted, await TextAsync(deep), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, admitted.StatusCode);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
    }

    [Fact]
    public async Task A_merge_the_apps_operation_refuses_leaves_the_guest_undecided_and_no_sweep_moves_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        var (email, password) = ($"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        var account = await UserAsync(app, email, password);
        await ConfirmedAsync(app, account, email);
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);
        var stamp = await StampAsync(app, subject);
        Outbox.RefusingWork[subject] = true;

        using var refused = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", email), ("Password", password), ("ReturnUrl", For("web")));
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        // Were it still decided, a sweep the app no longer refuses would move it.
        Outbox.RefusingWork.TryRemove(subject, out _);
        await ResumedAsync(app);
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        using var merged = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", email), ("Password", password), ("ReturnUrl", For("web")));

        Assert.Contains(LoginModel.Unmerged, await TextAsync(refused), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, merged.StatusCode);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
    }

    [Fact]
    public async Task A_merge_whose_first_send_may_have_committed_is_never_undone_by_a_refusal_after_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        var (email, password) = ($"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        var account = await UserAsync(app, email, password);
        await ConfirmedAsync(app, account, email);
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        // Its first send fails as one whose commit went unanswered may; the page's own resume, and the sweep's, are refused.
        (Outbox.FailingOnce[subject], Outbox.RefusingWork[subject]) = (true, true);

        using var failed = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", email), ("Password", password), ("ReturnUrl", For("web")));
        await ResumedAsync(app);
        var held = await RowAsync(app, subject);
        Outbox.RefusingWork.TryRemove(subject, out _);
        await ResumedAsync(app);

        Assert.Contains("couldn't be kept just now", await TextAsync(failed), StringComparison.Ordinal);
        Assert.Equal((true, account), (held.Live, held.Member));
        Assert.False((await RowAsync(app, subject)).Live);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
    }

    [Fact]
    public async Task A_merge_whose_operation_acts_outside_and_then_refuses_stays_decided()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords().Guests(p => new KeepGuestWorkOutside(p.Partition, p.Member))));
        var (email, password) = ($"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        var account = await UserAsync(app, email, password);
        await ConfirmedAsync(app, account, email);
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        Outbox.RefusingWork[subject] = true;

        using var refused = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", email), ("Password", password), ("ReturnUrl", For("web")));
        var held = await RowAsync(app, subject);
        Outbox.RefusingWork.TryRemove(subject, out _);

        Assert.Contains("couldn't be kept just now", await TextAsync(refused), StringComparison.Ordinal);
        Assert.Equal((true, account), (held.Live, held.Member));
    }

    /// <summary>
    /// A sign-in on a browser whose guest's merge another finisher is still sending signs no one in, the browser's cookie the
    /// guest's, nor does a native app's guest take the browser meanwhile; once that send is refused, the guest is the browser's
    /// as it was, and the native guest's proof, unspent, still hands it off.
    /// </summary>
    [Fact]
    public async Task A_sign_in_while_the_guests_merge_is_unresolved_signs_no_one_in_and_the_guest_is_the_browsers_once_it_is_refused()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await HostAsync(db, m => Guests(m.Passwords()), services: s => s.AddSingleton<TimeProvider>(clock));
        var (email, password) = ($"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        var account = await UserAsync(app, email, password);
        await ConfirmedAsync(app, account, email);
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);
        var stamp = await StampAsync(app, subject);
        using var native = Client(app);
        var nativeGuest = Access((await GuestGrantAsync(native)).Body);
        var handoff = NativeAuthorization();
        var token = await FormTokenAsync(http, "Identity/Account/Login");
        var gate = Outbox.Gated[subject] = new();
        (string, string)[] signIn = [("Name", email), ("Password", password), ("ReturnUrl", For("web"))];
        string? proof = null;

        // Each waits for the guest's turn the first send holds, until its patience runs out on the clock, moved only while it waits.
        async Task<HttpResponseMessage> RunOutAsync(Task<HttpResponseMessage> waiting)
        {
            while (await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromSeconds(1), Ct)) != waiting)
            {
                clock.Advance(TimeSpan.FromSeconds(31));
            }
            return await waiting;
        }

        try
        {
            var first = PostTokenAsync(http, token, "Identity/Account/Login", "Password", signIn);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            using var retried = await RunOutAsync(PostTokenAsync(http, token, "Identity/Account/Login", "Password", signIn));
            // Made just before it's handed off, so the clock moved for the retry doesn't age it.
            (_, proof) = await ProofAsync(native, nativeGuest);
            using var unhanded = await RunOutAsync(HandoffAsync(http, handoff, proof!, go: true));
            Assert.Contains("couldn't be kept just now", await TextAsync(retried), StringComparison.Ordinal);
            Assert.All(AppCookies(app, retried), s => Assert.Equal(subject, s));
            Assert.Contains("couldn't be kept just now", await TextAsync(unhanded), StringComparison.Ordinal);
            Assert.All(AppCookies(app, unhanded), s => Assert.Equal(subject, s));

            Outbox.RefusingWork[subject] = true;
            gate.Released.SetResult();
            using var refused = await first;
            Assert.Contains(LoginModel.Unmerged, await TextAsync(refused), StringComparison.Ordinal);
        }
        finally
        {
            gate.Released.TrySetResult();
            Outbox.Gated.TryRemove(subject, out _);
            Outbox.RefusingWork.TryRemove(subject, out _);
        }
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        using var spent = await HandoffAsync(http, handoff, proof!, go: true);

        Assert.Equal(HttpStatusCode.Redirect, spent.StatusCode);
        Assert.Contains(IdentityEndpoints.Authorize, spent.Headers.Location!.ToString(), StringComparison.Ordinal);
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

    /// <summary>
    /// A guest whose merge was decided longer ago than any finisher sends it is an operator's: a sign-in on its browser goes on
    /// without it, sending nothing.
    /// </summary>
    [Fact]
    public async Task A_sign_in_on_a_browser_whose_guests_merge_is_stranded_goes_on_without_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        var (email, password) = ($"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        var account = await UserAsync(app, email, password);
        await ConfirmedAsync(app, account, email);
        var other = await UserAsync(app, $"bea.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        await OwnerAsync(db, $"""
            update identity.levee_guests set member = '{other}', proof = 'password:{other}', decided_at = now() - interval '2 days' where subject = '{subject}'
            """);

        using var signedIn = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", email), ("Password", password), ("ReturnUrl", For("web")));

        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(subject + "->", StringComparison.Ordinal));
        Assert.Equal((true, other), ((await RowAsync(app, subject)).Live, (await RowAsync(app, subject)).Member));
    }

    /// <summary>The sweep's resuming of every promotion decided and not finished, as if it ran once they had settled.</summary>
    private static async Task ResumedAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        await IdentitySweep.ResumeAsync(scope.ServiceProvider, DateTimeOffset.UtcNow + SignInCaller.Settle + TimeSpan.FromMinutes(1), Ct);
    }

    /// <summary>The guest's merge decided as a sign-in decides it, in the guest's turn.</summary>
    private static async Task<GuestRow?> DecidedAsync(GuestStore guests, string subject, string member, string proof)
    {
        await using var turn = await guests.TurnAsync(subject, Ct);
        return (await turn!.DecideAsync(member, proof, null, Ct)).Decided;
    }

    private static async Task<GuestRow> RowAsync(WebApplication app, string subject)
    {
        using var scope = app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<GuestStore>().FindAsync(subject, Ct))!;
    }

    [Fact]
    public async Task A_merge_refused_after_its_send_committed_stays_decided_until_it_finishes()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Guests(m.Passwords()), services: s => s.AddScoped<IAdmission, AdmitsNoGuestWork>());
        var account = await UserAsync(app, $"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        using var scope = app.Services.CreateScope();
        var (guests, promotions, accounts) = (scope.ServiceProvider.GetRequiredService<GuestStore>(), scope.ServiceProvider.GetRequiredService<GuestPromotions>(),
            scope.ServiceProvider.GetRequiredService<Accounts>());
        // Sent and committed, and the Host stopped before the guest was merged; then an admission refuses it before its key is read.
        var decided = await DecidedAsync(guests, subject, account, "password:" + account);
        var first = await promotions.SendAsync(decided!, Ct);
        Outbox.NotAdmitting[subject] = true;

        var again = await promotions.SendAsync(decided!, Ct);
        var resumed = await accounts.ResumeAsync(decided!, (await FindAsync(app, subject))!, Ct);
        var held = await guests.FindAsync(subject, Ct);
        Outbox.NotAdmitting.TryRemove(subject, out _);
        var finished = await accounts.ResumeAsync(decided!, (await FindAsync(app, subject))!, Ct);

        Assert.Equal((PromotionSent.Moved, PromotionSent.Unknown, Finished.Unfinished), (first, again, resumed));
        Assert.Equal((true, account), (held!.Live, held.Member));
        Assert.Equal(Finished.Done, finished);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
    }

    [Fact]
    public async Task A_guests_refresh_and_authorization_while_its_merge_is_decided_wait_and_hold_once_the_app_refuses_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        var account = await UserAsync(app, $"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);
        using var scope = app.Services.CreateScope();
        var guests = scope.ServiceProvider.GetRequiredService<GuestStore>();

        var decided = await DecidedAsync(guests, subject, account, "password:" + account);
        var waiting = await RefreshedAsync(http, guest, "web");
        // Nor does its cookie make a token, a guest's or a member's.
        using var meanwhile = await http.GetAsync(Authorization.New().Url, Ct);
        await using (var turn = await guests.TurnAsync(subject, Ct))
        {
            Assert.True(await turn!.UndecideAsync(decided!, Ct));
        }

        Assert.Equal("temporarily_unavailable", Error(waiting));
        Assert.Equal("/Identity/Account/Login", At(meanwhile).AbsolutePath);
        await StillTheGuestAsync(app, http, guest, subject);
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

    [Theory]
    [InlineData("/connect/authorize?client_id=web&response_type=code", "web")]
    [InlineData("/connect/authorize/?client_id=web", "web")]
    [InlineData("/connect/./authorize?client_id=web", "web")]
    [InlineData("/Identity/x/../../connect/%61uthorize?client_id=web", "web")]
    [InlineData("/CONNECT/Authorize?client_id=web", "web")]
    [InlineData("/Identity/Account/../Account/Passkeys?returnUrl=%2Fconnect%2Fauthorize%3Fclient_id%3Dweb", "web")]
    [InlineData("/Identity/Account/Passkeys?add=1&returnUrl=%2Fconnect%2Fauthorize%3Fclient_id%3Dmembers", "members")]
    [InlineData("/Identity/Account/ExternalLogin?handler=Confirm&returnUrl=%2FIdentity%2FAccount%2FPasskeys%3Fadd%3D1%26returnUrl%3D%252Fconnect%252Fauthorize%253Fclient_id%253Dweb", "web")]
    [InlineData("/connect/authorize?response_type=code", "")]
    [InlineData("/connect/authorize?client_id=web&client_id=admin", "")]
    [InlineData("/Identity/Account/Passkeys?returnUrl=%2Fconnect%2Fauthorize%3Fclient_id%3Dweb&returnUrl=%2F", "")]
    [InlineData("/some-page?returnUrl=%2Fconnect%2Fauthorize%3Fclient_id%3Dweb", null)]
    [InlineData("/", null)]
    public void A_sign_ins_client_is_its_authorization_requests_through_the_providers_own_pages(string returnUrl, string? client) =>
        Assert.Equal(client, SignInDecisions.ClientOf(PathString.Empty, returnUrl));

    /// <summary><paramref name="returnUrl"/> carried <paramref name="pages"/> deep through the provider's Passkeys page.</summary>
    private static string Through(int pages, string returnUrl) =>
        pages == 0 ? returnUrl : Through(pages - 1, "/Identity/Account/Passkeys?add=1&returnUrl=" + Uri.EscapeDataString(returnUrl));

    [Fact]
    public void A_sign_ins_client_past_the_pages_it_follows_is_none_it_can_read_never_none_at_all()
    {
        Assert.Equal("web", SignInDecisions.ClientOf(PathString.Empty, Through(3, "/connect/authorize?client_id=web")));
        Assert.Equal("", SignInDecisions.ClientOf(PathString.Empty, Through(4, "/connect/authorize?client_id=web")));
        Assert.Equal("", SignInDecisions.ClientOf(PathString.Empty, Through(4, "/")));
        Assert.Null(SignInDecisions.ClientOf(PathString.Empty, Through(3, "/")));
    }

    [Fact]
    public void A_sign_ins_client_is_found_under_the_hosts_path_base()
    {
        var at = new PathString("/auth");

        Assert.Equal("web", SignInDecisions.ClientOf(at, "/auth/connect/authorize/?client_id=web"));
        Assert.Equal("web", SignInDecisions.ClientOf(at, "/auth/Identity/Account/Passkeys?returnUrl=%2Fauth%2Fconnect%2Fauthorize%3Fclient_id%3Dweb"));
        Assert.Null(SignInDecisions.ClientOf(at, "/connect/authorize?client_id=web"));
    }
}
