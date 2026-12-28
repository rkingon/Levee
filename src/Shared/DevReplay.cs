using System.Security.Cryptography;
using System.Text;

namespace Levee;

// How the checkout's collector replays a vendor's webhook through a Host's own route, compiled into both (Levee, Levee.Cli)
// from this one file. The credential dev handed the Host, its own and no other Host's, never travels: each replay carries
// a MAC made with it, over everything the Host acts on, so a listener that isn't the Host (a port taken after it stopped,
// another Host of the run) learns nothing it could use again.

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

    /// <summary>On a replay's answer: what the inbox made of it (<c>accepted</c>, <c>duplicate</c>, <c>declined</c> by its source's filter, ...).</summary>
    public const string InboxAnswer = "Levee-Dev-Inbox";

    /// <summary>
    /// How the collector asks a Host to prove it holds the credential dev handed it before anything else goes to it: a method
    /// of its own, so the hello takes no path of the app's and runs none of its routes. A webhook's is asked at the Host's
    /// root, naming no route or connection; the operations' at their own path, where the Host answers with
    /// <see cref="OperationsHello"/>.
    /// </summary>
    public const string HelloMethod = "LEVEE-DEV-HELLO";

    /// <summary>How the collector asks a Host where it maps its operations, answered with <see cref="OperationsPaths"/>: at the Host's root, the Host's own word.</summary>
    public const string PathsMethod = "LEVEE-DEV-OPERATIONS";

    /// <summary>The most paths a Host names in answer to <see cref="PathsMethod"/>.</summary>
    public const int MostPaths = 16;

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

    /// <summary>Apart from <see cref="Hello"/>, so a webhook route's answer never stands for the operations', and bound to the path they answer at.</summary>
    public static string OperationsHello(string token, string challenge, string authority, string path) =>
        Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes($"ops-hello\n{challenge}\n{authority.ToLowerInvariant()}\n{path}")));

    /// <summary>Over the paths named, so a listener without the Host's credential can't send the collector elsewhere.</summary>
    public static string OperationsPaths(string token, string challenge, string authority, IEnumerable<string> paths) =>
        Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(token),
            Encoding.UTF8.GetBytes($"ops-paths\n{challenge}\n{authority.ToLowerInvariant()}\n{string.Join('\n', paths)}")));

    public static bool Same(string expected, string? offered) =>
        offered is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(offered));

    public static string Nonce() => Base64Url(RandomNumberGenerator.GetBytes(16));

    private static string Canonical(IEnumerable<KeyValuePair<string, string>> headers) =>
        string.Join('\n', headers.Select(h => $"{h.Key.Trim().ToLowerInvariant()}:{h.Value.Trim()}").Order(StringComparer.Ordinal));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
