using Levee.Testing;

namespace Levee.IntegrationTests;

/// <summary>A test's delivery is signed with the secret as the vendor issued it, the text its connection is given.</summary>
public sealed class LeveeStandardWebhookTests
{
    [Fact]
    public void A_delivery_signed_with_the_secrets_text_is_signed_as_with_its_bytes()
    {
        var key = "MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw"u8.ToArray();
        var at = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

        using var byText = LeveeStandardWebhook.Delivery("/webhooks/acme/1", $"whsec_{Convert.ToBase64String(key)}", "{}", "msg_1", at);
        using var byBytes = LeveeStandardWebhook.Delivery("/webhooks/acme/1", key, "{}", "msg_1", at);

        Assert.Equal(byBytes.Headers.GetValues("webhook-signature"), byText.Headers.GetValues("webhook-signature"));
        Assert.Throws<ArgumentException>(() => LeveeStandardWebhook.Delivery("/webhooks/acme/1", "whsec_not base64!", "{}"));
    }
}
