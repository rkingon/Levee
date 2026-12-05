using Examples.Projection;
using Levee;
using Oxbow;

namespace Examples.Host;

internal static class SchedulerInbox
{
    // The secrets of the vendor accounts the platform itself holds: kept where the app composes, never read from the request.
    internal interface IPlatformAccounts
    {
        ValueTask<byte[]?> SecretAsync(string account, CancellationToken ct);
    }

    // begin-snippet: inbound-platform-registration
    // The platform's scheduler account: no tenant or organization holds it, so its ticks run as the system, bound to the
    // platform, and send only Platform or Unscoped operations.
    private static readonly SystemPrincipal Scheduler = new("scheduler");

    public static IOxbowBuilder AddSchedulerInbox(this IOxbowBuilder oxbow)
    {
        oxbow.Services.AddLeveeInbound<SchedulerInbound, SchedulerTick>("scheduler", o => o.Connect = async (services, connection, ct) =>
            connection == "platform" && await services.GetRequiredService<IPlatformAccounts>().SecretAsync("scheduler", ct) is { } secret
                ? new InboundConnection(Scheduler, InboundBinding.Platform("scheduler"), new InboundMaterial(secret))
                : null);
        return oxbow;
    }
    // end-snippet
}
