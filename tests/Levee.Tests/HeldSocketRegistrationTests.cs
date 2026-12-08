using Microsoft.Extensions.DependencyInjection;
using static Levee.Tests.InboundConnectionTests;

namespace Levee.Tests;

[Port(RunsLong = true)]
public interface IHookSocket : IInboundSocket;

[Port]
public interface IUnmarkedHookSocket : IInboundSocket;

[Port(RunsLong = true, Many = true)]
public interface IHookSockets : IInboundSocket;

/// <summary>A held socket's source: its connection a root's, named by the vendor, through a port of the app's that runs long, its holders on a queue of their own.</summary>
public sealed class HeldSocketRegistrationTests
{
    private static ArgumentException Refused(Action<InboundOptions> configure, IServiceCollection? services = null) =>
        Assert.Throws<ArgumentException>(() => (services ?? new ServiceCollection()).AddLeveeInbound<HookOnly, Hook>("hooks", configure));

    [Fact]
    public void A_socket_held_from_its_root_for_a_term_on_its_own_queue_is_registered_beside_a_poll_or_a_webhook()
    {
        var alone = new ServiceCollection().AddLeveeInbound<HookOnly, Hook>("hooks", o =>
        {
            o.HoldFrom<HookLine>(where: l => l.Enabled);
            o.HeldBy<IHookSocket>(TimeSpan.FromHours(1), "hook-sockets");
        }).BuildServiceProvider();
        var beside = new ServiceCollection().AddLeveeInbound<HookSource, Hook>("hooks", o =>
        {
            o.ConnectFrom<HookLine, HookKey>([l => l.KeyA], k => k.Secret);
            o.HeldBy<IHookSocket>(TimeSpan.FromMinutes(1), "hook-sockets");
        }).BuildServiceProvider();

        var held = Assert.Single(alone.GetServices<InboundSource>());
        Assert.Equal((typeof(IHookSocket), TimeSpan.FromHours(1), "hook-sockets"), (held.Options.Socket!.Port, held.Options.Socket.Term, held.Options.Socket.Queue));
        Assert.Equal((false, true), (held.Webhook, held.Options.Root!.Keyless));
        Assert.True(Assert.Single(beside.GetServices<InboundSource>()).Webhook);
        // A quarter of the term, from a second to 30; a successor two looks before its end; a lease never past the term.
        Assert.Equal(TimeSpan.FromSeconds(30), InboundSocketHolder.Supervision(held));
        Assert.Equal(TimeSpan.FromMinutes(1), InboundSocketHolder.Lease(held));
        Assert.Equal(TimeSpan.FromMinutes(62), InboundSocketHolder.Timeout(held));
    }

    [Fact]
    public void A_socket_from_settings_by_body_or_through_a_port_not_marked_to_run_long_is_refused()
    {
        Assert.Contains("connects with Connect", Assert.Throws<ArgumentException>(() => new ServiceCollection().AddLeveeInbound<HookSource, Hook>("hooks", o =>
        {
            o.Connect = (_, _, _) => ValueTask.FromResult<InboundConnection?>(null);
            o.HeldBy<IHookSocket>(TimeSpan.FromHours(1), "hook-sockets");
        })).Message, StringComparison.Ordinal);
        Assert.Contains("IdentifyByBody", Refused(o =>
        {
            o.HoldFrom<HookLine>();
            o.HeldBy<IHookSocket>(TimeSpan.FromHours(1), "hook-sockets");
            o.IdentifyByBody = true;
        }).Message, StringComparison.Ordinal);
        foreach (var refused in new[]
        {
            Refused(o =>
            {
                o.HoldFrom<HookLine>();
                o.HeldBy<IUnmarkedHookSocket>(TimeSpan.FromHours(1), "hook-sockets");
            }),
            Refused(o =>
            {
                o.HoldFrom<HookLine>();
                o.HeldBy<IHookSockets>(TimeSpan.FromHours(1), "hook-sockets");
            }),
        })
        {
            Assert.Contains("isn't an interface marked [Port(RunsLong = true)]", refused.Message, StringComparison.Ordinal);
        }
        Assert.Contains("names no poll and no socket", Refused(o => o.HoldFrom<HookLine>()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_term_out_of_bounds_or_holders_on_any_sources_delivery_queue_is_refused()
    {
        foreach (var (term, queue) in new[] { (TimeSpan.FromSeconds(59), "hook-sockets"), (TimeSpan.FromDays(2), "hook-sockets"), (TimeSpan.FromHours(1), " "), (TimeSpan.FromHours(1), "default") })
        {
            Assert.Contains("held socket is out of bounds", Refused(o =>
            {
                o.HoldFrom<HookLine>();
                o.HeldBy<IHookSocket>(term, queue);
            }).Message, StringComparison.Ordinal);
        }
        var services = new ServiceCollection().AddLeveeInbound<HookSource, Hook>("others", o =>
        {
            o.ConnectFrom<HookLine, HookKey>([l => l.KeyA], k => k.Secret);
            o.Queue = "others";
        });
        Assert.Contains("share a queue", Refused(o =>
        {
            o.HoldFrom<HookLine>();
            o.HeldBy<IHookSocket>(TimeSpan.FromHours(1), "others");
        }, services).Message, StringComparison.Ordinal);
    }
}
