using System.Security.Cryptography;
using System.Text;
using Examples.Projection;
using Levee;

namespace Examples.UnitTests;

/// <summary>The CMS's deliveries named by what its signature covers: a replay with any other header is the same event.</summary>
public sealed class CmsInboundTests
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);

    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static InboundEnvelope Posted(string body, params (string Name, string Value)[] headers)
    {
        var sent = Now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var signature = Convert.ToBase64String(InboundSignatures.HmacSha256(Key, Encoding.ASCII.GetBytes($"{sent}."), Encoding.UTF8.GetBytes(body)));
        var all = headers.Append(("Cms-Signature", $"t={sent},v1={signature}")).ToDictionary(h => h.Item1, h => h.Item2, StringComparer.OrdinalIgnoreCase);
        return new InboundEnvelope(Encoding.UTF8.GetBytes(body), "POST", new Uri("https://platform.test/webhooks/cms/0"), name => all.GetValueOrDefault(name));
    }

    [Fact]
    public void A_replay_with_another_unsigned_header_is_the_same_event()
    {
        var cms = new CmsInbound();
        const string Body = """{"id":"page-1","type":"page","revision":"rev-7"}""";
        var first = Posted(Body, ("Cms-Event-Id", "first"));
        var replayed = Posted(Body, ("Cms-Event-Id", "second"));

        Assert.True(cms.Verify(first, new InboundMaterial(Key), Now));
        Assert.True(cms.Verify(replayed, new InboundMaterial(Key), Now));
        Assert.Equal(("rev-7", "rev-7"), (cms.EventId(first), cms.EventId(replayed)));
    }

    [Fact]
    public void A_body_changed_after_its_signing_doesnt_verify()
    {
        var cms = new CmsInbound();
        var signed = Posted("""{"id":"page-1","type":"page","revision":"rev-7"}""");
        var altered = new InboundEnvelope(Encoding.UTF8.GetBytes("""{"id":"page-1","type":"page","revision":"rev-8"}"""), "POST", signed.Url, signed.Header);

        Assert.False(cms.Verify(altered, new InboundMaterial(Key), Now));
    }
}
