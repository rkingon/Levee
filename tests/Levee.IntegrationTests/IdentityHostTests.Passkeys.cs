using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Web;
using Microsoft.AspNetCore.Builder;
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_passkey_added_after_registering_by_code_goes_on_to_the_authorization_proved_for_that_sign_in(bool freshLogin)
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, m => Guests(m.Passkeys()));
        using var browser = Client(host);
        var authenticator = new SoftwareAuthenticator("localhost");
        var (ada, since) = (Address(), Now());
        // A web carrying a guest asks for a fresh login; either way the guest moves only for a sign-in proved for this request.
        var (authorization, offered, page) = await RegisteredAsync(browser, ada, freshLogin ? "&prompt=login" : null);
        var onward = HttpUtility.ParseQueryString(offered.Query)["returnUrl"]!;

        using var added = await AddRenderedPasskeyAsync(browser, page, authenticator);
        using var coded = await browser.GetAsync(added.Headers.Location!.ToString().TrimStart('/'), Ct);
        var person = Access(await RedeemAsync(browser, authorization, coded));

        Assert.Equal("/Identity/Account/Passkeys", offered.AbsolutePath);
        Assert.Contains("Make a passkey for this account", page, StringComparison.Ordinal);
        Assert.Equal(onward, Rendered(page, "href=\"([^\"]+)\">Not now"));
        Assert.Equal(onward, added.Headers.Location!.ToString());
        var subject = await AccountOfAsync(host, ada);
        Assert.Equal(subject, await SubjectAsync(host, person));
        Assert.Single(await PasskeysOfAsync(host, subject));
        var (guest, guestToken) = await WebGuestTokenAsync(Client(host), host);
        Assert.Equal((HttpStatusCode.OK, "True"), await MergeAsync(Client(host), person, guestToken, guest, NewTransfer(), since));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_registrations_passkey_offer_another_account_signed_in_over_adds_no_passkey_and_goes_on_to_sign_in_again(bool fromAnAuthorization)
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, m => Guests(m.Passkeys()));
        using var browser = Client(host);
        var authenticator = new SoftwareAuthenticator("localhost");
        var (ada, bea) = (Address(), Address());
        var (_, offered, page) = await RegisteredAsync(browser, ada, fromAnAuthorization ? "&prompt=login" : null, fromAnAuthorization);
        var offer = HttpUtility.ParseQueryString(offered.Query);
        // Ada's authenticator answers the offer, and before its form posts, another tab signs Bea in.
        var prepared = await PreparePasskeyAsync(browser, page, authenticator);
        using (await SendCodeAsync(browser, bea))
        using (await VerifyAsync(browser, bea))
        {
        }

        using var stale = await PostPasskeyAsync(browser, prepared);
        var again = await browser.GetStringAsync(At(stale).PathAndQuery.TrimStart('/'), Ct);
        // Asked with Bea's own token, the offer still names Ada's sign-in.
        using var options = await PostTokenAsync(browser, await FormTokenAsync(browser, "Identity/Account/Login"), "Identity/Account/Passkeys", "Options",
            ("Add", "true"), ("ReturnUrl", offer["returnUrl"]!), ("levee_proved", offer["levee_proved"]!));
        using var signIn = await browser.GetAsync(Rendered(again, "href=\"([^\"]+)\">Sign in again").TrimStart('/'), Ct);

        Assert.Equal(HttpStatusCode.SeeOther, stale.StatusCode);
        Assert.Contains("This page expired. Please try again.", again, StringComparison.Ordinal);
        Assert.Contains("This page was for an earlier sign-in on this browser", again, StringComparison.Ordinal);
        Assert.DoesNotContain("data-passkey", again, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, options.StatusCode);
        Assert.Empty(await PasskeysOfAsync(host, await AccountOfAsync(host, ada)));
        Assert.Empty(await PasskeysOfAsync(host, await AccountOfAsync(host, bea)));
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        Assert.Contains("Email me a code", await signIn.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        if (fromAnAuthorization)
        {
            using var answered = await browser.GetAsync(offer["returnUrl"]!.TrimStart('/'), Ct);
            Assert.Equal("/Identity/Account/Login", At(answered).AbsolutePath);
        }
    }

    [Fact]
    public async Task The_passkeys_page_signed_in_to_from_itself_is_the_persons_own_and_adds_their_passkey()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, m => Guests(m.Passkeys()));
        using var browser = Client(host);
        var ada = Address();

        using var asked = await browser.GetAsync("Identity/Account/Passkeys", Ct);
        using var sent = await SendCodeAsync(browser, ada, HttpUtility.ParseQueryString(At(asked).Query)["ReturnUrl"]!);
        using var verified = await VerifyAsync(browser, ada);
        var page = await browser.GetStringAsync(verified.Headers.Location!.ToString().TrimStart('/'), Ct);
        using var added = await AddRenderedPasskeyAsync(browser, page, new SoftwareAuthenticator("localhost"));

        Assert.Equal("/Identity/Account/Login", At(asked).AbsolutePath);
        Assert.Equal("/Identity/Account/Passkeys", verified.Headers.Location!.ToString());
        Assert.DoesNotContain("Make a passkey for this account", page, StringComparison.Ordinal);
        Assert.Equal("/Identity/Account/Passkeys", added.Headers.Location!.ToString());
        Assert.Single(await PasskeysOfAsync(host, await AccountOfAsync(host, ada)));
    }

    [Fact]
    public async Task A_passkeys_page_asked_to_add_without_a_registrations_proof_is_the_persons_own_page()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, m => Guests(m.Passkeys()));
        using var browser = Client(host);
        var ada = Address();
        using (await SendCodeAsync(browser, ada))
        using (await VerifyAsync(browser, ada))
        {
        }

        var page = await browser.GetStringAsync("Identity/Account/Passkeys?add=True&returnUrl=%2Felsewhere", Ct);

        Assert.DoesNotContain("Make a passkey for this account", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Not now", page, StringComparison.Ordinal);
        Assert.Equal("false", Rendered(page, "name=\"Add\" value=\"([^\"]+)\""));
    }

    /// <summary>
    /// An authorization sends the browser to sign in (or the browser opens the registration page itself), and it registers on
    /// the registration page's passkey form by a code to <paramref name="address"/>: the authorization, the passkeys page the
    /// code sent it to, and that page.
    /// </summary>
    private static async Task<(Authorization Authorization, Uri Offered, string Page)> RegisteredAsync(HttpClient browser, string address, string? extra,
        bool fromAnAuthorization = true)
    {
        var authorization = Authorization.New(extra, client: "funnel");
        var register = "Identity/Account/Register";
        if (fromAnAuthorization)
        {
            using var first = await browser.GetAsync(authorization.Url, Ct);
            register += "?returnUrl=" + Uri.EscapeDataString(HttpUtility.ParseQueryString(At(first).Query)["ReturnUrl"]!);
        }
        var registering = await browser.GetStringAsync(register, Ct);
        using var sent = await PostTokenAsync(browser, Antiforgery().Match(registering).Groups[1].Value, "Identity/Account/Code", "Send",
            ("Via", "email"), ("Address", address), ("ReturnUrl", Rendered(registering, "name=\"ReturnUrl\" value=\"([^\"]+)\"")));
        using var verified = await VerifyAsync(browser, address);
        var offered = At(verified);
        return (authorization, offered, await browser.GetStringAsync(offered.PathAndQuery.TrimStart('/'), Ct));
    }

    /// <summary>The page's passkey form as the browser sends it: its options asked with its own fields and token, then posted to its action.</summary>
    private static async Task<HttpResponseMessage> AddRenderedPasskeyAsync(HttpClient browser, string page, SoftwareAuthenticator authenticator) =>
        await PostPasskeyAsync(browser, await PreparePasskeyAsync(browser, page, authenticator));

    /// <summary>The page's passkey form, its options asked as its script asks them and the authenticator's credential made from them.</summary>
    private static async Task<(string Action, List<KeyValuePair<string, string>> Fields)> PreparePasskeyAsync(HttpClient browser, string page,
        SoftwareAuthenticator authenticator)
    {
        var form = Regex.Match(page, "<form method=\"post\" data-passkey=\"create\" data-options=\"([^\"]+)\" action=\"([^\"]+)\">(.*?)</form>", RegexOptions.Singleline);
        Assert.True(form.Success);
        var fields = Regex.Matches(form.Groups[3].Value, "<input (?:type=\"hidden\" )?name=\"([^\"]+)\" (?:type=\"hidden\" )?(?:value=\"([^\"]*)\")?")
            .Select(f => KeyValuePair.Create(f.Groups[1].Value, WebUtility.HtmlDecode(f.Groups[2].Value))).ToList();
        using var asked = new HttpRequestMessage(HttpMethod.Post, WebUtility.HtmlDecode(form.Groups[1].Value).TrimStart('/')) { Content = new FormUrlEncodedContent(fields) };
        asked.Headers.Add("RequestVerificationToken", fields.Single(f => f.Key == "__RequestVerificationToken").Value);
        using var options = await browser.SendAsync(asked, Ct);
        Assert.True(options.IsSuccessStatusCode, await options.Content.ReadAsStringAsync(Ct));
        var credential = authenticator.Create(JsonDocument.Parse(await options.Content.ReadAsStringAsync(Ct)).RootElement, "https://localhost");
        return (WebUtility.HtmlDecode(form.Groups[2].Value), [.. fields.Where(f => f.Key != "Credential"), KeyValuePair.Create("Credential", credential)]);
    }

    private static async Task<HttpResponseMessage> PostPasskeyAsync(HttpClient browser, (string Action, List<KeyValuePair<string, string>> Fields) prepared)
    {
        using var posted = new HttpRequestMessage(HttpMethod.Post, prepared.Action.TrimStart('/')) { Content = new FormUrlEncodedContent(prepared.Fields) };
        posted.Headers.Add("Origin", "https://localhost");
        return await browser.SendAsync(posted, Ct);
    }

    private static string Rendered(string page, string pattern) => WebUtility.HtmlDecode(Regex.Match(page, pattern).Groups[1].Value);

    private static async Task<IList<UserPasskeyInfo>> PasskeysOfAsync(WebApplication app, string id)
    {
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        return await users.GetPasskeysAsync((await users.FindByIdAsync(id))!);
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
