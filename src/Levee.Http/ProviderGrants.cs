using Microsoft.Extensions.DependencyInjection;

namespace Levee.Http;

/// <summary>
/// The connections of <typeparamref name="TClient"/>'s provider, where it authenticates by each connection's OAuth grant
/// (<see cref="OAuthGrant.RefreshToken"/>): what the app hands Levee once a connection's owner consented, and takes back
/// when they disconnect. Consent itself (the redirect to the vendor, its <c>state</c>, a PKCE verifier) is the Host's: its
/// callback's operation hands the code in here, through the app's port. Each grant is kept under the operation's scope and
/// committed on its own, whatever the operation comes to, since the vendor spent the code either way.
/// </summary>
[Brief("A vendor that authenticates each tenant's calls by OAuth, once the tenant consented",
    Shape = "A settings record with the token endpoint, client id and [property: Secret] client secret, and AddLeveeOAuth<TSettings>(settings => new OAuthClient(settings.TokenUrl, settings.ClientId, settings.ClientSecret), oauth => oauth.Grant = OAuthGrant.RefreshToken) on what AddLeveeProvider<TClient, TSettings> returns; each request names its connection, .WithCredential(ProviderCredential.OAuth(connectionId)), and Levee sends its token, refreshes it on one node, and sends again once on a 401. The Host's consent callback dispatches an operation whose adapter calls ProviderGrants<TClient>.ConnectAsync(connection, code, redirectUri, codeVerifier, ct). No token cache, refresh or token endpoint client of the app's own.",
    Index = "`AddLeveeOAuth(...)` on the provider, `.WithCredential(ProviderCredential.OAuth(id))` on each request, `ProviderGrants<TClient>.ConnectAsync` from the consent's operation",
    Doc = "docs/providers.md#OAuth")]
public sealed class ProviderGrants<TClient>
    where TClient : class
{
    private readonly ProviderOAuth _oauth;

    internal ProviderGrants(ProviderOAuth oauth) => _oauth = oauth;

    /// <summary>
    /// Exchanges the authorization code the vendor answered a connection's consent with (RFC 6749 §4.1.3) at the provider's
    /// token endpoint, and keeps the grant it answers as <paramref name="connection"/>'s, in this operation's scope.
    /// </summary>
    /// <param name="connection">The app's id for the connection: what its requests name, <c>WithCredential(ProviderCredential.OAuth(connection))</c>.</param>
    /// <param name="redirectUri">The redirect the consent was asked with, which the vendor holds the exchange to.</param>
    /// <param name="codeVerifier">The PKCE verifier the consent was asked with (RFC 7636), or null where it wasn't.</param>
    public Task<Result<Unit>> ConnectAsync(string connection, string code, Uri redirectUri, string? codeVerifier, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentNullException.ThrowIfNull(redirectUri);
        return _oauth.ConnectAsync(Key(connection), code, redirectUri, codeVerifier).WaitAsync(ct);
    }

    /// <summary>
    /// Keeps a refresh token the app holds already (moved from a table of its own) as <paramref name="connection"/>'s grant,
    /// in this operation's scope: its first send refreshes it.
    /// </summary>
    public Task<Result<Unit>> ConnectWithRefreshTokenAsync(string connection, string refreshToken, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);
        return _oauth.ConnectAsync(Key(connection), refreshToken).WaitAsync(ct);
    }

    /// <summary>Forgets <paramref name="connection"/>'s grant: its sends answer <see cref="LeveeErrors.ProviderNotConnected"/> until it's connected again.</summary>
    public Task<Result<Unit>> DisconnectAsync(string connection, CancellationToken ct) => _oauth.DisconnectAsync(Key(connection)).WaitAsync(ct);

    private ProviderGrantKey Key(string connection)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        if (_oauth.Options.Grant != OAuthGrant.RefreshToken)
        {
            throw new InvalidOperationException(OAuthChecks.NothingToConnect.Format(_oauth.Provider, typeof(TClient).Name));
        }
        return _oauth.KeyFor(connection, AmbientOperation.Current, "its grant");
    }
}

