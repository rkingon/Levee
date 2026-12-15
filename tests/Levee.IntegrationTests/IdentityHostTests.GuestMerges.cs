using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Levee.IntegrationTests;

/// <summary>
/// The provider's side of a web's guest: started by the grant for the web's visitor, counted by the address it names, and
/// merged into the person who signs in on that web only by the web itself, proving both, the person signed in for this sign-in.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>A web's guest, as its server asks for one with its own credentials, naming its visitor's address.</summary>
    private static async Task<(HttpStatusCode Status, JsonElement Body)> WebGuestAsync(HttpClient http, string? address = null, string client = "funnel",
        string scope = "openid offline_access")
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "urn:levee:params:oauth:grant-type:guest", ["client_id"] = client, ["client_secret"] = client + "-secret", ["scope"] = scope,
        };
        if (address is not null)
        {
            form["levee_address"] = address;
        }
        using var response = await http.PostAsync("connect/token", new FormUrlEncodedContent(form), Ct);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    private static async Task<(string Subject, string Access)> WebGuestTokenAsync(HttpClient http, WebApplication host)
    {
        var (status, body) = await WebGuestAsync(http);
        Assert.Equal(HttpStatusCode.OK, status);
        var access = Access(body);
        return ((await SendAsync(Client(host), "identity.whoami", new { }, access)).Body.GetProperty("subject").GetString()!, access);
    }

    private static string Now(TimeProvider? clock = null) => (clock ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string NewTransfer() => Guid.NewGuid().ToString("N");

    /// <summary>The web's merge, as its callback asks for it.</summary>
    private static async Task<(HttpStatusCode Status, string Answer)> MergeAsync(HttpClient http, string person, string? guestToken, string guest, string transfer,
        string since, string client = "funnel", string? secret = null)
    {
        var form = new Dictionary<string, string>
        {
            ["client_id"] = client, ["client_secret"] = secret ?? client + "-secret", ["person_token"] = person, ["guest"] = guest, ["transfer"] = transfer,
            ["since"] = since,
        };
        if (guestToken is not null)
        {
            form["guest_token"] = guestToken;
        }
        using var response = await http.PostAsync("connect/guest/merge", new FormUrlEncodedContent(form), Ct);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return (response.StatusCode, body.TryGetProperty("error", out var error) ? error.GetString()! : body.GetProperty("merged").ToString());
    }

    /// <summary>
    /// A cookie of the provider's signing <paramref name="guest"/> in on a browser, as a release before this one wrote for a guest it
    /// started: this one writes none.
    /// </summary>
    private static async Task<string> ProviderGuestCookieAsync(WebApplication host, string guest, string? session = null)
    {
        using var scope = host.Services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = http;
        var user = await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByIdAsync(guest);
        var properties = new Microsoft.AspNetCore.Authentication.AuthenticationProperties { IsPersistent = true };
        (properties.Items[Accounts.Method], properties.Items[Accounts.SignInId]) = (Accounts.GuestMethod, session ?? Guid.NewGuid().ToString("N"));
        properties.Items[Accounts.AuthTime] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        await scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>().SignInAsync(user!, properties, Accounts.GuestMethod);
        return string.Join("; ", Microsoft.Net.Http.Headers.SetCookieHeaderValue.ParseList([.. http.Response.Headers.SetCookie.OfType<string>()])
            .Select(c => $"{c.Name}={c.Value}"));
    }

    private async Task<long> GuestRowsAsync(Database db, string where) =>
        (long)(await OwnerScalarAsync(db, $"select count(*) from identity.levee_guests where {where}"))!;

    [Fact]
    public async Task A_web_guests_merge_holds_the_web_to_its_own_guest_and_the_person_to_a_sign_in_of_its_own()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var host = await HostAsync(db, Guests);
        using var api = Client(host);
        var (guest, guestToken) = await WebGuestTokenAsync(api, host);
        var (other, otherToken) = await WebGuestTokenAsync(api, host);
        var since = Now();
        var person = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var elsewhere = Access(await CodeSignInAsync(Client(host), Address()));
        var native = Access((await GuestGrantAsync(api)).Body);
        var nativeSubject = (await SendAsync(api, "identity.whoami", new { }, native)).Body.GetProperty("subject").GetString()!;
        using var browser = Client(host);
        var browserGuest = Access(await GuestAsync(browser));
        var browserSubject = (await SendAsync(api, "identity.whoami", new { }, browserGuest)).Body.GetProperty("subject").GetString()!;

        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), await MergeAsync(api, person, guestToken, guest, NewTransfer(), since, secret: "guess"));
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), await MergeAsync(api, person, guestToken, guest, NewTransfer(), since, secret: ""));
        // A web not registered for guests merges none another web started.
        Assert.Equal((HttpStatusCode.Conflict, "guest_gone"), await MergeAsync(api, elsewhere, guestToken, guest, NewTransfer(), since, client: "web"));
        // The person's sign-in is another client's: the sign-in stops.
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), await MergeAsync(api, elsewhere, guestToken, guest, NewTransfer(), since));
        // The provider's guest proved by no token of this web's is kept for a try with one; nothing is decided.
        Assert.Equal((HttpStatusCode.Conflict, "guest_unproved"), await MergeAsync(api, person, native, nativeSubject, NewTransfer(), since));
        Assert.Equal((HttpStatusCode.Conflict, "guest_unproved"), await MergeAsync(api, person, browserGuest, browserSubject, NewTransfer(), since));
        // One that isn't the one its credential is lets the person sign in without it.
        Assert.Equal((HttpStatusCode.Conflict, "guest_gone"), await MergeAsync(api, person, guestToken, other, NewTransfer(), since));
        // A reference to a merge never decided decides nothing: the guest is still a guest, kept for a try with its credential.
        Assert.Equal((HttpStatusCode.Conflict, "guest_unproved"), await MergeAsync(api, person, null, guest, NewTransfer(), since));
        Assert.Equal(0L, await GuestRowsAsync(db, "member is not null"));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(api, "identity.whoami", new { }, otherToken)).Status);

        var transfer = NewTransfer();
        Assert.Equal((HttpStatusCode.OK, "True"), await MergeAsync(api, person, guestToken, guest, transfer, since));
        // Its answer lost, asked again: reported, never sent twice; another transfer of this web's is answered the same, its member's.
        Assert.Equal((HttpStatusCode.OK, "True"), await MergeAsync(api, person, guestToken, guest, transfer, since));
        Assert.Equal((HttpStatusCode.OK, "True"), await MergeAsync(api, person, guestToken, guest, NewTransfer(), since));
        var member = (await SendAsync(api, "identity.whoami", new { }, person)).Body.GetProperty("subject").GetString()!;
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{member}"]);
        Assert.Null(await FindAsync(host, guest));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(api, "identity.whoami", new { }, guestToken)).Status);
    }

    [Fact]
    public async Task A_web_guests_merge_takes_only_a_person_who_signed_in_for_this_sign_in_and_still_can()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var host = await HostAsync(db, Guests, services: s => s.AddSingleton<TimeProvider>(clock));
        using var api = Client(host);
        var (guest, guestToken) = await WebGuestTokenAsync(api, host);
        var signedIn = await CodeSignInAsync(Client(host), Address(), client: "funnel");
        var person = Access(signedIn);
        var at = clock.GetUtcNow().ToUnixTimeSeconds();
        clock.Advance(TimeSpan.FromMinutes(2));
        // A newly refreshed token of the same login is no fresher than the login.
        var refreshed = Access(await TokenAsync(api, ("grant_type", "refresh_token"), ("refresh_token", signedIn.GetProperty("refresh_token").GetString()!),
            ("client_id", "funnel"), ("client_secret", "funnel-secret")));

        string Since(long seconds) => seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        // A login a minute before the challenge (a person the provider already had signed in), however its token is new.
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), await MergeAsync(api, person, guestToken, guest, NewTransfer(), Since(at + 60)));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), await MergeAsync(api, refreshed, guestToken, guest, NewTransfer(), Since(at + 60)));
        // A challenge older than any sign-in is kept for, one in the future, and one no instant is.
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), await MergeAsync(api, person, guestToken, guest, NewTransfer(), Since(at - 3600)));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), await MergeAsync(api, person, guestToken, guest, NewTransfer(), Since(at + 600)));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), await MergeAsync(api, person, guestToken, guest, NewTransfer(), long.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        // An account locked since the code exchange.
        var member = (await SendAsync(api, "identity.whoami", new { }, person)).Body.GetProperty("subject").GetString()!;
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            await users.SetLockoutEndDateAsync((await users.FindByIdAsync(member))!, DateTimeOffset.UtcNow.AddHours(1));
        }
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), await MergeAsync(api, person, guestToken, guest, NewTransfer(), Since(at)));
        Assert.Equal(0L, await GuestRowsAsync(db, "member is not null"));
    }

    [Fact]
    public async Task A_web_guests_merge_holds_the_persons_sign_in_and_its_authorization_as_they_are_now()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        using var api = Client(host);
        var (guest, guestToken) = await WebGuestTokenAsync(api, host);
        var since = Now();
        var ended = await CodeSignInAsync(Client(host), Address(), client: "funnel");
        var revoked = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        // The first's sign-in ended (its web revoked it); the second's authorization alone revoked, its sign-in still live.
        using (var revoke = await api.PostAsync("connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["token"] = ended.GetProperty("refresh_token").GetString()!, ["token_type_hint"] = "refresh_token", ["client_id"] = "funnel", ["client_secret"] = "funnel-secret",
        }), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        }
        var revokedSubject = (await SendAsync(api, "identity.whoami", new { }, revoked)).Body.GetProperty("subject").GetString()!;
        await OwnerScalarAsync(db, $"update identity.\"OpenIddictAuthorizations\" set \"Status\" = 'revoked' where \"Subject\" = '{revokedSubject}'");

        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), await MergeAsync(api, Access(ended), guestToken, guest, NewTransfer(), since));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), await MergeAsync(api, revoked, guestToken, guest, NewTransfer(), since));
        // A sign-in ended (signed out elsewhere) whose authorization still stands.
        var signedOut = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var signedOutSubject = (await SendAsync(api, "identity.whoami", new { }, signedOut)).Body.GetProperty("subject").GetString()!;
        using (var scope = host.Services.CreateScope())
        {
            var token = await scope.ServiceProvider.GetRequiredService<OpenIddict.Validation.OpenIddictValidationService>().ValidateAccessTokenAsync(signedOut, Ct);
            await scope.ServiceProvider.GetRequiredService<GuestStore>().EndSessionAsync(signedOutSubject, token.FindFirst("sid")!.Value, Ct);
        }
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from identity.\"OpenIddictAuthorizations\" where \"Subject\" = '{signedOutSubject}' and \"Status\" = 'valid'"));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), await MergeAsync(api, signedOut, guestToken, guest, NewTransfer(), since));
        // The web no longer registered for guests by the time it asks.
        await using (var source = Npgsql.NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.WebClientAsync(source, "funnel", "funnel-secret", new Uri(Web), new Uri("https://web.test/signout-callback-oidc"), Ct);
        }
        var person = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), await MergeAsync(api, person, guestToken, guest, NewTransfer(), since));
        await using (var source = Npgsql.NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.WebClientAsync(source, "funnel", "funnel-secret", new Uri(Web), new Uri("https://web.test/signout-callback-oidc"), guests: true, Ct);
        }
        // A guest token under no authorization (asked without offline_access) is no credential to merge by.
        var (status, unrefreshable) = await WebGuestAsync(api, scope: "openid");
        Assert.Equal(HttpStatusCode.OK, status);
        var unrefreshableSubject = (await SendAsync(api, "identity.whoami", new { }, Access(unrefreshable))).Body.GetProperty("subject").GetString()!;
        person = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        Assert.Equal((HttpStatusCode.Conflict, "guest_unproved"), await MergeAsync(api, person, Access(unrefreshable), unrefreshableSubject, NewTransfer(), since));
    }

    /// <summary>
    /// A web guest's merge whose send failed as one that may pass is under way: the guest's own credential waits, and the
    /// transfer alone settles it, however long after (past any window the dispatcher keeps an answer for): never stranded.
    /// </summary>
    [Fact]
    public async Task A_web_guests_merge_that_may_pass_is_finished_by_its_own_transfer_however_long_after()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var host = await HostAsync(db, Guests, services: s => s.AddSingleton<TimeProvider>(clock));
        using var api = Client(host);
        var (guest, guestToken) = await WebGuestTokenAsync(api, host);
        var (later, laterToken) = await WebGuestTokenAsync(api, host);
        var since = Now(clock);
        var person = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var member = (await SendAsync(api, "identity.whoami", new { }, person)).Body.GetProperty("subject").GetString()!;
        Outbox.FailingOnce[guest] = true;
        Outbox.FailingOnce[later] = true;
        var (transfer, other) = (NewTransfer(), NewTransfer());

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "temporarily_unavailable"), await MergeAsync(api, person, guestToken, guest, transfer, since));
        // Under way: the guest's own credential waits, and the transfer alone finishes it.
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(api, "identity.whoami", new { }, guestToken)).Status);
        Assert.Equal((HttpStatusCode.OK, "True"), await MergeAsync(api, person, null, guest, transfer, since));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{member}"]);

        // A finished merge's guest record forgotten: the move that moved it still answers its member.
        await OwnerScalarAsync(db, $"delete from identity.levee_guests where subject = '{guest}'");
        Assert.Equal((HttpStatusCode.OK, "True"), await MergeAsync(api, person, null, guest, transfer, since));

        // Left under way past any window the dispatcher keeps an answer for, the sweep settles it by its claim.
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "temporarily_unavailable"), await MergeAsync(api, person, laterToken, later, other, since));
        clock.Advance(host.Services.GetRequiredService<LeveeOptions>().IdempotencyKeyLifetime + TimeSpan.FromHours(1));
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await IdentitySweep.ResumeAsync(scope.ServiceProvider, clock.GetUtcNow(), Ct);
        }
        Assert.Equal(1, Outbox.Promotions[$"{later}->{member}"]);
        Assert.Null(await FindAsync(host, later));
    }

    /// <summary>
    /// A web guest's merge asked while another transfer's move of it is under way is answered at once, never told the guest is
    /// gone: its token waits as the move does, so it's unproved for now, kept for a try; once that move is refused, the guest is
    /// as it was, and the retry merges it.
    /// </summary>
    [Fact]
    public async Task A_web_guests_merge_while_another_transfers_move_is_under_way_is_unproved_and_merges_once_that_one_is_refused()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var host = await HostAsync(db, Guests, services: s => s.AddSingleton<TimeProvider>(clock));
        using var api = Client(host);
        var (guest, guestToken) = await WebGuestTokenAsync(api, host);
        var since = Now(clock);
        var first = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var second = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var gate = Outbox.Gated[guest] = new();

        try
        {
            var deciding = MergeAsync(Client(host), first, guestToken, guest, NewTransfer(), since);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            Assert.Equal((HttpStatusCode.Conflict, "guest_unproved"), await MergeAsync(Client(host), second, guestToken, guest, NewTransfer(), since));
            Outbox.RefusingWork[guest] = true;
            gate.Released.SetResult();
            Assert.Equal((HttpStatusCode.Conflict, "guest_refused"), await deciding);
        }
        finally
        {
            gate.Released.TrySetResult();
            Outbox.Gated.TryRemove(guest, out _);
            Outbox.RefusingWork.TryRemove(guest, out _);
        }
        var merged = await MergeAsync(api, second, guestToken, guest, NewTransfer(), since);

        Assert.Equal((HttpStatusCode.OK, "True"), merged);
        var member = (await SendAsync(api, "identity.whoami", new { }, second)).Body.GetProperty("subject").GetString()!;
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{member}"]);
    }

    [Fact]
    public async Task Two_merges_of_one_guest_at_once_send_its_work_once_to_the_sign_in_that_decided_it()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        using var api = Client(host);
        var since = Now();
        var first = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var second = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var (shared, sharedToken) = await WebGuestTokenAsync(api, host);
        var (contested, contestedToken) = await WebGuestTokenAsync(api, host);
        var transfer = NewTransfer();

        // The same transfer twice (a retry while the first is in flight): both merged, sent once.
        var same = await Task.WhenAll(MergeAsync(Client(host), first, sharedToken, shared, transfer, since), MergeAsync(Client(host), first, sharedToken, shared, transfer, since));
        // Two people's sign-ins on one guest: one takes its work, the other never does.
        var racing = await Task.WhenAll(MergeAsync(Client(host), first, contestedToken, contested, NewTransfer(), since),
            MergeAsync(Client(host), second, contestedToken, contested, NewTransfer(), since));

        Assert.All(same, answer => Assert.Equal((HttpStatusCode.OK, "True"), answer));
        var firstMember = (await SendAsync(api, "identity.whoami", new { }, first)).Body.GetProperty("subject").GetString()!;
        var secondMember = (await SendAsync(api, "identity.whoami", new { }, second)).Body.GetProperty("subject").GetString()!;
        Assert.Equal(1, Outbox.Promotions[$"{shared}->{firstMember}"]);
        Assert.Single(racing, answer => answer == (HttpStatusCode.OK, "True"));
        // The other's token waited as the first move did (kept for a try), its move found the first under way (try again), or it
        // found the guest moved to the other person.
        Assert.Single(racing, answer => answer is (HttpStatusCode.Conflict, "guest_moved" or "guest_unproved") or (HttpStatusCode.ServiceUnavailable, "temporarily_unavailable"));
        var winner = racing[0].Status == HttpStatusCode.OK ? firstMember : secondMember;
        var loser = winner == firstMember ? secondMember : firstMember;
        Assert.Equal(1, Outbox.Promotions[$"{contested}->{winner}"]);
        Assert.False(Outbox.Promotions.ContainsKey($"{contested}->{loser}"));
    }

    /// <summary>A web's visitors' attestation, by the address the web names: one refused, one a device.</summary>
    private sealed class VisitorAttestation : IGuestAttestation
    {
        public Task<GuestAttestation> AttestAsync(GuestAttempt attempt, CancellationToken ct) => Task.FromResult(
            attempt.Evidence is not null ? GuestAttestation.Refused
            : attempt.Address?.ToString() switch
            {
                "198.51.100.66" => GuestAttestation.Refused,
                "198.51.100.77" => GuestAttestation.Attested("visitor-device"),
                _ => GuestAttestation.Unattested,
            });
    }

    [Fact]
    public async Task A_webs_guests_are_counted_by_the_visitors_address_it_names_however_written_and_only_a_web_names_one()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var host = await HostAsync(db, Guests, o => o.SignIn.GuestsPerAddressPerHour = 2, s => s.AddScoped<IGuestAttestation, VisitorAttestation>());
        using var api = Client(host);

        var answers = new List<HttpStatusCode>();
        // Two visitors behind one address, then one written another way: the third is past the count, another address isn't.
        foreach (var address in new[] { "203.0.113.7", "203.0.113.7", "::ffff:203.0.113.7", "203.0.113.8" })
        {
            answers.Add((await WebGuestAsync(api, address)).Status);
        }
        var malformed = await WebGuestAsync(api, "nope");
        var range = await WebGuestAsync(api, "203.0.113.0/24");
        var refused = await WebGuestAsync(api, "198.51.100.66");
        var attested = await WebGuestAsync(api, "198.51.100.77");
        var unregistered = await WebGuestAsync(api, "203.0.113.9", client: "web");
        using var asNative = await api.PostAsync("connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "urn:levee:params:oauth:grant-type:guest", ["client_id"] = "app", ["scope"] = "offline_access", ["levee_address"] = "203.0.113.9",
        }), Ct);

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests, HttpStatusCode.OK], answers);
        Assert.Equal("invalid_request", malformed.Body.GetProperty("error").GetString());
        Assert.Equal("invalid_request", range.Body.GetProperty("error").GetString());
        Assert.Equal("invalid_grant", refused.Body.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.OK, attested.Status);
        Assert.Equal("unauthorized_client", unregistered.Body.GetProperty("error").GetString());
        Assert.Equal("invalid_request", (await asNative.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error").GetString());
        Assert.Equal(4L, await GuestRowsAsync(db, "web_client = 'funnel'"));
        Assert.Equal(1L, await GuestRowsAsync(db, "web_client = 'funnel' and device is not null"));
    }

    [Fact]
    public async Task A_webs_guest_naming_no_address_is_counted_by_the_webs_own_and_an_unanswered_decision_isnt_too_many()
    {
        var db = await DatabaseAsync();
        await using (var source = Npgsql.NpgsqlDataSource.Create(db.Owner))
        {
            // A web the app's decision admits no guest into.
            await LeveeIdentitySetup.WebClientAsync(source, "refusing", "refusing-secret", new Uri(Web), new Uri("https://web.test/signout-callback-oidc"), guests: true, Ct);
        }
        await using var host = await HostAsync(db, m => { Guests(m); Decided(m); }, o => o.SignIn.GuestsPerAddressPerHour = 1);
        using var api = Client(host);

        var first = await WebGuestAsync(api);
        var second = await WebGuestAsync(api);
        Staffing.FailingClients["funnel"] = true;
        var undecided = await WebGuestAsync(api, "203.0.113.20");
        var refused = await WebGuestAsync(api, "203.0.113.21", client: "refusing");

        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.Status);
        Assert.Equal((HttpStatusCode.BadRequest, "temporarily_unavailable"), (undecided.Status, undecided.Body.GetProperty("error").GetString()));
        Assert.Equal((HttpStatusCode.BadRequest, "access_denied"), (refused.Status, refused.Body.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task A_webs_guest_never_reaches_a_browser_through_the_providers_cookie()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        using var api = Client(host);
        var (guest, _) = await WebGuestTokenAsync(api, host);
        // Forced onto the provider's cookie, as nothing of Levee's ever puts it.
        var cookie = await ProviderGuestCookieAsync(host, guest);

        foreach (var extra in new[] { "", "&levee_guest=1" })
        {
            using var client = Client(host);
            using var request = new HttpRequestMessage(HttpMethod.Get, Authorization.New(extra).Url);
            request.Headers.Add("Cookie", cookie);
            using var answered = await client.SendAsync(request, Ct);
            // Neither a guest's token nor a person's: the browser is asked to sign in.
            Assert.Equal("/Identity/Account/Login", At(answered).AbsolutePath);
        }
        Assert.Equal(1L, await GuestRowsAsync(db, $"subject = '{guest}' and member is null and deleted_at is null"));
    }

    [Fact]
    public async Task A_moved_guest_whose_account_wasnt_removed_is_removed_by_the_sweep_and_its_work_isnt_sent_again()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        using var api = Client(host);
        var (guest, _) = await WebGuestTokenAsync(api, host);
        var person = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var member = (await SendAsync(api, "identity.whoami", new { }, person)).Body.GetProperty("subject").GetString()!;
        // Begun, its operation committed and its move recorded done, and then the Host stopped before the account went.
        var move = await BegunMoveAsync(host, guest, member, client: "funnel");
        using (var scope = host.Services.CreateScope())
        {
            Assert.IsType<OnceSent.Done>(await scope.ServiceProvider.GetRequiredService<Dispatcher>().SendOnceAsync(new KeepGuestWork(guest, member),
                SignInCaller.Principal, guest, GuestMoves.Once(move.Id), Ct, alone: true));
            await scope.ServiceProvider.GetRequiredService<GuestMoveStore>().DoneAsync(move, Ct);
        }
        await OwnerScalarAsync(db, $"update identity.levee_guests set deleted_at = now() - interval '2 hours', promoted_at = now() - interval '2 hours' where subject = '{guest}'");

        await SweepAsync(host);
        await SweepAsync(host);

        Assert.Null(await FindAsync(host, guest));
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{member}"]);
    }
}
