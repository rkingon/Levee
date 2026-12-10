using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Levee.IntegrationTests;

/// <summary>
/// A certificate replaced beside the one it replaces: the one that expires last signs and encrypts, and every one configured
/// still validates and decrypts what it issued, until it's taken out.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static string Kid(string jwt) =>
        JsonSerializer.Deserialize<JsonElement>(Convert.FromBase64String(Padded(jwt.Split('.')[0]))).GetProperty("kid").GetString()!;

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
        Assert.NotEqual(Kid(issued.GetProperty("id_token").GetString()!), Kid(idToken.GetString()!));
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
    public async Task A_staged_certificate_an_old_one_outlives_is_refused_at_start_and_one_outliving_it_starts()
    {
        var db = await DatabaseAsync();
        var outliving = Certificate("signing", X509KeyUsageFlags.DigitalSignature, days: 30, minutesValid: 60);
        var staged = Certificate("signing", X509KeyUsageFlags.DigitalSignature, days: 2, from: DateTimeOffset.UtcNow.AddHours(1));
        var stagedLonger = Certificate("signing", X509KeyUsageFlags.DigitalSignature, days: 60, from: DateTimeOffset.UtcNow.AddHours(1));
        var encryption = Certificate("encryption", X509KeyUsageFlags.KeyEncipherment);
        var settings = Pair(outliving, encryption);
        settings["Identity:Signing:0:Path"] = staged;
        settings["Identity:Signing:0:Password"] = "test";

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, settings: settings));
        settings["Identity:Signing:0:Path"] = stagedLonger;
        await using var rolling = await HostAsync(db, settings: settings);
        using var http = Client(rolling);
        await UserAsync(rolling, "ivy.keys@example.test", "Correct-horse-32");
        var issued = await SignInAsync(http, "ivy.keys@example.test", "Correct-horse-32");

        Assert.Contains($"certificate {outliving} expires no sooner than {staged}", refused.Message, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.whoami", new { }, issued.GetProperty("access_token").GetString())).Status);
    }
}
