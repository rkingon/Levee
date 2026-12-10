using System.Text;
using Levee.Testing;

namespace Levee.IntegrationTests;

/// <summary>A test's Ed25519 delivery: signed as RFC 8032 signs, so Levee's own verifier takes it at the time it was sent, and only then.</summary>
public sealed class LeveeEd25519WebhookTests
{
    [Theory]
    [InlineData("9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60", "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a")]
    [InlineData("4ccd089b28ff96da9db6c346ec114e0f5b8a319f35aba624da8cf6ed4fb8a6fb", "3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c")]
    [InlineData("c5aa8df43f9f837bedb7442f31dcb7b166d38535076f094b85ce3a2e0b4458f7", "fc51cd8e6218a1a38da47ed00230f0580816ed13ba3303ac5deb911548908025")]
    public void A_private_keys_public_key_is_RFC_8032s(string privateKey, string publicKey) =>
        Assert.Equal(publicKey, Convert.ToHexStringLower(LeveeEd25519Webhook.PublicKey(Convert.FromHexString(privateKey))));

    // RFC 8032 §7.1's signatures, the signing itself held to the RFC's bytes rather than to Levee's own verifier alone.
    [Theory]
    [InlineData("9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60", "",
        "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b")]
    [InlineData("4ccd089b28ff96da9db6c346ec114e0f5b8a319f35aba624da8cf6ed4fb8a6fb", "72",
        "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00")]
    [InlineData("c5aa8df43f9f837bedb7442f31dcb7b166d38535076f094b85ce3a2e0b4458f7", "af82",
        "6291d657deec24024827e69c3abe01a30ce548a284743a445e3680d7db5ac3ac18ff9b538d16f290ae67f760984dc6594a7c15e9716ed28dc027beceea1ec40a")]
    public void A_message_is_signed_as_RFC_8032_signs_it(string privateKey, string message, string signature)
    {
        // Internal, as the delivery is what a test signs; the vectors' messages aren't a delivery's.
        var sign = typeof(LeveeEd25519Webhook).GetMethod("Sign", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

        Assert.Equal(signature, Convert.ToHexStringLower((byte[])sign.Invoke(null, [Convert.FromHexString(privateKey), Convert.FromHexString(message)])!));
    }

    [Theory]
    [InlineData(InboundSignatureText.Base64, "telnyx-signature-ed25519", "telnyx-timestamp", "|")]
    [InlineData(InboundSignatureText.Hex, "X-Signature-Ed25519", "X-Signature-Timestamp", "")]
    public async Task A_delivery_verifies_as_its_vendors_at_the_time_it_was_sent_and_not_minutes_later(InboundSignatureText text, string signature, string timestamp, string separator)
    {
        var key = Convert.FromHexString("9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60");
        var at = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        const string Body = """{"id":"t1"}""";
        using var delivery = LeveeEd25519Webhook.Delivery("/webhooks/telnyx/1", key, Body, signature, text, timestamp, separator, at);
        var envelope = new InboundEnvelope(Encoding.UTF8.GetBytes(await delivery.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken)), "POST",
            new Uri("http://host.test/webhooks/telnyx/1"), name => delivery.Headers.TryGetValues(name, out var values) ? values.Single() : null);
        var material = new InboundMaterial([LeveeEd25519Webhook.PublicKey(key)]);

        Assert.True(InboundSignatures.Ed25519(envelope, material, at, signature, text, timestamp, separator));
        Assert.False(InboundSignatures.Ed25519(envelope, material, at.AddMinutes(6), signature, text, timestamp, separator));
        Assert.False(InboundSignatures.Ed25519(envelope, new InboundMaterial([LeveeEd25519Webhook.PublicKey(new byte[32])]), at, signature, text, timestamp, separator));
    }
}
