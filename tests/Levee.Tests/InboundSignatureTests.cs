using System.Text;

namespace Levee.Tests;

/// <summary>
/// A vendor's delivery verified as its scheme signs it: Standard Webhooks against the specification's own vector, any of a
/// connection's keys while one rotates, nothing stale, nothing tampered with.
/// </summary>
public sealed class InboundSignatureTests
{
    // standardwebhooks.com's (and Svix's) published vector: its secret, message id, timestamp, payload and signature.
    private static readonly byte[] Secret = Convert.FromBase64String("MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw");
    private const string Id = "msg_p5jXN8AQM9LWM0D4loKWxJek";
    private const string Timestamp = "1614265330";
    private const string Payload = """{"test": 2432232314}""";
    private const string Signature = "v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=";
    private static readonly DateTimeOffset SentAt = DateTimeOffset.FromUnixTimeSeconds(1614265330);

    private static InboundEnvelope Envelope(string payload = Payload, string? signature = Signature, string timestamp = Timestamp, string? id = Id) =>
        new(Encoding.UTF8.GetBytes(payload), "POST", new Uri("https://platform.test/webhooks/acme/c1"), name => name switch
        {
            "webhook-id" => id,
            "webhook-timestamp" => timestamp,
            "webhook-signature" => signature,
            _ => null,
        });

    [Fact]
    public void The_specifications_vector_verifies()
    {
        Assert.True(InboundSignatures.StandardWebhooks(Envelope(), new InboundMaterial(Secret), SentAt));
        Assert.Equal(Id, InboundSignatures.StandardWebhooksId(Envelope()));
    }

    [Fact]
    public void Any_of_several_signatures_under_any_of_the_connections_keys_verifies_while_a_secret_rotates()
    {
        var retired = new byte[24];
        Assert.True(InboundSignatures.StandardWebhooks(Envelope(signature: $"v1,bm90IGl0 {Signature}"), new InboundMaterial(retired, Secret), SentAt));
        Assert.False(InboundSignatures.StandardWebhooks(Envelope(), new InboundMaterial(retired), SentAt));
    }

    [Theory]
    [InlineData("""{"test": 2432232315}""", Signature, Timestamp, Id)]
    [InlineData(Payload, "v2,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=", Timestamp, Id)]
    [InlineData(Payload, Signature, "1614265331", Id)]
    [InlineData(Payload, Signature, Timestamp, "msg_other")]
    [InlineData(Payload, Signature, Timestamp, null)]
    [InlineData(Payload, null, Timestamp, Id)]
    [InlineData(Payload, Signature, "not a time", Id)]
    public void A_tampered_or_incomplete_delivery_doesnt_verify(string payload, string? signature, string timestamp, string? id) =>
        Assert.False(InboundSignatures.StandardWebhooks(Envelope(payload, signature, timestamp, id), new InboundMaterial(Secret), SentAt));

    [Fact]
    public void A_delivery_signed_outside_the_tolerance_is_stale()
    {
        Assert.True(InboundSignatures.StandardWebhooks(Envelope(), new InboundMaterial(Secret), SentAt.AddMinutes(4)));
        Assert.False(InboundSignatures.StandardWebhooks(Envelope(), new InboundMaterial(Secret), SentAt.AddMinutes(6)));
        Assert.False(InboundSignatures.StandardWebhooks(Envelope(), new InboundMaterial(Secret), SentAt.AddMinutes(-6)));
        Assert.True(InboundSignatures.StandardWebhooks(Envelope(), new InboundMaterial(Secret), SentAt.AddMinutes(9), TimeSpan.FromMinutes(10)));
    }

    [Fact]
    public void A_connections_material_prints_no_key_and_holds_one_at_least()
    {
        Assert.Equal("[2 keys]", new InboundMaterial(Secret, Secret).ToString());
        Assert.Throws<ArgumentException>(() => new InboundMaterial());
        Assert.Throws<ArgumentException>(() => new InboundMaterial([]));
    }

    [Fact]
    public void A_binding_names_its_namespace_and_one_scope_or_parent()
    {
        var scoped = InboundBinding.InScope("c1:1", "acme");
        var parented = InboundBinding.UnderParent("c1:1", "org");

        Assert.Equal(("c1:1", "acme", null), (scoped.Namespace, scoped.Scope, scoped.Parent));
        Assert.Equal(("c1:1", null, "org"), (parented.Namespace, parented.Scope, parented.Parent));
        Assert.Throws<ArgumentException>(() => InboundBinding.InScope(" ", "acme"));
        Assert.Throws<ArgumentException>(() => InboundBinding.UnderParent("c1:1", ""));
    }

