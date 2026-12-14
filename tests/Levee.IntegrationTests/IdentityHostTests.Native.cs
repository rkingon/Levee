using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Web;
using Levee.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A native app's guest: started at the token endpoint with no browser, held by the app's own tokens, and carried into its
/// sign-in on the system browser by a proof spent once, where the sign-in promotes it as a web's guest is promoted.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string AppRedirect = "com.example.app:/signed-in";

    private static async Task NativeAsync(Database db, string clientId = "app", bool guests = true)
    {
        await using var source = NpgsqlDataSource.Create(db.Owner);
        await LeveeIdentitySetup.NativeClientAsync(source, clientId, "The app", new Uri(AppRedirect), guests, Ct);
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> GuestGrantAsync(HttpClient http, string clientId = "app", string? attestation = null)
    {
        var form = new Dictionary<string, string> { ["grant_type"] = "urn:levee:params:oauth:grant-type:guest", ["client_id"] = clientId, ["scope"] = "offline_access" };
        if (attestation is not null)
        {
            form["levee_attestation"] = attestation;
        }
        using var response = await http.PostAsync("connect/token", new FormUrlEncodedContent(form), Ct);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    private static async Task<(HttpStatusCode Status, string? Proof)> ProofAsync(HttpClient http, string? accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "connect/guest/proof");
        if (accessToken is not null)
        {
            request.Headers.Authorization = new("Bearer", accessToken);
        }
        using var response = await http.SendAsync(request, Ct);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return (response.StatusCode, null);
        }
        Assert.True(response.Headers.CacheControl?.NoStore);
        return (response.StatusCode, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("guest_proof").GetString());
    }

    /// <summary>A native app's authorization request, as it opens it on the system browser, and the verifier it keeps.</summary>
    private static Authorization NativeAuthorization(string clientId = "app", string redirect = AppRedirect)
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier)));
        return new($"client_id={clientId}&response_type=code&scope=offline_access&redirect_uri={Uri.EscapeDataString(redirect)}"
            + $"&code_challenge={challenge}&code_challenge_method=S256&state=s", verifier);
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// The handoff opened as the system browser opens it: the page, its query the app's authorization request, then the proof
    /// its script posts from after the <c>#</c>.
    /// </summary>
    private static async Task<HttpResponseMessage> HandoffAsync(HttpClient http, Authorization authorization, string proof, bool go = false, string? extra = null)
    {
        var page = "Identity/Account/GuestHandoff?" + authorization.Url + extra;
        using var opened = await http.GetAsync(page, Ct);
        Assert.Equal((true, "no-referrer"), (opened.Headers.CacheControl?.NoStore, opened.Headers.GetValues("Referrer-Policy").Single()));
        var token = Antiforgery().Match(await opened.Content.ReadAsStringAsync(Ct)).Groups[1].Value;
        using var post = new HttpRequestMessage(HttpMethod.Post, page)
        {
            Content = new FormUrlEncodedContent(go
                ? new Dictionary<string, string> { ["Key"] = proof, ["Continue"] = "true", ["__RequestVerificationToken"] = token }
                : new Dictionary<string, string> { ["Key"] = proof, ["__RequestVerificationToken"] = token }),
        };
        post.Headers.Add("Origin", "https://localhost");
        return await http.SendAsync(post, Ct);
    }

    /// <summary>The native app's sign-in after the handoff: a code to <paramref name="address"/>, the code back to the app, redeemed.</summary>
    private static async Task<JsonElement> NativeSignInAsync(HttpClient browser, Authorization authorization, HttpResponseMessage handedOff, string address)
    {
        Assert.Equal(HttpStatusCode.Redirect, handedOff.StatusCode);
        Assert.Equal("/connect/authorize?" + authorization.Url, handedOff.Headers.Location!.ToString());
        using var asked = await browser.GetAsync(handedOff.Headers.Location!.ToString().TrimStart('/'), Ct);
        var login = At(asked);
        Assert.Equal("/Identity/Account/Login", login.AbsolutePath);
        var back = HttpUtility.ParseQueryString(login.Query)["ReturnUrl"]!;
        Assert.DoesNotContain("levee_guest", back, StringComparison.Ordinal);
        using var sent = await SendCodeAsync(browser, address, back);
        using var verified = await VerifyAsync(browser, address);
        // The guest carried, its move named: the authorization is the sign-in's last step.
        Assert.StartsWith(back, verified.Headers.Location!.ToString(), StringComparison.Ordinal);
        using var coded = await browser.GetAsync(verified.Headers.Location!.ToString().TrimStart('/'), Ct);
        Assert.StartsWith(AppRedirect, coded.Headers.Location!.ToString(), StringComparison.Ordinal);
        var code = HttpUtility.ParseQueryString(coded.Headers.Location!.Query)["code"]!;
        return await TokenAsync(browser, ("grant_type", "authorization_code"), ("code", code), ("redirect_uri", AppRedirect), ("client_id", "app"),
            ("code_verifier", authorization.Verifier));
    }

    [Fact]
    public async Task A_native_apps_guest_signs_in_through_the_system_browser_and_keeps_what_it_made()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, Guests);
        using var native = Client(app);
        using var browser = Client(app);

        var (status, guest) = await GuestGrantAsync(native);
        Assert.Equal(HttpStatusCode.OK, status);
        var subject = (await SendAsync(native, "identity.whoami", new { }, Access(guest))).Body.GetProperty("subject").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(native, "identity.guest_write", new { scope = subject }, Access(guest))).Status);
        // The app keeps its refresh token; each refresh answers the next.
        var refreshed = await TokenAsync(native, ("grant_type", "refresh_token"), ("refresh_token", guest.GetProperty("refresh_token").GetString()!), ("client_id", "app"));
        Assert.NotEqual(guest.GetProperty("refresh_token").GetString(), refreshed.GetProperty("refresh_token").GetString());
        var (_, proof) = await ProofAsync(native, Access(refreshed));
        var authorization = NativeAuthorization();
        var address = Address();

        using var handedOff = await HandoffAsync(browser, authorization, proof!);
        var member = await NativeSignInAsync(browser, authorization, handedOff, address);

        var who = await SendAsync(native, "identity.whoami", new { }, Access(member));
        var person = who.Body.GetProperty("subject").GetString()!;
        Assert.Equal("Person", who.Body.GetProperty("kind").GetString());
        Assert.NotEqual(subject, person);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{person}"]);
        // What it made is the member's: its partition, now theirs to work in.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(native, "identity.keys_list", new { scope = subject }, Access(member))).Status);
        Assert.Equal("invalid_grant", (await TokenAsync(native, ("grant_type", "refresh_token"),
            ("refresh_token", refreshed.GetProperty("refresh_token").GetString()!), ("client_id", "app"))).GetProperty("error").GetString());
    }

    [Fact]
    public async Task The_app_decides_a_native_guest_at_its_grant_and_each_refresh_and_each_grant_is_a_sign_in_of_its_own()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await NativeAsync(db, "kiosk");
        await using var app = await HostAsync(db, m =>
        {
            Guests(m);
            Decided(m);
        });
        using var native = Client(app);

        var (status, guest) = await GuestGrantAsync(native);
        Assert.Equal(HttpStatusCode.OK, status);
        var who = await WhoAsync(native, guest);
        Assert.Equal("Visitor", who.Kind);
        Assert.False(string.IsNullOrEmpty(who.Session));
        Assert.Contains(Staffing.Asked[who.Subject], d => (d.Client, d.Method, d.ThirdParty) == ("app", "guest", false));
        // Its session holds across refreshes; another grant is another.
        var refreshed = await TokenAsync(native, ("grant_type", "refresh_token"), ("refresh_token", guest.GetProperty("refresh_token").GetString()!), ("client_id", "app"));
        Assert.Equal(who.Session, (await WhoAsync(native, refreshed)).Session);
        Assert.NotEqual(who.Session, (await WhoAsync(native, (await GuestGrantAsync(native)).Body)).Session);

        // A client the app admits no guest to starts none.
        var (_, refused) = await GuestGrantAsync(native, "kiosk");
        Assert.Equal("access_denied", Error(refused));

        // Refused later, the next refresh ends it for good.
        Staffing.RefusedClients["app"] = true;
        try
        {
            Assert.Equal("invalid_grant", Error(await TokenAsync(native, ("grant_type", "refresh_token"),
                ("refresh_token", refreshed.GetProperty("refresh_token").GetString()!), ("client_id", "app"))));
        }
        finally
        {
            Staffing.RefusedClients.TryRemove("app", out _);
        }
        Assert.Equal("invalid_grant", Error(await TokenAsync(native, ("grant_type", "refresh_token"),
            ("refresh_token", refreshed.GetProperty("refresh_token").GetString()!), ("client_id", "app"))));
    }

    [Fact]
    public async Task A_native_guest_signing_into_an_account_it_already_has_is_merged_into_it()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, Guests);
        var address = Address();
        string existing;
        using (var before = Client(app))
        {
            existing = (await SendAsync(before, "identity.whoami", new { }, Access(await CodeSignInAsync(before, address)))).Body.GetProperty("subject").GetString()!;
        }
        using var native = Client(app);
        using var browser = Client(app);
        var guest = (await GuestGrantAsync(native)).Body;
        var subject = (await SendAsync(native, "identity.whoami", new { }, Access(guest))).Body.GetProperty("subject").GetString()!;
        var authorization = NativeAuthorization();

        using var handedOff = await HandoffAsync(browser, authorization, (await ProofAsync(native, Access(guest))).Proof!);
        var member = await NativeSignInAsync(browser, authorization, handedOff, address);

        Assert.Equal(existing, (await SendAsync(native, "identity.whoami", new { }, Access(member))).Body.GetProperty("subject").GetString());
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{existing}"]);
        Assert.Null(await FindAsync(app, subject));
    }

    [Fact]
    public async Task A_guest_proof_is_spent_once_and_only_by_the_client_it_was_minted_for()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await NativeAsync(db, "other-app");
        await using var app = await HostAsync(db, Guests);
        using var native = Client(app);
        var guest = (await GuestGrantAsync(native)).Body;

        var (_, first) = await ProofAsync(native, Access(guest));
        using var elsewhere = Client(app);
        using var otherClient = await HandoffAsync(elsewhere, NativeAuthorization("other-app"), first!);
        using var browser = Client(app);
        using var spent = await HandoffAsync(browser, NativeAuthorization(), first!);
        using var again = Client(app);
        using var replayed = await HandoffAsync(again, NativeAuthorization(), first!);
        // A new proof ends the last.
        var (_, second) = await ProofAsync(native, Access(guest));
        var (_, third) = await ProofAsync(native, Access(guest));
        using var ended = Client(app);
        using var stale = await HandoffAsync(ended, NativeAuthorization(), second!);

        Assert.Equal(HttpStatusCode.OK, otherClient.StatusCode);
        Assert.Contains("expired, or was already used", await otherClient.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, spent.StatusCode);
        Assert.Contains("expired, or was already used", await replayed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Contains("expired, or was already used", await stale.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.NotNull(third);
    }

    [Fact]
    public async Task A_proof_is_minted_only_for_a_live_guest_of_a_native_client_registered_for_guests()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, Guests);
        using var native = Client(app);
        var guest = (await GuestGrantAsync(native)).Body;
        using var signedIn = Client(app);
        var person = await CodeSignInAsync(signedIn, Address());

        var forPerson = await ProofAsync(native, Access(person));
        var forNoOne = await ProofAsync(native, null);
        // Its session revoked: its token, of a sign-in now ended, is no one's, and no proof it minted before is spent.
        var (_, minted) = await ProofAsync(native, Access(guest));
        using var revoke = await native.PostAsync("connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["token"] = guest.GetProperty("refresh_token").GetString()!, ["client_id"] = "app",
        }), Ct);
        var afterRevoke = await ProofAsync(native, Access(guest));
        using var browser = Client(app);
        using var revoked = await HandoffAsync(browser, NativeAuthorization(), minted!);

        Assert.Equal(HttpStatusCode.Forbidden, forPerson.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, forNoOne.Status);
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, afterRevoke.Status);
        Assert.Contains("expired, or was already used", await revoked.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_client_registered_again_without_guests_starts_none_and_spends_no_proof()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, Guests);
        using var native = Client(app);
        var guest = (await GuestGrantAsync(native)).Body;
        var (_, proof) = await ProofAsync(native, Access(guest));

        await NativeAsync(db, guests: false);
        var grant = await GuestGrantAsync(native);
        using var browser = Client(app);
        using var handedOff = await HandoffAsync(browser, NativeAuthorization(), proof!);
        // Nor does a native client start a browser's guest at the authorization endpoint, past its attestation.
        using var stranger = Client(app);
        using var asBrowserGuest = await stranger.GetAsync("connect/authorize?" + NativeAuthorization().Url + "&levee_guest=1", Ct);

        Assert.Equal((HttpStatusCode.BadRequest, "unauthorized_client"), (grant.Status, grant.Body.GetProperty("error").GetString()));
        Assert.Contains("keep what you made. Go back to the app", await handedOff.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal("/Identity/Account/Login", At(asBrowserGuest).AbsolutePath);
    }

    [Fact]
    public async Task A_person_signed_in_on_the_system_browser_is_asked_before_the_guest_takes_it()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, Guests);
        using var native = Client(app);
        using var browser = Client(app);
        await CodeSignInAsync(browser, Address());
        var guest = (await GuestGrantAsync(native)).Body;
        var subject = (await SendAsync(native, "identity.whoami", new { }, Access(guest))).Body.GetProperty("subject").GetString()!;
        var authorization = NativeAuthorization();
        var (_, proof) = await ProofAsync(native, Access(guest));

        using var asked = await HandoffAsync(browser, authorization, proof!);
        var page = await asked.Content.ReadAsStringAsync(Ct);
        // A link another site sent can't answer the question for the person: only its own form goes on.
        using var forged = await HandoffAsync(browser, authorization, proof!, extra: "&Continue=true");
        Assert.Contains("sign in again here", await forged.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        // Asked, nothing spent: going on spends it.
        using var handedOff = await HandoffAsync(browser, authorization, proof!, go: true);
        var member = await NativeSignInAsync(browser, authorization, handedOff, Address());

        Assert.Contains("To keep what you made in The app, sign in again here.", page, StringComparison.Ordinal);
        var person = (await SendAsync(native, "identity.whoami", new { }, Access(member))).Body.GetProperty("subject").GetString()!;
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{person}"]);
    }

    [Fact]
    public async Task A_native_guest_holds_the_system_browser_for_its_sign_in_alone()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        var time = new ShiftedTime();
        await using var app = await HostAsync(db, Guests, services: s => s.AddSingleton<TimeProvider>(time));
        using var native = Client(app);
        using var browser = Client(app);
        var (_, proof) = await ProofAsync(native, Access((await GuestGrantAsync(native)).Body));
        using var handedOff = await HandoffAsync(browser, NativeAuthorization(), proof!);

        // Each page of the provider's renews the cookie, and none carries it past the sign-in's window.
        using var within = await browser.GetAsync("Identity/Account/Guest?client_id=web&returnUrl=%2F", Ct);
        time.Shift = Accounts.HandoffWindow - TimeSpan.FromMinutes(1);
        using var later = await browser.GetAsync("Identity/Account/Guest?client_id=web&returnUrl=%2F", Ct);
        time.Shift = Accounts.HandoffWindow + TimeSpan.FromSeconds(1);
        using var past = await browser.GetAsync("Identity/Account/Guest?client_id=web&returnUrl=%2F", Ct);

        Assert.Contains("Make my link", await within.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Contains("Make my link", await later.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.DoesNotContain("Make my link", await past.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_handoff_to_an_authorization_the_client_cant_finish_spends_nothing()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, Guests);
        using var native = Client(app);
        using var browser = Client(app);
        var (_, proof) = await ProofAsync(native, Access((await GuestGrantAsync(native)).Body));

        using var elsewhere = await HandoffAsync(browser, NativeAuthorization(redirect: "com.example.elsewhere:/signed-in"), proof!);
        var noPkce = NativeAuthorization();
        using var unproved = await HandoffAsync(browser, noPkce with { Url = noPkce.Url.Replace("&code_challenge_method=S256", "", StringComparison.Ordinal) }, proof!);
        using var handedOff = await HandoffAsync(browser, NativeAuthorization(), proof!);

        Assert.Contains("keep what you made. Go back to the app", await elsewhere.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Contains("keep what you made. Go back to the app", await unproved.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, handedOff.StatusCode);
    }

    [Fact]
    public async Task The_guest_grant_counts_per_address_and_answers_429_past_it()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, Guests, o => o.SignIn.GuestsPerAddressPerHour = 2);
        using var native = Client(app);

        var answers = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            answers.Add((await GuestGrantAsync(native)).Status);
        }
        using var past = await native.PostAsync("connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "urn:levee:params:oauth:grant-type:guest", ["client_id"] = "app",
        }), Ct);

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], answers);
        Assert.Equal("temporarily_unavailable", (await past.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error").GetString());
        Assert.NotNull(past.Headers.RetryAfter);
    }

    /// <summary>An app's attestation as the tests' vendor answers it: <c>refuse</c>, <c>none</c>, or a device's key.</summary>
    private sealed class TestAttestation : IGuestAttestation
    {
        public Task<GuestAttestation> AttestAsync(GuestAttempt attempt, CancellationToken ct) => Task.FromResult(attempt.Evidence switch
        {
            "refuse" => GuestAttestation.Refused,
            null or "none" => GuestAttestation.Unattested,
            var device => GuestAttestation.Attested(device),
        });
    }

    [Fact]
    public async Task An_attested_device_is_counted_on_its_own_and_a_refused_one_starts_no_guest()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, Guests, o =>
        {
            o.SignIn.GuestsPerAddressPerHour = 1;
            o.SignIn.GuestsPerDevicePerHour = 2;
        }, s => s.AddScoped<IGuestAttestation, TestAttestation>());
        using var native = Client(app);

        var refused = await GuestGrantAsync(native, attestation: "refuse");
        // Three devices behind one address, past the address's count: each counted on its own.
        var devices = new List<HttpStatusCode>();
        foreach (var device in new[] { "device-a", "device-a", "device-b", "device-c" })
        {
            devices.Add((await GuestGrantAsync(native, attestation: device)).Status);
        }
        var oneDevice = await GuestGrantAsync(native, attestation: "device-a");
        var unattested = new[] { (await GuestGrantAsync(native)).Status, (await GuestGrantAsync(native, attestation: "none")).Status };

        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (refused.Status, refused.Body.GetProperty("error").GetString()));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK], devices);
        Assert.Equal(HttpStatusCode.TooManyRequests, oneDevice.Status);
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.TooManyRequests], unattested);
        // A device is kept as a keyed hash, never as the app named it.
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var kept = new NpgsqlCommand("select count(*), count(*) filter (where device = convert_to('device-a', 'UTF8')) from identity.levee_guests where device is not null", owner);
        await using var reader = await kept.ExecuteReaderAsync(Ct);
        await reader.ReadAsync(Ct);
        Assert.Equal((4L, 0L), (reader.GetInt64(0), reader.GetInt64(1)));
    }

    [Fact]
    public async Task A_device_key_the_key_ring_cant_open_is_kept_and_no_attested_guest_starts()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, Guests, services: s => s.AddScoped<IGuestAttestation, TestAttestation>());
        using var native = Client(app);
        Assert.Equal(HttpStatusCode.OK, (await GuestGrantAsync(native, attestation: "device-a")).Status);
        await OwnerAsync(db, "update identity.levee_keys set key = '\\x00'::bytea where purpose = 'guest_device'");

        var unreadable = await GuestGrantAsync(native, attestation: "device-a");

        Assert.Equal("server_error", unreadable.Body.GetProperty("error").GetString());
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var kept = new NpgsqlCommand("select key from identity.levee_keys where purpose = 'guest_device'", owner);
        Assert.Equal(new byte[] { 0 }, (byte[])(await kept.ExecuteScalarAsync(Ct))!);
    }

    [Fact]
    public async Task With_no_guests_declared_a_native_client_starts_none_and_carries_none()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, Codes);
        using var native = Client(app);

        var grant = await GuestGrantAsync(native);
        using var proof = await native.PostAsync("connect/guest/proof", null, Ct);
        using var page = await native.GetAsync("Identity/Account/GuestHandoff?" + NativeAuthorization().Url, Ct);

        Assert.Equal("unsupported_grant_type", grant.Body.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.NotFound, proof.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
    }

    [Theory]
    [InlineData("http://app.example/signed-in")]
    [InlineData("myapp:/signed-in")]
    [InlineData("/signed-in")]
    public async Task A_native_redirect_the_app_doesnt_own_is_refused_as_its_registered(string redirect)
    {
        await using var source = NpgsqlDataSource.Create("Host=unused");
        var refused = await Assert.ThrowsAsync<ArgumentException>(() =>
            LeveeIdentitySetup.NativeClientAsync(source, "app", "The app", new Uri(redirect, UriKind.RelativeOrAbsolute), guests: true, Ct));
        Assert.Equal("redirect", refused.ParamName);
    }
}
