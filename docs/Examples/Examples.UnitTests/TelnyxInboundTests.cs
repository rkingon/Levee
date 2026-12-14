using System.Text;
using Examples.Projection;
using Levee;

namespace Examples.UnitTests;

/// <summary>Telnyx's deliveries verified and named as the docs' source does, against a message signed apart from Levee.</summary>
public sealed class TelnyxInboundTests
{
    // Telnyx publishes no signed vector, so this one was signed by OpenSSL (`openssl pkeyutl -sign -rawin`) over "1765132200|"
    // and the body, exactly.
    private static readonly byte[] Key = Convert.FromBase64String("Eb132kc3te/21Xgp2YRt2U3jBvqchqpkQ3iX7TSC8lM=");
    private static readonly DateTimeOffset SignedAt = DateTimeOffset.FromUnixTimeSeconds(1765132200);
    private const string Body = """{"data":{"event_type":"message.received","id":"6c1f02f4-8a7d-4b8e-9b51-2f1d1b8f0a77","occurred_at":"2025-12-07T18:30:00.000+00:00","payload":{"from":{"phone_number":"+13125550001"},"messaging_profile_id":"4001767e-ce0f-4cae-9d5f-0d5e636e7809","text":"Hello again","to":[{"phone_number":"+13125550002"}]},"record_type":"event"}}""";
    private const string Signature = "MkOPgt+rX3hXWvI3Yu+oQuQllDgcrX2Bg03jq04YTT6ByPohJnDjuejf/HJ4QKprlJX9b+c9+PdXAe0gu08uDw==";

    private static InboundEnvelope Posted(string body) =>
        new(Encoding.UTF8.GetBytes(body), "POST", new Uri("https://platform.test/webhooks/telnyx/0"), name => name switch
        {
            "telnyx-signature-ed25519" => Signature,
            "telnyx-timestamp" => "1765132200",
            _ => null,
        });

    [Fact]
    public void A_signed_message_verifies_and_is_named_by_its_events_id()
    {
        var telnyx = new TelnyxInbound();

        Assert.True(telnyx.Verify(Posted(Body), new InboundMaterial(Key), SignedAt));
        Assert.Equal("6c1f02f4-8a7d-4b8e-9b51-2f1d1b8f0a77", telnyx.EventId(Posted(Body)));
    }

    [Fact]
    public void A_message_changed_after_its_signing_or_verified_long_after_doesnt_verify()
    {
        var telnyx = new TelnyxInbound();

        Assert.False(telnyx.Verify(Posted(Body.Replace("Hello again", "Hello there", StringComparison.Ordinal)), new InboundMaterial(Key), SignedAt));
        Assert.False(telnyx.Verify(Posted(Body), new InboundMaterial(Key), SignedAt.AddMinutes(6)));
    }
}