    // Neither Telnyx nor Discord publishes a signed delivery to test against, so these were signed apart from Levee, by OpenSSL:
    // `openssl pkeyutl -sign -rawin -inkey <key> -in <message>`, the message exactly the timestamp, the separator and the body
    // below. Retired and Current are two of Telnyx's keys, overlapping while one rotates, each signing a delivery of its own.
    private const string SignedAt = "1765132200";
    private static readonly DateTimeOffset Signed = DateTimeOffset.FromUnixTimeSeconds(1765132200);
    private static readonly byte[] Retired = Convert.FromBase64String("RVY1evowv8lXy/+ljf+8fxfvq9z50fNom+IcLtyl8Wo=");
    private static readonly byte[] Current = Convert.FromBase64String("Eb132kc3te/21Xgp2YRt2U3jBvqchqpkQ3iX7TSC8lM=");
    private const string RetiredBody = """{"data":{"event_type":"message.received","id":"b301ed3f-1490-491f-995f-6e64e69674d4","occurred_at":"2025-12-07T18:30:00.000+00:00","payload":{"from":{"phone_number":"+13125550001"},"messaging_profile_id":"4001767e-ce0f-4cae-9d5f-0d5e636e7809","text":"Hello","to":[{"phone_number":"+13125550002"}]},"record_type":"event"}}""";
    private const string RetiredSignature = "nxaCdvpxmrbzy1S5CZopcIrWlKrj8Beg9iclpZqhbc/wBGmu5bo1Bv9MkrsQ8ZaQWf6PkyYQFU9BjWcd+6XMCA==";
    private const string CurrentBody = """{"data":{"event_type":"message.received","id":"6c1f02f4-8a7d-4b8e-9b51-2f1d1b8f0a77","occurred_at":"2025-12-07T18:30:00.000+00:00","payload":{"from":{"phone_number":"+13125550001"},"messaging_profile_id":"4001767e-ce0f-4cae-9d5f-0d5e636e7809","text":"Hello again","to":[{"phone_number":"+13125550002"}]},"record_type":"event"}}""";
    private const string CurrentSignature = "MkOPgt+rX3hXWvI3Yu+oQuQllDgcrX2Bg03jq04YTT6ByPohJnDjuejf/HJ4QKprlJX9b+c9+PdXAe0gu08uDw==";
    private static readonly byte[] DiscordKey = Convert.FromHexString("28c4afd6dd0968b88da5d7ea1f8c0630db78a76a110ca41ebc45f40a132a595e");
    private const string DiscordBody = """{"application_id":"1300000000000000000","id":"1300000000000000001","token":"interaction-token","type":1,"version":1}""";
    private const string DiscordSignature = "cb68de291f8cc5bd916976ee07380faa5d45d55d24377182fc56cf8247c3b8d7e5289952b02599ac4e6dbe568605069ac1e35d527c5f6e1cde6651109a63a70c";

    private static InboundEnvelope Telnyx(string body, string? signature, string? timestamp = SignedAt) =>
        new(Encoding.UTF8.GetBytes(body), "POST", new Uri("https://platform.test/webhooks/calls/c1"), name => name switch
        {
            "telnyx-signature-ed25519" => signature,
            "telnyx-timestamp" => timestamp,
            _ => null,
        });

    private static bool TelnyxVerifies(InboundEnvelope envelope, DateTimeOffset now, params byte[][] keys) =>
        InboundSignatures.Ed25519(envelope, new InboundMaterial(keys), now, "telnyx-signature-ed25519", InboundSignatureText.Base64, "telnyx-timestamp", "|");

    private static bool DiscordVerifies(string body, string? signature, string? timestamp = SignedAt) =>
        InboundSignatures.Ed25519(new InboundEnvelope(Encoding.UTF8.GetBytes(body), "POST", new Uri("https://platform.test/interactions"), name => name switch
        {
            "X-Signature-Ed25519" => signature,
            "X-Signature-Timestamp" => timestamp,
            _ => null,
        }), new InboundMaterial(DiscordKey), Signed, "X-Signature-Ed25519", InboundSignatureText.Hex, "X-Signature-Timestamp", "");

    [Fact]
    public void Telnyxs_and_discords_signatures_verify_over_the_timestamp_and_the_raw_body()
    {
        Assert.True(TelnyxVerifies(Telnyx(CurrentBody, CurrentSignature), Signed, Current));
        Assert.True(DiscordVerifies(DiscordBody, DiscordSignature));
    }

