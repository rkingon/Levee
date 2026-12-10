using Microsoft.Extensions.DependencyInjection;
using static Levee.Tests.InboundConnectionTests;

namespace Levee.Tests;

/// <summary>A source over several roots, a root polled per child, and a cadence by a child's age: each held to its shape as it's registered.</summary>
public sealed class InboundRootsTests
{
    private static InboundSource Registered<TSource>(Action<InboundOptions> configure)
        where TSource : class, IInboundHook<Hook> =>
        Assert.Single(new ServiceCollection().AddLeveeInbound<TSource, Hook>("hooks", configure).BuildServiceProvider().GetServices<InboundSource>());

    private static string Refused(Action<InboundOptions> configure) =>
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddLeveeInbound<HookSource, Hook>("hooks", configure)).Message;

    [Fact]
    public void A_source_over_several_roots_each_named_is_registered_and_its_webhook_resolves_in_its_one_keyed_root_or_the_one_named()
    {
        var one = Registered<HookSource>(o =>
        {
            o.ConnectFrom<HookLine, HookKey>("lines", [l => l.KeyA], k => k.Secret);
            o.PollFrom<OtherLine>("others", where: l => l.Enabled);
            o.PolledBy<HookPoll>(TimeSpan.FromMinutes(5));
        });
        var two = Registered<HookSource>(o =>
        {
            o.ConnectFrom<HookLine, HookKey>("lines", [l => l.KeyA], k => k.Secret);
            o.ConnectFrom<OtherLine, HookKey>("others", [l => l.KeyA], k => k.Secret);
        });

        Assert.Equal(["lines", "others"], one.Options.Roots.Select(r => r.Name));
        Assert.True(one.Webhook);
        Assert.Equal((typeof(HookLine), (InboundRoot?)null), (one.WebhookRoot(null)?.Type, one.WebhookRoot("others")));
        Assert.Equal(typeof(OtherLine), one.PolledRoot("others")?.Type);
        Assert.Null(one.PolledRoot(null));
        Assert.Null(two.WebhookRoot(null));
        Assert.Equal(typeof(OtherLine), two.WebhookRoot("others")?.Type);
    }

    [Fact]
    public async Task A_source_over_several_roots_with_no_store_to_read_them_doesnt_start()
    {
        var services = new ServiceCollection().AddLeveeInbound<HookSource, Hook>("hooks", o =>
        {
            o.ConnectFrom<HookLine, HookKey>("lines", [l => l.KeyA], k => k.Secret);
            o.PollFrom<OtherLine>("others", where: null);
            o.PolledBy<HookPoll>(TimeSpan.FromMinutes(5));
        }).BuildServiceProvider();

        var problems = await InboundAtStart.Instance.ProblemsAsync(services, TestContext.Current.CancellationToken);

        Assert.Contains(problems, p => p.StartsWith("The inbound sources hooks (HookLine, OtherLine) connect from an aggregate root, but no store", StringComparison.Ordinal));
    }

    [Fact]
    public void A_source_from_settings_still_takes_webhooks()
    {
        var settings = Registered<HookSource>(o => o.Connect = (_, _, _) => ValueTask.FromResult<InboundConnection?>(null));

        Assert.True(settings.Webhook);
        Assert.Null(settings.WebhookRoot(null));
    }

    public static TheoryData<Action<InboundOptions>, string> Misnamed() => new()
    {
        { o => { o.ConnectFrom<HookLine, HookKey>([l => l.KeyA], k => k.Secret); o.PollFrom<OtherLine>("others", where: null); o.PolledBy<HookPoll>(TimeSpan.FromMinutes(5)); },
            "connects from several roots (HookLine, OtherLine), and HookLine isn't named" },
        { o => { o.PollFrom<HookLine>("same", where: null); o.PollFrom<OtherLine>("same", where: null); o.PolledBy<HookPoll>(TimeSpan.FromMinutes(5)); }, "names two of its roots alike" },
        { o => { o.PollFrom<HookLine>("lines", where: null); o.PollFrom<HookLine>("again", where: null); o.PolledBy<HookPoll>(TimeSpan.FromMinutes(5)); }, "or one root type twice" },
    };

    [Theory]
    [MemberData(nameof(Misnamed))]
    public void Several_roots_unnamed_named_alike_or_one_type_twice_are_refused(Action<InboundOptions> configure, string refused)
    {
        var message = Refused(configure);

        Assert.Contains(refused, message, StringComparison.Ordinal);
        Assert.Contains("Fix: ", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_held_source_over_several_roots_is_refused()
    {
        var message = Assert.Throws<ArgumentException>(() => new ServiceCollection().AddLeveeInbound<HookOnly, Hook>("hooks", o =>
        {
            o.HoldFrom<HookLine>();
            o.PollFrom<OtherLine>("others", where: null);
            o.HeldBy<IHookSocket>(TimeSpan.FromHours(1), "sockets");
            o.PolledBy<HookPoll>(TimeSpan.FromMinutes(5));
        })).Message;

        Assert.Contains("is held open (HeldBy), but connects from several roots (HookLine, OtherLine)", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_root_polled_per_child_is_registered_with_its_childs_own_properties()
    {
        var source = Registered<HookOnly>(o =>
        {
            o.PollFrom<HookLine>(where: l => l.Enabled);
            o.PolledPer<HookLine, HookNumber>(n => n.Line, n => n.Number, where: n => n.Active, age: n => n.SentAt);
            o.PolledBy<HookPoll>(InboundCadence.ByAge((TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(1)), (TimeSpan.FromHours(6), TimeSpan.FromMinutes(15))));
        });

        var children = source.Options.Root!.Children!;
        Assert.Equal(("Line", "Number", "SentAt"), (children.RootKey, children.Name, children.Age));
        Assert.Equal(TimeSpan.FromMinutes(1), source.Options.Poll!.Every);
    }

    public static TheoryData<Action<InboundOptions>, string> Unchilded() => new()
    {
        { o => { o.PollFrom<HookLine>(); o.PolledPer<OtherLine, HookNumber>(n => n.Line, n => n.Number); o.PolledBy<HookPoll>(TimeSpan.FromMinutes(5)); },
            "polls HookNumber per child of OtherLine, which isn't one of its roots" },
        { o => { o.PollFrom<HookLine>(); o.PolledPer<HookLine, HookNumber>(n => n.Line, n => n.Number); o.PolledPer<HookLine, HookNumber>(n => n.Line, n => n.Number);
                o.PolledBy<HookPoll>(TimeSpan.FromMinutes(5)); }, "names HookLine's children twice" },
        { o => { o.ConnectFrom<HookLine, HookKey>([l => l.KeyA], k => k.Secret); o.PolledPer<HookLine, HookNumber>(n => n.Line, n => n.Number); },
            "names HookNumber as children to poll, but no poll" },
        { o => { o.PollFrom<HookLine>(); o.PolledPer<HookLine, HookNumber>(n => n.Line, n => n.Number.ToUpperInvariant()); o.PolledBy<HookPoll>(TimeSpan.FromMinutes(5)); },
            "which isn't one of HookNumber's own properties" },
        { o => { o.PollFrom<HookLine>(); o.PolledPer<HookLine, HookNumber>(n => n.Line, n => n.Number);
                o.PolledBy<HookPoll>(InboundCadence.ByAge((TimeSpan.FromHours(1), TimeSpan.FromMinutes(1)))); },
            "is polled by age (InboundCadence.ByAge), but HookLine isn't polled per child with an age" },
    };

    [Theory]
    [MemberData(nameof(Unchilded))]
    public void A_child_that_doesnt_fit_its_source_is_refused_as_the_source_is_registered(Action<InboundOptions> configure, string refused)
    {
        var message = Refused(configure);

        Assert.Contains(refused, message, StringComparison.Ordinal);
        Assert.Contains("Fix: ", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_cadence_by_age_polls_each_age_at_its_step_and_none_past_its_last()
    {
        var cadence = InboundCadence.ByAge((TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(1)), (TimeSpan.FromHours(6), TimeSpan.FromMinutes(15)));

        Assert.Equal(TimeSpan.FromMinutes(1), cadence.At(TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromMinutes(1), cadence.At(TimeSpan.FromMinutes(10) - TimeSpan.FromTicks(1)));
        Assert.Equal(TimeSpan.FromMinutes(15), cadence.At(TimeSpan.FromMinutes(10)));
        Assert.Null(cadence.At(TimeSpan.FromHours(6)));
        Assert.Equal(TimeSpan.FromMinutes(5), InboundCadence.Every(TimeSpan.FromMinutes(5)).At(TimeSpan.FromDays(400)));
        Assert.Throws<ArgumentException>(() => InboundCadence.ByAge());
        Assert.Throws<ArgumentException>(() => InboundCadence.ByAge((TimeSpan.FromHours(1), TimeSpan.FromMinutes(1)), (TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(5))));
    }

    public sealed class OtherLine : IAggregateRoot
    {
        public Guid Id { get; private set; }

        public Sealed<HookKey>? KeyA { get; private set; }

        public bool Enabled { get; private set; }
    }

    public sealed class HookNumber
    {
        public Guid Id { get; private set; }

        public Guid Line { get; private set; }

        public string Number { get; private set; } = "";

        public bool Active { get; private set; }

        public DateTimeOffset SentAt { get; private set; }
    }

    [Port(RunsLong = true)]
    public interface IHookSocket : IInboundSocket;
}
