using Microsoft.Extensions.DependencyInjection;

namespace Levee.Http;

/// <summary>
/// A provider whose connections are each an OAuth 2.0 client of their own (a tenant's own client at the vendor): one token
/// endpoint, the deployment's, and which members of the connection's sealed credential are its client's id and secret,
/// declared once. A token is kept per connection and per credential, so a rotated secret is a client of its own, never
/// served the old one's token; only the token is kept, never the client's secret.
/// </summary>
internal sealed class ConnectionClients(ProviderRegistration provider, ClientCredentialsOptions options, ProviderRegistration endpoint, Uri tokenEndpoint,
    Type credential, string clientId, string secret, IServiceProvider services)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(SealedSlot Slot, string Generation), LinkedListNode<(SealedSlot Slot, string Generation, ProviderClientCredentials Tokens)>> _held = [];
    private readonly LinkedList<(SealedSlot Slot, string Generation, ProviderClientCredentials Tokens)> _used = new();

    public string Provider => provider.Name;

    public Type Credential => credential;

    public string ClientId => clientId;

    public string Secret => secret;

    public Uri TokenEndpoint => tokenEndpoint;

    /// <summary>The provider's base address as its registration made it, https: where a connection's token may go.</summary>
    public Uri Resource { get; } = Tokens(provider, options, endpoint, tokenEndpoint, services).Resource;

    /// <summary>
    /// The tokens of the connection at <paramref name="slot"/>, its credential as sealed now (<paramref name="ciphertext"/>):
    /// the least recently used let go past <see cref="ClientCredentialsOptions.Connections"/>, an exchange under way finishing
    /// for its own waiters.
    /// </summary>
    public ProviderClientCredentials For(SealedSlot slot, byte[] ciphertext)
    {
        var key = (slot, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(ciphertext)));
        lock (_lock)
        {
            if (_held.TryGetValue(key, out var node))
            {
                _used.Remove(node);
                _used.AddFirst(node);
                return node.Value.Tokens;
            }
            var added = _used.AddFirst((key.slot, key.Item2, Tokens(provider, options, endpoint, tokenEndpoint, services)));
            _held[key] = added;
            while (_used.Count > options.Connections)
            {
                var last = _used.Last!;
                _used.RemoveLast();
                _held.Remove((last.Value.Slot, last.Value.Generation));
            }
            return added.Value.Tokens;
        }
    }

    private static ProviderClientCredentials Tokens(ProviderRegistration provider, ClientCredentialsOptions options, ProviderRegistration endpoint, Uri tokenEndpoint,
        IServiceProvider services) => new(provider, options, endpoint, tokenEndpoint, client: null, services);
}

/// <summary>A provider's connection clients, as composed: what refuses a provider-wide client beside them.</summary>
internal sealed record ConnectionClientsRegistration(string ClientName, string Provider);
