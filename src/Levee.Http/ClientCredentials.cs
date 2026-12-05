namespace Levee.Http;

/// <summary>
/// The app's client at a vendor's OAuth 2.0 token endpoint, for the client-credentials grant (RFC 6749 §4.4), made from the
/// app's settings record (<c>settings =&gt; new ClientCredentials(settings.TokenUrl, settings.ClientId, settings.ClientSecret)</c>),
/// its secret marked <c>[property: Secret]</c> there: where the token endpoint is (https), and who the client is. It never
/// prints its secret, or anything of the endpoint's address but its scheme, host and path.
/// </summary>
[Brief("A vendor whose API takes a bearer token the app's own client id and secret are exchanged for (OAuth 2.0 client credentials)",
    Shape = "A settings record with the token endpoint, client id and [property: Secret] client secret, and AddLeveeClientCredentials<TSettings>(settings => new ClientCredentials(settings.TokenUrl, settings.ClientId, settings.ClientSecret)) on what AddLeveeProvider<TClient, TSettings> returns: Levee exchanges the token, keeps it until a skew before it expires, has it once however many sends wait, sends it on every attempt, and sends again once on a 401, the second recorded as a retry of the first; a client the vendor refuses is provider.credential_refused. No token endpoint client, cache or authentication handler of the app's own.",
    Index = "`AddLeveeClientCredentials<TSettings>(settings => new ClientCredentials(...))` on the provider",
    Doc = "docs/providers.md#OAuth 2.0 client credentials")]
public sealed class ClientCredentials
{
    public ClientCredentials(Uri tokenEndpoint, string clientId, string clientSecret)
    {
        ArgumentNullException.ThrowIfNull(tokenEndpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientSecret);
        TokenEndpoint = tokenEndpoint;
        ClientId = clientId;
        Secret = clientSecret;
    }

    /// <summary>The vendor's token endpoint, absolute and https: <c>https://auth.acme.example/oauth/token</c>.</summary>
    public Uri TokenEndpoint { get; }

    /// <summary>The app's client id at the vendor.</summary>
    public string ClientId { get; }

    internal string Secret { get; }

    public override string ToString() => $"client {ClientId} at {Shown(TokenEndpoint)}";

    /// <summary>An address as a diagnostic may show it: its scheme, host and path, never a user's part or a query, which may hold a credential.</summary>
    internal static string Shown(Uri address) =>
        address.IsAbsoluteUri ? address.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped) : "a relative address";
}

/// <summary>
/// How a provider's OAuth 2.0 client-credentials tokens are asked for, as the app's code decides it: the scope, how the
/// client authenticates at the token endpoint, and how long before a token expires it's had again.
/// </summary>
public sealed class ClientCredentialsOptions
{
    /// <summary>The scope the token is asked for, space-separated, where the vendor takes one; none when unset.</summary>
    public string? Scope { get; set; }

    /// <summary>How the client authenticates at the token endpoint: HTTP Basic, which RFC 6749 has every server take, unless the vendor says otherwise.</summary>
    public TokenEndpointAuthentication Authentication { get; set; } = TokenEndpointAuthentication.Basic;

    /// <summary>
    /// How long before a token expires it's had again, so none is sent as it runs out: a minute, or half the token's lifetime
    /// when that's shorter.
    /// </summary>
    public TimeSpan ExpirySkew { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Where each connection is a client of its own (<c>AddLeveeConnectionClientCredentials</c>), how many connections' tokens
    /// this process keeps: past it, the least recently sent is let go, and had again when it's next sent.
    /// </summary>
    public int Connections { get; set; } = 1000;

    internal ClientCredentialsOptions Checked(string provider)
    {
        if (Connections < 1)
        {
            throw new InvalidOperationException($"{provider}'s tokens are kept for {Connections} connections, and it's at least one. Fix: leave Connections unset (1000), or set it to how many connections send at once.");
        }
        if (!Enum.IsDefined(Authentication))
        {
            throw new InvalidOperationException($"{provider}'s token endpoint authentication is {(int)Authentication}, which TokenEndpointAuthentication doesn't name. "
                + "Fix: set Authentication to TokenEndpointAuthentication.Basic or .Body.");
        }
        if (ExpirySkew < TimeSpan.Zero || ExpirySkew > TimeSpan.FromHours(1))
        {
            throw new InvalidOperationException($"{provider}'s expiry skew is {ExpirySkew}, and it's none to an hour. Fix: leave ExpirySkew unset (a minute), or set it within an hour.");
        }
        return this;
    }
}

/// <summary>How a client authenticates at a token endpoint (RFC 6749 §2.3.1).</summary>
public enum TokenEndpointAuthentication
{
    /// <summary>HTTP Basic, the client id and secret as its user and password (<c>client_secret_basic</c>).</summary>
    Basic,

    /// <summary>The client id and secret as fields of the form (<c>client_secret_post</c>).</summary>
    Body,
}
