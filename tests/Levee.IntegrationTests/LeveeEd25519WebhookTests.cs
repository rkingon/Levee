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
