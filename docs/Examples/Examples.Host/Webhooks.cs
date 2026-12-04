using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Levee;
using Levee.AspNetCore;

namespace Examples.Host;

// begin-snippet: webhook-caller
// A vendor's connection, the caller its webhook runs as: what it writes is recorded as the connection, in its tenant.
internal sealed record WebhookConnection(string Id, string Tenant) : Principal($"connection/{Id}");

// Where the app keeps each connection's secret, the one the vendor was given when it was connected.
internal interface IWebhookConnections
{
    ValueTask<(string Tenant, byte[] Secret)?> FindAsync(string connection, CancellationToken ct);
}

internal static class WebhookCallers
{
    private const int MaxBytes = 64 * 1024;
    private const long SkewSeconds = 300;

    // The vendor signs "{timestamp}.{body}" with the connection's secret. Null, for a stale timestamp or a signature that
    // doesn't verify, answers 401; a body over the cap, 413.
    public static async ValueTask<Principal?> CallerAsync(HttpContext http) =>
        http.GetRouteValue("connection") is string id
        && await http.RequestServices.GetRequiredService<IWebhookConnections>().FindAsync(id, http.RequestAborted) is ({ } tenant, { } secret)
        && await SignedAsync(http, secret)
            ? new WebhookConnection(id, tenant)
            : null;

    public static async ValueTask<bool> SignedAsync(HttpContext http, byte[] secret)
    {
        var now = TimeProvider.System.GetUtcNow().ToUnixTimeSeconds();
        if (!long.TryParse(http.Request.Headers["Webhook-Timestamp"], NumberStyles.None, CultureInfo.InvariantCulture, out var sent)
            || sent < now - SkewSeconds || sent > now + SkewSeconds)
        {
            return false;
        }
        var body = await http.Request.LeveeRawBodyAsync(MaxBytes, http.RequestAborted); // the bytes the route's LeveeBody<T> binds
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, secret);
        hmac.AppendData(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{sent}.")));
        hmac.AppendData(body.Span);
        var expected = Encoding.ASCII.GetBytes(Convert.ToHexStringLower(hmac.GetHashAndReset()));
        return CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(http.Request.Headers["Webhook-Signature"].ToString()));
    }
}
// end-snippet