/// <summary>What OAuth refuses: as it's registered, as a Host starts, and as a request is sent, before anything leaves.</summary>
internal static class OAuthChecks
{
    public static readonly RunTimeCheck NoConnection = new("Vendor calls",
        "{0} {1} names no connection, and {0} authenticates by each connection's OAuth grant: a refresh grant is a connection's. "
        + "Fix: name the connection the request is sent for, .WithCredential(ProviderCredential.OAuth(<yourConnectionId>)) on its request, the id its grant was connected under.");

    public static readonly RunTimeCheck ConnectionOfClient = new("Vendor calls",
        "{0} {1} names a connection's OAuth grant (ProviderCredential.OAuth), and {0} authenticates by its client's own OAuth grant (OAuthGrant.ClientCredentials), which is no connection's: "
        + "every request is sent with the provider's own token. "
        + "Fix: send it without that credential; a connection whose owner consents is AddLeveeOAuth(oauth => oauth.Grant = OAuthGrant.RefreshToken).");

    public static readonly RunTimeCheck OutsideOperation = new("Vendor calls",
        "{0} {1} is sent with a connection's OAuth grant outside any operation's handler (an access policy, an admission, a hosted loop): "
        + "a connection's grant is kept under the scope of the operations that use it, and there's none here. "
        + "Fix: send it from the handler of the operation that needs it, through its port; scheduled work is an operation a periodic job sends.");

    public static readonly RunTimeCheck NoStore = new("Vendor calls",
        "{0} authenticates by each connection's OAuth grant, and nothing keeps grants (connection {1}): no IProviderGrantStore is registered. "
        + "Fix: compose the app's database with AddLeveePostgres<TContext>(), which keeps them in Levee's schema; "
        + "a test of an adapter alone registers Levee.Testing's services.AddLeveeProviderGrantsInMemory().");

    public static readonly RunTimeCheck NothingToConnect = new("Vendor calls",
        "ProviderGrants<{1}> is asked to connect, and {0} authenticates by its client's own OAuth grant (OAuthGrant.ClientCredentials): there's no connection's grant to keep. "
        + "Fix: if each connection's owner consents, register it AddLeveeOAuth(oauth => oauth.Grant = OAuthGrant.RefreshToken); otherwise connect nothing.");

    public static readonly StartupCheck EndpointCleartext = new("Vendor calls",
        "{0}'s OAuth token endpoint is {1}, and the client's secret and every grant are sent to it: it's an absolute https address. "
        + "Fix: set the setting the OAuthClient's token endpoint is read from to the vendor's https address, https://<your-vendor>/<your-token-path>.");

    public static readonly RunTimeCheck SpentHandedTwice = new("Vendor calls",
        "{0} {1} spends what it sends (a refresh token, an authorization code), and a handler of the provider's sent one attempt of it to the vendor twice: the second is a reuse, which the vendor may answer by revoking the grant. "
        + "Fix: send each attempt once from the provider's handlers (base.SendAsync once), or add no handler to every client: ConfigureHttpClientDefaults reaches the token endpoint's too.");

    public static readonly RunTimeCheck EndpointMoved = new("Vendor calls",
        "{0}'s OAuth token endpoint is registered at {1}, and its client would send to {2}: a configuration of its named client after AddLeveeOAuth moved it, and the client's secret and every grant would go there. "
        + "Fix: set the token endpoint once, in the settings the OAuthClient is made from, and configure no base address of its client.");

    public static readonly RunTimeCheck BearerCleartext = new("Vendor calls",
        "{0} {1} would carry its OAuth token to {2}, which isn't https: a bearer token on the network in the clear is anyone's who reads it. "
        + "Fix: set the provider's base address to the vendor's https address, AddLeveeProvider<{3}>(http => http.BaseAddress = new Uri(\"https://<your-vendor>/\")).");

