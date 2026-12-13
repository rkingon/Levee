using System.Security.Cryptography;
using System.Text;

namespace Levee;

// How the checkout's collector replays a vendor's webhook through a Host's own route, compiled into both (Levee, Levee.Cli)
// from this one file. The run's token never travels: each replay carries a MAC made with it, over everything the Host acts
// on, so a listener that isn't the Host (a port taken after it stopped) learns nothing it could use again.

/// <summary>
/// One replay's mark (<see cref="Header"/>): <c>v1.&lt;seconds&gt;.&lt;nonce&gt;.&lt;signed|fixture&gt;.&lt;mac&gt;</c>, the MAC
/// over the Host it's for, the path, the body and, for a signed fixture, each header it carries.
/// </summary>
internal static class DevReplay
{
    public const string Header = "Levee-Dev-Replay";

    /// <summary>The fixture's header names, comma-separated, each covered by the mark.</summary>
    public const string FixtureHeaders = "Levee-Dev-Fixture-Headers";

    /// <summary>On a replay's answer: the source whose route took it, and how it was signed (a scheme's name, or <c>fixture</c>).</summary>
    public const string WebhookAnswer = "Levee-Dev-Webhook";

    public const string SignedAnswer = "Levee-Dev-Signed";

    /// <summary>Asked of a Host before a replay's bytes go to it: it answers <see cref="Hello"/>, which only a holder of the run's token can.</summary>
    public const string HelloPath = "/_levee/dev/hello";

    /// <summary>
    /// The operations' own hello, under their prefix: what the collector's playground asks before a credential goes to a
    /// Host, so a Host whose <c>/ops</c> isn't Levee's operations, or isn't this run's, never sees one.
    /// </summary>
    public const string OperationsHelloPath = "_levee/dev/hello";

    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    /// <summary>The largest body a replay carries: past any webhook's own cap, which the route still holds it to.</summary>
    public const int MaxBody = 4 * 1024 * 1024;

    public static string Mark(string token, DateTimeOffset now, string nonce, string authority, string pathAndQuery, bool fixture, ReadOnlySpan<byte> body,
        IEnumerable<KeyValuePair<string, string>> headers)
    {
        var seconds = now.ToUnixTimeSeconds();
        var mode = fixture ? "fixture" : "signed";
        return $"v1.{seconds}.{nonce}.{mode}.{Mac(token, seconds, nonce, authority, pathAndQuery, mode, body, headers)}";
    }

    /// <summary>A mark's parts, or null for one that isn't of this version's shape.</summary>
    public static (long Seconds, string Nonce, bool Fixture, string Mac)? Parse(string? mark)
    {
        var parts = mark?.Split('.');
        return parts is ["v1", var seconds, { Length: > 0 } nonce, "signed" or "fixture", { Length: > 0 } mac]
            && long.TryParse(seconds, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var at)
            ? (at, nonce, parts[3] == "fixture", mac)
            : null;
    }

    public static string Mac(string token, long seconds, string nonce, string authority, string pathAndQuery, string mode, ReadOnlySpan<byte> body,
        IEnumerable<KeyValuePair<string, string>> headers)
    {
        var signed = string.Join('\n', "v1", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture), nonce, authority.ToLowerInvariant(), pathAndQuery, mode,
            Convert.ToBase64String(SHA256.HashData(body)), Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(headers)))));
        return Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(signed)));
    }

    public static string Hello(string token, string challenge, string authority) =>
        Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes($"hello\n{challenge}\n{authority.ToLowerInvariant()}")));

    /// <summary>Apart from <see cref="Hello"/>, so a webhook route's answer never stands for the operations'.</summary>
    public static string OperationsHello(string token, string challenge, string authority) =>
        Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes($"ops-hello\n{challenge}\n{authority.ToLowerInvariant()}")));

    public static bool Same(string expected, string? offered) =>
        offered is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(offered));

    public static string Nonce() => Base64Url(RandomNumberGenerator.GetBytes(16));

    private static string Canonical(IEnumerable<KeyValuePair<string, string>> headers) =>
        string.Join('\n', headers.Select(h => $"{h.Key.Trim().ToLowerInvariant()}:{h.Value.Trim()}").Order(StringComparer.Ordinal));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
