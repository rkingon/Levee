namespace Levee.Http;

/// <summary>
/// How a provider's calls are authenticated by OAuth 2.0 (RFC 6749), as the app's code decides it: the grant its tokens are
/// had by, the scope, how the client authenticates and the skew. Where the token endpoint is and who the client is are the
/// deployment's, an <see cref="OAuthClient"/> made from the app's settings record. Levee exchanges, keeps and refreshes each
/// token; the app's code names only the connection a request is sent with.
/// </summary>
public sealed class ProviderOAuthOptions
{
    /// <summary>The grant the provider's tokens are had by: the client's own, or each connection's refresh token.</summary>
    public OAuthGrant Grant { get; set; }

    /// <summary>The scope a client's own token is asked for, space-separated, where the vendor takes one; none when unset.</summary>
    public string? Scope { get; set; }

    /// <summary>How the client authenticates at the token endpoint: HTTP Basic, which RFC 6749 has every server take, unless the vendor says otherwise.</summary>
    public OAuthClientAuthentication ClientAuthentication { get; set; } = OAuthClientAuthentication.Basic;

    /// <summary>
    /// How long before a token expires it's had again, so none is sent as it runs out: a minute, or half the token's lifetime
    /// when that's shorter.
    /// </summary>
    public TimeSpan ExpirySkew { get; set; } = TimeSpan.FromMinutes(1);

    internal ProviderOAuthOptions Checked(string provider)
    {
        if (!Enum.IsDefined(Grant) || !Enum.IsDefined(ClientAuthentication))
        {
            throw new InvalidOperationException($"{provider}'s OAuth grant is {Grant} and its client authentication {ClientAuthentication}, which OAuthGrant and OAuthClientAuthentication don't both name. "
                + "Fix: set Grant to an OAuthGrant and ClientAuthentication to an OAuthClientAuthentication by name.");
        }
        if (ExpirySkew < TimeSpan.Zero || ExpirySkew > TimeSpan.FromHours(1))
        {
            throw new InvalidOperationException($"{provider}'s OAuth expiry skew is {ExpirySkew}, and it's none to an hour. Fix: leave ExpirySkew unset (a minute), or set it within an hour.");
        }
        return this;
    }

    /// <summary>
    /// Whether a credential sent to <paramref name="address"/> is encrypted on its way (RFC 6749 §10.3, §10.4): https, even to
    /// the machine itself, since what decides an address is configuration that ships to every environment.
    /// </summary>
    internal static bool Encrypted(Uri address) => address.Scheme == Uri.UriSchemeHttps;
}

/// <summary>
/// The app's client at a vendor's token endpoint, made from the app's settings record
/// (<c>settings =&gt; new OAuthClient(settings.TokenUrl, settings.ClientId, settings.ClientSecret)</c>), its secret marked
/// <c>[property: Secret]</c> there: where the token endpoint is (https), and who the client is. It never prints its secret.
/// </summary>
public sealed class OAuthClient
{
    public OAuthClient(Uri tokenEndpoint, string id, string secret)
    {
        ArgumentNullException.ThrowIfNull(tokenEndpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        TokenEndpoint = tokenEndpoint;
        Id = id;
        Secret = secret;
    }

    /// <summary>The vendor's token endpoint, absolute and https: <c>https://auth.acme.example/oauth/token</c>.</summary>
    public Uri TokenEndpoint { get; }

    /// <summary>The app's client id at the vendor.</summary>
    public string Id { get; }

    internal string Secret { get; }

    public override string ToString() => $"OAuth client {Id} at {TokenEndpoint}";
}

/// <summary>The grant a provider's OAuth tokens are had by.</summary>
public enum OAuthGrant
{
    /// <summary>The client's own credentials (RFC 6749 §4.4): the provider's own token, had again whenever it's needed, by any node.</summary>
    ClientCredentials,

    /// <summary>
    /// Each connection's refresh token (§6), handed in once its owner consented (<see cref="ProviderGrants{TClient}"/>) and
    /// kept where every node reads it, so one node refreshes it and the rest send what it got.
    /// </summary>
    RefreshToken,
}

/// <summary>How a client authenticates at a token endpoint (RFC 6749 §2.3.1).</summary>
public enum OAuthClientAuthentication
{
    /// <summary>HTTP Basic, the client id and secret as its user and password (<c>client_secret_basic</c>).</summary>
    Basic,

    /// <summary>The client id and secret as fields of the form (<c>client_secret_post</c>).</summary>
    Body,
}