    [Fact]
    public void While_a_key_rotates_both_keys_deliveries_verify_and_once_its_retired_only_the_current_ones_do()
    {
        Assert.True(TelnyxVerifies(Telnyx(RetiredBody, RetiredSignature), Signed, Retired, Current));
        Assert.True(TelnyxVerifies(Telnyx(CurrentBody, CurrentSignature), Signed, Retired, Current));
        Assert.True(TelnyxVerifies(Telnyx(CurrentBody, CurrentSignature), Signed, Current, Retired));

        Assert.False(TelnyxVerifies(Telnyx(RetiredBody, RetiredSignature), Signed, Current));
        Assert.True(TelnyxVerifies(Telnyx(CurrentBody, CurrentSignature), Signed, Current));
    }

    [Fact]
    public void A_key_that_isnt_one_is_no_match_and_the_others_still_verify()
    {
        var unusable = new byte[31];
        // 32 bytes, but y = 2 is no point on the curve.
        var offCurve = new byte[32];
        offCurve[0] = 2;
        Assert.True(TelnyxVerifies(Telnyx(CurrentBody, CurrentSignature), Signed, unusable, Current));
        Assert.True(TelnyxVerifies(Telnyx(CurrentBody, CurrentSignature), Signed, Current, unusable));
        Assert.True(TelnyxVerifies(Telnyx(CurrentBody, CurrentSignature), Signed, offCurve, Current));
        Assert.True(TelnyxVerifies(Telnyx(CurrentBody, CurrentSignature), Signed, Current, offCurve));
        // A key registered as the text it was issued in (Utf8), 44 bytes of base64: never one, so the delivery answers 401.
        Assert.False(TelnyxVerifies(Telnyx(CurrentBody, CurrentSignature), Signed, unusable, Encoding.UTF8.GetBytes(Convert.ToBase64String(Current))));
    }

    [Theory]
    // The body's whitespace alone changed: what's verified is the raw body, not the JSON it reads as.
    [InlineData(" ", CurrentSignature, SignedAt)]
    // A second later, inside the window: the timestamp is signed.
    [InlineData("", CurrentSignature, "1765132201")]
    [InlineData("", RetiredSignature, SignedAt)]
    [InlineData("", null, SignedAt)]
    [InlineData("", CurrentSignature, null)]
    [InlineData("", "not a signature", SignedAt)]
    [InlineData("", "MkOPgt+rX3hXWvI3Yu+oQuQllDgcrX2Bg03jq04YTT6ByPohJnDjuejf/HJ4QKprlJX9b+c9+PdXAe0gu08u", SignedAt)]
    public void A_tampered_or_incomplete_delivery_doesnt_verify_with_ed25519(string padding, string? signature, string? timestamp) =>
        Assert.False(TelnyxVerifies(Telnyx(CurrentBody + padding, signature, timestamp), Signed.AddSeconds(1), Current));

    [Fact]
    public void A_signature_in_the_encoding_the_vendor_doesnt_use_is_refused()
    {
        var hex = Convert.ToHexStringLower(Convert.FromBase64String(CurrentSignature));
        var base64 = Convert.ToBase64String(Convert.FromHexString(DiscordSignature));

        Assert.False(TelnyxVerifies(Telnyx(CurrentBody, hex), Signed, Current));
        Assert.False(DiscordVerifies(DiscordBody, base64));
        Assert.True(DiscordVerifies(DiscordBody, DiscordSignature.ToUpperInvariant()));
        Assert.False(DiscordVerifies(DiscordBody, "zz" + DiscordSignature[2..]));
    }

    [Fact]
    public void An_ed25519_delivery_signed_outside_the_tolerance_is_stale()
    {
        var delivery = Telnyx(CurrentBody, CurrentSignature);
        Assert.True(TelnyxVerifies(delivery, Signed.AddMinutes(4), Current));
        Assert.False(TelnyxVerifies(delivery, Signed.AddMinutes(6), Current));
        Assert.False(TelnyxVerifies(delivery, Signed.AddMinutes(-6), Current));
        Assert.True(InboundSignatures.Ed25519(delivery, new InboundMaterial(Current), Signed.AddMinutes(9), "telnyx-signature-ed25519", InboundSignatureText.Base64,
            "telnyx-timestamp", "|", TimeSpan.FromMinutes(10)));
    }
}
