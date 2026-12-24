using System.Text.Json;

namespace Levee.Tests;

/// <summary>A consent's request and callback as a client before 0.21 has them: built and taken apart by position, and on the wire with no holder.</summary>
public sealed class ConsentRecordTests
{
    [Fact]
    public void An_ordinary_consents_request_and_callback_are_what_they_were_by_position_and_on_the_wire()
    {
        var callback = new OAuthConsentCallback("acme", "state-1", "code-1");
        var (scope, state, code) = callback;
        var request = new OAuthConsentRequest(new Uri("https://auth.test/authorize"), "state-1", new Uri("https://app.test/callback"), "acme", DateTimeOffset.UnixEpoch);
        var (_, _, _, requested, _) = request;

        Assert.Equal(("acme", "state-1", "code-1", "acme"), (scope, state, code, requested));
        Assert.DoesNotContain("holder", JsonSerializer.Serialize(callback, LeveeJson.Options), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("holder", JsonSerializer.Serialize(request, LeveeJson.Options), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(callback, JsonSerializer.Deserialize<OAuthConsentCallback>("""{"scope":"acme","state":"state-1","code":"code-1"}""", LeveeJson.Options));
    }

    [Fact]
    public void A_consent_for_a_holder_carries_it_on_the_wire_both_ways()
    {
        var callback = new OAuthConsentCallback("acme", "state-1", "code-1") { Holder = "agent:1" };

        var read = JsonSerializer.Deserialize<OAuthConsentCallback>(JsonSerializer.Serialize(callback, LeveeJson.Options), LeveeJson.Options);

        Assert.Equal(callback, read);
        Assert.Equal("agent:1", read!.Holder);
    }
}
