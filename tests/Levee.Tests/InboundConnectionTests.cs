using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>A source connecting from the app's root: held to selections as it's registered, its keys read as the vendor issued them, its caller named apart.</summary>
public sealed class InboundConnectionTests
{
    private static ArgumentException Refused(Action<InboundOptions> configure) =>
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddLeveeInbound<HookSource, Hook>("hooks", configure));

    [Fact]
    public void A_source_connecting_from_its_roots_own_keys_is_registered()
    {
        var services = new ServiceCollection().AddLeveeInbound<HookSource, Hook>("hooks",
            o => o.ConnectFrom<HookLine, HookKey>([l => l.KeyA, l => l.KeyB], k => k.Secret, InboundKeyText.StandardWebhooks, where: l => l.Enabled, account: l => l.Account));

        var root = Assert.Single(services.BuildServiceProvider().GetServices<InboundSource>()).Options.Root!;
        Assert.Equal(["KeyA", "KeyB"], root.Slots);
        Assert.Equal(("Secret", "Account"), (root.Secret, root.Account));
    }

    [Fact]
    public void A_source_with_no_connection_or_two_is_refused()
    {
        Assert.Contains("has no Connect", Refused(_ => { }).Message, StringComparison.Ordinal);
        Assert.Contains("names its connection twice", Refused(o =>
        {
            o.Connect = (_, _, _) => ValueTask.FromResult<InboundConnection?>(null);
            o.ConnectFrom<HookLine, HookKey>([l => l.KeyA], k => k.Secret);
        }).Message, StringComparison.Ordinal);
        Assert.Contains("names its connection twice", Refused(o =>
        {
            o.ConnectFrom<HookLine, HookKey>([l => l.KeyA], k => k.Secret);
            o.PollFrom<HookLine>();
            o.PolledBy<HookPoll>(TimeSpan.FromMinutes(5));
        }).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_source_polled_beside_its_webhook_or_alone_is_registered()
    {
        var mixed = new ServiceCollection().AddLeveeInbound<HookSource, Hook>("hooks", o =>
        {
            o.ConnectFrom<HookLine, HookKey>([l => l.KeyA, l => l.KeyB], k => k.Secret, where: l => l.Enabled);
            o.PolledBy<HookPoll>(TimeSpan.FromMinutes(5));
        }).BuildServiceProvider();
        var registered = new ServiceCollection().AddLeveeInbound<HookOnly, Hook>("hooks", o =>
        {
            o.PollFrom<HookLine>(where: l => l.Enabled);
            o.PolledBy<HookPoll>(TimeSpan.FromMinutes(5));
        });
        var alone = registered.BuildServiceProvider();

        var webhook = Assert.Single(mixed.GetServices<InboundSource>());
        var polled = Assert.Single(alone.GetServices<InboundSource>());
        Assert.Equal((true, typeof(HookPoll), TimeSpan.FromMinutes(5)), (webhook.Webhook, webhook.Options.Poll!.Type, webhook.Options.Poll.Every));
        Assert.Equal((false, true, (Type?)null), (polled.Webhook, polled.Options.Root!.Keyless, polled.Options.Root.Key));
        Assert.Contains(registered, d => d.ServiceType == typeof(InboundPoller));
        Assert.Contains(registered, d => d.ServiceType == typeof(HookPoll));
    }

    public static TheoryData<Action<InboundOptions>, string> Unpollable() => new()
    {
        { o => { o.Connect = (_, _, _) => ValueTask.FromResult<InboundConnection?>(null); o.PolledBy<HookPoll>(TimeSpan.FromMinutes(5)); }, "is polled, but connects with Connect" },
        { o => { o.ConnectFrom<HookLine, HookKey>([l => l.KeyA], k => k.Secret); o.IdentifyByBody = true; o.PolledBy<HookPoll>(TimeSpan.FromMinutes(5)); }, "tells deliveries apart by their body's hash" },
        { o => { o.ConnectFrom<HookLine, HookKey>([l => l.KeyA], k => k.Secret); o.PolledBy<OtherPoll>(TimeSpan.FromMinutes(5)); }, "is polled by OtherPoll, which isn't an IInboundPoll<Hook>" },
        { o => { o.ConnectFrom<HookLine, HookKey>([l => l.KeyA], k => k.Secret); o.PolledBy<HookPoll>(TimeSpan.FromMilliseconds(500)); }, "a poll every second or longer" },
        { o => o.PollFrom<HookLine>(), "polls or holds from HookLine, but names no poll and no socket" },
    };

    [Theory]
    [MemberData(nameof(Unpollable))]
    public void A_poll_that_doesnt_fit_its_source_is_refused_as_the_source_is_registered(Action<InboundOptions> configure, string refused)
    {
        var message = Refused(configure).Message;

        Assert.Contains(refused, message, StringComparison.Ordinal);
        Assert.Contains("Fix: ", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_hook_alone_takes_no_webhook()
    {
        var message = Assert.Throws<ArgumentException>(() => new ServiceCollection().AddLeveeInbound<HookOnly, Hook>("hooks",
            o => o.ConnectFrom<HookLine, HookKey>([l => l.KeyA], k => k.Secret))).Message;

        Assert.Contains("takes webhooks, but HookOnly is an IInboundHook<Hook>, not an IInboundSource<Hook>", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_polled_event_is_named_by_the_vendors_id()
    {
        Assert.Throws<ArgumentException>(() => new InboundPolled<Hook>(" ", new Hook("h1")));
        Assert.Throws<ArgumentNullException>(() => new InboundPolled<Hook>("h1", null!));
        Assert.Throws<ArgumentNullException>(() => new InboundPage<Hook>(null!, null));
    }

    [Fact]
    public void A_webhook_and_a_poll_name_one_event_with_one_key()
    {
        var body = "{\"id\":\"h1\"}"u8.ToArray();

        Assert.Equal(("vendor", "h1"), InboxEntry.Key("h1", body, byBody: false));
        Assert.Equal("body_hash", InboxEntry.Key("h1", body, byBody: true).Kind);
        Assert.Equal("body_hash", InboxEntry.Key(null, body, byBody: false).Kind);
    }

    public static TheoryData<Action<InboundOptions>, string> Computed() => new()
    {
        { o => o.ConnectFrom<HookLine, HookKey>([], k => k.Secret), "names nothing as a webhook key" },
        { o => o.ConnectFrom<HookLine, HookKey>([l => l.Enabled ? l.KeyA : l.KeyB], k => k.Secret), "isn't one of HookLine's own Sealed<HookKey> properties" },
        { o => o.ConnectFrom<HookLine, HookKey>([l => l.KeyA, l => l.KeyA], k => k.Secret), "names one slot twice as a webhook key" },
        { o => o.ConnectFrom<HookLine, HookKey>([l => l.KeyA], k => k.Secret.Trim()), "which isn't one of HookKey's members" },
        { o => o.ConnectFrom<HookLine, HookKey>([l => l.KeyA], k => k.Label), "reads its key from HookKey.Label, which isn't [Secret]" },
        { o => o.ConnectFrom<HookLine, HookKey>([l => l.KeyA], k => k.Secret, account: l => l.Account + "x"), "isn't one of HookLine's own properties" },
    };

    [Theory]
    [MemberData(nameof(Computed))]
    public void A_selection_that_isnt_a_member_is_refused_as_the_source_is_registered(Action<InboundOptions> configure, string refused)
    {
        var message = Refused(configure).Message;

        Assert.Contains(refused, message, StringComparison.Ordinal);
        Assert.Contains("Fix: ", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("hunter2", InboundKeyText.Utf8, "aHVudGVyMg==")]
    [InlineData("aHVudGVyMg==", InboundKeyText.Base64, "aHVudGVyMg==")]
    [InlineData("whsec_aHVudGVyMg==", InboundKeyText.StandardWebhooks, "aHVudGVyMg==")]
    [InlineData("whsec_aHVudGVyMg==", InboundKeyText.Base64, null)]
    [InlineData("aHVu dGVy Mg==", InboundKeyText.Base64, "aHVudGVyMg==")]
    [InlineData("aHVudGVyMg", InboundKeyText.Base64, null)]
    [InlineData(" ", InboundKeyText.Utf8, null)]
    [InlineData("68756e74657232", InboundKeyText.Hex, "aHVudGVyMg==")]
    [InlineData(" 68756E74657232 ", InboundKeyText.Hex, "aHVudGVyMg==")]
    [InlineData("68756e7465723", InboundKeyText.Hex, null)]
    [InlineData("aHVudGVyMg==", InboundKeyText.Hex, null)]
    public void A_key_is_its_texts_bytes_as_the_vendor_issued_it(string text, InboundKeyText kind, string? bytes)
    {
        Assert.Equal(bytes, InboundRoot.Bytes(text, kind) is { } read ? Convert.ToBase64String(read) : null);
    }

    [Fact]
    public void A_decrypted_payload_is_cleared_once_its_members_are_read()
    {
        byte[] plain = [1, .. "{\"Secret\":\"k\"}"u8];

        var opened = SealedOpen.Open(_ => plain, [1]);

        Assert.Equal("k", opened.Payload!["Secret"]);
        Assert.All(plain, b => Assert.Equal(0, b));
    }

    [Fact]
    public void A_ring_that_cant_reach_its_key_is_told_from_ciphertext_that_wont_open()
    {
        var ciphertext = new byte[] { 1 };

        Assert.Equal(SealedOutcome.Unreachable,
            SealedOpen.Open(_ => throw new CryptographicException("key", new IOException("the KMS didn't answer")), ciphertext).Outcome);
        Assert.Equal(SealedOutcome.Unreadable,
            SealedOpen.Open(_ => throw new CryptographicException("payload", new CryptographicException("tag mismatch")), ciphertext).Outcome);
        Assert.Equal(SealedOutcome.Unreadable, SealedOpen.Open(_ => [1, .. "{\"Secret\":3}"u8], ciphertext).Outcome);
        Assert.Equal(SealedOutcome.Unreadable, SealedOpen.Open(_ => [9], ciphertext).Outcome);
        Assert.Equal("k", SealedOpen.Open(_ => [1, .. "{\"Secret\":\"k\"}"u8], ciphertext).Payload!["Secret"]);
    }

    [Fact]
    public void A_connections_caller_names_its_source_and_row_each_apart()
    {
        var key = Guid.CreateVersion7();
        var parent = new ConnectionUnderParent("cms", "public.lines", key, "acme");
        var scoped = new ConnectionInScope("cms/staging", "public.lines", key, "t1");

        Assert.Equal($"connection/cms/public.lines/{key:D}", parent.Subject);
        Assert.Equal($"connection/cms%2Fstaging/public.lines/{key:D}", scoped.Subject);
        Assert.False(scoped.Subject.StartsWith("connection/cms/", StringComparison.Ordinal));
        Assert.Equal("acme", ((IParentScopedPrincipal)parent).ParentKey);
        Assert.Equal("t1", ((IScopedPrincipal)scoped).ScopeKey);
        Assert.IsNotAssignableFrom<IParentScopedPrincipal>(scoped);
        Assert.Equal((SubjectKind.System, SubjectKind.System), (parent.Kind, scoped.Kind));
    }

    [Theory]
    [InlineData(typeof(ConnectionInScope))]
    [InlineData(typeof(ConnectionUnderParent))]
    public void Nothing_outside_Levee_makes_or_derives_a_connections_caller(Type caller)
    {
        Assert.True(caller.IsSealed);
        Assert.Empty(caller.GetConstructors(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance));
        Assert.DoesNotContain(caller.GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance),
            c => c.IsFamily || c.IsFamilyOrAssembly);
    }

    public sealed record Hook(string Id);

    public sealed class HookSource : IInboundSource<Hook>
    {
        public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

        public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

        public Task<Result<Unit>> DeliverAsync(Hook record, InboundDelivery delivery, InboundSender send, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
    }

    public sealed class HookOnly : IInboundHook<Hook>
    {
        public Task<Result<Unit>> DeliverAsync(Hook record, InboundDelivery delivery, InboundSender send, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
    }

    public sealed class HookPoll : IInboundPoll<Hook>
    {
        public Task<Result<InboundPage<Hook>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
            Task.FromResult(Result<InboundPage<Hook>>.Success(new InboundPage<Hook>([], poll.Cursor)));
    }

    public sealed class OtherPoll : IInboundPoll<HookKey>
    {
        public Task<Result<InboundPage<HookKey>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
            Task.FromResult(Result<InboundPage<HookKey>>.Success(new InboundPage<HookKey>([], poll.Cursor)));
    }

    public sealed class HookLine : IAggregateRoot
    {
        public Guid Id { get; private set; }

        public Sealed<HookKey>? KeyA { get; private set; }

        public Sealed<HookKey>? KeyB { get; private set; }

        public string Account { get; private set; } = "";

        public bool Enabled { get; private set; }
    }
}

[Credential]
public sealed partial record HookKey([property: Secret] string Secret, string Label);
