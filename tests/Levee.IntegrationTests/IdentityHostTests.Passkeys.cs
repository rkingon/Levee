using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>Passkeys, first-class: an account made with one, and signed into with it from another browser.</summary>
public sealed partial class IdentityHostTests
{
    [Fact]
    public async Task A_passkey_makes_an_account_and_signs_it_in_from_another_browser()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => m.Passkeys());
        using var http = Client(app);
        using var other = Client(app);
        var authenticator = new SoftwareAuthenticator("localhost");

        var created = await PasskeyAsync(http, "Identity/Account/Register", "PasskeyOptions", "Passkey", ("Name", "ada"),
            options => authenticator.Create(options, "https://localhost"));
        var signedIn = await PasskeyAsync(other, "Identity/Account/Login", "PasskeyOptions", "Passkey", null,
            options => authenticator.Get(options, "https://localhost"));
        using var mine = await other.GetAsync("Identity/Account/Passkeys", Ct);
        var tokens = await AuthorizedAsync(other);

        Assert.Equal("/", created.Headers.Location?.ToString());
        Assert.Equal("/", signedIn.Headers.Location?.ToString());
        Assert.Contains("A passkey, made", await mine.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        var who = await SendAsync(other, "identity.whoami", new { }, tokens.GetProperty("access_token").GetString());
        Assert.Equal("Person", who.Body.GetProperty("kind").GetString());
        Assert.Equal("ada", (await FindAsync(app, who.Body.GetProperty("subject").GetString()!))!.UserName);
    }

    [Fact]
    public async Task A_passkey_from_another_site_signs_no_one_in()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => m.Passkeys());
        using var http = Client(app);
        using var other = Client(app);
        var authenticator = new SoftwareAuthenticator("localhost");
        await PasskeyAsync(http, "Identity/Account/Register", "PasskeyOptions", "Passkey", ("Name", "bo"), options => authenticator.Create(options, "https://localhost"));

        var phished = await PasskeyAsync(other, "Identity/Account/Login", "PasskeyOptions", "Passkey", null,
            options => authenticator.Get(options, "https://localhost.example"));

        Assert.Equal(HttpStatusCode.OK, phished.StatusCode);
        Assert.Equal("/Identity/Account/Login", At(await other.GetAsync(Authorization.New().Url, Ct)).AbsolutePath);
    }

    [Fact]
    public async Task A_passkey_sign_in_whose_passkey_Identity_doesnt_keep_signs_no_one_in_and_keeps_the_guest()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => KeptGuests(m.Passkeys()), services: s => s.AddScoped<IUserValidator<IdentityUser>, RefusingUpdates>());
        using var http = Client(app);
        using var other = Client(app);
        var authenticator = new SoftwareAuthenticator("localhost");
        var name = $"ada-{Guid.NewGuid():N}";
        await PasskeyAsync(other, "Identity/Account/Register", "PasskeyOptions", "Passkey", ("Name", name), options => authenticator.Create(options, "https://localhost"));
        string account;
        using (var scope = app.Services.CreateScope())
        {
            account = (await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByNameAsync(name))!.Id;
        }
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);
        var stamp = await StampAsync(app, subject);
        RefusingUpdates.Accounts[account] = true;

        using var refused = await PasskeyAsync(http, "Identity/Account/Login", "PasskeyOptions", "Passkey", null, options => authenticator.Get(options, "https://localhost"));
        await StillTheGuestAsync(app, http, guest, subject, stamp);
        RefusingUpdates.Accounts.TryRemove(account, out _);
        using var admitted = await MovedAsync(http,
            await PasskeyAsync(http, "Identity/Account/Login", "PasskeyOptions", "Passkey", null, options => authenticator.Get(options, "https://localhost")));

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("That passkey didn't sign you in", await TextAsync(refused), StringComparison.Ordinal);
        Assert.Equal("/", admitted.Headers.Location?.ToString());
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{account}"]);
    }

    /// <summary>Identity refusing every update to the accounts named, as an app's own validator may.</summary>
    private sealed class RefusingUpdates : IUserValidator<IdentityUser>
    {
        public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Accounts = new();

        public Task<IdentityResult> ValidateAsync(UserManager<IdentityUser> manager, IdentityUser user) => Task.FromResult(Accounts.ContainsKey(user.Id)
            ? IdentityResult.Failed(new IdentityError { Code = "refused", Description = "This account isn't updated just now." })
            : IdentityResult.Success);
    }

    /// <summary>A passkey's ceremony as the page's script runs it: the options, the authenticator, the credential posted back.</summary>
    private static async Task<HttpResponseMessage> PasskeyAsync(HttpClient http, string page, string optionsHandler, string handler, (string, string)? field,
        Func<JsonElement, string> authenticate, string returnUrl = "/")
    {
        var token = await FormTokenAsync(http, "Identity/Account/Login");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{page}?handler={optionsHandler}")
        {
            Content = new FormUrlEncodedContent(field is { } f ? [KeyValuePair.Create(f.Item1, f.Item2)] : []),
        };
        request.Headers.Add("RequestVerificationToken", token);
        using var options = await http.SendAsync(request, Ct);
        Assert.True(options.IsSuccessStatusCode, await options.Content.ReadAsStringAsync(Ct));
        var credential = authenticate(JsonDocument.Parse(await options.Content.ReadAsStringAsync(Ct)).RootElement);
        return await PostAsync(http, page, handler, [.. field is { } named ? [named] : Array.Empty<(string, string)>(), ("Credential", credential), ("ReturnUrl", returnUrl)]);
    }

    private static async Task<JsonElement> AuthorizedAsync(HttpClient http)
    {
        var authorization = Authorization.New();
        using var back = await http.GetAsync(authorization.Url, Ct);
        return await RedeemAsync(http, authorization, back);
    }

    /// <summary>
    /// An authenticator in software: an ES256 key per credential, attestation "none", user verified, as a platform
    /// authenticator answers WebAuthn; its signatures over what the relying party's options asked.
    /// </summary>
    private sealed class SoftwareAuthenticator(string rpId)
    {
        private readonly Dictionary<string, (ECDsa Key, byte[] UserHandle)> _credentials = [];
        private uint _count;

        public string Create(JsonElement options, string origin)
        {
            var id = RandomNumberGenerator.GetBytes(16);
            var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var user = B64(options.GetProperty("user").GetProperty("id").GetString()!);
            _credentials[Url(id)] = (key, user);
            var point = key.ExportParameters(false).Q;
            var cose = Cbor.Map((Cbor.Int(1), Cbor.Int(2)), (Cbor.Int(3), Cbor.Int(-7)), (Cbor.Int(-1), Cbor.Int(1)), (Cbor.Int(-2), Cbor.Bytes(point.X!)), (Cbor.Int(-3), Cbor.Bytes(point.Y!)));
            var data = new List<byte>(SHA256.HashData(Encoding.UTF8.GetBytes(rpId))) { 0x45 };
            data.AddRange(BitConverter.GetBytes(++_count).Reverse());
            data.AddRange(new byte[16]);
            data.AddRange([(byte)(id.Length >> 8), (byte)id.Length]);
            data.AddRange(id);
            data.AddRange(cose);
            var attestation = Cbor.Map((Cbor.Text("fmt"), Cbor.Text("none")), (Cbor.Text("attStmt"), Cbor.Map()), (Cbor.Text("authData"), Cbor.Bytes([.. data])));
            var client = ClientData("webauthn.create", options.GetProperty("challenge").GetString()!, origin);
            return new JsonObject
            {
                ["id"] = Url(id), ["rawId"] = Url(id), ["type"] = "public-key", ["authenticatorAttachment"] = "platform",
                ["clientExtensionResults"] = new JsonObject(),
                ["response"] = new JsonObject { ["clientDataJSON"] = Url(client), ["attestationObject"] = Url(attestation), ["transports"] = new JsonArray("internal") },
            }.ToJsonString();
        }

        public string Get(JsonElement options, string origin)
        {
            var (id, (key, user)) = _credentials.First();
            var data = new List<byte>(SHA256.HashData(Encoding.UTF8.GetBytes(rpId))) { 0x05 };
            data.AddRange(BitConverter.GetBytes(++_count).Reverse());
            var client = ClientData("webauthn.get", options.GetProperty("challenge").GetString()!, origin);
            var signature = key.SignData([.. data, .. SHA256.HashData(client)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            return new JsonObject
            {
                ["id"] = id, ["rawId"] = id, ["type"] = "public-key", ["authenticatorAttachment"] = "platform", ["clientExtensionResults"] = new JsonObject(),
                ["response"] = new JsonObject
                {
                    ["clientDataJSON"] = Url(client), ["authenticatorData"] = Url([.. data]), ["signature"] = Url(signature), ["userHandle"] = Url(user),
                },
            }.ToJsonString();
        }

        private static byte[] ClientData(string type, string challenge, string origin) =>
            Encoding.UTF8.GetBytes(new JsonObject { ["type"] = type, ["challenge"] = challenge, ["origin"] = origin, ["crossOrigin"] = false }.ToJsonString());

        private static string Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static byte[] B64(string text) => Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight(text.Length + (4 - text.Length % 4) % 4, '='));
    }

    /// <summary>Just enough CBOR (RFC 8949) for an attestation: small maps of integers, text and bytes.</summary>
    private static class Cbor
    {
        public static byte[] Int(int value) => value >= 0 ? Head(0, (ulong)value) : Head(1, (ulong)(-1 - value));

        public static byte[] Text(string value) => [.. Head(3, (ulong)Encoding.UTF8.GetByteCount(value)), .. Encoding.UTF8.GetBytes(value)];

        public static byte[] Bytes(byte[] value) => [.. Head(2, (ulong)value.Length), .. value];

        public static byte[] Map(params (byte[] Key, byte[] Value)[] entries) =>
            [.. Head(5, (ulong)entries.Length), .. entries.SelectMany(e => e.Key.Concat(e.Value))];

        private static byte[] Head(int major, ulong length) => length switch
        {
            < 24 => [(byte)(major << 5 | (int)length)],
            < 256 => [(byte)(major << 5 | 24), (byte)length],
            _ => [(byte)(major << 5 | 25), (byte)(length >> 8), (byte)length],
        };
    }
}
