using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Levee.Generated;
using Levee.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Who signs into which web is the app's: its decision asked as a client is signed into and again for every token issued, the
/// kind it answers carried through each, staff its own kind; and each token names the provider's sign-in it came from.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static void Decided(SignInMethods m) => m.Decides(attempt => new DecideSignIn(attempt.Subject, attempt.Client, attempt.Method, attempt.Login?.Provider,
        attempt.Login?.Claims.FirstOrDefault(c => c.Type == "hd")?.Value, attempt.ThirdParty, attempt.Session,
        [.. attempt.Memberships.Select(m => $"{(m.Level == ScopeLevel.Parent ? "parent" : "member")}:{m.Partition}:{m.Role}"),
            .. attempt.Invitations.Select(i => $"{(i.Level == ScopeLevel.Parent ? "parent-invited" : "invited")}:{i.Partition}:{i.Role}")], attempt.Staff));

    /// <summary>The browser signed in on the provider's own page, before any client asks.</summary>
    /// <param name="followed">A browser that follows the redirect back, to a page of the provider's own.</param>
    private static async Task PasswordAsync(HttpClient http, string email, string password, bool followed = false)
    {
        var page = await http.GetStringAsync("Identity/Account/Login", Ct);
        using var signedIn = await http.PostAsync("Identity/Account/Login?handler=Password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Name"] = email, ["Password"] = password, ["ReturnUrl"] = followed ? "/Identity/Account/Login" : "/",
            ["__RequestVerificationToken"] = Antiforgery().Match(page).Groups[1].Value,
        }), Ct);
        Assert.Equal(followed ? HttpStatusCode.OK : HttpStatusCode.Redirect, signedIn.StatusCode);
    }

    /// <summary>A web's authorization with the browser's cookie: its tokens, or the error the provider sent it back with.</summary>
    private static async Task<JsonElement> AuthorizedAsync(HttpClient http, string client, string extra = "")
    {
        var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var challenge = Convert.ToBase64String(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        using var answered = await http.GetAsync($"connect/authorize?client_id={client}&response_type=code&scope=openid%20offline_access"
            + $"&redirect_uri={Uri.EscapeDataString(Web)}&code_challenge={challenge}&code_challenge_method=S256&state=s{extra}", Ct);
        Assert.Equal(HttpStatusCode.Redirect, answered.StatusCode);
        Assert.StartsWith(Web, answered.Headers.Location!.ToString(), StringComparison.Ordinal);
        var query = System.Web.HttpUtility.ParseQueryString(answered.Headers.Location.Query);
        if (query["error"] is not null)
        {
            return JsonSerializer.SerializeToElement(new[] { "error", "error_description", "error_uri" }.Where(k => query[k] is not null).ToDictionary(k => k, k => query[k]));
        }
        return await TokenAsync(http, ("grant_type", "authorization_code"), ("code", query["code"]!), ("redirect_uri", Web), ("client_id", client),
            ("client_secret", client + "-secret"), ("code_verifier", verifier));
    }

    private static Task<JsonElement> RefreshedAsync(HttpClient http, JsonElement tokens, string client) =>
        TokenAsync(http, ("grant_type", "refresh_token"), ("refresh_token", tokens.GetProperty("refresh_token").GetString()!), ("client_id", client),
            ("client_secret", client + "-secret"));

    /// <summary>The identity token's claims, as the web reads them (it's signed, not encrypted).</summary>
    private static JsonElement IdClaims(JsonElement tokens)
    {
        var payload = tokens.GetProperty("id_token").GetString()!.Split('.')[1].Replace('-', '+').Replace('_', '/');
        return JsonSerializer.Deserialize<JsonElement>(Convert.FromBase64String(payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=')));
    }

    private static string Error(JsonElement answer) => answer.TryGetProperty("error", out var error) ? error.GetString()! : answer.ToString();

    private static async Task<WhoIs> WhoAsync(HttpClient http, JsonElement tokens)
    {
        var who = await SendAsync(http, "identity.whoami", new { }, tokens.GetProperty("access_token").GetString());
        Assert.Equal(HttpStatusCode.OK, who.Status);
        return who.Body.Deserialize<WhoIs>(WireRead)!;
    }

    private static readonly JsonSerializerOptions WireRead = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    [Fact]
    public async Task Who_signs_into_which_web_is_the_apps_and_every_token_it_issues_carries_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Decided(m.Passwords()));
        var ada = await UserAsync(app, "ada.staff@example.test", "Correct-horse-11");
        var bo = await UserAsync(app, "bo.member@example.test", "Correct-horse-12");
        Staffing.Staff[ada] = true;
        using var adas = Client(app);
        using var bos = Client(app);
        await PasswordAsync(adas, "ada.staff@example.test", "Correct-horse-11");
        await PasswordAsync(bos, "bo.member@example.test", "Correct-horse-12");

        var admin = await AuthorizedAsync(adas, "admin");
        var staff = await WhoAsync(adas, admin);
        var member = await AuthorizedAsync(bos, "web");

        // Staff at Admin: its own kind, an operator's, the sign-in its identity token names; refused the member's Console.
        Assert.Equal(("StaffMember", ada, SubjectKind.Operator), (staff.Kind, staff.Subject, staff.As));
        Assert.Equal(IdClaims(admin).GetProperty("sid").GetString(), staff.Session);
        Assert.Equal("staff", IdClaims(admin).GetProperty("levee_caller").GetString());
        Assert.Equal("access_denied", Error(await AuthorizedAsync(adas, "web")));
        // A member at the Console, refused Admin.
        Assert.Equal(("Person", bo), ((await WhoAsync(bos, member)).Kind, (await WhoAsync(bos, member)).Subject));
        Assert.Equal("access_denied", Error(await AuthorizedAsync(bos, "admin")));
        Assert.Contains(Staffing.Asked[ada], d => (d.Client, d.Method, d.Provider) == ("admin", "pwd", null));
        // Staff hold no memberships: asking for theirs is refused, not answered empty.
        Assert.NotEqual(HttpStatusCode.OK, (await SendAsync(adas, "identity.my_memberships", new { }, admin.GetProperty("access_token").GetString())).Status);

        // Another client can't redeem it; its own refresh asks again, and staff stays staff in the same sign-in.
        Assert.Equal("invalid_grant", Error(await RefreshedAsync(adas, admin, "web")));
        var asked = Staffing.Asked[ada].Count;
        var refreshed = await RefreshedAsync(adas, admin, "admin");
        Assert.Equal(("StaffMember", staff.Session), ((await WhoAsync(adas, refreshed)).Kind, (await WhoAsync(adas, refreshed)).Session));
        Assert.True(Staffing.Asked[ada].Count > asked);

        // Standing taken away at the app ends the session at its next refresh, for good: restored, the same token still doesn't hold.
        Staffing.Staff.TryRemove(ada, out _);
        Assert.Equal("invalid_grant", Error(await RefreshedAsync(adas, refreshed, "admin")));
        Staffing.Staff[ada] = true;
        Assert.Equal("invalid_grant", Error(await RefreshedAsync(adas, refreshed, "admin")));
    }

    [Fact]
    public async Task A_decision_that_cant_answer_refuses_nothing_for_good()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Decided(m.Passwords()));
        var bo = await UserAsync(app, "bo.later@example.test", "Correct-horse-13");
        using var http = Client(app);
        await PasswordAsync(http, "bo.later@example.test", "Correct-horse-13");

        Staffing.FailingOnce[bo] = true;
        var unanswered = await AuthorizedAsync(http, "web");
        var tokens = await AuthorizedAsync(http, "web");
        Staffing.FailingOnce[bo] = true;
        var later = await RefreshedAsync(http, tokens, "web");
        var refreshed = await RefreshedAsync(http, tokens, "web");

        Assert.Equal("temporarily_unavailable", Error(unanswered));
        Assert.Equal("temporarily_unavailable", Error(later));
        Assert.True(refreshed.TryGetProperty("access_token", out _), refreshed.ToString());
    }

    [Fact]
    public async Task A_sid_is_the_providers_sign_in_kept_across_refreshes_shared_by_its_webs_and_new_for_each_sign_in()
    {
        var db = await DatabaseAsync();
        var resource = $"rs-{Guid.CreateVersion7():N}";
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.ResourceServerAsync(source, resource, "rs-secret", Ct);
        }
        await using var app = await HostAsync(db);
        await UserAsync(app, "cy.session@example.test", "Correct-horse-14");
        using var http = Client(app);

        var tokens = await SignInAsync(http, "cy.session@example.test", "Correct-horse-14");
        var sid = IdClaims(tokens).GetProperty("sid").GetString();
        var refreshed = await RefreshAsync(http, tokens);
        var again = await RefreshAsync(http, refreshed);
        var other = await AuthorizedAsync(http, "admin");
        await PasswordAsync(http, "cy.session@example.test", "Correct-horse-14");
        var anew = await AuthorizedAsync(http, "web");
        var told = await IntrospectAsync(http, resource, "rs-secret", tokens.GetProperty("access_token").GetString()!);

        Assert.False(string.IsNullOrEmpty(sid));
        Assert.Equal(sid, (await WhoAsync(http, tokens)).Session);
        Assert.Equal([sid, sid], new[] { IdClaims(refreshed), IdClaims(again) }.Select(c => c.GetProperty("sid").GetString()));
        Assert.Equal(sid, (await WhoAsync(http, again)).Session);
        // Two webs signed in through one sign-in of the provider share it; signing in again is another.
        Assert.Equal(sid, IdClaims(other).GetProperty("sid").GetString());
        Assert.NotEqual(sid, IdClaims(anew).GetProperty("sid").GetString());
        Assert.Equal(sid, told.Body.GetProperty("sid").GetString());
        // How the sign-in was proved stays in the code and the refresh token: no token a client or a resource server reads has it.
        Assert.All(new[] { IdClaims(tokens), IdClaims(again), told.Body }, claims =>
            Assert.DoesNotContain(claims.EnumerateObject(), c => c.Name.StartsWith("levee.", StringComparison.Ordinal) || c.Name.Contains("SecurityStamp", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_generated_mapping_takes_a_session_id_only_from_a_token_carrying_one()
    {
        static Principal? Of(params (string Type, string Value)[] claims) =>
            LeveeSignIn.Principal(new ClaimsPrincipal(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "test")));

        Assert.Equal(new Person("ada", "s1"), Of(("sub", "ada"), ("levee_caller", "person"), ("sid", "s1")));
        Assert.Null(Of(("sub", "ada"), ("levee_caller", "person")));
        Assert.Null(Of(("sub", "ada"), ("levee_caller", "person"), ("sid", " ")));
        Assert.Null(Of(("sub", "ada"), ("levee_caller", "person"), ("sid", "s1"), ("sid", "s2")));
        Assert.Equal(new StaffMember("ada", "s1"), Of(("sub", "ada"), ("levee_caller", "staff"), ("sid", "s1")));
        Assert.Equal(SubjectKind.Operator, Of(("sub", "ada"), ("levee_caller", "staff"), ("sid", "s1"))!.Kind);
        // Staff carry no scope and no access words: a token claiming either is no one's.
        Assert.Null(Of(("sub", "ada"), ("levee_caller", "staff"), ("sid", "s1"), ("levee_scope", "acme")));
        Assert.Null(Of(("sub", "ada"), ("levee_caller", "staff"), ("sid", "s1"), ("levee_access", "everything")));
    }

    [Fact]
    public async Task The_decision_sees_the_external_login_that_proved_the_sign_in_at_every_issuance()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => { Codes(m.ExternalLogins().Passwords()); Decided(m); }, services: TestProviderAdded);
        var key = Guid.NewGuid().ToString("N");
        using var http = ExternalClient(app, key, "Ada");
        http.DefaultRequestHeaders.Add("X-Test-Claims", "hd=acme.test;group=ops");

        using var asked = await ExternalAsync(http);
        using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
        var id = (await HolderOfAsync(app, key))!;
        var tokens = await AuthorizedAsync(http, "web");
        var refreshed = await RefreshedAsync(http, tokens, "web");
        await RefreshedAsync(http, refreshed, "web");
        await AuthorizedAsync(http, "web");

        // At authorize, at the code's exchange, at each refresh and at a second authorize on the same cookie: the same evidence.
        var seen = Staffing.Asked[id].ToList();
        Assert.True(seen.Count >= 5, string.Join(", ", seen));
        Assert.All(seen, d => Assert.Equal(("web", "external", "Test", "acme.test"), (d.Client, d.Method, d.Provider, d.Domain)));
        Assert.DoesNotContain(IdClaims(tokens).EnumerateObject(), c => c.Name.StartsWith("levee.", StringComparison.Ordinal));

        // A password set later and signed in with is no external sign-in: none of the provider's claims come with it.
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser>>();
            var user = (await users.FindByIdAsync(id))!;
            await users.SetUserNameAsync(user, "ada.external@example.test");
            await users.AddPasswordAsync(user, "Correct-horse-15");
        }
        using var other = Client(app);
        await PasswordAsync(other, "ada.external@example.test", "Correct-horse-15");
        await AuthorizedAsync(other, "web");
        var last = Staffing.Asked[id].Last();
        Assert.Equal(("pwd", (string?)null, (string?)null), (last.Method, last.Provider, last.Domain));
    }

    [Fact]
    public async Task A_login_too_large_to_hold_is_refused_before_anything_is_made()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => { Codes(m.ExternalLogins()); Decided(m); }, services: TestProviderAdded);
        var (fits, crowded, over) = (Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        // Near the evidence's bound: kept with a short return address, not with a long one beside it; past it, never.
        var near = string.Join(';', Enumerable.Range(0, 30).Select(i => $"group=ops-team-{i:D2}-{new string('x', 30)}"));
        using var short_ = ExternalClient(app, fits, "Ada");
        short_.DefaultRequestHeaders.Add("X-Test-Claims", near);
        using var long_ = ExternalClient(app, crowded, "Bo");
        long_.DefaultRequestHeaders.Add("X-Test-Claims", near);
        using var huge = ExternalClient(app, over, "Cy");
        huge.DefaultRequestHeaders.Add("X-Test-Claims", near + ";" + near);

        using var kept = await ExternalAsync(short_);
        using var made = await PostAsync(short_, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await kept.Content.ReadAsStringAsync(Ct))));
        using var unheld = await ExternalAsync(long_, "/" + new string('a', 1500));
        using var refused = await ExternalAsync(huge);

        Assert.NotNull(await HolderOfAsync(app, fits));
        Assert.Contains("be held here. Start again", await unheld.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.DoesNotContain(unheld.Headers.TryGetValues("Set-Cookie", out var set) ? set : [], c => c.StartsWith(".Levee.Identity.Link=", StringComparison.Ordinal) && !c.StartsWith(".Levee.Identity.Link=;", StringComparison.Ordinal));
        Assert.Contains("be held here. Start again", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Null(await HolderOfAsync(app, crowded));
        Assert.Null(await HolderOfAsync(app, over));
    }

    [Fact]
    public async Task A_guest_signs_into_a_web_that_admits_guests_alone()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => { Guests(m); Decided(m); });
        using var console = Client(app);
        using var admin = Client(app);

        var guest = await AuthorizedAsync(console, "web", "&levee_guest=1");
        var refused = await AuthorizedAsync(admin, "admin", "&levee_guest=1");
        var refreshed = await RefreshedAsync(console, guest, "web");

        Assert.Equal("Visitor", (await WhoAsync(console, guest)).Kind);
        Assert.Equal("guest", IdClaims(guest).GetProperty("levee_caller").GetString());
        Assert.Equal(IdClaims(guest).GetProperty("sid").GetString(), IdClaims(refreshed).GetProperty("sid").GetString());
        Assert.Equal("access_denied", Error(refused));
        // Refused before it was started: no guest was made for Admin.
        Assert.Equal(1L, await OwnerScalarAsync(db, "select count(*) from identity.levee_guests"));
    }

    [Fact]
    public async Task A_device_is_signed_in_as_the_app_decides_for_its_own_client()
    {
        var db = await DatabaseAsync();
        var cli = $"cli-{Guid.CreateVersion7():N}";
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.DeviceClientAsync(source, cli, "Acme CLI", Ct);
        }
        await using var app = await HostAsync(db, m => { Guests(m.Passwords()); Decided(m); });
        var ada = await UserAsync(app, "ada.device@example.test", "Correct-horse-16");
        Staffing.Staff[ada] = true;
        using var device = Client(app);
        using var browser = Client(app);
        await PasswordAsync(browser, "ada.device@example.test", "Correct-horse-16");
        var browsers = IdClaims(await AuthorizedAsync(browser, "admin")).GetProperty("sid").GetString();

        var asked = await DeviceAsync(device, cli);
        using (await AnswerAsync(browser, asked.GetProperty("user_code").GetString()!, allow: true))
        {
        }
        var tokens = await PollAsync(device, cli, asked);
        var staff = await WhoAsync(device, tokens);
        var refreshed = await TokenAsync(device, ("grant_type", "refresh_token"), ("client_id", cli), ("refresh_token", tokens.GetProperty("refresh_token").GetString()!));

        // The app was asked for the device's own client; the device is a session of its own, kept across its refresh.
        Assert.Contains(Staffing.Asked[ada], d => d.Client == cli && d.Method == "pwd");
        Assert.Equal("StaffMember", staff.Kind);
        Assert.NotEqual(browsers, staff.Session);
        Assert.Equal(("StaffMember", staff.Session), ((await WhoAsync(device, refreshed)).Kind, (await WhoAsync(device, refreshed)).Session));

        // Refused by the app: the device is denied, and the page says so.
        var tool = $"staff-cli-{Guid.CreateVersion7():N}";
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.DeviceClientAsync(source, tool, "Acme CLI", Ct);
        }
        var refusedAsk = await DeviceAsync(device, tool);
        var person = await DeviceAsync(device, cli);
        Staffing.Staff.TryRemove(ada, out _);
        using (var denied = await AnswerAsync(browser, refusedAsk.GetProperty("user_code").GetString()!, allow: true))
        {
            Assert.Contains("denied", denied.Headers.Location?.ToString() ?? "", StringComparison.Ordinal);
        }
        Staffing.Staff[ada] = true;
        Assert.Equal("access_denied", Error(await PollAsync(device, tool, refusedAsk)));

        // A guest's browser approves no device.
        using var guests = Client(app);
        await AuthorizedAsync(guests, "web", "&levee_guest=1");
        using (var byGuest = await AnswerAsync(guests, person.GetProperty("user_code").GetString()!, allow: true))
        {
            Assert.Contains("denied", byGuest.Headers.Location?.ToString() ?? "", StringComparison.Ordinal);
        }
        Assert.Equal("access_denied", Error(await PollAsync(device, cli, person)));
    }

    [Fact]
    public async Task A_device_decision_that_cant_answer_leaves_the_code_pending_for_the_person_to_allow_again()
    {
        var db = await DatabaseAsync();
        var cli = $"cli-{Guid.CreateVersion7():N}";
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.DeviceClientAsync(source, cli, "Acme CLI", Ct);
        }
        await using var app = await HostAsync(db, m => Decided(m.Passwords()));
        var bo = await UserAsync(app, "bo.device@example.test", "Correct-horse-20");
        using var device = Client(app);
        using var browser = Client(app);
        await PasswordAsync(browser, "bo.device@example.test", "Correct-horse-20");
        var asked = await DeviceAsync(device, cli);
        var code = asked.GetProperty("user_code").GetString()!;

        Staffing.FailingOnce[bo] = true;
        using var unanswered = await AnswerAsync(browser, code, allow: true);
        var meanwhile = Error(await PollAsync(device, cli, asked));
        using var allowed = await AnswerAsync(browser, code, allow: true);
        var tokens = await PollAsync(device, cli, asked);

        Assert.Equal(HttpStatusCode.OK, unanswered.StatusCode);
        Assert.Contains("couldn&#x27;t be decided just now", await unanswered.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal("authorization_pending", meanwhile);
        Assert.Contains("allowed", allowed.Headers.Location?.ToString() ?? "", StringComparison.Ordinal);
        Assert.Equal(("Person", bo), ((await WhoAsync(device, tokens)).Kind, (await WhoAsync(device, tokens)).Subject));
    }

    [Fact]
    public async Task A_decision_not_declared_as_sign_in_sends_it_refuses_to_start()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, m => m.Passwords().Decides(a => new DecideByWriting(a.Subject))));

        Assert.Equal(SignInChecks.OperationMisdeclared.Format("DecideByWriting", "o.SignIn.Decides", "an internal read of no one's scope, Unscoped = true, never [Cached]"),
            refused.Message);
    }

    [Fact]
    public async Task An_earlier_sign_in_of_the_same_account_signs_out_a_later_one_only_once_asked()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        await UserAsync(app, "dee.twice@example.test", "Correct-horse-17");
        using var http = Client(app);
        var first = await SignInAsync(http, "dee.twice@example.test", "Correct-horse-17");
        using (await http.PostAsync("connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
               {
                   ["client_id"] = "web", ["client_secret"] = "web-secret", ["token"] = first.GetProperty("refresh_token").GetString()!,
               }), Ct))
        {
        }
        await PasswordAsync(http, "dee.twice@example.test", "Correct-horse-17");
        var second = await AuthorizedAsync(http, "web");

        using var byFirst = await EndSessionAsync(http, first.GetProperty("id_token").GetString(), WebSignedOut);
        using var bySecond = await EndSessionAsync(http, second.GetProperty("id_token").GetString(), WebSignedOut);

        Assert.True(AsksFirst(byFirst));
        Assert.False(AsksFirst(bySecond));
    }

    [Fact]
    public async Task A_staff_web_reads_its_kind_and_its_session_holds_while_the_decision_cant_answer()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, m => { Guests(m.Passwords()); Decided(m); });
        var ada = await UserAsync(host, "ada.admin@example.test", "Correct-horse-18");
        Staffing.Staff[ada] = true;
        var (admin, _) = await WebAsync(host, recheck: TimeSpan.Zero, client: "admin");
        await using var _admin = admin;
        using var browser = new HttpClient(new TwoSites(host, admin));
        var page = await browser.GetStringAsync("https://localhost/Identity/Account/Login", Ct);
        using (await browser.PostAsync("https://localhost/Identity/Account/Login?handler=Password", new FormUrlEncodedContent(new Dictionary<string, string>
               {
                   ["Name"] = "ada.admin@example.test", ["Password"] = "Correct-horse-18", ["ReturnUrl"] = "/",
                   ["__RequestVerificationToken"] = Antiforgery().Match(page).Groups[1].Value,
               }), Ct))
        {
        }

        var caller = await browser.GetStringAsync("https://web.test/caller", Ct);
        var first = await AccessAsync(browser);
        Staffing.FailingOnce[ada] = true;
        var held = await AccessAsync(browser);
        var next = await AccessAsync(browser);

        Assert.Equal("Staff", caller);
        // The provider couldn't decide just then: the session keeps the token it has, and refreshes at the next request.
        Assert.Equal(first, held);
        Assert.NotEqual(first, next);
        Assert.Equal("StaffMember", (await SendAsync(Client(host), "identity.whoami", new { }, next)).Body.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task A_grant_issued_before_sessions_were_kept_takes_its_authorizations_id_once_and_for_all()
    {
        var db = await DatabaseAsync();
        var legacy = true;
        // As Levee issued them before: no session id, nothing of how the sign-in was proved.
        await using var app = await HostAsync(db, m => Decided(m.Passwords()), services: services => services.AddOpenIddict().AddServer(o =>
            o.AddEventHandler<OpenIddict.Server.OpenIddictServerEvents.ProcessSignInContext>(handler => handler.UseInlineHandler(context =>
            {
                if (legacy && context.Principal is { } principal)
                {
                    OpenIddict.Abstractions.OpenIddictExtensions.RemoveClaims(principal, "sid");
                    OpenIddict.Abstractions.OpenIddictExtensions.RemoveClaims(principal, "levee.amr");
                }
                return ValueTask.CompletedTask;
            }).SetOrder(int.MinValue))));
        var id = await UserAsync(app, "eli.legacy@example.test", "Correct-horse-19");
        using var http = Client(app);

        var tokens = await SignInAsync(http, "eli.legacy@example.test", "Correct-horse-19");
        legacy = false;
        // Two replicas refreshing it, the second within the leeway a refresh token is honored again for.
        JsonElement[] both = [await RefreshAsync(http, tokens), await RefreshAsync(http, tokens)];
        Assert.All(both, t => Assert.True(t.TryGetProperty("id_token", out _), t.ToString()));
        var sids = both.Select(t => IdClaims(t).GetProperty("sid").GetString()).ToList();
        var later = await RefreshAsync(http, both[0]);

        // Its access token names no session, so a record that takes one is no one's until its session refreshes.
        Assert.False(IdClaims(tokens).TryGetProperty("sid", out _));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.whoami", new { }, tokens.GetProperty("access_token").GetString())).Status);
        // They agree on one, which stays.
        Assert.Single(sids.Distinct());
        Assert.False(string.IsNullOrEmpty(sids[0]));
        Assert.Equal(sids[0], IdClaims(later).GetProperty("sid").GetString());
        Assert.Equal(sids[0], (await WhoAsync(http, later)).Session);
        // The app is still asked, with no method to go on.
        Assert.Contains(Staffing.Asked[id], d => d.Method == "");
    }
}
