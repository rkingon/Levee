using System.Security.Cryptography;
using System.Text;

namespace Levee;

/// <summary>How a replay under <c>dotnet levee dev</c> came out of signing: signed by a scheme, or why not.</summary>
internal sealed record DevSigned(InboundEnvelope? Envelope, string? Scheme, string? Refusal)
{
    public static DevSigned By(InboundEnvelope envelope, string scheme) => new(envelope, scheme, null);

    public static DevSigned Refused(string refusal) => new(null, null, refusal);
}

internal static class DevInboundChecks
{
    public static readonly RunTimeCheck Unsigned = new("Inbound",
        "{0}'s verifier accepts none of the schemes dotnet levee dev inbound signs with ({1}); a vendor that signs with a private key (Ed25519) can't be signed for, "
        + "its connection holding only the public key. Fix: replay a delivery the vendor signed, its headers as it sent them: "
        + "dotnet levee dev inbound <your-route> --file <your-payload.json> --header \"<Your-Signature-Header>: <its-value>\".");

    public static readonly RunTimeCheck NoConnection = new("Inbound",
        "No connection {1} of {0} has the keys its webhook is verified with. Fix: replay to a connection the database holds: dotnet levee dev inbound <your-route-with-its-connection> --file <your-payload.json>.");
}

internal sealed partial class InboundAcceptor
{
    /// <summary>
    /// A replay's envelope signed for the connection its route names, as the vendor would sign it: each scheme Levee knows
    /// tried, the first the source's own verifier accepts kept. Its keys are opened here alone, never handed out, and those
    /// opened for it zeroed after; what's handed back is the envelope with that scheme's headers, which <see cref="AcceptAsync"/>
    /// then verifies again, as any delivery.
    /// </summary>
    public async Task<DevSigned> DevSignAsync(InboundSource source, string connection, InboundEnvelope envelope, string? rootName, CancellationToken ct)
    {
        await using var services = OwnedScope.Of(scopes, log, source.Name);
        var found = await source.ConnectAsync(services.ServiceProvider, dispatcher, connection, source.WebhookRoot(rootName), accepting: true, keyed: true, ct);
        if (found is not { Material: { } material })
        {
            return DevSigned.Refused(DevInboundChecks.NoConnection.Format(source.Name, connection));
        }
        try
        {
            var now = time.GetUtcNow();
            foreach (var signer in DevWebhookSigners.All)
            {
                var signed = DevWebhookSigners.With(envelope, signer.Sign(envelope, material.Keys[0], now));
                bool verified;
                try
                {
                    verified = source.Verify(services.ServiceProvider, signed, material, now);
                }
                catch (Exception e) when (e is FormatException or ArgumentException or InvalidOperationException)
                {
                    verified = false;
                }
                if (verified)
                {
                    return DevSigned.By(signed, signer.Name);
                }
            }
            return DevSigned.Refused(DevInboundChecks.Unsigned.Format(source.Name, string.Join(", ", DevWebhookSigners.All.Select(s => s.Name))));
        }
        finally
        {
            if (found.Owned)
            {
                foreach (var opened in material.Keys)
                {
                    CryptographicOperations.ZeroMemory(opened);
                }
            }
        }
    }
}

/// <summary>
/// The webhook schemes a replay is signed with, each as its vendor documents it, over a key's bytes as the connection's
/// material holds them. Tried in turn against the source's own verifier: Levee never assumes which a source checks.
/// </summary>
internal static class DevWebhookSigners
{
    public sealed record Signer(string Name, Func<InboundEnvelope, byte[], DateTimeOffset, IReadOnlyList<KeyValuePair<string, string>>> Sign);

    public static IReadOnlyList<Signer> All { get; } =
    [
        new("Standard Webhooks", StandardWebhooks),
        new("Stripe", Stripe),
        new("GitHub", GitHub),
        new("Slack", Slack),
        new("Shopify", Shopify),
    ];

    /// <summary><paramref name="envelope"/> as sent with <paramref name="headers"/> too, each in place of one it carried by that name.</summary>
    public static InboundEnvelope With(InboundEnvelope envelope, IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        var added = headers.ToDictionary(h => h.Key, h => h.Value, StringComparer.OrdinalIgnoreCase);
        return new InboundEnvelope(envelope.Body, envelope.Method, envelope.Url, name => added.TryGetValue(name, out var value) ? value : envelope.Header(name));
    }

    // standardwebhooks.com: v1, base64 HMAC-SHA256 of "id.timestamp.body".
    private static IReadOnlyList<KeyValuePair<string, string>> StandardWebhooks(InboundEnvelope envelope, byte[] key, DateTimeOffset now)
    {
        var id = $"msg_dev_{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12))}";
        var timestamp = Seconds(now);
        var signature = Convert.ToBase64String(InboundSignatures.HmacSha256(key, Encoding.UTF8.GetBytes($"{id}.{timestamp}."), envelope.Body));
        return [new("webhook-id", id), new("webhook-timestamp", timestamp), new("webhook-signature", $"v1,{signature}")];
    }

    // Stripe-Signature: t=<timestamp>,v1=<hex HMAC-SHA256 of "timestamp.body">.
    private static IReadOnlyList<KeyValuePair<string, string>> Stripe(InboundEnvelope envelope, byte[] key, DateTimeOffset now)
    {
        var timestamp = Seconds(now);
        var signature = Convert.ToHexStringLower(InboundSignatures.HmacSha256(key, Encoding.UTF8.GetBytes($"{timestamp}."), envelope.Body));
        return [new("Stripe-Signature", $"t={timestamp},v1={signature}")];
    }

    // X-Hub-Signature-256: sha256=<hex HMAC-SHA256 of the body>.
    private static IReadOnlyList<KeyValuePair<string, string>> GitHub(InboundEnvelope envelope, byte[] key, DateTimeOffset now) =>
        [new("X-Hub-Signature-256", $"sha256={Convert.ToHexStringLower(InboundSignatures.HmacSha256(key, envelope.Body))}")];

    // X-Slack-Signature: v0=<hex HMAC-SHA256 of "v0:timestamp:body">, its timestamp in X-Slack-Request-Timestamp.
    private static IReadOnlyList<KeyValuePair<string, string>> Slack(InboundEnvelope envelope, byte[] key, DateTimeOffset now)
    {
        var timestamp = Seconds(now);
        var signature = Convert.ToHexStringLower(InboundSignatures.HmacSha256(key, Encoding.UTF8.GetBytes($"v0:{timestamp}:"), envelope.Body));
        return [new("X-Slack-Request-Timestamp", timestamp), new("X-Slack-Signature", $"v0={signature}")];
    }

    // X-Shopify-Hmac-Sha256: base64 HMAC-SHA256 of the body.
    private static IReadOnlyList<KeyValuePair<string, string>> Shopify(InboundEnvelope envelope, byte[] key, DateTimeOffset now) =>
        [new("X-Shopify-Hmac-Sha256", Convert.ToBase64String(InboundSignatures.HmacSha256(key, envelope.Body)))];

    private static string Seconds(DateTimeOffset now) => now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
}
