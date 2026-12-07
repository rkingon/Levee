using System.Net;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Testing;

/// <summary>
/// What a tenant's endpoint's host resolves to, as a test says, in place of DNS: each connection asks it, as each does in
/// production, so a test can show an endpoint refused for the address it resolves to now (a private one, the cloud's
/// metadata), whatever it resolved to when it was saved. A host it hasn't been told is thrown, never looked up.
/// </summary>
public sealed class EndpointResolver : IEndpointResolver
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Queue<IPAddress[]>> _answers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _asked = new(StringComparer.OrdinalIgnoreCase);

    internal EndpointResolver()
    {
    }

    /// <summary>
    /// <paramref name="host"/>'s next lookup answers <paramref name="addresses"/>; told again, the lookup after that answers the
    /// next, and the last answer told repeats: <c>Resolves(host, "203.0.113.7").Resolves(host, "10.0.0.7")</c> is a host that
    /// rebinds to a private address after its first connection.
    /// </summary>
    public EndpointResolver Resolves(string host, params string[] addresses)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentNullException.ThrowIfNull(addresses);
        var parsed = addresses.Select(IPAddress.Parse).ToArray();
        lock (_lock)
        {
            if (!_answers.TryGetValue(host, out var queued))
            {
                _answers[host] = queued = new();
            }
            queued.Enqueue(parsed);
        }
        return this;
    }

    /// <summary>How many times <paramref name="host"/> was resolved: once per connection made to it.</summary>
    public int Lookups(string host)
    {
        lock (_lock)
        {
            return _asked.GetValueOrDefault(host);
        }
    }

    Task<IPAddress[]> IEndpointResolver.ResolveAsync(string host, CancellationToken ct)
    {
        lock (_lock)
        {
            _asked[host] = _asked.GetValueOrDefault(host) + 1;
            if (!_answers.TryGetValue(host, out var queued) || queued.Count == 0)
            {
                throw new InvalidOperationException(TestingChecks.ResolverUnanswered.Format(host));
            }
            return Task.FromResult(queued.Count > 1 ? queued.Dequeue() : queued.Peek());
        }
    }
}

public static class EndpointResolverServiceCollectionExtensions
{
    /// <summary>
    /// Resolves tenants' endpoints' hosts as the test says (<see cref="EndpointResolver.Resolves"/>), for production's own
    /// transport and for a faked wire (<c>AddLeveeVendorWire</c>), which vets each send's destination as production's
    /// connection would.
    /// </summary>
    public static EndpointResolver AddLeveeEndpointResolver(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var resolver = new EndpointResolver();
        services.AddSingleton(resolver);
        services.AddSingleton<IEndpointResolver>(resolver);
        return resolver;
    }
}
