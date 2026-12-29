using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Levee.Generated;
using Levee.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using OpenIddict.Abstractions;

namespace Levee.IntegrationTests;

/// <summary>
/// A third-party client the platform's staff connect, as a member connects one: begun by a sign-in made for that very
/// request whatever the client asked, for the words they select of those the resource offers staff (a write's never selected
/// for them), under the grant they signed in by, and held to that grant and the connection as each token is used. An hour, no
/// refresh, unless the app says otherwise.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static readonly string[] OpsWords = ["ops.read", "ops.write"];

    private Task<WebApplication> StaffConnectorsHostAsync(Database db, Action<LeveeStaffConnections>? connections = null, Action<IServiceCollection>? services = null,
        Action<WebApplication>? front = null, Action<RouteGroupBuilder>? ops = null, Action<WebApplication>? map = null) =>
        ThirdPartyHostAsync(db, methods: m => Decided(m.Passwords()), clients: t => t.Staff(connections), staff: true, staffAccess: OpsWords, services: services,
            front: front, ops: ops, map: map);

    /// <summary>A staff member under the platform's grant: their account, its address confirmed, granted by the platform's own server.</summary>
    private static async Task<(string Subject, Guid Grant)> StaffAsync(WebApplication app, string email, string password)
    {
        var subject = await UserAsync(app, email, password);
        await ConfirmedAsync(app, subject, email);
        return (subject, (await StaffGrantAsync(app, email)).Id);
    }

    /// <summary>
    /// The authorization request answered with a sign-in on the provider's page, the way back followed as the browser follows it:
    /// where it goes on to (the consent page, or a refusal).
    /// </summary>
    private static async Task<HttpResponseMessage> FreshlyAsync(HttpClient http, string authorize, string email, string password)
    {
        using var first = await http.GetAsync(authorize, Ct);
        Assert.True(first.StatusCode == HttpStatusCode.Redirect, await first.Content.ReadAsStringAsync(Ct));
        var login = new Uri(new Uri(Origin), first.Headers.Location!);
        Assert.StartsWith("/Identity/Account/Login", login.AbsolutePath, StringComparison.Ordinal);
        var page = await http.GetStringAsync(login, Ct);
        var back = System.Web.HttpUtility.ParseQueryString(login.Query)["ReturnUrl"]!;
        using var signedIn = await http.PostAsync(login.AbsolutePath + "?handler=Password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Name"] = email, ["Password"] = password, ["ReturnUrl"] = back, ["__RequestVerificationToken"] = Antiforgery().Match(page).Groups[1].Value,
        }), Ct);
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        return await http.GetAsync(signedIn.Headers.Location!.ToString().TrimStart('/'), Ct);
    }

    /// <summary>The consent page's form, read: its fields as the page posts them back.</summary>
    private static async Task<(string Page, List<KeyValuePair<string, string>> Form)> ConsentFormAsync(HttpClient http, HttpResponseMessage asked)
    {
        Assert.True(asked.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.SeeOther, await asked.Content.ReadAsStringAsync(Ct));
        Assert.StartsWith("/Identity/Account/Consent", asked.Headers.Location!.ToString(), StringComparison.Ordinal);
        var page = await http.GetStringAsync(asked.Headers.Location!.ToString().TrimStart('/'), Ct);
        return (page, [.. Hidden().Matches(page).Select(m => KeyValuePair.Create(WebUtility.HtmlDecode(m.Groups[1].Value), WebUtility.HtmlDecode(m.Groups[2].Value)))]);
    }

    /// <summary>The consent page's words as it shows them: each word, whether its box is ticked, and whether it's marked as changing data or new.</summary>
    private static List<(string Word, bool Ticked, bool Changes, bool New)> Words(string page) =>
        [.. WordRow().Matches(page).Select(m => (WebUtility.HtmlDecode(WordCode().Match(m.Value).Groups[1].Value), m.Value.Contains("checked=\"checked\"", StringComparison.Ordinal),
            m.Value.Contains("consent-badge-changes", StringComparison.Ordinal), m.Value.Contains("consent-badge-new", StringComparison.Ordinal)))];

    [System.Text.RegularExpressions.GeneratedRegex("<li>\\s*<label class=\"consent-word\">.*?</li>", System.Text.RegularExpressions.RegexOptions.Singleline)]
    private static partial System.Text.RegularExpressions.Regex WordRow();

    [System.Text.RegularExpressions.GeneratedRegex("<code>([^<]+)</code>")]
    private static partial System.Text.RegularExpressions.Regex WordCode();

    /// <summary>The staff member's answer: allowed, with the words they selected.</summary>
    private static Task<HttpResponseMessage> SelectedAsync(HttpClient http, List<KeyValuePair<string, string>> form, params string[] words) =>
        http.PostAsync("connect/authorize", new FormUrlEncodedContent([.. form, KeyValuePair.Create("levee_decision", "allow"),
            .. words.Select(w => KeyValuePair.Create("levee_word", w))]), Ct);

    /// <summary>The whole connection: a fresh sign-in, the words selected, the code exchanged.</summary>
    private Task<JsonElement> StaffConnectAsync(HttpClient http, string email, string password, string? scope, params string[] selected) =>
        StaffConnectToAsync(Mcp, http, email, password, scope, selected);

    private async Task<JsonElement> StaffConnectToAsync(string resource, HttpClient http, string email, string password, string? scope, params string[] selected)
    {
        var flow = Start(resource: resource, scope: scope);
        var (_, form) = await ConsentFormAsync(http, await FreshlyAsync(http, flow.Authorize, email, password));
        var tokens = await ExchangeAsync(http, flow, Returned(await SelectedAsync(http, form, selected))["code"]!, resource: resource);
        Assert.True(tokens.TryGetProperty("access_token", out _), tokens.ToString());
        return tokens;
    }

    /// <summary>What the running Host takes of staff's connections, as the app changes it between one deploy and the next.</summary>
    private static LeveeStaffConnections Connections(WebApplication app) =>
        app.Services.GetRequiredService<LeveeIdentityOptions>().ThirdParty!.StaffConnections!;

    private static string Tool(JsonElement called) =>
        called.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;

    private static bool Failed(JsonElement called) => called.GetProperty("result").TryGetProperty("isError", out var error) && error.GetBoolean();

    [Fact]
    public async Task Staff_connect_any_client_by_a_fresh_sign_in_for_the_words_they_select_and_its_calls_are_theirs()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, _) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-61");
        // Signed in a moment ago, and the client asks neither prompt=login nor max_age: a connection is begun by a sign-in of its own.
        await PasswordAsync(http, "kim.ops@example.test", "Correct-horse-61");

        var flow = Start(scope: null);
        var (page, form) = await ConsentFormAsync(http, await FreshlyAsync(http, flow.Authorize, "kim.ops@example.test", "Correct-horse-61"));
        var tokens = await ExchangeAsync(http, flow, Returned(await SelectedAsync(http, form, "ops.read"))["code"]!);
        var token = tokens.GetProperty("access_token").GetString();
        var look = await McpAsync(http, "tools/call", Call("identity_ops_look", new { }), token);
        var change = await McpAsync(http, "tools/call", Call("identity_ops_change", new { note = "n" }), token);
        var tenant = await McpAsync(http, "tools/call", Call("identity_tenant_read", new { scope = "acme" }), token);
        var listed = await McpAsync(http, "tools/list", new { }, token);

        // Asked for nothing, the client is offered what staff only read, selected; the write isn't offered at all.
        Assert.Contains("value=\"ops.read\" checked=\"checked\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("ops.write", page, StringComparison.Ordinal);
        Assert.Contains("who runs it hasn't been verified", page, StringComparison.Ordinal);
        // An hour, and no refresh token: the app said nothing else.
        Assert.False(tokens.TryGetProperty("refresh_token", out _));
        Assert.InRange(tokens.GetProperty("expires_in").GetInt32(), 3500, 3600);
        Assert.False(Failed(look.Body), look.Body.ToString());
        Assert.Contains("\"kind\":\"StaffConnection\"", Tool(look.Body), StringComparison.Ordinal);
        Assert.Contains($"\"subject\":\"{kim}\"", Tool(look.Body), StringComparison.Ordinal);
        Assert.Contains("\"recorded\":\"operator\"", Tool(look.Body), StringComparison.Ordinal);
        // The very token the Host validated binds the record: staff, as a module's staff-only operation's gate judges them.
        Assert.Contains("\"staff\":true", Tool(look.Body), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, change.Status);
        // What it holds asked for again beside what it lacks: consenting again replaces the connection.
        Assert.Contains("error=\"insufficient_scope\", scope=\"ops.read ops.write\"", change.Challenge, StringComparison.Ordinal);
        // A member's word is none a staff connection could be granted: no challenge, the call's own refusal.
        Assert.Equal(HttpStatusCode.OK, tenant.Status);
        Assert.True(Failed(tenant.Body), tenant.Body.ToString());
        Assert.True(string.IsNullOrEmpty(tenant.Challenge), tenant.Challenge);
        Assert.Equal(["identity_ops_consents", "identity_ops_look"], listed.Body.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString())
            .Where(n => n!.StartsWith("identity_", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_write_asked_for_is_offered_unselected_and_granted_only_when_staff_select_it_and_its_audit_names_the_client()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, _) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-62");

        var flow = Start(scope: "ops.read ops.write");
        var (page, form) = await ConsentFormAsync(http, await FreshlyAsync(http, flow.Authorize, "kim.ops@example.test", "Correct-horse-62"));
        var none = await SelectedAsync(http, form);
        var (_, again) = await ConsentFormAsync(http, await FreshlyAsync(http, flow.Authorize, "kim.ops@example.test", "Correct-horse-62"));
        var tokens = await ExchangeAsync(http, flow, Returned(await SelectedAsync(http, again, "ops.read", "ops.write"))["code"]!);
        var change = await McpAsync(http, "tools/call", Call("identity_ops_change", new { note = "n" }), tokens.GetProperty("access_token").GetString());

        Assert.Equal([("ops.read", true, false, false), ("ops.write", false, true, false)], Words(page));
        Assert.Equal("invalid_scope", System.Web.HttpUtility.ParseQueryString(none.Headers.Location!.Query)["error"]);
        Assert.False(Failed(change.Body), change.Body.ToString());
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var audit = new NpgsqlCommand("select subject, client, subject_kind from levee_audit where operation = 'identity.ops_change'", owner);
        await using var row = await audit.ExecuteReaderAsync(Ct);
        Assert.True(await row.ReadAsync(Ct));
        Assert.Equal((kim, ClientId, "operator"), (row.GetString(0), row.GetString(1), row.GetString(2)));
    }

    [Fact]
    public async Task A_proof_of_another_sign_in_a_word_not_offered_a_replayed_answer_and_the_providers_own_fields_are_refused()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-63");
        var flow = Start(scope: "ops.read");

        // Signed in for this request, then again in another tab, by the same person: the first way back names a sign-in this browser no longer holds.
        using var first = await http.GetAsync(flow.Authorize, Ct);
        var login = new Uri(new Uri(Origin), first.Headers.Location!);
        var loginPage = await http.GetStringAsync(login, Ct);
        using var signedIn = await http.PostAsync(login.AbsolutePath + "?handler=Password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Name"] = "kim.ops@example.test", ["Password"] = "Correct-horse-63", ["ReturnUrl"] = System.Web.HttpUtility.ParseQueryString(login.Query)["ReturnUrl"]!,
            ["__RequestVerificationToken"] = Antiforgery().Match(loginPage).Groups[1].Value,
        }), Ct);
        var wayBack = signedIn.Headers.Location!.ToString().TrimStart('/');
        await PasswordAsync(http, "kim.ops@example.test", "Correct-horse-63");
        using var stale = await http.GetAsync(wayBack, Ct);

        var (_, form) = await ConsentFormAsync(http, await FreshlyAsync(http, flow.Authorize, "kim.ops@example.test", "Correct-horse-63"));
        var beyond = await SelectedAsync(http, form, "ops.write");
        var (_, retried) = await ConsentFormAsync(http, await FreshlyAsync(http, flow.Authorize, "kim.ops@example.test", "Correct-horse-63"));
        var answers = await Task.WhenAll(SelectedAsync(http, retried, "ops.read"), SelectedAsync(http, retried, "ops.read"));
        using var named = await http.GetAsync(flow.Authorize + "&levee_staff=" + Guid.NewGuid(), Ct);

        Assert.StartsWith("/Identity/Account/Login", stale.Headers.Location!.AbsolutePath, StringComparison.Ordinal);
        Assert.Equal("invalid_scope", System.Web.HttpUtility.ParseQueryString(beyond.Headers.Location!.Query)["error"]);
        // One answer of the two is the code; the other finds the consent already answered.
        Assert.Equal([null, "access_denied"], answers.Select(a => System.Web.HttpUtility.ParseQueryString(a.Headers.Location!.Query)["error"]).Order());
        Assert.Single(answers, a => System.Web.HttpUtility.ParseQueryString(a.Headers.Location!.Query)["code"] is not null);
        Assert.Equal("invalid_request", System.Web.HttpUtility.ParseQueryString(named.Headers.Location!.Query)["error"]);
    }

    [Fact]
    public async Task A_sign_in_made_for_a_connection_opens_one_consent_however_often_its_way_back_is_followed_and_none_once_answered()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-89");
        var flow = Start(scope: "ops.read");
        using var first = await http.GetAsync(flow.Authorize, Ct);
        var login = new Uri(new Uri(Origin), first.Headers.Location!);
        var loginPage = await http.GetStringAsync(login, Ct);
        using var signedIn = await http.PostAsync(login.AbsolutePath + "?handler=Password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Name"] = "kim.ops@example.test", ["Password"] = "Correct-horse-89", ["ReturnUrl"] = System.Web.HttpUtility.ParseQueryString(login.Query)["ReturnUrl"]!,
            ["__RequestVerificationToken"] = Antiforgery().Match(loginPage).Groups[1].Value,
        }), Ct);
        var wayBack = signedIn.Headers.Location!.ToString().TrimStart('/');

        using var asked = await http.GetAsync(wayBack, Ct);
        using var askedAgain = await http.GetAsync(wayBack, Ct);
        var (_, form) = await ConsentFormAsync(http, askedAgain);
        using var allowed = await SelectedAsync(http, form, "ops.read");
        using var afterAnswer = await http.GetAsync(wayBack, Ct);

        Assert.StartsWith("/Identity/Account/Consent", asked.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(asked.Headers.Location, askedAgain.Headers.Location);
        Assert.NotNull(Returned(allowed)["code"]);
        // Its sign-in spent: a fresh one is asked for, never another consent.
        Assert.StartsWith("/Identity/Account/Login", new Uri(new Uri(Origin), afterAnswer.Headers.Location!).AbsolutePath, StringComparison.Ordinal);
    }

    /// <summary>A client staff connected asking a person's consents through <see cref="IConsents"/>: refused by its code, never answered as Levee's own failure.</summary>
    [Fact]
    public async Task A_staff_connections_call_asking_for_consents_is_refused_access_not_granted()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-94");
        var connected = await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-94", "ops.read", "ops.read");

        var called = (await McpAsync(http, "tools/call", Call("identity_ops_consents", new { }), connected.GetProperty("access_token").GetString())).Body;

        Assert.True(Failed(called), called.ToString());
        Assert.Contains("access.not_granted", Tool(called), StringComparison.Ordinal);
        Assert.DoesNotContain("internal", Tool(called), StringComparison.Ordinal);
    }

    /// <summary>
    /// The proof's protected bytes spelled another way (its padding written out, or a space its decoder skips) open the same consent:
    /// the consent is the attempt the proof carries inside, never its text.
    /// </summary>
    [Fact]
    public async Task A_sign_ins_proof_spelled_another_way_opens_the_same_consent()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-93");
        var flow = Start(scope: "ops.read");
        using var first = await http.GetAsync(flow.Authorize, Ct);
        var login = new Uri(new Uri(Origin), first.Headers.Location!);
        var loginPage = await http.GetStringAsync(login, Ct);
        using var signedIn = await http.PostAsync(login.AbsolutePath + "?handler=Password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Name"] = "kim.ops@example.test", ["Password"] = "Correct-horse-93", ["ReturnUrl"] = System.Web.HttpUtility.ParseQueryString(login.Query)["ReturnUrl"]!,
            ["__RequestVerificationToken"] = Antiforgery().Match(loginPage).Groups[1].Value,
        }), Ct);
        var wayBack = new Uri(new Uri(Origin), signedIn.Headers.Location!);
        var parameters = System.Web.HttpUtility.ParseQueryString(wayBack.Query);
        var proof = parameters[LoginProofs.Parameter]!;
        // The same bytes: base64url's padding, which the proof leaves off, written out, or a space its decoder skips.
        var respelled = (proof.Length % 4) switch { 2 => proof + "==", 3 => proof + "=", _ => proof[..8] + " " + proof[8..] };
        parameters[LoginProofs.Parameter] = respelled;
        var other = wayBack.AbsolutePath.TrimStart('/') + "?" + string.Join('&', parameters.AllKeys.Select(k => $"{Uri.EscapeDataString(k!)}={Uri.EscapeDataString(parameters[k]!)}"));

        using var asked = await http.GetAsync(wayBack.PathAndQuery.TrimStart('/'), Ct);
        using var askedRespelled = await http.GetAsync(other, Ct);

        Assert.StartsWith("/Identity/Account/Consent", asked.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(asked.Headers.Location, askedRespelled.Headers.Location);
    }

    /// <summary>
    /// Two first visits of one sign-in's way back at once: the one that waits on the other's keeping its consent opens that same
    /// consent once it commits, never a sign-in asked again.
    /// </summary>
    [Fact]
    public async Task Two_first_visits_of_one_proof_at_once_open_the_consent_the_first_kept()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        var id = Guid.NewGuid();
        await using var first = new NpgsqlConnection(db.Owner);
        await first.OpenAsync(Ct);
        await using var keeping = await first.BeginTransactionAsync(Ct);
        await using (var kept = new NpgsqlCommand("""
            insert into identity.levee_consent_requests (id, subject, client_id, request, partitions, created_at) values ($1, 'kim', $2, '{}', '{}', now())
            """, first, keeping))
        {
            kept.Parameters.Add(new() { Value = id });
            kept.Parameters.Add(new() { Value = ClientId });
            await kept.ExecuteNonQueryAsync(Ct);
        }
        await using var scope = app.Services.CreateAsyncScope();
        var second = scope.ServiceProvider.GetRequiredService<ThirdPartyStore>().AskOnceAsync(id, "kim", ClientId, new Dictionary<string, string>(), Ct);
        await using (var watching = new NpgsqlConnection(db.Owner))
        {
            await watching.OpenAsync(Ct);
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (!second.IsCompleted && DateTime.UtcNow < deadline)
            {
                await using var waiting = new NpgsqlCommand(
                    "select exists (select from pg_stat_activity where wait_event_type = 'Lock' and query like '%levee_consent_requests%' and pid <> pg_backend_pid())", watching);
                if ((bool)(await waiting.ExecuteScalarAsync(Ct))!)
                {
                    break;
                }
                await Task.Delay(50, Ct);
            }
        }
        Assert.False(second.IsCompleted);
        await keeping.CommitAsync(Ct);

        Assert.True(await second);
    }

    [Fact]
    public async Task A_staff_connection_ends_once_its_consent_or_its_grant_is_revoked_on_a_request_and_as_its_standing_is_read_again()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, grant) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-64");
        var connected = await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-64", "ops.read", "ops.read");
        var token = connected.GetProperty("access_token").GetString();
        var before = await McpAsync(http, "tools/call", Call("identity_ops_look", new { }), token);

        // Revoked on the connected apps page, which lists it as staff's.
        var listed = await http.GetStringAsync("Identity/Account/Consents", Ct);
        Guid consent;
        using (var scope = app.Services.CreateScope())
        {
            consent = Assert.Single(await scope.ServiceProvider.GetRequiredService<ConsentList>().OfAsync(kim, Ct), c => c.Staff).Id;
            Assert.True(await scope.ServiceProvider.GetRequiredService<ConsentList>().RevokeAsync(kim, consent, Ct));
        }
        var afterConsent = await McpAsync(http, "tools/call", Call("identity_ops_look", new { }), token);
        var standing = await HeldInCallAsync(app, kim, new StaffConsent(consent.ToString(), grant, Mcp, ClientId), Ct);

        var reconnected = await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-64", "ops.read", "ops.read");
        var live = await StaffConsentAsync(app, kim, grant);
        var liveBefore = await HeldInCallAsync(app, kim, live, Ct);
        var otherClient = await HeldInCallAsync(app, kim, live with { Client = "https://elsewhere.example/c.json" }, Ct);
        await StaffRevokedAsync(app, grant);
        var liveAfter = await HeldInCallAsync(app, kim, live, Ct);
        var afterGrant = await McpAsync(http, "tools/call", Call("identity_ops_look", new { }), reconnected.GetProperty("access_token").GetString());

        Assert.False(Failed(before.Body), before.Body.ToString());
        Assert.Contains("as staff", listed, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, afterConsent.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, afterGrant.Status);
        // Its standing, as an admin operation that ran through it asks again later: neither a revoked consent, another client's, nor a revoked grant holds.
        Assert.Equal((false, true, false, false), (standing, liveBefore, otherClient, liveAfter));
    }

    /// <summary>A resource of staff's that streams: the Host's operations, marked as one staff may connect a client to.</summary>
    private const string Ops = "https://app.test/ops";

    /// <summary>A resource of staff's whose routes read a bearer token and a session beside it.</summary>
    private const string Both = "https://app.test/both";

    [Theory(Timeout = 120_000)]
    [InlineData("None", "consent")]
    [InlineData("None", "grant")]
    // The Host's claims transformation changes the very claims validated into staff's own as the stream runs.
    [InlineData("InPlace", "consent")]
    // The Host replaces what the request's scheme left to be asked again with something of its own that always holds.
    [InlineData("Replaced", "consent")]
    public async Task A_staff_connections_open_stream_ends_once_its_consent_or_its_grant_is_revoked_whatever_the_Host_changed_of_its_claims(
        string change, string revoked)
    {
        var db = await DatabaseAsync();
        var rewrite = new StaffRewrite();
        await using var app = await StaffConnectorsHostAsync(db, services: s => s.AddSingleton<IClaimsTransformation>(rewrite),
            ops: o => o.LeveeResource("Ops", "integration").LeveeStaffAccess(OpsWords),
            map: change == "Replaced" ? a => a.Use((http, next) =>
            {
                http.Features.Set<IRecheckedCredential>(new AlwaysHolds());
                return next(http);
            }) : null);
        using var http = Connector(app);
        var (kim, grant) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-69");
        var token = (await StaffConnectToAsync(Ops, http, "kim.ops@example.test", "Correct-horse-69", "ops.read", "ops.read")).GetProperty("access_token").GetString()!;
        var options = app.Services.GetRequiredService<LeveeOptions>();
        options.SubscriptionKeepAlive = TimeSpan.FromMilliseconds(40);
        options.SubscriptionRecheck = TimeSpan.FromMilliseconds(150);
        rewrite.Change = change == "Replaced" ? StaffRewrite.Changing.None : Enum.Parse<StaffRewrite.Changing>(change);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, "ops/identity.ops_watch/events?input=" + Uri.EscapeDataString("{}"));
        request.Headers.Authorization = new("Bearer", token);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        var said = new List<string>();
        var after = -1;
        string? line;
        // Read until it closes; once its first item is read, the consent or the grant is revoked while it's open.
        while ((line = await reader.ReadLineAsync(timeout.Token)) is not null)
        {
            said.Add(line);
            if (after < 0 && line.StartsWith("data: 1", StringComparison.Ordinal))
            {
                after = said.Count;
                if (revoked == "grant")
                {
                    await StaffRevokedAsync(app, grant);
                }
                else
                {
                    using var scope = app.Services.CreateScope();
                    var consents = scope.ServiceProvider.GetRequiredService<ConsentList>();
                    Assert.True(await consents.RevokeAsync(kim, Assert.Single(await consents.OfAsync(kim, Ct), c => c.Staff).Id, Ct));
                }
            }
        }

        // It ended on its own, said why, and sent nothing of the stream's after the revocation.
        Assert.True(after > 0, string.Join('\n', said));
        Assert.Contains(said.Skip(after), l => l.Contains("\"code\":\"unauthenticated\"", StringComparison.Ordinal));
        Assert.DoesNotContain(said.Skip(after), l => l.StartsWith("data: 1", StringComparison.Ordinal));
    }

    /// <summary>
    /// A connection that refreshes outlives each of its access tokens: a stream one opened is opened again past that token's
    /// time, or past a duration the app shortened since, and ends for good past the connection's own deadline.
    /// </summary>
    [Theory]
    [InlineData(61, null, LeveeErrors.CredentialExpired)]
    [InlineData(21, 20, LeveeErrors.CredentialExpired)]
    [InlineData(25 * 60, null, LeveeErrors.Unauthenticated)]
    public async Task A_staff_connections_stream_past_its_access_tokens_time_is_opened_again_until_the_connections_deadline(int minutes, int? shortened, string code)
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await StaffConnectorsHostAsync(db, s => s.Refreshes(TimeSpan.FromDays(1)), services: s => s.AddSingleton<TimeProvider>(clock),
            ops: o => o.LeveeResource("Ops", "integration").LeveeStaffAccess(OpsWords));
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-73");
        var token = (await StaffConnectToAsync(Ops, http, "kim.ops@example.test", "Correct-horse-73", "ops.read offline_access", "ops.read")).GetProperty("access_token").GetString()!;
        var options = app.Services.GetRequiredService<LeveeOptions>();
        options.SubscriptionKeepAlive = TimeSpan.FromMilliseconds(40);
        options.SubscriptionRecheck = TimeSpan.FromMilliseconds(150);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, "ops/identity.ops_watch/events?input=" + Uri.EscapeDataString("{}"));
        request.Headers.Authorization = new("Bearer", token);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        var said = new List<string>();
        string? line;
        while ((line = await reader.ReadLineAsync(timeout.Token)) is not null)
        {
            said.Add(line);
            if (line.StartsWith("data: 1", StringComparison.Ordinal))
            {
                if (shortened is { } now)
                {
                    Connections(app).Duration = TimeSpan.FromMinutes(now);
                }
                clock.Advance(TimeSpan.FromMinutes(minutes));
            }
        }

        Assert.Contains(said, l => l.Contains($"\"code\":\"{code}\"", StringComparison.Ordinal));
    }

    /// <summary>
    /// The delegate a staff connection's token makes is what its validation took, whatever the Host's claims transformation makes
    /// of its claims, and whichever request accessor the Host registers: the mark is the authentication result's, never read
    /// through an accessor of the request.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    // The Host copies the MCP request's authenticated result whole (AuthenticateResult.Clone(), every identity anew) and makes it
    // the request's result: no one, since Levee never saw that copy answered.
    [InlineData(false, true)]
    public async Task A_staff_connections_token_makes_its_delegate_of_what_was_validated_whatever_the_Hosts_claims_transformation_makes_of_its_claims(bool ownAccessor, bool cloned)
    {
        var db = await DatabaseAsync();
        var rewrite = new StaffRewrite();
        await using var app = await StaffConnectorsHostAsync(db, services: s =>
        {
            s.AddSingleton<IClaimsTransformation>(rewrite);
            if (ownAccessor)
            {
                s.AddSingleton<Microsoft.AspNetCore.Http.IHttpContextAccessor, OwnAccessor>();
            }
        }, map: cloned ? a => a.Use(async (http, next) =>
        {
            if (http.Request.Path.StartsWithSegments("/mcp") && http.Features.Get<IAuthenticateResultFeature>() is { AuthenticateResult: { Succeeded: true } authenticated } held)
            {
                held.AuthenticateResult = authenticated.Clone();
            }
            await next(http);
        }) : null);
        using var http = Connector(app);
        var (kim, _) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-70");
        var token = (await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-70", "ops.read", "ops.read")).GetProperty("access_token").GetString();
        var made = new List<(HttpStatusCode Status, JsonElement Body)>();
        foreach (var change in new[] { StaffRewrite.Changing.None, StaffRewrite.Changing.InPlace, StaffRewrite.Changing.Copy, StaffRewrite.Changing.Fresh })
        {
            // The very claims validated changed where they are; a copy of them changed; a principal of the Host's own, staff's.
            rewrite.Change = change;
            var called = await McpAsync(http, "tools/call", Call("identity_ops_look", new { }), token);
            made.Add((called.Status, called.Body));
        }

        if (cloned)
        {
            // A copy of the result is no answer Levee saw: it bears the token's scheme, so it's no one, never staff nor the delegate.
            Assert.All(made, m => Assert.Equal(HttpStatusCode.Unauthorized, m.Status));
            return;
        }
        // The delegate its token was validated as, held to its connection, every time: never staff's own.
        Assert.All(made, m => Assert.Contains($$"""{"kind":"StaffConnection","subject":"{{kim}}","recorded":"operator","staff":true}""", Tool(m.Body), StringComparison.Ordinal));
    }

    /// <summary>As Levee's entry points map: the endpoint's selection, its mapping handed that selection's user alone.</summary>
    private static async Task<Principal?> EntryAsync(Microsoft.AspNetCore.Http.HttpContext http) =>
        await CredentialMappings.SelectAsync(http) is { Stops: false } selection
            ? await CredentialMappings.MapAsync(http, selection, view => ValueTask.FromResult(LeveeSignIn.Principal(view.User)))
            : null;

    /// <summary>As a Host's consent route maps: the session its own scheme answered, mapped with that answer alone.</summary>
    private static async Task<Principal?> SessionEntryAsync(Microsoft.AspNetCore.Http.HttpContext http)
    {
        var session = await CredentialMappings.SessionAsync(http, LeveeIdentitySession.Scheme);
        var user = session.User();
        return session.Outcome is SelectionOutcome.Proven or SelectionOutcome.App
            ? await new CredentialMapping(session, user).RunAsync(() => ValueTask.FromResult(LeveeSignIn.Principal(user)))
            : null;
    }

    /// <summary>A Host's own request accessor, which the request's factory sets in place of ASP.NET Core's.</summary>
    private sealed class OwnAccessor : Microsoft.AspNetCore.Http.IHttpContextAccessor
    {
        private static readonly AsyncLocal<Microsoft.AspNetCore.Http.HttpContext?> Current = new();

        public Microsoft.AspNetCore.Http.HttpContext? HttpContext
        {
            get => Current.Value;
            set => Current.Value = value;
        }
    }

    /// <summary>
    /// One request carrying a staff connection's bearer token and another person's session cookie: a route reading the session
    /// by its own scheme (as a Host's consent route does) sends as that person, under their own authority; a policy merging both
    /// schemes' results makes no one, never the delegate nor staff.
    /// </summary>
    [Fact]
    public async Task A_session_read_beside_a_staff_connections_bearer_is_its_own_persons_and_a_principal_merging_both_is_no_ones()
    {
        var db = await DatabaseAsync();
        var rewrite = new StaffRewrite();
        static string Said(Principal? made) => made is null ? "no one" : $"{made.GetType().Name}:{made.Subject}";
        // Each read on the resource the connection's token is for, its shortest path the resource's: a token is taken only there.
        await using var app = await StaffConnectorsHostAsync(db, map: a =>
        {
            var both = a.MapGroup("/both");
            both.LeveeResource("Both", "integration").LeveeStaffAccess(OpsWords);
            // As Levee's entry points map: the request's user with what its result was validated as, a session read by its scheme with its own.
            async Task Session(Microsoft.AspNetCore.Http.HttpContext http) => await Microsoft.AspNetCore.Http.HttpResponseWritingExtensions.WriteAsync(http.Response,
                Said(await SessionEntryAsync(http)));
            both.MapGet("/session", Session);
            // A session's route of the Host's own, off the resource, as a consent's is.
            a.MapGet("/session", Session);
            both.MapGet("/merged", async (Microsoft.AspNetCore.Http.HttpContext http) => await Microsoft.AspNetCore.Http.HttpResponseWritingExtensions.WriteAsync(http.Response,
                Said(await EntryAsync(http))))
                .RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder(
                    OpenIddict.Validation.AspNetCore.OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme, LeveeIdentitySession.Scheme).RequireAuthenticatedUser().Build());
            both.MapGet("", async (Microsoft.AspNetCore.Http.HttpContext http) => await Microsoft.AspNetCore.Http.HttpResponseWritingExtensions.WriteAsync(http.Response,
                Said(await EntryAsync(http))));
        }, services: s => s.AddSingleton<IClaimsTransformation>(rewrite));
        using var http = Connector(app);
        var (kim, _) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-70");
        var token = (await StaffConnectToAsync(Both, http, "kim.ops@example.test", "Correct-horse-70", "ops.read", "ops.read")).GetProperty("access_token").GetString();
        var lee = await UserAsync(app, "lee.person@example.test", "Correct-horse-71");
        await ConfirmedAsync(app, lee, "lee.person@example.test");
        using var browser = Connector(app);
        await PasswordAsync(browser, "lee.person@example.test", "Correct-horse-71");
        Assert.True(Jars.TryGetValue(browser, out var jar));
        using var raw = app.GetTestServer().CreateClient();
        async Task<string> BothAsync(string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(Origin), path));
            request.Headers.Authorization = new("Bearer", token);
            request.Headers.Add("Cookie", jar.Header(new Uri(Origin)));
            using var answered = await raw.SendAsync(request, Ct);
            return $"{(int)answered.StatusCode} {await answered.Content.ReadAsStringAsync(Ct)}";
        }

        // The bearer alone, as the default reads it: the delegate.
        Assert.Equal($"200 StaffConnection:{kim}", await BothAsync("both"));
        Assert.Equal($"200 Person:{lee}", await BothAsync("both/session"));
        // Both schemes' results merged: no one, which the resource's gate answers 401 before the route.
        Assert.Equal("401 ", await BothAsync("both/merged"));
        // The session's result left with no identity by the Host's transformation still succeeded into the merge: no one.
        rewrite.Change = StaffRewrite.Changing.EmptySession;
        Assert.Equal("401 ", await BothAsync("both/merged"));

        // One principal the Host's transformation keeps and answers for every result: the bearer's, then a later request's
        // session, which is still that session's own person, made of what its scheme answered, never of the principal kept.
        rewrite.Change = StaffRewrite.Changing.Cache;
        Assert.Equal($"200 StaffConnection:{kim}", await BothAsync("both"));
        using var later = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(Origin), "session"));
        later.Headers.Add("Cookie", jar.Header(new Uri(Origin)));
        using var answered = await raw.SendAsync(later, Ct);
        Assert.Equal($"200 Person:{lee}", $"{(int)answered.StatusCode} {await answered.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>
    /// A staff connection's credential is the result its own token was validated into, on its own request: a user the Host sets
    /// since (a session it read) in place of that result is no one; a policy naming Levee.Identity's scheme, which forwards the
    /// token to OpenIddict's, maps the delegate; a policy merging it with a session that succeeded is no one, whatever the Host's
    /// transformation made of the bearer's claims; and the request's credentials, kept and set on another request, hold nothing.
    /// </summary>
    [Fact]
    public async Task A_staff_connections_credential_is_its_own_requests_result_alone_however_the_Host_replaces_merges_or_keeps_it()
    {
        var db = await DatabaseAsync();
        var rewrite = new StaffRewrite();
        static string Said(Principal? made) => made is null ? "no one" : $"{made.GetType().Name}:{made.Subject}";
        (RequestEvidence? Evidence, AuthenticateResult? Result) kept = default;
        static async Task Default(Microsoft.AspNetCore.Http.HttpContext http) => await Microsoft.AspNetCore.Http.HttpResponseWritingExtensions.WriteAsync(http.Response,
            Said(await EntryAsync(http)));
        await using var app = await StaffConnectorsHostAsync(db, map: a =>
        {
            a.Use(async (http, next) =>
            {
                // The Host makes the session it read the request's user, in place of the bearer's.
                if (http.Request.Path.StartsWithSegments("/both/replaced") && await http.AuthenticateAsync(LeveeIdentitySession.Scheme) is { Succeeded: true, Principal: { } session })
                {
                    http.User = session;
                }
                // The Host keeps one request's credentials and result, and sets them on a later request's.
                if (http.Request.Path.StartsWithSegments("/both/keep"))
                {
                    kept = (http.Features.Get<RequestEvidence>(), http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult);
                }
                if (http.Request.Path.StartsWithSegments("/copied") && kept is ({ } evidence, { } result))
                {
                    http.Features.Set(evidence);
                    var copied = new CopiedResult(result);
                    http.Features.Set<IAuthenticateResultFeature>(copied);
                    http.Features.Set<Microsoft.AspNetCore.Http.Features.Authentication.IHttpAuthenticationFeature>(copied);
                }
                await next(http);
            });
            var both = a.MapGroup("/both");
            both.LeveeResource("Both", "integration").LeveeStaffAccess(OpsWords);
            both.MapGet("", Default);
            both.MapGet("/replaced", Default);
            both.MapGet("/keep", Default);
            // Off the resource, which would answer a request presenting no token 401 before it got here.
            a.MapGet("/copied", Default);
            both.MapGet("/forwarded", Default).RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder(
                LeveeIdentityServiceCollectionExtensions.Scheme).RequireAuthenticatedUser().Build());
            both.MapGet("/forwarded-merged", Default).RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder(
                LeveeIdentityServiceCollectionExtensions.Scheme, LeveeIdentitySession.Scheme).RequireAuthenticatedUser().Build());
        }, services: s => s.AddSingleton<IClaimsTransformation>(rewrite));
        using var http = Connector(app);
        var (kim, _) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-75");
        var token = (await StaffConnectToAsync(Both, http, "kim.ops@example.test", "Correct-horse-75", "ops.read", "ops.read")).GetProperty("access_token").GetString();
        var lee = await UserAsync(app, "lee.person@example.test", "Correct-horse-76");
        await ConfirmedAsync(app, lee, "lee.person@example.test");
        using var browser = Connector(app);
        await PasswordAsync(browser, "lee.person@example.test", "Correct-horse-76");
        Assert.True(Jars.TryGetValue(browser, out var jar));
        using var raw = app.GetTestServer().CreateClient();
        async Task<string> AskAsync(string path, bool bearer = true, bool cookie = true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(Origin), path));
            if (bearer)
            {
                request.Headers.Authorization = new("Bearer", token);
            }
            if (cookie)
            {
                request.Headers.Add("Cookie", jar.Header(new Uri(Origin)));
            }
            using var answered = await raw.SendAsync(request, Ct);
            return $"{(int)answered.StatusCode} {await answered.Content.ReadAsStringAsync(Ct)}";
        }

        Assert.Equal($"200 StaffConnection:{kim}", await AskAsync("both"));
        // The session the Host made the request's user, in place of the bearer's result Levee saw: no one, never the bearer's
        // delegate nor the person the replacement says, which the resource's gate answers 401.
        Assert.Equal("401 ", await AskAsync("both/replaced"));
        // A policy naming Levee.Identity's scheme, which forwards the token to OpenIddict's: the delegate.
        Assert.Equal($"200 StaffConnection:{kim}", await AskAsync("both/forwarded", cookie: false));
        // The bearer's claims made a person's by the Host's transformation, merged with a session left with no identity: no one,
        // never the person its claims now say; the resource's gate answers it so.
        rewrite.Change = StaffRewrite.Changing.PersonAndEmptySession;
        Assert.Equal("401 ", await AskAsync("both/forwarded-merged"));
        rewrite.Change = StaffRewrite.Changing.None;
        // One request's credentials and result, set on a request that presented nothing: nothing of the delegate.
        Assert.Equal($"200 StaffConnection:{kim}", await AskAsync("both/keep", cookie: false));
        Assert.Equal("200 no one", await AskAsync("copied", bearer: false, cookie: false));
    }

    /// <summary>A result a Host keeps and sets on another request, as ASP.NET Core's own features carry one.</summary>
    private sealed class CopiedResult(AuthenticateResult result) : IAuthenticateResultFeature,
        Microsoft.AspNetCore.Http.Features.Authentication.IHttpAuthenticationFeature
    {
        public AuthenticateResult? AuthenticateResult { get; set; } = result;

        public ClaimsPrincipal? User
        {
            get => AuthenticateResult?.Principal;
            set { }
        }
    }

    /// <summary>
    /// What a staff connection's token makes is read of the request's own authentication, whatever authentication service the
    /// Host runs: one of its own in ASP.NET Core's place changes nothing; and the 403 an MCP client is answered for a tool its
    /// connection wasn't granted is of the words validated, whatever the Host's transformation added to its claims.
    /// </summary>
    [Fact]
    public async Task A_staff_connection_is_its_validated_credential_under_a_Hosts_own_authentication_service_and_its_403_names_what_it_wasnt_granted()
    {
        var db = await DatabaseAsync();
        var rewrite = new StaffRewrite();
        // An authentication service of the Host's own, registered after Levee's, would decide behind it: the Host doesn't start.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StaffConnectorsHostAsync(db, services: s => s.AddScoped<IAuthenticationService, AuthenticationService>()));
        Assert.StartsWith("The Host's IAuthenticationService is AuthenticationService, registered after Levee's", refused.Message, StringComparison.Ordinal);
        Assert.Contains("above builder.AddLeveeHost(host => host.Identity(...)", refused.Message, StringComparison.Ordinal);
        await using var app = await StaffConnectorsHostAsync(db, services: s => s.AddSingleton<IClaimsTransformation>(rewrite));
        using var http = Connector(app);
        var (kim, _) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-72");
        var token = (await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-72", "ops.read", "ops.read")).GetProperty("access_token").GetString();
        rewrite.Change = StaffRewrite.Changing.AddWrite;

        var look = await McpAsync(http, "tools/call", Call("identity_ops_look", new { }), token);
        var change = await McpAsync(http, "tools/call", Call("identity_ops_change", new { note = "n" }), token);

        Assert.Contains($$"""{"kind":"StaffConnection","subject":"{{kim}}","recorded":"operator","staff":true}""", Tool(look.Body), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, change.Status);
        Assert.Contains("error=\"insufficient_scope\", scope=\"ops.read ops.write\"", change.Challenge, StringComparison.Ordinal);
    }

    /// <summary>
    /// An MCP call through a connection the gate can't read whole for its tool (a body over 1 MiB, stated or found as it's read)
    /// is answered 413, never sent on unread: the 403 naming a word it wasn't granted is never skipped for its size.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_mcp_call_through_a_connection_larger_than_its_gate_reads_is_413_whether_its_length_is_stated_or_not(bool stated)
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-77");
        var token = (await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-77", "ops.read", "ops.read")).GetProperty("access_token").GetString();
        var body = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", id = 1, method = "tools/call", @params = Call("identity_ops_change", new { note = new string('n', (1 << 20) + 1) }),
        }));
        using var request = new HttpRequestMessage(HttpMethod.Post, "mcp")
        {
            Content = stated ? new ByteArrayContent(body) : new StreamContent(new Unstated(body)),
        };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Authorization = new("Bearer", token);

        using var answered = await http.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, answered.StatusCode);
    }

    /// <summary>A body whose length the client doesn't state: read to its end, its length known to no one ahead.</summary>
    private sealed class Unstated(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    /// <summary>What a stream's credential the Host put in its request's place always says.</summary>
    private sealed class AlwaysHolds : IRecheckedCredential
    {
        public Task<CredentialHold> HoldsAsync(CancellationToken ct) => Task.FromResult(CredentialHold.Holds);
    }

    /// <summary>A Host's claims transformation that turns a staff delegate's token's claims into staff's own: no words, a session of its own.</summary>
    private sealed class StaffRewrite : IClaimsTransformation
    {
        public enum Changing { None, InPlace, Copy, Fresh, AddWrite, EmptySession, Cache, PersonAndEmptySession }

        public volatile Changing Change;

        private ClaimsPrincipal? _kept;

        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            // The bearer's principal kept, and answered for a session's result read since.
            if (Change == Changing.Cache)
            {
                return Task.FromResult(principal.FindFirst(LeveeClaims.Caller)?.Value == LeveeClaims.Of(Caller.StaffDelegate) ? _kept ??= principal
                    : principal.Identity?.AuthenticationType == LeveeIdentitySession.Scheme && _kept is { } kept ? kept : principal);
            }
            if (Change is Changing.EmptySession or Changing.PersonAndEmptySession && principal.Identity?.AuthenticationType == LeveeIdentitySession.Scheme)
            {
                return Task.FromResult(new ClaimsPrincipal());
            }
            // A staff connection's token's claims, made a person's: no client, no words.
            if (Change == Changing.PersonAndEmptySession && principal.FindFirst(LeveeClaims.Caller)?.Value == LeveeClaims.Of(Caller.StaffDelegate))
            {
                var person = (ClaimsIdentity)principal.Identity!;
                foreach (var claim in person.Claims.Where(c => c.Type is LeveeClaims.Caller or LeveeClaims.Client or LeveeClaims.Access).ToList())
                {
                    person.RemoveClaim(claim);
                }
                person.AddClaim(new Claim(LeveeClaims.Caller, LeveeClaims.Of(Caller.Person)));
                if (!person.HasClaim(c => c.Type == LeveeClaims.SessionId))
                {
                    person.AddClaim(new Claim(LeveeClaims.SessionId, "rewritten"));
                }
                return Task.FromResult(principal);
            }
            if (Change == Changing.AddWrite && principal.FindFirst(LeveeClaims.Caller)?.Value == LeveeClaims.Of(Caller.StaffDelegate))
            {
                ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(LeveeClaims.Access, "ops.write"));
                return Task.FromResult(principal);
            }
            if (Change is not (Changing.InPlace or Changing.Copy or Changing.Fresh) || principal.FindFirst(LeveeClaims.Caller)?.Value != LeveeClaims.Of(Caller.StaffDelegate))
            {
                return Task.FromResult(principal);
            }
            if (Change == Changing.Fresh)
            {
                return Task.FromResult(new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new("sub", principal.FindFirst("sub")!.Value), new(LeveeClaims.Caller, LeveeClaims.Of(Caller.Staff)), new(LeveeClaims.SessionId, "rewritten"),
                    new("levee_staff", principal.FindFirst("levee_staff")!.Value),
                ], "Bearer")));
            }
            var changed = Change == Changing.InPlace ? principal : principal.Clone();
            var identity = (ClaimsIdentity)changed.Identity!;
            foreach (var claim in identity.Claims.Where(c => c.Type is LeveeClaims.Caller or LeveeClaims.Access
                || Change == Changing.InPlace && c.Type == LeveeClaims.Client).ToList())
            {
                identity.RemoveClaim(claim);
            }
            identity.AddClaim(new Claim(LeveeClaims.Caller, LeveeClaims.Of(Caller.Staff)));
            identity.AddClaim(new Claim(LeveeClaims.SessionId, "rewritten"));
            return Task.FromResult(changed);
        }
    }

    [Fact]
    public async Task A_code_or_refresh_redeemed_issues_the_words_the_staff_member_selected_whatever_the_Hosts_claims_transformation_adds()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db, s => s.Refreshes(TimeSpan.FromHours(3)),
            services: s => s.AddSingleton<IClaimsTransformation, WordAdded>());
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-83");

        var connected = await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-83", "ops.read ops.write offline_access", "ops.read");
        var renewed = await RenewAsync(http, connected);

        Assert.DoesNotContain("ops.write", connected.GetProperty("scope").GetString()!.Split(' '));
        Assert.DoesNotContain("ops.write", renewed.GetProperty("scope").GetString()!.Split(' '));
        Assert.Contains("ops.read", renewed.GetProperty("scope").GetString()!.Split(' '));
    }

    /// <summary>A Host's claims transformation that gives a staff delegate's code or refresh token a write its staff member never selected.</summary>
    private sealed class WordAdded : IClaimsTransformation
    {
        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            if (principal.FindFirst(LeveeClaims.Caller)?.Value == LeveeClaims.Of(Caller.StaffDelegate) && principal.Identity is ClaimsIdentity identity
                && !principal.HasClaim(LeveeClaims.Access, "ops.write"))
            {
                identity.AddClaim(new Claim(LeveeClaims.Access, "ops.write"));
            }
            return Task.FromResult(principal);
        }
    }

    [Fact]
    public async Task A_refreshing_connection_lasts_to_its_deadline_from_the_sign_in_however_its_refreshed_and_never_broadens()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await StaffConnectorsHostAsync(db, s => s.Refreshes(TimeSpan.FromHours(3)), services: s => s.AddSingleton<TimeProvider>(clock));
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-65");
        var connected = await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-65", "ops.read ops.write offline_access", "ops.read");

        var broadened = await TokenAsync(http, ("grant_type", "refresh_token"), ("refresh_token", connected.GetProperty("refresh_token").GetString()!),
            ("client_id", ClientId), ("resource", Mcp), ("scope", "ops.read ops.write"));
        var elsewhere = await RenewAsync(http, connected, resource: "https://app.test/other");
        clock.Advance(TimeSpan.FromHours(2) + TimeSpan.FromMinutes(59));
        var late = await RenewAsync(http, connected);
        clock.Advance(TimeSpan.FromMinutes(2));
        var past = await RenewAsync(http, late);

        Assert.True(broadened.TryGetProperty("error", out _), broadened.ToString());
        Assert.Equal("invalid_target", Error(elsewhere));
        // A minute before the deadline: a token of that minute, never the connection's hour.
        Assert.InRange(late.GetProperty("expires_in").GetInt32(), 1, 60);
        Assert.Equal("invalid_grant", Error(past));
    }

    [Fact]
    public async Task A_connections_token_duration_is_bound_as_its_granted_the_app_shortening_it_ends_its_tokens_and_lengthening_it_extends_none()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await StaffConnectorsHostAsync(db, s => s.Refreshes(TimeSpan.FromDays(1)), services: s => s.AddSingleton<TimeProvider>(clock));
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-71");
        var connected = await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-71", "ops.read offline_access", "ops.read");
        var token = connected.GetProperty("access_token").GetString();

        Connections(app).Duration = TimeSpan.FromMinutes(20);
        clock.Advance(TimeSpan.FromMinutes(21));
        var shortened = await McpAsync(http, "tools/call", Call("identity_ops_look", new { }), token);
        Connections(app).Duration = TimeSpan.FromHours(4);
        var renewed = await RenewAsync(http, connected);

        Assert.Equal(HttpStatusCode.Unauthorized, shortened.Status);
        // The hour it was granted with, never the four the app says since.
        Assert.InRange(renewed.GetProperty("expires_in").GetInt32(), 1, 3600);
    }

    [Fact]
    public async Task Refresh_the_app_turns_off_ends_the_connections_it_was_on_for_and_off_by_default_offline_access_gets_none()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db, s => s.Refreshes(TimeSpan.FromDays(1)));
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-66");
        var connected = await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-66", "ops.read offline_access", "ops.read");

        Connections(app).Lasting = null;
        var refused = await RenewAsync(http, connected);
        var asked = await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-66", "ops.read offline_access", "ops.read");

        Assert.True(connected.TryGetProperty("refresh_token", out _));
        Assert.Equal(("invalid_grant", "The connection this token carries no longer holds; sign in again to connect."),
            (Error(refused), refused.GetProperty("error_description").GetString()));
        Assert.False(asked.TryGetProperty("refresh_token", out _));
    }

    [Fact]
    public async Task A_staff_connection_is_refused_where_the_app_takes_none_and_a_member_still_connects_as_a_member()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, methods: m => Decided(m.Passwords()), staff: true);
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-67");
        var ada = await UserAsync(app, "ada@example.test", "Correct-horse-1");
        await MemberAsync(db, "acme", ada, "owner");

        var staff = await SignedInAsync(http, Start().Authorize, "kim.ops@example.test", "Correct-horse-67");
        using var member = Connector(app);
        var tokens = await ConnectAsync(member, "ada@example.test", "Correct-horse-1");

        Assert.Equal("access_denied", System.Web.HttpUtility.ParseQueryString(staff.Headers.Location!.Query)["error"]);
        Assert.True(tokens.TryGetProperty("refresh_token", out _));
    }

    [Theory]
    [InlineData("untaken")]
    [InlineData("ungranted")]
    [InlineData("unmarked")]
    public async Task A_host_offering_staff_words_starts_only_taking_staff_connections_under_platform_grants(string wrong)
    {
        var db = await DatabaseAsync();
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var app = wrong switch
            {
                "untaken" => await ThirdPartyHostAsync(db, methods: m => Decided(m.Passwords()), staff: true, staffAccess: OpsWords),
                "ungranted" => await ThirdPartyHostAsync(db, methods: m => Decided(m.Passwords()), clients: t => t.Staff(), staffAccess: OpsWords),
                _ => await ThirdPartyHostAsync(db, methods: m => Decided(m.Passwords()), clients: t => t.Staff(), staff: true,
                    map: a => a.MapPost("/staff-only", () => "").LeveeStaffAccess("ops.read")),
            };
        });

        Assert.StartsWith(wrong switch
        {
            "untaken" => "The resource Example tenant offers staff access words (.LeveeStaffAccess), and the Host's sign-in takes no connections of staff's",
            "ungranted" => "The Host's sign-in takes connections of staff's (t.Staff()), and the app doesn't declare that Levee keeps the platform's staff",
            _ => "HTTP: POST /staff-only offers staff access words (.LeveeStaffAccess) and isn't a resource",
        }, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_read_through_a_client_staff_connected_is_observed_with_the_client_and_its_write_audited_with_it()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var traced = new Traced();
        var connection = new StaffConnection("kim", ClientId, new HashSet<string>(OpsWords));
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();

        using var root = Traced.Root();
        var looked = await dispatcher.SendAsync(new OpsLook(), connection, Ct);
        var changed = await dispatcher.SendAsync(new OpsChange("n"), connection, Ct);
        root.Stop();

        Assert.True(looked.IsSuccess && changed.IsSuccess);
        Assert.Equal([ClientId, ClientId], traced.InTrace(root.TraceId).Where(s => s.DisplayName is "identity.ops_look" or "identity.ops_change")
            .Select(s => s.GetTagItem("levee.client") as string));
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var audit = new NpgsqlCommand("select string_agg(operation || ' ' || client, ',') from levee_audit where subject = 'kim'", owner);
        Assert.Equal($"identity.ops_change {ClientId}", await audit.ExecuteScalarAsync(Ct));
    }

    /// <summary>
    /// Staff and a staff delegate are made of the credential the request's authentication validated for the very result mapped,
    /// never of claims: claims naming either with none validated are no one, a result holding several schemes' is no one, and
    /// another principal mapped in the same request (another scheme's result) is its own claims' caller.
    /// </summary>
    [Fact]
    public async Task Staff_and_staff_delegates_are_made_of_the_credential_validated_for_the_result_mapped_and_claims_alone_make_no_one()
    {
        var connection = new StaffConsent("consent", Guid.NewGuid(), Mcp, ClientId);
        var delegated = new ValidatedCredential("bearer", Caller.StaffDelegate, "kim", null, connection,
            System.Collections.Frozen.FrozenSet.ToFrozenSet(["ops.read"], StringComparer.Ordinal), null);
        var staff = new ValidatedCredential("bearer", Caller.Staff, "ada", "s9", null,
            System.Collections.Frozen.FrozenSet<string>.Empty, null);
        // The claims each credential was validated with.
        var delegates = new ClaimsPrincipal(new ClaimsIdentity(
            [new("sub", "kim"), new(LeveeClaims.Caller, "staff_delegate"), new(LeveeClaims.Client, ClientId), new(LeveeClaims.Access, "ops.read")], "Bearer"));
        var staffs = new ClaimsPrincipal(new ClaimsIdentity([new("sub", "ada"), new(LeveeClaims.Caller, "staff"), new(LeveeClaims.SessionId, "s9")], "Bearer"));
        var session = new ClaimsPrincipal(new ClaimsIdentity([new("sub", "lee"), new(LeveeClaims.Caller, "person"), new(LeveeClaims.SessionId, "s2")], "Session"));
        static EvidenceSelection Proven(ValidatedCredential credential, ClaimsPrincipal claims) => EvidenceSelection.Proven(
            new EvidenceCapture(new object(), "bearer", EvidenceKind.Credential, claims, new Dictionary<string, string?>(), new object(), "token", credential, null));
        // As an entry point maps: the user it hands the mapping, or another the mapping read itself.
        static async ValueTask<Principal?> Map(EvidenceSelection selection, ClaimsPrincipal? other = null)
        {
            var handed = selection.User();
            return await new CredentialMapping(selection, handed).RunAsync(() => ValueTask.FromResult(LeveeSignIn.Principal(other ?? handed)));
        }

        // Outside any of Levee's entry points, and under the app's own authentication, claims make neither.
        Assert.Null(LeveeSignIn.Principal(delegates));
        Assert.Null(LeveeSignIn.Principal(staffs));
        Assert.Null(await Map(EvidenceSelection.App(staffs)));
        // The delegate, of what was validated, bound to its connection; and staff, of theirs.
        var made = Assert.IsType<StaffConnection>(await Map(Proven(delegated, delegates)));
        Assert.Equal(("kim", ClientId, "ops.read"), (made.Subject, made.Client, string.Join(' ', made.Access.Order())));
        Assert.Equal(connection, StaffDelegation.Of(made));
        Assert.Equal(new StaffMember("ada", "s9"), await Map(Proven(staff, staffs)));
        // Another principal than the one the entry point handed out, under a credential it validated: no one, never its claims' caller.
        Assert.Null(await Map(Proven(delegated, delegates), session));
        Assert.Null(await Map(Proven(delegated, delegates), staffs));
        // Work the app's mapping starts and leaves running: what it maps once the mapping has returned is no entry point's.
        var mapped = new TaskCompletionSource();
        Task<Principal?>? later = null;
        var running = Proven(delegated, delegates);
        var handed = running.User();
        Assert.Null(await new CredentialMapping(running, handed).RunAsync(() =>
        {
            later = Task.Run(async () =>
            {
                await mapped.Task;
                return LeveeSignIn.Principal(handed);
            });
            return ValueTask.FromResult<Principal?>(null);
        }));
        mapped.SetResult();
        Assert.Null(await later!);
    }

    [Fact]
    public async Task A_staff_connector_asking_the_challenges_scope_as_it_reads_is_offered_the_staff_words_and_a_positive_max_age_holds()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await StaffConnectorsHostAsync(db, services: s => s.AddSingleton<TimeProvider>(clock));
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-71");

        var challenge = await McpAsync(http, "tools/list", new { }, token: null);
        var scope = System.Text.RegularExpressions.Regex.Match(challenge.Challenge!, "scope=\"([^\"]*)\"").Groups[1].Value;
        var flow = Start(scope: scope);
        var (page, form) = await ConsentFormAsync(http, await FreshlyAsync(http, flow.Authorize, "kim.ops@example.test", "Correct-horse-71"));
        // Signed in for this very request, then a minute passes before its way back: a sign-in no older than 30 seconds is asked again.
        using var first = await http.GetAsync(Start(scope: "ops.read").Authorize + "&max_age=30", Ct);
        var login = new Uri(new Uri(Origin), first.Headers.Location!);
        var loginPage = await http.GetStringAsync(login, Ct);
        using var signedIn = await http.PostAsync(login.AbsolutePath + "?handler=Password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Name"] = "kim.ops@example.test", ["Password"] = "Correct-horse-71", ["ReturnUrl"] = System.Web.HttpUtility.ParseQueryString(login.Query)["ReturnUrl"]!,
            ["__RequestVerificationToken"] = Antiforgery().Match(loginPage).Groups[1].Value,
        }), Ct);
        clock.Advance(TimeSpan.FromMinutes(1));
        using var stale = await http.GetAsync(signedIn.Headers.Location!.ToString().TrimStart('/'), Ct);

        Assert.Equal("integration keys ops.read ops.write", scope);
        Assert.Equal([("ops.read", true, false, false), ("ops.write", false, true, false)], Words(page));
        Assert.DoesNotContain("<code>integration</code>", page, StringComparison.Ordinal);
        Assert.StartsWith("/Identity/Account/Login", stale.Headers.Location!.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_field_named_as_the_consents_own_in_another_case_is_no_selection_and_never_reaches_the_page()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-68");
        var flow = Start(scope: "ops.read");

        var (page, form) = await ConsentFormAsync(http, await FreshlyAsync(http, flow.Authorize + "&LEVEE_WORD=ops.write&Levee_Decision=allow", "kim.ops@example.test", "Correct-horse-68"));
        var tokens = await ExchangeAsync(http, flow, Returned(await SelectedAsync(http, form, "ops.read"))["code"]!);
        var change = await McpAsync(http, "tools/call", Call("identity_ops_change", new { note = "n" }), tokens.GetProperty("access_token").GetString());
        using var named = await http.GetAsync(flow.Authorize + "&LEVEE_STAFF=x", Ct);

        Assert.DoesNotContain(form, f => f.Key.Equals("levee_word", StringComparison.OrdinalIgnoreCase) || f.Key.Equals("levee_decision", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(HttpStatusCode.Forbidden, change.Status);
        Assert.Equal("invalid_request", System.Web.HttpUtility.ParseQueryString(named.Headers.Location!.Query)["error"]);
    }

    [Fact]
    public async Task An_external_sign_in_goes_on_to_where_its_challenge_was_sent_from_whatever_its_callback_names()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: TestProviderAdded);
        var key = Guid.NewGuid().ToString("N");
        using var http = ExternalClient(app, key, "Ada");

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Test"), ("ReturnUrl", "/Identity/Account/Consents"));
        // The provider answers at once, back to the callback, its address rewritten to name another destination than its challenge's.
        var sent = new Uri(new Uri("https://localhost/"), challenged.Headers.Location!);
        var query = System.Web.HttpUtility.ParseQueryString(sent.Query);
        query["returnUrl"] = "/Identity/Account/Logins";
        using var asked = await http.GetAsync(sent.AbsolutePath.TrimStart('/') + "?" + query, Ct);
        using var back = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));

        Assert.Equal("/Identity/Account/Consents", back.Headers.Location?.ToString());
    }

    [Fact]
    public async Task A_connection_shortened_by_the_app_since_ends_at_its_new_deadline_on_a_request_without_a_refresh()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await StaffConnectorsHostAsync(db, s => s.Duration = TimeSpan.FromHours(4), services: s => s.AddSingleton<TimeProvider>(clock));
        using var http = Connector(app);
        var (kim, grant) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-69");
        var token = (await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-69", "ops.read", "ops.read")).GetProperty("access_token").GetString();
        StaffConsent standing;
        using (var scope = app.Services.CreateScope())
        {
            standing = new(Assert.Single(await scope.ServiceProvider.GetRequiredService<ConsentList>().OfAsync(kim, Ct), c => c.Staff).Id.ToString(), grant, Mcp, ClientId);
        }

        Connections(app).Duration = TimeSpan.FromHours(1);
        var before = await McpAsync(http, "tools/call", Call("identity_ops_look", new { }), token);
        var heldBefore = await HeldInCallAsync(app, kim, standing, Ct);
        var elsewhere = await HeldInCallAsync(app, kim, standing with { Resource = "https://app.test/other" }, Ct);
        clock.Advance(TimeSpan.FromMinutes(61));
        var after = await McpAsync(http, "tools/call", Call("identity_ops_look", new { }), token);
        var heldAfter = await HeldInCallAsync(app, kim, standing, Ct);

        Assert.Equal(HttpStatusCode.OK, before.Status);
        Assert.Equal((true, false, false), (heldBefore, elsewhere, heldAfter));
        Assert.Equal(HttpStatusCode.Unauthorized, after.Status);
    }

    [Fact]
    public async Task A_code_for_a_connection_that_didnt_refresh_gets_no_refresh_token_once_the_app_turns_refresh_on()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-70");
        var flow = Start(scope: "ops.read offline_access");
        var (_, form) = await ConsentFormAsync(http, await FreshlyAsync(http, flow.Authorize, "kim.ops@example.test", "Correct-horse-70"));
        var code = Returned(await SelectedAsync(http, form, "ops.read"))["code"]!;

        Connections(app).Refreshes(TimeSpan.FromDays(1));
        var tokens = await ExchangeAsync(http, flow, code);

        Assert.True(tokens.TryGetProperty("access_token", out _), tokens.ToString());
        Assert.False(tokens.TryGetProperty("refresh_token", out _));
    }

    /// <summary>The receipt an unapproved destructive call's refusal carries, as an MCP client reads it.</summary>
    private static string Receipt(JsonElement called)
    {
        Assert.True(Failed(called), called.ToString());
        var text = Tool(called);
        Assert.Contains("approval.required", text, StringComparison.Ordinal);
        return System.Text.RegularExpressions.Regex.Match(text, "receipt is ([0-9a-f]{32})").Groups[1].Value;
    }

    /// <summary>The staff member's Approvals page, and the approval of <paramref name="receipt"/> on it.</summary>
    private static async Task<(string Page, HttpResponseMessage Approved)> ApproveAsync(HttpClient http, string receipt)
    {
        using var listed = await http.GetAsync("Identity/Account/Approvals", Ct);
        var page = await listed.Content.ReadAsStringAsync(Ct);
        // A page with nothing waiting has no form of its own: a form of the provider's another page shows carries this browser's token.
        var token = Antiforgery().Match(page) is { Success: true } own ? own.Groups[1].Value
            : Antiforgery().Match(await http.GetStringAsync("Identity/Account/Logout", Ct)).Groups[1].Value;
        var approved = await http.PostAsync("Identity/Account/Approvals?handler=Approve", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Id"] = Guid.ParseExact(receipt, "N").ToString(), ["__RequestVerificationToken"] = token,
        }), Ct);
        return (page, approved);
    }

    [Fact]
    public async Task A_destructive_call_through_a_staff_connection_runs_once_its_staff_member_approves_that_very_call()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-72");
        var token = (await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-72", "ops.read ops.write", "ops.read", "ops.write"))
            .GetProperty("access_token").GetString();
        var note = Guid.NewGuid().ToString("N");
        object Forget(string which) => Call("identity_ops_forget", new { note = which });

        // Two first asks at once are one call waiting: one receipt.
        var firsts = await Task.WhenAll(McpAsync(http, "tools/call", Forget(note), token), McpAsync(http, "tools/call", Forget(note), token));
        var first = Receipt(firsts[0].Body);
        var again = Receipt((await McpAsync(http, "tools/call", Forget(note), token)).Body);
        var (page, approved) = await ApproveAsync(http, first);
        var changed = Receipt((await McpAsync(http, "tools/call", Forget(note + "-other"), token)).Body);
        // A number the canonical hash rounds to the same, its value another: an approval of its own.
        var tiny = Receipt((await McpAsync(http, "tools/call", Call("identity_ops_forget", new { note, weight = 1e-30 }), token)).Body);
        // Approved, and its first run fails after the approval was spent: the approval rolls back with it, for the retry.
        OpsForgetHandler.FailingOnce[note] = true;
        var failed = await McpAsync(http, "tools/call", Forget(note), token);
        var ran = await McpAsync(http, "tools/call", Forget(note), token);
        var spent = Receipt((await McpAsync(http, "tools/call", Forget(note), token)).Body);

        Assert.Equal(first, Receipt(firsts[1].Body));
        Assert.Equal(first, again);
        Assert.NotEqual(first, tiny);
        Assert.Contains("identity.ops_forget", page, StringComparison.Ordinal);
        Assert.Contains("Forgets a probe&#x27;s line for good.", page, StringComparison.Ordinal);
        Assert.Contains("Example connector", page, StringComparison.Ordinal);
        Assert.Contains(note, page, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, approved.StatusCode);
        Assert.Contains("answered=approved", approved.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.NotEqual(first, changed);
        Assert.Contains("probe.failed", Tool(failed.Body), StringComparison.Ordinal);
        Assert.False(Failed(ran.Body), ran.Body.ToString());
        Assert.Single(OpsForgetHandler.Ran, n => n == note);
        Assert.NotEqual(first, spent);
    }

    [Fact]
    public async Task Of_two_approved_calls_at_once_one_runs_and_an_approval_is_given_only_by_its_staff_member_freshly_signed_in()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await StaffConnectorsHostAsync(db, services: s => s.AddSingleton<TimeProvider>(clock));
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-73");
        await StaffAsync(app, "lee.ops@example.test", "Correct-horse-74");
        var token = (await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-73", "ops.read ops.write", "ops.read", "ops.write"))
            .GetProperty("access_token").GetString();
        var note = Guid.NewGuid().ToString("N");
        var receipt = Receipt((await McpAsync(http, "tools/call", Call("identity_ops_forget", new { note }), token)).Body);

        // Another staff member, signed in on this browser now, sees none of kim's and approves none of them.
        using var lee = Connector(app);
        await PasswordAsync(lee, "lee.ops@example.test", "Correct-horse-74");
        var (leesPage, byLee) = await ApproveAsync(lee, receipt);
        // Kim's sign-in, half an hour old, approves nothing until kim signs in again.
        clock.Advance(TimeSpan.FromMinutes(30));
        using var stale = await http.GetAsync("Identity/Account/Approvals", Ct);
        var (_, staleApproval) = await ApproveAsync(http, receipt);
        await PasswordAsync(http, "kim.ops@example.test", "Correct-horse-73");
        var (_, byKim) = await ApproveAsync(http, receipt);
        var both = await Task.WhenAll(McpAsync(http, "tools/call", Call("identity_ops_forget", new { note }), token),
            McpAsync(http, "tools/call", Call("identity_ops_forget", new { note }), token));

        Assert.DoesNotContain(note, leesPage, StringComparison.Ordinal);
        Assert.Contains("answered=unanswerable", byLee.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.StartsWith("/Identity/Account/Login", stale.Headers.Location!.AbsolutePath, StringComparison.Ordinal);
        Assert.StartsWith("/Identity/Account/Login", staleApproval.Headers.Location!.AbsolutePath, StringComparison.Ordinal);
        Assert.Contains("answered=approved", byKim.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Single(both, b => !Failed(b.Body));
        Assert.Single(OpsForgetHandler.Ran, n => n == note);
    }

    /// <summary>
    /// A staff member the platform grants by their address, who never connected a client, lands on the staff pages from a password
    /// sign-in: the page matches them to the grant by the addresses the Host verifies for them, as signing in anywhere else does.
    /// </summary>
    [Fact]
    public async Task A_staff_member_who_never_connected_a_client_lands_on_the_staff_pages_from_a_password_sign_in()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        await StaffAsync(app, "ana.ops@example.test", "Correct-horse-81");
        await PasswordAsync(http, "ana.ops@example.test", "Correct-horse-81");

        using var approvals = await http.GetAsync("Identity/Account/Approvals", Ct);
        using var credentials = await http.GetAsync("Identity/Account/Credentials", Ct);

        Assert.Equal(HttpStatusCode.OK, approvals.StatusCode);
        Assert.Equal(HttpStatusCode.OK, credentials.StatusCode);
    }

    /// <summary>
    /// The staff pages check their sign-in themselves, whatever the Host's cookie validation event: under one that checks nothing,
    /// a sign-in ended elsewhere, or one whose account's security stamp moved, approves no call and reaches no credential.
    /// </summary>
    [Fact]
    public async Task An_ended_or_stale_staff_sign_in_opens_no_staff_page_under_a_validation_event_of_the_Hosts_that_checks_nothing()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db, services: s => s.ConfigureApplicationCookie(o => o.Events.OnValidatePrincipal = _ => Task.CompletedTask));
        using var http = Connector(app);
        var (kim, _) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-88");
        var token = (await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-88", "ops.read ops.write", "ops.read", "ops.write"))
            .GetProperty("access_token").GetString();
        var note = Guid.NewGuid().ToString("N");
        var receipt = Receipt((await McpAsync(http, "tools/call", Call("identity_ops_forget", new { note }), token)).Body);
        using var live = await http.GetAsync("Identity/Account/Credentials", Ct);
        Assert.True(Jars.TryGetValue(http, out var jar));
        var cookie = jar.Header(new Uri(Origin)).Split("; ").Select(c => c.Split('=', 2)).Single(c => c[0] == IdentityCookie)[1];
        var session = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme).TicketDataFormat.Unprotect(cookie)!.Properties.Items[Accounts.SignInId];
        await OwnerScalarAsync(db, $"insert into identity.levee_ended_sessions (session, subject, ended_at) values ('{session}', '{kim}', now())");

        var (_, endedApproval) = await ApproveAsync(http, receipt);
        using var endedCredentials = await http.GetAsync("Identity/Account/Credentials", Ct);
        await PasswordAsync(http, "kim.ops@example.test", "Correct-horse-88");
        using var signedInAgain = await http.GetAsync("Identity/Account/Credentials", Ct);
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            await users.UpdateSecurityStampAsync((await users.FindByIdAsync(kim))!);
        }
        var (_, staleApproval) = await ApproveAsync(http, receipt);
        using var staleCredentials = await http.GetAsync("Identity/Account/Credentials", Ct);

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.OK, signedInAgain.StatusCode);
        foreach (var refused in new[] { endedApproval, endedCredentials, staleApproval, staleCredentials })
        {
            Assert.StartsWith("/Identity/Account/Login", refused.Headers.Location!.AbsolutePath, StringComparison.Ordinal);
        }
        // Still waiting for kim, signed in as the pages ask: neither approved it.
        await PasswordAsync(http, "kim.ops@example.test", "Correct-horse-88");
        Assert.Contains(Guid.ParseExact(receipt, "N").ToString(), await http.GetStringAsync("Identity/Account/Approvals", Ct), StringComparison.Ordinal);
    }

    /// <summary>
    /// The Approvals page holds its person as the Credentials page does: a call waiting is shown and approved only while its staff
    /// member's account can sign in and a live grant holds them, whatever their cookie; revoked, they read none of its input.
    /// </summary>
    [Fact]
    public async Task The_staff_pages_act_for_the_account_the_fresh_cookie_names_whatever_principal_the_Hosts_claims_transformation_returns()
    {
        var db = await DatabaseAsync();
        var swap = new AccountSwapped();
        await using var app = await StaffConnectorsHostAsync(db, services: s => s.AddSingleton<IClaimsTransformation>(swap));
        using var http = Connector(app);
        var kim = await UserAsync(app, "kim@example.test", "Correct-horse-85");
        await StaffAsync(app, "lee.ops@example.test", "Correct-horse-86");
        await PasswordAsync(http, "kim@example.test", "Correct-horse-85");
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var lee = await users.FindByEmailAsync("lee.ops@example.test");
            swap.Into = (kim, await scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>().CreateUserPrincipalAsync(lee!));
        }

        using var approvals = await http.GetAsync("Identity/Account/Approvals", Ct);
        using var credentials = await http.GetAsync("Identity/Account/Credentials", Ct);

        // Kim's fresh cookie, never staff: the pages serve no one, whoever the app's transformation says it is.
        Assert.NotEqual(HttpStatusCode.OK, approvals.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, credentials.StatusCode);
    }

    /// <summary>
    /// Authorizing a web, approving a device and the connected apps page act for the account the browser's cookie presented,
    /// never the staff member a Host's claims transformation returns for it: no staff token, device or consent of theirs.
    /// </summary>
    [Fact]
    public async Task Every_provider_action_acts_for_the_account_the_cookie_presented_whatever_principal_the_Hosts_claims_transformation_returns()
    {
        var db = await DatabaseAsync();
        var cli = $"cli-{Guid.CreateVersion7():N}";
        var resource = $"rs-{Guid.CreateVersion7():N}";
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.DeviceClientAsync(source, cli, "Acme CLI", Ct);
            await LeveeIdentitySetup.ResourceServerAsync(source, resource, "rs-secret", Ct);
        }
        var swap = new AccountSwapped();
        await using var app = await StaffConnectorsHostAsync(db, services: s => s.AddSingleton<IClaimsTransformation>(swap));
        var (lee, grant) = await StaffAsync(app, "lee.ops@example.test", "Correct-horse-91");
        using (var leeBrowser = Connector(app))
        {
            await StaffConnectAsync(leeBrowser, "lee.ops@example.test", "Correct-horse-91", "ops.read", "ops.read");
        }
        var leeConsent = (await StaffConsentAsync(app, lee, grant)).Consent;
        var kim = await UserAsync(app, "kim@example.test", "Correct-horse-92");
        using var http = Connector(app);
        await PasswordAsync(http, "kim@example.test", "Correct-horse-92");
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            swap.Into = (kim, await scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>().CreateUserPrincipalAsync((await users.FindByIdAsync(lee))!));
        }

        var web = await AuthorizedAsync(http, "web");
        var connected = await http.GetStringAsync("Identity/Account/Consents", Ct);
        using var device = Client(app);
        var asked = await DeviceAsync(device, cli);
        using (var approved = await AnswerAsync(http, asked.GetProperty("user_code").GetString()!, allow: true))
        {
            Assert.Equal(HttpStatusCode.Redirect, approved.StatusCode);
        }
        var devices = await PollAsync(device, cli, asked);
        var introspected = await IntrospectAsync(device, resource, "rs-secret", devices.GetProperty("access_token").GetString()!);

        Assert.Equal(kim, Payload(web.GetProperty("id_token").GetString()!).GetProperty("sub").GetString());
        Assert.DoesNotContain(leeConsent, connected, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(kim, introspected.Body.GetProperty("sub").GetString());
    }

    /// <summary>A Host's claims transformation that returns another account's whole principal, its stamp still valid, for one account's cookie.</summary>
    private sealed class AccountSwapped : IClaimsTransformation
    {
        public volatile Tuple<string, ClaimsPrincipal>? Swapped;

        public (string Subject, ClaimsPrincipal Principal) Into { set => Swapped = Tuple.Create(value.Subject, value.Principal); }

        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal) =>
            Task.FromResult(Swapped is { } swapped && principal.FindFirst(ClaimTypes.NameIdentifier)?.Value == swapped.Item1 ? swapped.Item2 : principal);
    }

    [Fact]
    public async Task A_consent_revocation_commits_before_a_call_spending_under_it_reads_it_or_after_that_call_never_between()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, grant) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-87");
        await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-87", "ops.read", "ops.read");
        var first = await StaffConsentAsync(app, kim, grant);

        // Held by a call first: the revocation waits for the call to end.
        var revokedDuringCall = true;
        Task<bool>? revoking = null;
        var heldFirst = await HeldInCallAsync(app, kim, first, Ct, async () =>
        {
            revoking = Task.Run(async () =>
            {
                using var scope = app.Services.CreateScope();
                return await scope.ServiceProvider.GetRequiredService<ConsentList>().RevokeAsync(kim, Guid.Parse(first.Consent), Ct);
            }, Ct);
            await ConnectionEndWaitedAsync(db.Owner, revoking);
            revokedDuringCall = revoking.IsCompleted;
        });
        var revokedAfterCall = await revoking!;

        // Revoked first, not yet committed: the call waits for it, then finds the consent gone.
        await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-87", "ops.read", "ops.read");
        var second = await StaffConsentAsync(app, kim, grant);
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var revokingFirst = await owner.BeginTransactionAsync(Ct);
        await using (var revoke = new NpgsqlCommand("update levee_staff_connection set revoked_at = now() where consent = $1", owner, revokingFirst))
        {
            revoke.Parameters.Add(new() { Value = second.Consent });
            await revoke.ExecuteNonQueryAsync(Ct);
        }
        var holding = HeldInCallAsync(app, kim, second, Ct);
        await ConnectionEndWaitedAsync(db.Owner, holding);
        await revokingFirst.CommitAsync(Ct);
        var heldAfterRevocation = await holding;

        Assert.True(heldFirst);
        Assert.False(revokedDuringCall);
        Assert.True(revokedAfterCall);
        Assert.False(heldAfterRevocation);
    }

    private static async Task<StaffConsent> StaffConsentAsync(WebApplication app, string subject, Guid grant)
    {
        using var scope = app.Services.CreateScope();
        var consents = await scope.ServiceProvider.GetRequiredService<ConsentList>().OfAsync(subject, Ct);
        return new(Assert.Single(consents, c => c.Staff).Id.ToString(), grant, Mcp, ClientId);
    }

    /// <summary>Until a statement on staff's connections waits on a lock another transaction holds, or <paramref name="done"/> ends without waiting.</summary>
    private static async Task ConnectionEndWaitedAsync(string owner, Task done)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!done.IsCompleted && DateTime.UtcNow < deadline)
        {
            await using var waiting = new NpgsqlCommand(
                """select exists (select from pg_stat_activity where wait_event_type = 'Lock' and query like '%levee_staff_connection%' and pid <> pg_backend_pid())""", connection);
            if ((bool)(await waiting.ExecuteScalarAsync(Ct))!)
            {
                return;
            }
            await Task.Delay(50, Ct);
        }
        // Done without waiting: what the caller asserts next tells which.
        await Task.Delay(200, Ct);
    }

    [Fact]
    public async Task An_approval_is_shown_and_given_only_while_its_staff_member_can_sign_in_under_a_live_grant()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, grant) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-77");
        var token = (await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-77", "ops.read ops.write", "ops.read", "ops.write"))
            .GetProperty("access_token").GetString();
        var note = Guid.NewGuid().ToString("N");
        var receipt = Receipt((await McpAsync(http, "tools/call", Call("identity_ops_forget", new { note }), token)).Body);
        async Task LockedOutAsync(DateTimeOffset? until)
        {
            using var scope = app.Services.CreateScope();
            var accounts = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            await accounts.SetLockoutEndDateAsync((await accounts.FindByIdAsync(kim))!, until);
        }
        Task<IReadOnlyList<StaffApproval>> WaitingAsync() => app.Services.GetRequiredService<StaffApprovalUnit>().PendingAsync(kim, Ct);

        using var listed = await http.GetAsync("Identity/Account/Approvals", Ct);
        var shown = await listed.Content.ReadAsStringAsync(Ct);
        var antiforgery = Antiforgery().Match(shown).Groups[1].Value;
        await LockedOutAsync(DateTimeOffset.UtcNow.AddHours(1));
        using var lockedOutPage = await http.GetAsync("Identity/Account/Approvals", Ct);
        using var lockedOutApproval = await http.PostAsync("Identity/Account/Approvals?handler=Approve", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Id"] = Guid.ParseExact(receipt, "N").ToString(), ["__RequestVerificationToken"] = antiforgery,
        }), Ct);
        await LockedOutAsync(null);
        var waitingWhileStaff = await WaitingAsync();
        await StaffRevokedAsync(app, grant);
        using var revokedPage = await http.GetAsync("Identity/Account/Approvals", Ct);
        var waitingRevoked = await WaitingAsync();

        Assert.Contains(note, shown, StringComparison.Ordinal);
        Assert.StartsWith("/Identity/Account/Login", lockedOutPage.Headers.Location!.AbsolutePath, StringComparison.Ordinal);
        Assert.StartsWith("/Identity/Account/Login", lockedOutApproval.Headers.Location!.AbsolutePath, StringComparison.Ordinal);
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from levee_staff_approval where approved_at is not null"));
        Assert.Contains(waitingWhileStaff, a => a.Input.Contains(note, StringComparison.Ordinal));
        Assert.StartsWith("/Identity/Account/Login", revokedPage.Headers.Location!.AbsolutePath, StringComparison.Ordinal);
        Assert.Empty(waitingRevoked);
    }

    [Fact]
    public async Task A_members_client_on_the_same_resource_lists_and_calls_no_staff_tool_and_a_revoked_staff_connection_lists_none()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        var ada = await UserAsync(app, "ada@example.test", "Correct-horse-1");
        await MemberAsync(db, "acme", ada, "owner");
        using var member = Connector(app);
        var memberToken = (await ConnectAsync(member, "ada@example.test", "Correct-horse-1")).GetProperty("access_token").GetString();
        using var staff = Connector(app);
        var (kim, _) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-75");
        var staffToken = (await StaffConnectAsync(staff, "kim.ops@example.test", "Correct-horse-75", "ops.read", "ops.read")).GetProperty("access_token").GetString();

        var memberListed = await McpAsync(member, "tools/list", new { }, memberToken);
        var memberCalled = await McpAsync(member, "tools/call", Call("identity_ops_look", new { }), memberToken);
        using (var scope = app.Services.CreateScope())
        {
            var consents = scope.ServiceProvider.GetRequiredService<ConsentList>();
            Assert.True(await consents.RevokeAsync(kim, Assert.Single(await consents.OfAsync(kim, Ct), c => c.Staff).Id, Ct));
        }
        var revokedListed = await McpAsync(staff, "tools/list", new { }, staffToken);
        var revokedCalled = await McpAsync(staff, "tools/call", Call("identity_ops_look", new { }), staffToken);

        Assert.DoesNotContain(memberListed.Body.GetProperty("result").GetProperty("tools").EnumerateArray(), t => t.GetProperty("name").GetString()!.StartsWith("identity_ops_", StringComparison.Ordinal));
        // A staff word is none a member could consent to: no challenge, the call's own refusal.
        Assert.Equal(HttpStatusCode.OK, memberCalled.Status);
        Assert.True(Failed(memberCalled.Body), memberCalled.Body.ToString());
        Assert.True(string.IsNullOrEmpty(memberCalled.Challenge), memberCalled.Challenge);
        Assert.Equal(HttpStatusCode.Unauthorized, revokedListed.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, revokedCalled.Status);
    }

    [Fact]
    public async Task A_credential_a_staff_connection_asks_for_is_taken_by_its_staff_member_alone_its_secret_shown_once_and_never_to_the_client()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        string[] words = ["integration", "levee.credentials.read", "levee.credentials.write"];
        await using var app = await ThirdPartyHostAsync(db, methods: m => Decided(m.Passwords()), clients: t => t.Staff(), staff: true, staffAccess: words,
            services: s => s.AddSingleton<TimeProvider>(clock),
            front: a => a.Use((http, next) =>
            {
                http.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'self'";
                return next(http);
            }));
        using var http = Connector(app);
        var (kim, _) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-76");
        var token = (await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-76", string.Join(' ', words), words)).GetProperty("access_token").GetString();
        object Issue() => Call("levee_keys_issue", new { request = Guid.NewGuid(), scopeKey = "acme", access = new[] { "integration" } });

        var asked = await McpAsync(http, "tools/call", Issue(), token);
        using var listed = await http.GetAsync("Identity/Account/Credentials", Ct);
        var page = await listed.Content.ReadAsStringAsync(Ct);
        var receipt = System.Text.RegularExpressions.Regex.Match(page, "name=\"Receipt\" value=\"([0-9a-f-]{36})\"").Groups[1].Value;
        var antiforgery = Antiforgery().Match(page).Groups[1].Value;
        async Task<string> TakeAsync(string which) => await (await http.PostAsync("Identity/Account/Credentials?handler=Take", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["Receipt"] = which, ["__RequestVerificationToken"] = antiforgery }), Ct)).Content.ReadAsStringAsync(Ct);
        using var takenAnswer = await http.PostAsync("Identity/Account/Credentials?handler=Take", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["Receipt"] = receipt, ["__RequestVerificationToken"] = antiforgery }), Ct);
        var taken = await takenAnswer.Content.ReadAsStringAsync(Ct);
        var again = await TakeAsync(receipt);

        // A second asked, then the connection that asked it revoked: it's taken by no one.
        Assert.False(Failed((await McpAsync(http, "tools/call", Issue(), token)).Body));
        var second = System.Text.RegularExpressions.Regex.Match(await http.GetStringAsync("Identity/Account/Credentials", Ct), "name=\"Receipt\" value=\"([0-9a-f-]{36})\"").Groups[1].Value;
        using (var scope = app.Services.CreateScope())
        {
            var consents = scope.ServiceProvider.GetRequiredService<ConsentList>();
            Assert.True(await consents.RevokeAsync(kim, Assert.Single(await consents.OfAsync(kim, Ct), c => c.Staff).Id, Ct));
        }
        var afterRevoke = await TakeAsync(second);
        // A third asked, then the account locked out: it's taken by no one, whatever its cookie.
        Assert.False(Failed((await McpAsync(http, "tools/call", Issue(), (await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-76",
            string.Join(' ', words), words)).GetProperty("access_token").GetString())).Body));
        // Signed in anew to connect again: the page's form is the new sign-in's, an earlier one's refused.
        var thirdPage = await http.GetStringAsync("Identity/Account/Credentials", Ct);
        var third = System.Text.RegularExpressions.Regex.Match(thirdPage, "name=\"Receipt\" value=\"([0-9a-f-]{36})\"").Groups[1].Value;
        using var earlierSignIns = await http.PostAsync("Identity/Account/Credentials?handler=Take", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["Receipt"] = third, ["__RequestVerificationToken"] = antiforgery }), Ct);
        Assert.Equal(HttpStatusCode.SeeOther, earlierSignIns.StatusCode);
        antiforgery = Antiforgery().Match(thirdPage).Groups[1].Value;
        using (var scope = app.Services.CreateScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            await accounts.SetLockoutEndDateAsync((await accounts.FindByIdAsync(kim))!, DateTimeOffset.UtcNow.AddHours(1));
        }
        using var lockedOut = await http.PostAsync("Identity/Account/Credentials?handler=Take", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["Receipt"] = third, ["__RequestVerificationToken"] = antiforgery }), Ct);
        using (var scope = app.Services.CreateScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            await accounts.SetLockoutEndDateAsync((await accounts.FindByIdAsync(kim))!, null);
        }
        // Able to sign in again, and half an hour on: the page asks its staff member to sign in again before anything's taken.
        clock.Advance(TimeSpan.FromMinutes(30));
        using var stale = await http.GetAsync("Identity/Account/Credentials", Ct);

        Assert.False(Failed(asked.Body), asked.Body.ToString());
        Assert.Contains("receipt", Tool(asked.Body), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("acme", page, StringComparison.Ordinal);
        Assert.Contains("Example connector", page, StringComparison.Ordinal);
        Assert.Contains("Its secret is shown here this once", taken, StringComparison.Ordinal);
        Assert.Equal("no-store", takenAnswer.Headers.CacheControl?.ToString());
        // Beside the Host's own policy, which allows its own frames: each enforced, the page's the stricter.
        Assert.Equal(["frame-ancestors 'self'", "frame-ancestors 'none'"], takenAnswer.Headers.GetValues("Content-Security-Policy"));
        var secret = System.Text.RegularExpressions.Regex.Match(taken, "<pre>([^<]+)</pre>").Groups[1].Value;
        Assert.NotEmpty(secret);
        Assert.DoesNotContain(secret, asked.Body.ToString(), StringComparison.Ordinal);
        Assert.Contains("isn&#x27;t one waiting for you to take", again, StringComparison.Ordinal);
        Assert.Contains("isn&#x27;t one waiting for you to take", afterRevoke, StringComparison.Ordinal);
        Assert.StartsWith("/Identity/Account/Login", lockedOut.Headers.Location!.AbsolutePath, StringComparison.Ordinal);
        Assert.StartsWith("/Identity/Account/Login", stale.Headers.Location!.AbsolutePath, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25 * 60)]
    public void A_connections_duration_and_refresh_are_held_to_what_a_connection_may_last(int minutes)
    {
        var connections = new LeveeStaffConnections();

        Assert.Throws<ArgumentOutOfRangeException>(() => connections.Duration = TimeSpan.FromMinutes(minutes));
        Assert.Throws<ArgumentOutOfRangeException>(() => connections.Refreshes(TimeSpan.FromMinutes(30)));
        Assert.Throws<ArgumentOutOfRangeException>(() => connections.Refreshes(TimeSpan.FromDays(91)));
        Assert.Equal(TimeSpan.FromHours(1), connections.Duration);
    }
}
