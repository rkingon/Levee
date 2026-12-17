using System.Globalization;
using System.Text;

namespace Levee.Testing;

/// <summary>
/// A delivery signed as a Standard Webhooks vendor signs it, for a test that posts to a Host's webhook route (<c>o.Webhook&lt;TSource&gt;</c> in <c>AddLeveeHost</c>):
/// verified by <c>InboundSignatures.StandardWebhooks</c> as production's is, kept and processed as production's is.
/// </summary>
[Brief("A test of the pipeline as production runs it, or of a vendor's webhook",
    Shape = "LeveeStandardWebhook.Delivery(\"/webhooks/<vendor>/<connection>\", secret, body, eventId) with the Host's test client, through the route the Host maps (o.Webhook<TSource> in AddLeveeHost) as in production, awaiting what processing committed. Ed25519: LeveeEd25519Webhook.Delivery, a test's own key. Otherwise: as its vendor documents.",
    Index = "`LeveeStandardWebhook.Delivery(path, secret, body, eventId)` with the Host's test client",
    Doc = "docs/inbound.md#Testing it")]
public static class LeveeStandardWebhook
{
    /// <summary>
    /// A POST of <paramref name="body"/> (JSON) to <paramref name="path"/>, signed with <paramref name="secret"/> as the vendor
    /// issued it (<c>whsec_</c>, then base64), the text the connection is given and <see cref="VendorSend.SignedWith"/> takes,
    /// under <paramref name="eventId"/> (a new one when null), as sent at <paramref name="at"/> (now when null).
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0026", Justification = "The overloads differ by the key's form, text or bytes, not by the optional event id or time.")]
    public static HttpRequestMessage Delivery(string path, string secret, string body, string? eventId = null, DateTimeOffset? at = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        return Delivery(path, InboundRoot.Bytes(secret, InboundKeyText.StandardWebhooks)
            ?? throw new ArgumentException("A Standard Webhooks secret is whsec_, then base64.", nameof(secret)), body, eventId, at);
    }

    /// <summary>
    /// A POST of <paramref name="body"/> (JSON) to <paramref name="path"/>, signed with <paramref name="key"/> (the secret's
    /// bytes) under <paramref name="eventId"/> (a new one when null), as sent at <paramref name="at"/> (now when null).
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0026", Justification = "The overloads differ by the key's form, text or bytes, not by the optional event id or time.")]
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
