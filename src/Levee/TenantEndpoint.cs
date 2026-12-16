using System.Net;

namespace Levee;

/// <summary>
/// Where a tenant has the platform send (its webhook's URL, its own service serving the app's contract): a value on the
/// app's connection aggregate, saved by the unit of work, its origin kept in the clear and its path and query sealed under
/// the row it's saved on, since a catch-hook's URL is itself a credential and no app can tell which ones are. An adapter sends
/// to it, in the operation that loaded the connection; no handler passes a URL, so a send goes only where the connection
/// points. Every sealed credential on the same row is held to its origin: a changed endpoint leaves them unopenable.
/// </summary>
[Brief("A vendor's API over HTTP",
    Shape = "A TenantEndpoint (TenantEndpoint.Of(url), taken [property: Secret]) on the connection; AddLeveeEndpointProvider<YourClient>(); ProviderRequest.Post(endpoint, body).WithCredential(ProviderCredential.Signed([c.SecretA, c.SecretB], s => s.Secret)), Acts.ByKey; a test adds AddLeveeEndpointResolver().Resolves(host, address). Never a URL string through a port.",
    Index = "a tenant's URL: `TenantEndpoint`, sent through `AddLeveeEndpointProvider`",
    Doc = "docs/connections.md#A tenant's endpoint")]
public sealed class TenantEndpoint
{
    /// <summary>What a stored endpoint is: its origin, this, and its sealed path and query.</summary>
    internal const char Separator = '#';

    private const int Longest = 2048;

    private TenantEndpoint(string origin, string? pending, byte[]? ciphertext, string? stored, SealedSlot? slot, object? loadedBy, Type? root)
    {
        Origin = origin;
        Pending = pending;
        Ciphertext = ciphertext;
        Stored = stored;
        Slot = slot;
        LoadedBy = loadedBy;
        Root = root;
    }

    /// <summary>The scheme, host and port it's sent to (<c>https://hooks.example.com</c>): what records, logs and spans name, never its path.</summary>
    public string Origin { get; }

    /// <summary>Its path and query, not yet sealed: set by <see cref="Of"/>, until the save that seals it.</summary>
    internal string? Pending { get; }

    internal byte[]? Ciphertext { get; }

    /// <summary>Its text as the column holds it, as read: parsed only as it's opened, so what a hand's edit left there is never echoed.</summary>
    internal string? Stored { get; }

    internal SealedSlot? Slot { get; }

    internal object? LoadedBy { get; }

    internal Type? Root { get; }

    /// <summary>The holder of the row it was loaded from or saved to, which its path is sealed under; null for none.</summary>
    internal string? Holder { get; private init; }

    /// <summary>
    /// <paramref name="url"/> as a tenant's endpoint, judged by its syntax alone (no lookup): https, a host, no user info or
    /// fragment, an IP literal in no range a tenant may not reach (loopback, private, link-local, CGNAT, reserved, multicast,
    /// unspecified, unique-local, IPv6 forms of IPv4). Its host is judged again by every address it resolves to as each
    /// connection is made. Refused <see cref="LeveeErrors.ProviderEndpointRefused"/>, the URL never quoted.
    /// </summary>
    public static Result<TenantEndpoint> Of(string url)
    {
        if (Refuses(url, out var uri) is { } why)
        {
            return Error.Validation(LeveeErrors.ProviderEndpointRefused, $"That isn't an endpoint the platform sends to: {why}.");
        }
        return new TenantEndpoint(OriginOf(uri!), uri!.PathAndQuery, null, null, null, null, null);
    }

    /// <summary>Why <paramref name="url"/> can't be a tenant's endpoint, or null, with it parsed.</summary>
    internal static string? Refuses(string? url, out Uri? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(url) || url.Length > Longest)
        {
            return $"it's empty or longer than {Longest} characters";
        }
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.IsFile || uri.IsUnc)
        {
            return "it isn't an absolute URL";
        }
        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            return "it isn't https";
        }
        if (uri.UserInfo.Length > 0)
        {
            return "it carries user info, which is a credential in the URL";
        }
        if (uri.Fragment.Length > 0 || url.Contains('#', StringComparison.Ordinal))
        {
            return "it carries a fragment";
        }
        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
        {
            if (EndpointAddresses.Why(IPAddress.Parse(uri.DnsSafeHost)) is { } refused)
            {
                return $"its address is {refused}";
            }
        }
        else if (uri.HostNameType != UriHostNameType.Dns)
        {
            return "its host isn't a name or an address";
        }
        parsed = uri;
        return null;
    }

    /// <summary>The origin as it's compared and sealed under: lowercase, its host as DNS reads it, its port only when it isn't 443.</summary>
    internal static string OriginOf(Uri uri)
    {
        var host = uri.HostNameType == UriHostNameType.IPv6 ? $"[{IPAddress.Parse(uri.DnsSafeHost)}]" : uri.IdnHost.ToLowerInvariant();
        return uri.IsDefaultPort ? $"https://{host}" : $"https://{host}:{uri.Port}";
    }

    /// <summary>As the store reads it: from no row yet, until the entity it's on binds it. Malformed text reads as one that won't open.</summary>
    internal static TenantEndpoint Read(string stored)
    {
        var at = stored.IndexOf(Separator, StringComparison.Ordinal);
        // Only a canonical origin is shown as one: text before the separator that carries a path or a query isn't, and is never echoed.
        var canonical = at > 0 && Refuses(stored[..at], out var parsed) is null && parsed!.PathAndQuery == "/" && OriginOf(parsed) == stored[..at];
        var origin = canonical ? stored[..at] : Unreadable;
        byte[]? ciphertext = null;
        if (canonical)
        {
            try
            {
                ciphertext = Convert.FromBase64String(stored[(at + 1)..]);
            }
            catch (FormatException)
            {
                ciphertext = null;
            }
        }
        return new TenantEndpoint(origin, null, ciphertext, stored, null, null, null);
    }

    /// <summary>Its column's text: the origin, then its sealed path and query.</summary>
    internal string Store() => Ciphertext is { } sealedPath && Stored is null ? $"{Origin}{Separator}{Convert.ToBase64String(sealedPath)}" : Stored
        ?? throw new RepeatedBugException(SealedChecks.SealedCredentialStoredUnsealed.Format(nameof(TenantEndpoint)));

    /// <summary>Sealed for its row as it's saved.</summary>
    internal TenantEndpoint Sealed(byte[] ciphertext, SealedSlot slot, object loadedBy, Type root, string? holder = null) =>
        new(Origin, null, ciphertext, null, slot, loadedBy, root) { Holder = holder };

    /// <summary>Bound to the row and unit it was loaded by.</summary>
    internal TenantEndpoint Bind(SealedSlot slot, object? loadedBy, Type root, string? holder = null) => new(Origin, null, Ciphertext, Stored, slot, loadedBy, root) { Holder = holder };

    /// <summary>The purposes its path is sealed under: its row's slot, its origin, and its row's holder where it has one (0.17.0).</summary>
    internal string[] Purposes(SealedSlot slot, string? holder = null) =>
        [Purpose, slot.Database, slot.Schema, slot.Table, slot.Column, slot.Key.ToString("D"), Origin, .. holder is null ? [] : new[] { $"holder:{holder}" }];

    internal const string Purpose = "Levee.Endpoint.v1";

    /// <summary>The origin a stored endpoint that isn't one reads as: it matches no endpoint, so nothing held to it opens.</summary>
    internal const string Unreadable = "(unreadable)";

    public override string ToString() => Origin;
}
