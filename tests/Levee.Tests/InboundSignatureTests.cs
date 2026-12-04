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
}
