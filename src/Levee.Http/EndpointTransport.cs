using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Levee.Http;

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

/// <summary>A tenant's endpoint that resolved, as it connected, to an address a tenant may not reach: nothing was sent.</summary>
internal sealed class DestinationRefusedException(string host, string why)
    : Exception($"A tenant's endpoint at {host} resolved to an address that's {why}, which the platform doesn't send to.")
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
/// The transport of a provider registered for tenants' endpoints: Levee's own <see cref="SocketsHttpHandler"/>, each connection
/// made to an address <see cref="EndpointGuard"/> vetted, with nothing of the platform's to hand a tenant's host (no proxy,
/// which would connect for it; no cookie, no transport credential, no client certificate) and nothing that follows it
/// elsewhere (no redirect).
/// </summary>
internal static class EndpointTransport
{
    private static readonly ConditionalWeakTable<SocketsHttpHandler, Made> Handlers = [];

    /// <summary>What Levee made a handler for, and the callback it vets each connection with.</summary>
    private sealed record Made(ProviderRegistration Provider, Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> Connect);

    public static SocketsHttpHandler Make(IServiceProvider services, ProviderRegistration provider)
    {
        var guard = services.GetRequiredService<EndpointGuard>();
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> connect = async (context, ct) =>
            {
                var addresses = await guard.VetAsync(context.DnsEndPoint.Host, provider.Localhost, ct);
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
            };
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            ActivityHeadersPropagator = null,
            ConnectCallback = connect,
        };
        Handlers.AddOrUpdate(handler, new Made(provider, connect));
        return handler;
    }

    /// <summary>
    /// What's wrong with <paramref name="transport"/> as a tenant's endpoint's, to name in a refusal, or null where it's the
    /// one Levee made for <paramref name="provider"/>, as Levee made it. Held at its first send, after every configuration
    /// of it has had its say.
    /// </summary>
    public static string? Unheld(HttpMessageHandler transport, ProviderRegistration provider)
    {
        if (transport is not SocketsHttpHandler sockets || !Handlers.TryGetValue(sockets, out var made) || !ReferenceEquals(made.Provider, provider))
        {
            return $"its transport is {transport.GetType().Name}, not the one Levee makes for it";
        }
        if (!ReferenceEquals(sockets.ConnectCallback, made.Connect))
        {
            return "its connections are made past the callback that vets each address";
        }
        var ssl = sockets.SslOptions;
        return sockets.UseProxy || sockets.Proxy is not null || sockets.DefaultProxyCredentials is not null ? "it's sent through a proxy"
            : sockets.UseCookies ? "it keeps cookies"
            : sockets.Credentials is not null ? "it answers a challenge with credentials of its own"
            : sockets.AllowAutoRedirect ? "it follows redirects"
            : sockets.PlaintextStreamFilter is not null ? "a filter reads its stream"
            : ssl.ClientCertificates is { Count: > 0 } || ssl.ClientCertificateContext is not null || ssl.LocalCertificateSelectionCallback is not null
                ? "it presents a client certificate"
            : ssl.RemoteCertificateValidationCallback is not null ? "it validates the tenant's certificate its own way"
            : null;
    }
}

/// <summary>A provider's tenants' endpoints on localhost: Development's alone, refused at start anywhere else, Testing included.</summary>
internal sealed class EndpointsAtStart : IStartCheck
{
    public static readonly EndpointsAtStart Instance = new();

    public static readonly StartupCheck LocalhostOutsideDevelopment = new("Vendor calls",
        "{0} sends to tenants' endpoints on localhost (localhost: true), and the environment is {1}: a tenant's endpoint reaches no address of "
        + "the platform's own outside Development. Fix: register it AddLeveeEndpointProvider<{0}>(localhost: builder.Environment.IsDevelopment()); "
        + "a test answers the endpoint's host with services.AddLeveeEndpointResolver() (Levee.Testing).");

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var environment = services.GetService<IHostEnvironment>()?.EnvironmentName ?? "unknown";
        IReadOnlyList<string> problems = environment == Environments.Development ? []
            : [.. services.GetServices<ProviderRegistration>().Where(p => p.Localhost).Select(p => EndpointsAtStart.LocalhostOutsideDevelopment.Format(p.Client.Name, environment))];
        return Task.FromResult(problems);
    }
}
