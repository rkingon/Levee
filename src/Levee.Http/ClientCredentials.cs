namespace Levee.Http;

/// <summary>
/// The app's client at a vendor's OAuth 2.0 token endpoint, for the client-credentials grant (RFC 6749 §4.4), made from the
/// app's settings record (<c>settings =&gt; new ClientCredentials(settings.TokenUrl, settings.ClientId, settings.ClientSecret)</c>),
/// its secret marked <c>[property: Secret]</c> there: where the token endpoint is (https), and who the client is. It never
/// prints its secret, or anything of the endpoint's address but its scheme, host and path.
/// </summary>
[Brief("A vendor's token for the app's client id and secret (OAuth 2.0 client credentials)",
    Shape = "A settings record (token URL, client id, [property: Secret] client secret); AddLeveeClientCredentials<TSettings>(s => new ClientCredentials(s.TokenUrl, s.ClientId, s.ClientSecret)) on AddLeveeProvider<TClient, TSettings>'s result. No token client, cache or authentication handler of the app's.",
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

    /// <summary>The vendor's token endpoint, absolute and https, its path and query written into the token request as given: <c>https://auth.acme.example/oauth/token</c>.</summary>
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

/// <summary>
/// A token endpoint's path and query as the app wrote them: never resolved, unescaped or collapsed, since a vendor may match
/// the path byte for byte and an exchange spends what it carries.
/// </summary>
internal static class TokenEndpointPath
{
    private static readonly UriCreationOptions AsWritten = new() { DangerousDisablePathAndQueryCanonicalization = true };

    /// <summary>
    /// The path and query of <paramref name="endpoint"/>, absolute, as written ("/" for none); null where it can't be sent so: a
    /// fragment, which a token endpoint never has (RFC 6749 §3.2), or a character a request's target carries only escaped.
    /// </summary>
    public static string? Written(Uri endpoint)
    {
        var written = new Uri(endpoint.OriginalString, AsWritten).PathAndQuery;
        written = written.StartsWith('/') ? written : $"/{written}";
        return Sendable(written) ? written : null;
    }

    /// <summary>The address a request to <paramref name="written"/> is sent to, at <paramref name="origin"/>, its path and query untouched.</summary>
    public static Uri At(Uri origin, string written) => new(origin.GetLeftPart(UriPartial.Authority) + written, AsWritten);

    /// <summary>Only RFC 3986's characters of a path and a query, each percent sign beginning an escape.</summary>
    private static bool Sendable(string written)
    {
        for (var i = 0; i < written.Length; i++)
        {
            var c = written[i];
            if (c == '%')
            {
                if (i + 2 >= written.Length || !char.IsAsciiHexDigit(written[i + 1]) || !char.IsAsciiHexDigit(written[i + 2]))
                {
                    return false;
                }
                i += 2;
            }
            else if (!char.IsAsciiLetterOrDigit(c) && !"-._~!$&'()*+,;=:@/?".Contains(c, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }
}
