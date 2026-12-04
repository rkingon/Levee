using System.Globalization;
using System.Text;

namespace Levee.Testing;

/// <summary>
/// A delivery signed as a Standard Webhooks vendor signs it, for a test that posts to a Host's <c>MapLeveeWebhook</c> route:
/// verified by <c>InboundSignatures.StandardWebhooks</c> as production's is, kept and processed as production's is.
/// </summary>
[Brief("A test of a vendor's webhook, posting what the vendor would",
    Shape = "LeveeStandardWebhook.Delivery(\"/webhooks/<vendor>/<connection>\", key, body, eventId) sent with the Host's test client: the delivery goes through MapLeveeWebhook, its signature verified and the delivery kept and processed as production's; the test then waits for what processing committed. A source signed another way is posted as its vendor documents, against a vector the vendor publishes.",
    Index = "`LeveeStandardWebhook.Delivery(path, key, body, eventId)` with the Host's test client",
    Doc = "docs/inbound.md#Testing it")]
public static class LeveeStandardWebhook
{
    /// <summary>
    /// A POST of <paramref name="body"/> (JSON) to <paramref name="path"/>, signed with <paramref name="key"/> (the secret's
    /// bytes) under <paramref name="eventId"/> (a new one when null), as sent at <paramref name="at"/> (now when null).
    /// </summary>
    public static HttpRequestMessage Delivery(string path, byte[] key, string body, string? eventId = null, DateTimeOffset? at = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(body);
        eventId ??= $"msg_{Guid.NewGuid():N}";
        var timestamp = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var signature = Convert.ToBase64String(InboundSignatures.HmacSha256(key, Encoding.UTF8.GetBytes($"{eventId}.{timestamp}."), Encoding.UTF8.GetBytes(body)));
        return new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
            Headers = { { "webhook-id", eventId }, { "webhook-timestamp", timestamp }, { "webhook-signature", $"v1,{signature}" } },
        };
    }
}
