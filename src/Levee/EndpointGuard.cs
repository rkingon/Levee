using System.Net;
using System.Net.Sockets;

namespace Levee;

/// <summary>The addresses a host resolves to: DNS, or a test's own answers (Levee.Testing's resolver).</summary>
internal interface IEndpointResolver
{
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct);
}

internal sealed class DnsEndpointResolver : IEndpointResolver
{
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Dns.GetHostAddressesAsync(host, ct);
}

/// <summary>
/// Where a tenant's endpoint may connect: every address its host resolves to as each connection is made, so a name that
/// answered a public address when it was saved, and a private one now, is refused now. One address refused refuses them all.
/// </summary>
internal sealed class EndpointGuard(IEndpointResolver resolver)
{
    public async Task<IPAddress[]> VetAsync(string host, bool localhost, CancellationToken ct)
    {
        var addresses = IPAddress.TryParse(host.Trim('[', ']'), out var literal) ? [literal] : await resolver.ResolveAsync(host, ct);
        if (addresses.Length == 0)
        {
            throw new DestinationRefusedException(host, "nothing");
        }
        foreach (var address in addresses)
        {
            if (EndpointAddresses.Why(address, localhost) is { } why)
            {
                throw new DestinationRefusedException(host, why);
            }
        }
        return addresses;
    }
}

/// <summary>An outbound destination (a tenant's endpoint, a client's metadata document) that resolved, as it connected, to an address a tenant may not reach: nothing was sent.</summary>
internal sealed class DestinationRefusedException(string host, string why)
    : Exception($"{host} resolved to an address that's {why}, which the platform doesn't send to.")
{
    public string Why { get; } = why;

    /// <summary>The refusal a transport's failure carries, or null.</summary>
    public static DestinationRefusedException? In(Exception? failure)
    {
        for (var inner = failure; inner is not null; inner = inner.InnerException)
        {
            if (inner is DestinationRefusedException refused)
            {
                return refused;
            }
        }
        return null;
    }
}

/// <summary>
/// A transport to an address the platform doesn't choose (a tenant's endpoint, a client's metadata document): each connection
/// made to an address <see cref="EndpointGuard"/> vetted as it connects, with nothing of the platform's to hand that host (no
/// proxy, which would connect for it; no cookie, no transport credential) and nothing that follows it elsewhere (no redirect).
/// </summary>
internal static class GuardedTransport
{
    public static SocketsHttpHandler Make(EndpointGuard guard, bool localhost) => new()
    {
        UseProxy = false,
        UseCookies = false,
        AllowAutoRedirect = false,
        ActivityHeadersPropagator = null,
        ConnectCallback = async (context, ct) =>
        {
            var addresses = await guard.VetAsync(context.DnsEndPoint.Host, localhost, ct);
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };
}
