using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Levee.IntegrationTests;

/// <summary>
/// A certificate replaced beside the one it replaces: the newest signs and encrypts, every one configured still validates and
/// decrypts what it issued until it's taken out, and one not yet valid refuses the start.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static string Kid(string jwt) =>
        JsonSerializer.Deserialize<JsonElement>(Convert.FromBase64String(Padded(jwt.Split('.')[0]))).GetProperty("kid").GetString()!;

    private static string Thumbprint(string path)
    {
        using var certificate = X509CertificateLoader.LoadPkcs12FromFile(path, "test");
        return certificate.Thumbprint;
    }

    private static string Padded(string segment)
    {
        var base64 = segment.Replace('-', '+').Replace('_', '/');
        return base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
    }

    private static Dictionary<string, string?> Pair(string signing, string encryption, string prefix = "") => new()
    {
        [$"Identity:Signing:{prefix}Path"] = signing,
        [$"Identity:Signing:{prefix}Password"] = "test",
        [$"Identity:Encryption:{prefix}Path"] = encryption,
        [$"Identity:Encryption:{prefix}Password"] = "test",
    };

    [Fact]
    public async Task A_new_certificate_beside_the_old_signs_from_then_on_and_what_the_old_issued_still_holds_until_its_taken_out()
    {
        var db = await DatabaseAsync();
        var (oldSigning, oldEncryption) = (Certificate("signing", X509KeyUsageFlags.DigitalSignature, minutesValid: 60),
            Certificate("encryption", X509KeyUsageFlags.KeyEncipherment, minutesValid: 60));
        var (newSigning, newEncryption) = (Certificate("signing", X509KeyUsageFlags.DigitalSignature, days: 2),
            Certificate("encryption", X509KeyUsageFlags.KeyEncipherment, days: 2));
        JsonElement issued;
        await using (var before = await HostAsync(db, settings: Pair(oldSigning, oldEncryption)))
        {
            await UserAsync(before, "hal.keys@example.test", "Correct-horse-31");
            issued = await SignInAsync(Client(before), "hal.keys@example.test", "Correct-horse-31");
        }
        var both = Pair(newSigning, newEncryption);
        foreach (var (key, value) in Pair(oldSigning, oldEncryption, "0:"))
        {
            both[key] = value;
        }

        await using var rolled = await HostAsync(db, settings: both);
        using var http = Client(rolled);
        var oldAccess = await SendAsync(http, "identity.whoami", new { }, issued.GetProperty("access_token").GetString());
        var refreshed = await RefreshAsync(http, issued);
        var keys = (await http.GetFromJsonAsync<JsonElement>(".well-known/jwks", Ct)).GetProperty("keys").EnumerateArray().Select(k => k.GetProperty("kid").GetString()).ToList();
        await using var retired = await HostAsync(db, settings: Pair(newSigning, newEncryption));
        var afterRetired = await SendAsync(Client(retired), "identity.whoami", new { }, issued.GetProperty("access_token").GetString());
        var newAccess = await SendAsync(Client(retired), "identity.whoami", new { }, refreshed.GetProperty("access_token").GetString());
        await using var unrolled = await HostAsync(db, settings: Pair(oldSigning, oldEncryption));
        var newOnOld = await SendAsync(Client(unrolled), "identity.whoami", new { }, refreshed.GetProperty("access_token").GetString());

        Assert.Equal(HttpStatusCode.OK, oldAccess.Status);
        Assert.True(refreshed.TryGetProperty("id_token", out var idToken), refreshed.ToString());
        Assert.Equal(2, keys.Count);
        Assert.Contains(Kid(idToken.GetString()!), keys);
        Assert.Equal(Thumbprint(newSigning), Kid(idToken.GetString()!));
        Assert.Equal(Thumbprint(oldSigning), Kid(issued.GetProperty("id_token").GetString()!));
        Assert.Equal(HttpStatusCode.Unauthorized, afterRetired.Status);
        Assert.Equal(HttpStatusCode.OK, newAccess.Status);
        // Signed and encrypted with the new pair alone.
        Assert.Equal(HttpStatusCode.Unauthorized, newOnOld.Status);
    }

    [Fact]
    public async Task A_certificate_that_cant_be_read_is_named_by_its_key()
    {
        var db = await DatabaseAsync();
        var settings = Pair(Certificate("signing", X509KeyUsageFlags.DigitalSignature), Certificate("encryption", X509KeyUsageFlags.KeyEncipherment));
        settings["Identity:Signing:0:Path"] = Path.Combine(_keys, "missing.pfx");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, settings: settings));

        Assert.StartsWith($"AddLeveeIdentity couldn't read the certificate {Path.Combine(_keys, "missing.pfx")} that Identity:Signing:0:Path names", refused.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_certificate_an_old_one_outlives_is_refused_at_start_naming_both()
    {
        var db = await DatabaseAsync();
        var outliving = Certificate("signing", X509KeyUsageFlags.DigitalSignature, days: 30, minutesValid: 60);
        var issuedLater = Certificate("signing", X509KeyUsageFlags.DigitalSignature, days: 2);
        var encryption = Certificate("encryption", X509KeyUsageFlags.KeyEncipherment);
        var settings = Pair(issuedLater, encryption);
        settings["Identity:Signing:0:Path"] = outliving;
        settings["Identity:Signing:0:Password"] = "test";

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, settings: settings));

        Assert.Contains($"certificate {outliving} expires no sooner than {issuedLater}", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_certificate_an_old_one_expires_with_is_refused_at_start_naming_both()
    {
        var db = await DatabaseAsync();
        var expires = DateTimeOffset.UtcNow.AddDays(2);
        var older = Certificate("signing", X509KeyUsageFlags.DigitalSignature, minutesValid: 60, expires: expires);
        var issuedLater = Certificate("signing", X509KeyUsageFlags.DigitalSignature, expires: expires);
        var settings = Pair(older, Certificate("encryption", X509KeyUsageFlags.KeyEncipherment));
        settings["Identity:Signing:0:Path"] = issuedLater;
        settings["Identity:Signing:0:Password"] = "test";

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, settings: settings));

        Assert.Contains($"certificate {older} expires no sooner than {issuedLater}", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_certificate_not_yet_valid_is_refused_at_start_naming_it_even_one_outliving_every_other()
    {
        var db = await DatabaseAsync();
        var from = DateTimeOffset.UtcNow.AddHours(1);
        var signing = Certificate("signing", X509KeyUsageFlags.DigitalSignature);
        var encryption = Certificate("encryption", X509KeyUsageFlags.KeyEncipherment);
        var stagedSigning = Certificate("signing", X509KeyUsageFlags.DigitalSignature, days: 60, from: from);
        var stagedEncryption = Certificate("encryption", X509KeyUsageFlags.KeyEncipherment, days: 60, from: from);
        var signingStaged = Pair(signing, encryption);
        signingStaged["Identity:Signing:0:Path"] = stagedSigning;
        signingStaged["Identity:Signing:0:Password"] = "test";
        var encryptionStaged = Pair(signing, encryption);
        encryptionStaged["Identity:Encryption:0:Path"] = stagedEncryption;
        encryptionStaged["Identity:Encryption:0:Password"] = "test";

        var refusedSigning = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, settings: signingStaged));
        var refusedEncryption = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, settings: encryptionStaged));

        Assert.StartsWith($"AddLeveeIdentity's Signing certificate {stagedSigning} isn't valid until", refusedSigning.Message, StringComparison.Ordinal);
        Assert.StartsWith($"AddLeveeIdentity's Encryption certificate {stagedEncryption} isn't valid until", refusedEncryption.Message, StringComparison.Ordinal);
    }
}