    public static readonly RunTimeCheck PlatformConnection = new("Vendor calls",
        "{0} {1} is sent with a connection's OAuth grant from {2}, a platform operation: its scope is every tenant's, so no connection's grant is kept under it. "
        + "Fix: send it from an operation in the connection's own scope (a job per tenant), or, for a connection that's no tenant's, an unscoped operation ([Operation(..., Unscoped = true)]).");

    public static readonly RunTimeCheck GrantWithoutOAuth = new("Vendor calls",
        "{0} {1} is sent with a connection's OAuth grant (ProviderCredential.OAuth), and {0} isn't registered with OAuth: nothing has a token for it. "
        + "Fix: register its OAuth where its typed client is, AddLeveeProvider<{0}>(...).AddLeveeOAuth(oauth => oauth.Grant = OAuthGrant.RefreshToken), "
        + "or send the connection's own credential, WithCredential(ProviderCredential.Bearer(<yourConnectionId>, <yourToken>)).");

    public static readonly RunTimeCheck CredentialOfOAuth = new("Vendor calls",
        "{0} {1} carries a credential of its own (WithCredential of a key or token, or an Authorization header by WithHeader), and {0} authenticates by OAuth: its token is Levee's to send. "
        + "Fix: send the request without it; name the connection it's for, WithCredential(ProviderCredential.OAuth(<yourConnectionId>)), where the grant is a connection's.");

    public static readonly RunTimeCheck GrantUnreadable = new("Vendor calls",
        "{0}'s grant for connection {1} can't be read with this node's Data Protection key ring ({2}), so its sends answer provider.not_connected; "
        + "the grant is kept as it was, since the ring may be what's wrong. "
        + "Fix: give this node the ring and key-encryption key every node has, the ones the grant was written with "
        + "(the repository AddDataProtection() keeps its keys in, the key-encryption key that protects them, its application name); "
        + "a grant whose key is lost is connected again, once its owner consents.");

    public static readonly StartupCheck StoreUndurable = new("Vendor calls",
        "{0} by each connection's OAuth grant, and the grant store, {1}, isn't durable: a refresh token the vendor rotated and the store then lost is a grant the vendor won't refresh again. "
        + "Fix: keep grants where every node reads them and a restart keeps them: AddLeveePostgres<TContext>()'s store, or a store of the app's whose Durable is true and that passes ProviderGrantStoreConformance.CheckAsync.");

    public static readonly StartupCheck StoreMissing = new("Vendor calls",
        "{0} by each connection's OAuth grant, and no IProviderGrantStore is registered to keep them. "
        + "Fix: compose the app's database with AddLeveePostgres<TContext>(), which keeps them in Levee's schema, or register a durable store of the app's.");
}

/// <summary>
/// Each provider's OAuth as a Host starts: its client read from the app's settings record and its token endpoint held to
/// https, so a deployment that would send a secret in the clear stops at the start, not at its first call.
/// </summary>
internal sealed class OAuthAtStart : IStartCheck
{
    public static readonly OAuthAtStart Instance = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var problems = new List<string>();
        foreach (var registered in services.GetServices<ProviderOAuthRegistration>())
        {
            try
            {
                _ = services.GetRequiredKeyedService<ProviderOAuth>(registered.ClientName);
            }
            catch (InvalidOperationException e)
            {
                problems.Add(e.Message);
            }
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }
}

/// <summary>
/// The grant store as a Host starts, wherever a provider refreshes connections' grants: one is registered, it's durable, and
/// the key ring its grants are encrypted with is every node's and protected.
/// </summary>
internal sealed class GrantStoreAtStart : IStartCheck
{
    public static readonly GrantStoreAtStart Instance = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        if (KeyRingChecks.Named(services) is not { Length: > 0 } named)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        return Task.FromResult<IReadOnlyList<string>>(services.GetService<IProviderGrantStore>() switch
        {
            null => [OAuthChecks.StoreMissing.Format(named)],
            { Durable: false } store => [OAuthChecks.StoreUndurable.Format(named, store.GetType().Name)],
            _ => [.. KeyRingChecks.Configured(services, named)],
        });
    }
}
