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
/// A native app's guest: started at the token endpoint with no browser, held by the app's own tokens; its person signs in on
/// the system browser as themselves, the guest left to the app.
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

    /// <summary>A native app's authorization request, as it opens it on the system browser, and the verifier it keeps.</summary>
    private static Authorization NativeAuthorization(string clientId = "app", string redirect = AppRedirect)
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier)));
        return new($"client_id={clientId}&response_type=code&scope=offline_access&redirect_uri={Uri.EscapeDataString(redirect)}"
            + $"&code_challenge={challenge}&code_challenge_method=S256&state=s", verifier);
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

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
    public async Task A_client_registered_again_without_guests_starts_none()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, Guests);
        using var native = Client(app);

        await NativeAsync(db, guests: false);
        var grant = await GuestGrantAsync(native);
        // Nor does a native client start a browser's guest at the authorization endpoint, past its attestation.
        using var stranger = Client(app);
        using var asBrowserGuest = await stranger.GetAsync("connect/authorize?" + NativeAuthorization().Url + "&levee_guest=1", Ct);

        Assert.Equal((HttpStatusCode.BadRequest, "unauthorized_client"), (grant.Status, grant.Body.GetProperty("error").GetString()));
        Assert.Equal("/Identity/Account/Login", At(asBrowserGuest).AbsolutePath);
    }

    [Fact]
    public async Task A_native_apps_person_signs_in_on_the_system_browser_as_themselves_and_its_guest_goes_on()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, Guests);
        using var native = Client(app);
        using var browser = Client(app);
        var guest = (await GuestGrantAsync(native)).Body;
        var subject = (await SendAsync(native, "identity.whoami", new { }, Access(guest))).Body.GetProperty("subject").GetString()!;
        var authorization = NativeAuthorization();

        using var asked = await browser.GetAsync("connect/authorize?" + authorization.Url, Ct);
        var back = HttpUtility.ParseQueryString(At(asked).Query)["ReturnUrl"]!;
        var address = Address();
        using (await SendCodeAsync(browser, address, back))
        using (var verified = await VerifyAsync(browser, address))
        using (var coded = await browser.GetAsync(verified.Headers.Location!.ToString().TrimStart('/'), Ct))
        {
            var member = await TokenAsync(browser, ("grant_type", "authorization_code"), ("code", HttpUtility.ParseQueryString(coded.Headers.Location!.Query)["code"]!),
                ("redirect_uri", AppRedirect), ("client_id", "app"), ("code_verifier", authorization.Verifier));
            Assert.Equal("Person", (await SendAsync(native, "identity.whoami", new { }, Access(member))).Body.GetProperty("kind").GetString());
        }
        using var proof = await native.PostAsync("connect/guest/proof", null, Ct);

        Assert.Equal(HttpStatusCode.NotFound, proof.StatusCode);
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(subject + "->", StringComparison.Ordinal));
        Assert.Equal("Visitor", (await SendAsync(native, "identity.whoami", new { }, Access(guest))).Body.GetProperty("kind").GetString());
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

        Assert.Equal("unsupported_grant_type", grant.Body.GetProperty("error").GetString());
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
