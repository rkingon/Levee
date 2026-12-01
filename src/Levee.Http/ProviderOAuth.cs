using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Http;

/// <summary>
/// A provider's OAuth tokens, as every send of it has them: keyed by Levee (the provider, the request's connection and the
/// operation's scope) and had by one exchange per key at a time. The client's own token is kept in this process until a
/// skew before it expires. A connection's is the grant store's, read on every send, so a disconnect or a reconnect on any
/// node holds on the next send everywhere; one node refreshes it under the grant's lease. An exchange runs to its end
/// whatever its caller does, so a refresh token the vendor rotated is never lost to a caller that stopped waiting.
/// </summary>
internal sealed partial class ProviderOAuth
{
    private readonly ProviderRegistration _endpoint;
    private readonly Uri _origin;
    private readonly OAuthClient _client;
    private readonly IHttpClientFactory _http;
    private readonly IServiceProvider _services;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<ProviderGrantKey, Token> _tokens = new();
    private readonly ConcurrentDictionary<Exchanging, Task<Result<Token>>> _exchanges = new();

    public ProviderOAuth(ProviderRegistration provider, ProviderOAuthOptions options, ProviderRegistration endpoint, OAuthClient client, IServiceProvider services)
    {
        if (client.TokenEndpoint is not { IsAbsoluteUri: true } address || !ProviderOAuthOptions.Encrypted(address))
        {
            throw new InvalidOperationException(OAuthChecks.EndpointCleartext.Format(provider.Name, client.TokenEndpoint.OriginalString));
        }
        _client = client;
        _origin = OriginOf(client.TokenEndpoint);
        Provider = provider.Name;
        ClientName = provider.ClientName;
        Options = options;
        _endpoint = endpoint;
        _services = services;
        _http = services.GetRequiredService<IHttpClientFactory>();
        _log = services.GetRequiredService<ILoggerFactory>().CreateLogger("Levee.Http");
        _time = services.GetRequiredService<TimeProvider>();
    }

    /// <summary>The origin a token endpoint's client is addressed at, and held to: its scheme, host and port.</summary>
    public static Uri OriginOf(Uri endpoint) => new(endpoint.GetLeftPart(UriPartial.Authority) + "/");

    /// <summary>The provider whose calls it authenticates, by its name.</summary>
    public string Provider { get; }

    /// <summary>The registration whose calls it authenticates: its typed client's own, never another's of the same name.</summary>
    public string ClientName { get; }

    public ProviderOAuthOptions Options { get; }

    /// <summary>
    /// How long a refresh may hold its grant's lease: the token endpoint's whole call and a margin, so a lease never runs out
    /// under an exchange the vendor may already have answered with a rotated refresh token.
    /// </summary>
    private TimeSpan Hold => _endpoint.Options.TotalTimeout + TimeSpan.FromSeconds(30);

    /// <summary>
    /// The grant a send of <paramref name="action"/> with <paramref name="connection"/> is authenticated by, from the
    /// operation it's sent in: a connection's grant is its scope's, so it's had only where an operation names the scope.
    /// </summary>
    public ProviderGrantKey KeyFor(string? connection, ICallContext? running, string action) => (Options.Grant, connection) switch
    {
        (OAuthGrant.ClientCredentials, null) => new(Provider, null, ""),
        (OAuthGrant.ClientCredentials, { }) => throw new InvalidOperationException(OAuthChecks.ConnectionOfClient.Format(Provider, action)),
        (_, null) => throw new InvalidOperationException(OAuthChecks.NoConnection.Format(Provider, action)),
        (_, { }) when running is null => throw new InvalidOperationException(OAuthChecks.OutsideOperation.Format(Provider, action)),
        // A platform operation's scope is every scope, so no connection's grant is kept under it.
        (_, { }) when running!.Scope.Platform => throw new InvalidOperationException(OAuthChecks.PlatformConnection.Format(Provider, action, running.Descriptor.Name)),
        (_, { } named) => new(Provider, named, running!.Scope.Key ?? ""),
    };

    /// <summary>
    /// The token to send under <paramref name="key"/>: the client's own while this process holds it fresh, a connection's as
    /// its store holds it, read by this send after it started, or one had again. Not <paramref name="refused"/>, the token
    /// the vendor answered 401 to, unless that's all there is.
    /// </summary>
    public async Task<Result<string>> TokenAsync(ProviderGrantKey key, string? refused, CancellationToken ct)
    {
        if (Options.Grant == OAuthGrant.ClientCredentials)
        {
            if (_tokens.TryGetValue(key, out var held))
            {
                if (Fresh(held, refused))
                {
                    return held.Value;
                }
                _tokens.TryRemove(new(key, held));
            }
            return await HadAsync(new(key, ""), refused, ClientsOwnAsync, ct);
        }
        byte[]? observed;
        try
        {
            observed = await Store(key).ReadAsync(key, ct);
        }
        catch (Exception e) when (Unreached(e))
        {
            return StoreUnreached(key);
        }
        return Read(key, observed, says: true) switch
        {
            null => NotConnected(key),
            { Spent: true } => Spent(key),
            { Access: { } token } when Fresh(token, refused) => token.Value,
            // Joined only by sends that read this same grant: one read before a disconnect or a reconnect is never another's answer.
            _ => await HadAsync(new(key, Observed(observed)), refused, () => RefreshedAsync(key, refused), ct),
        };
    }

    private async Task<Result<string>> HadAsync(Exchanging key, string? refused, Func<Task<Result<Token>>> exchange, CancellationToken ct)
    {
        for (var exchanges = 0; ; exchanges++)
        {
            var had = await Exchange(key, exchange).WaitAsync(ct);
            // Joined an exchange started before the 401: it may have answered the token refused. Once more, then that answer.
            if (!had.IsSuccess || had.Value.Value != refused || exchanges > 0)
            {
                return had.Map(t => t.Value);
            }
        }
    }

    /// <summary>The grant a send read, by its bytes' digest: what an exchange it may join must have started from.</summary>
    private static string Observed(byte[]? grant) => grant is null ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(grant));

    /// <summary>An exchange, by the grant it's had for and the grant the sends joining it read.</summary>
    private readonly record struct Exchanging(ProviderGrantKey Key, string Observed);

    /// <summary>The one exchange under way for <paramref name="key"/>, joined, or started on no caller's time.</summary>
    private Task<Result<Token>> Exchange(Exchanging key, Func<Task<Result<Token>>> exchange)
    {
        var started = new TaskCompletionSource<Result<Token>>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_exchanges.TryAdd(key, started.Task))
        {
            return _exchanges.TryGetValue(key, out var running) ? running : Exchange(key, exchange);
        }
        _ = AmbientOperation.Detached(async () =>
        {
            Result<Token> had;
            try
            {
                had = await exchange();
                if (had.IsSuccess && Options.Grant == OAuthGrant.ClientCredentials)
                {
                    _tokens[key.Key] = had.Value;
                }
            }
            catch (Exception e) when (Unreached(e))
            {
                had = StoreUnreached(key.Key);
            }
            catch (Exception e)
            {
                _exchanges.TryRemove(new(key, started.Task));
                started.SetException(e);
                return;
            }
            _exchanges.TryRemove(new(key, started.Task));
            started.SetResult(had);
        });
        return started.Task;
    }

    /// <summary>A store that couldn't be reached, as stores say it: a database's transient failure, a transport's, a timeout. Anything else is a bug.</summary>
    private static bool Unreached(Exception e) => e is IOException or TimeoutException or System.Data.Common.DbException { IsTransient: true }
        || e.InnerException is IOException or TimeoutException;

    private static Error StoreUnreached(ProviderGrantKey key) =>
        Error.Unavailable(LeveeErrors.StoreUnavailable, $"{key}'s grant couldn't be read or kept: its store wasn't reached. Try again.");

    private bool Fresh(Token token, string? refused) => token.Value != refused && token.RefreshAt > _time.GetUtcNow();

    private async Task<Result<Token>> ClientsOwnAsync()
    {
        var (answered, _, failed) = await EndpointAsync(Form("client_credentials") with { Scope = Options.Scope }, connection: null, spends: false);
        if (failed is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failed);
        }
        return answered.Map(a => Issued(a).Token);
    }

    /// <summary>
    /// A connection's token: the store's while it's fresh, or refreshed under its lease, by one node. A refresh that may have
    /// reached the vendor and whose answer never came spent the refresh token or didn't, which nothing can tell: the grant is
    /// kept marked spent, so nothing sends it again (RFC 9700 §4.14.2), and its sends answer not connected until its owner
    /// consents again.
    /// </summary>
    private async Task<Result<Token>> RefreshedAsync(ProviderGrantKey key, string? refused)
    {
        var store = Store(key);
        Exception? thrown = null;
        var refreshed = await ProviderGrantLeases.FreshAsync<Token>(store, key, Hold,
            kept => Read(key, kept, says: false) is { Spent: false, Access: { } token } && Fresh(token, refused) ? token : null,
            async kept =>
            {
                // A grant this ring can't read isn't forgotten: the ring may be what's wrong, and the grant fine once it's right.
                switch (Read(key, kept, says: true))
                {
                    case null:
                        return (NotConnected(key), null, false);
                    case { Spent: true }:
                        return (Spent(key), null, false);
                    case { } grant:
                        // Protected once before the exchange, so a ring that can't protect fails here, not after the vendor rotated the token.
                        _ = Written(key, grant);
                        var (answered, reached, failed) = await EndpointAsync(Form("refresh_token") with { RefreshToken = grant.RefreshToken }, key.Connection, spends: true);
                        thrown = failed;
                        if (reached && (failed is not null || answered.Error?.Code == LeveeErrors.ProviderUnavailable))
                        {
                            LogSpent(_log, Provider, key.Connection ?? "");
                            return (Spent(key), Written(key, new Grant(grant.RefreshToken, null, spent: true)), true);
                        }
                        if (!answered.IsSuccess)
                        {
                            // A grant the vendor refused is forgotten, so the next send answers at once rather than asking again.
                            return (answered.Error, null, answered.Error.Code == LeveeErrors.ProviderNotConnected);
                        }
                        var (token, rotated) = Issued(answered.Value);
                        return (token, Written(key, new Grant(rotated ?? grant.RefreshToken, token)), true);
                }
            }, CancellationToken.None);
        if (thrown is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(thrown);
        }
        return refreshed;
    }

    /// <summary>A connection's grant, had by the authorization code its owner's consent was answered with, kept under its lease.</summary>
    public async Task<Result<Unit>> ConnectAsync(ProviderGrantKey key, string code, Uri redirectUri, string? codeVerifier)
    {
        var store = Store(key);
        // As a refresh is: a code is spent once, so a ring that can't protect fails before it's sent.
        _ = Written(key, new Grant(code, null));
        var (answered, reached, failed) = await EndpointAsync(
            Form("authorization_code") with { Code = code, RedirectUri = redirectUri.AbsoluteUri, CodeVerifier = codeVerifier }, key.Connection, spends: true);
        if (failed is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failed);
        }
        if (!answered.IsSuccess)
        {
            // A code that may have reached the vendor is spent, whatever came of it: sent again, it's a reuse.
            return reached && answered.Error.Code == LeveeErrors.ProviderUnavailable
                ? Error.Conflict(LeveeErrors.ProviderNotConnected,
                    $"{Provider}'s token endpoint may have received connection {key.Connection}'s authorization code and its answer never came: the code is spent, so the connection is connected again once its owner consents.")
                : answered.Error;
        }
        var (token, refresh) = Issued(answered.Value);
        if (refresh is null)
        {
            return Error.Conflict(LeveeErrors.ProviderUnexpectedResponse,
                $"{Provider}'s token endpoint answered the authorization code with no refresh token, so the connection can't be kept: ask for the scope the vendor grants one with (offline access, say).");
        }
        var kept = await KeepAsync(store, key, new Grant(refresh, token));
        if (!kept.IsSuccess)
        {
            LogUnkept(_log, Provider, key.Connection ?? "", kept.Error.Code);
        }
        return kept;
    }

    /// <summary>A refresh token the app holds already (from its own table, from before), kept as the connection's grant.</summary>
    public Task<Result<Unit>> ConnectAsync(ProviderGrantKey key, string refreshToken) => KeepAsync(Store(key), key, new Grant(refreshToken, null));

    public Task<Result<Unit>> DisconnectAsync(ProviderGrantKey key) => KeepAsync(Store(key), key, null);

    private async Task<Result<Unit>> KeepAsync(IProviderGrantStore store, ProviderGrantKey key, Grant? grant)
    {
        try
        {
            return await LeasedAsync(store, key, grant);
        }
        catch (Exception e) when (Unreached(e))
        {
            return Error.Unavailable(LeveeErrors.StoreUnavailable, $"{key}'s grant wasn't kept: its store wasn't reached. Try again.");
        }
    }

    private async Task<Result<Unit>> LeasedAsync(IProviderGrantStore store, ProviderGrantKey key, Grant? grant)
    {
        await using var lease = await store.LeaseAsync(key, Hold, CancellationToken.None);
        return await lease.WriteAsync(grant is null ? null : Written(key, grant), CancellationToken.None)
            ? Unit.Value
            : Error.Unavailable(LeveeErrors.StoreUnavailable, $"{key}'s grant wasn't kept: its lease ran out before it was written. Try again.");
    }

    private IProviderGrantStore Store(ProviderGrantKey key) =>
        _services.GetService<IProviderGrantStore>() ?? throw new InvalidOperationException(OAuthChecks.NoStore.Format(Provider, key.Connection));

    private ProviderGrantProtection Protection => _services.GetRequiredService<ProviderGrantProtection>();

    private byte[] Written(ProviderGrantKey key, Grant grant) => Protection.Protect(key, grant.Written());

    /// <summary>
    /// The grant kept under <paramref name="key"/>, or null when there's none or this node's ring can't read it, which
    /// <paramref name="says"/> logs: where the grant is answered, not at each read on the way.
    /// </summary>
    private Grant? Read(ProviderGrantKey key, byte[]? kept, bool says)
    {
        if (kept is null)
        {
            return null;
        }
        try
        {
            return Grant.Read(Protection.Unprotect(key, kept));
        }
        catch (System.Security.Cryptography.CryptographicException e)
        {
            if (says)
            {
                LogUnreadable(_log, OAuthChecks.GrantUnreadable.Format(Provider, key.Connection, e.Message), e);
            }
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "{Refusal}")]
    private static partial void LogUnreadable(ILogger logger, string refusal, Exception exception);

    private Error Spent(ProviderGrantKey key) =>
        Error.Conflict(LeveeErrors.ProviderNotConnected,
            $"{Provider} connection {key.Connection}'s last refresh may have reached the vendor and its answer never came, so its refresh token may be spent: it's connected again once its owner consents.");

    private Error NotConnected(ProviderGrantKey key) =>
        Error.Conflict(LeveeErrors.ProviderNotConnected, $"{Provider} has no grant for connection {key.Connection}: it's connected once its owner consents.");

    private OAuthTokenForm Form(string grant) => Options.ClientAuthentication == OAuthClientAuthentication.Body
        ? new(grant, _client.Id, _client.Secret)
        : new(grant, null, null);

    /// <param name="spends">The exchange spends what it sends (a rotating refresh token, an authorization code), so it's never
    /// sent again once it may have reached the vendor.</param>
    /// <returns>Its answer; whether any of it may have reached the vendor; and what it threw after it may have, which the caller
    /// throws once it has kept what that means for the grant.</returns>
    private async Task<(Result<OAuthTokenAnswer> Answer, bool Reached, Exception? Failed)> EndpointAsync(OAuthTokenForm form, string? connection, bool spends)
    {
        var http = _http.CreateClient(_endpoint.ClientName);
        http.Timeout = Timeout.InfiniteTimeSpan;
        // The address the client secret and the grant go to is the one registered, checked as https there: a configuration
        // of the named client after AddLeveeOAuth's can't move it.
        if (http.BaseAddress is not { } address || !ProviderSnapshot.OnOrigin(address, _origin) || !ProviderOAuthOptions.Encrypted(address))
        {
            throw new InvalidOperationException(OAuthChecks.EndpointMoved.Format(Provider, _origin.GetLeftPart(UriPartial.Authority), http.BaseAddress?.GetLeftPart(UriPartial.Authority) ?? "none"));
        }
        var client = new ProviderClient<OAuthTokenEndpoint>(http, _endpoint, _log, _time);
        // An endpoint at its origin's root is the base address itself.
        var path = _client.TokenEndpoint.PathAndQuery.TrimStart('/') is { Length: > 0 } under ? under : ".";
        var request = ProviderRequest.PostForm(path, form);
        if (Options.ClientAuthentication == OAuthClientAuthentication.Basic)
        {
            var (id, secret) = (_client.Id, _client.Secret);
            // RFC 6749 §2.3.1: each form-encoded before they're joined, so a colon in either is the client's own.
            var basic = $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{FormEncoded(id)}:{FormEncoded(secret)}"))}";
            // A connection's refresh names it on the exchange's span, as its sends do.
            request = connection is null ? request.WithHeader("Authorization", basic) : request.WithCredential(ProviderCredential.Header(connection, "Authorization", basic));
        }
        var endpoint = new OAuthTokenEndpoint(client);
        try
        {
            var answer = spends ? await endpoint.SpendAsync(request, CancellationToken.None) : await endpoint.TokenAsync(request, CancellationToken.None);
            return (answer, client.Reached, null);
        }
        catch (Exception e) when (client.Reached)
        {
            return (Error.Unavailable(LeveeErrors.ProviderUnavailable, $"{Provider}'s token endpoint failed after the exchange may have reached it."), true, e);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "{Provider} connection {Connection}'s refresh may have reached the vendor and its answer never came: its refresh token may be spent, so it's never sent again, and the connection answers not connected until its owner consents again")]
    private static partial void LogSpent(ILogger logger, string provider, string connection);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "{Provider} connection {Connection}'s authorization code was exchanged and its grant wasn't kept ({Code}): the code is spent, so the connection is connected again")]
    private static partial void LogUnkept(ILogger logger, string provider, string connection, string code);

    private static string FormEncoded(string text) => Uri.EscapeDataString(text).Replace("%20", "+", StringComparison.Ordinal);

    /// <summary>
    /// The token as issued, to be had again a skew before it expires, or halfway through a lifetime shorter than two skews;
    /// one the vendor gives no lifetime is sent until it's refused. And the refresh token, where the vendor rotated it.
    /// </summary>
    private (Token Token, string? Refresh) Issued(OAuthTokenAnswer answer)
    {
        var now = _time.GetUtcNow();
        var refreshAt = answer.ExpiresIn is { } seconds
            ? now + TimeSpan.FromSeconds(Math.Max(seconds - Options.ExpirySkew.TotalSeconds, seconds / 2.0))
            : DateTimeOffset.MaxValue;
        return (new Token(answer.AccessToken, refreshAt), string.IsNullOrEmpty(answer.RefreshToken) ? null : answer.RefreshToken);
    }

    /// <summary>A token as this process holds it. Never printed: a record's own <c>ToString</c> would write it whole.</summary>
    internal sealed class Token(string value, DateTimeOffset refreshAt)
    {
        public string Value { get; } = value;

        public DateTimeOffset RefreshAt { get; } = refreshAt;

        public override string ToString() => $"a token to refresh at {RefreshAt:O}";
    }

    /// <summary>
    /// A connection's grant as it's written before it's protected: its refresh token, the access token last had by it, and
    /// whether it's spent, all inside what's encrypted. One written before <c>Spent</c> was reads as not spent.
    /// </summary>
    private sealed class Grant(string refreshToken, Token? access, bool spent = false)
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

        public string RefreshToken { get; } = refreshToken;

        public Token? Access { get; } = access;

        /// <summary>Its last refresh may have reached the vendor and never answered: its refresh token is never sent again.</summary>
        public bool Spent { get; } = spent;

        public byte[] Written() => JsonSerializer.SerializeToUtf8Bytes(new Kept(RefreshToken, Access?.Value, Access?.RefreshAt, Spent), Json);

        public static Grant? Read(byte[]? kept)
        {
            if (kept is null)
            {
                return null;
            }
            var read = JsonSerializer.Deserialize<Kept>(kept, Json)
                ?? throw new InvalidOperationException("A provider's grant was kept as null: the store holds what Levee wrote.");
            return new(read.RefreshToken, read.AccessToken is { } access && read.RefreshAt is { } at ? new Token(access, at) : null, read.Spent);
        }

        public override string ToString() => "a provider's grant";

        private sealed record Kept(string RefreshToken, string? AccessToken, DateTimeOffset? RefreshAt, bool Spent = false)
        {
            public override string ToString() => "a provider's grant";
        }
    }
}

/// <summary>
/// A token endpoint, as Levee's own typed client of it (RFC 6749 §5): its form sent, its token read, its refusals mapped.
/// Each provider's is registered under a name of its own, <c>{provider}_oauth</c>, which its calls are logged and traced under.
/// </summary>
[Provider("oauth", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class OAuthTokenEndpoint(ProviderClient<OAuthTokenEndpoint> endpoint)
{
    // The client's own: sent again, it issues another token and changes nothing else.
    [ProviderAction("token", Acts.Reads)]
    public Task<Result<OAuthTokenAnswer>> TokenAsync(ProviderRequest request, CancellationToken ct) => endpoint.SendAsync(request, Read, ct);

    // A refresh token the vendor may rotate, or an authorization code: sent again once it may have reached the vendor, it's
    // a reuse the vendor may answer by revoking the grant, so Levee's retries stop at the wire, as a billed send's do.
    [ProviderAction("token.spend", Acts.Reads)]
    [SpentOnce]
    public Task<Result<OAuthTokenAnswer>> SpendAsync(ProviderRequest request, CancellationToken ct) => endpoint.SendAsync(request, Read, ct);

    private static Result<OAuthTokenAnswer> Read(ProviderReply reply) => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<OAuthTokenAnswer>().Bind(answer => string.Equals(answer.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase)
                ? Result<OAuthTokenAnswer>.Success(answer)
                : reply.Unexpected("its token isn't a bearer token")),
            HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized => reply.Read<OAuthRefusal>().Bind<OAuthTokenAnswer>(refusal => refusal.Error switch
            {
                // The grant is dead (consent withdrawn, a refresh token revoked or used up, a code spent): connected again, never retried.
                "invalid_grant" => Error.Conflict(LeveeErrors.ProviderNotConnected, "The vendor refused the connection's grant: it's connected again once its owner consents."),
                "invalid_client" or "unauthorized_client" => reply.Unexpected("it refused the app's client id or secret"),
                "invalid_scope" or "invalid_request" or "unsupported_grant_type" => reply.Unexpected($"it refused the exchange, {refusal.Error}"),
                _ => reply.Unexpected("a refusal RFC 6749 doesn't name"),
            }),
            _ => reply.Unexpected(),
        };

    /// <summary>
    /// The endpoint's wire, RFC 6749's whatever the provider's own is: snake_case members, and a lifetime taken as a number
    /// written as a string too, as some vendors send it.
    /// </summary>
    public static JsonSerializerOptions Wire()
    {
        var wire = new JsonSerializerOptions(ProviderRegistration.WireOf(JsonKnownNamingPolicy.SnakeCaseLower)) { NumberHandling = JsonNumberHandling.AllowReadingFromString };
        wire.MakeReadOnly();
        return wire;
    }
}

/// <summary>A token endpoint's form: null members are left out, so each grant sends only its own.</summary>
internal sealed record OAuthTokenForm(string GrantType, string? ClientId, string? ClientSecret)
{
    public string? Scope { get; init; }

    public string? RefreshToken { get; init; }

    public string? Code { get; init; }

    public string? RedirectUri { get; init; }

    public string? CodeVerifier { get; init; }

    public override string ToString() => $"a {GrantType} exchange";
}

/// <summary>A token endpoint's answer (RFC 6749 §5.1).</summary>
internal sealed record OAuthTokenAnswer(string AccessToken, string TokenType, long? ExpiresIn = null, string? RefreshToken = null)
{
    public override string ToString() => "a token endpoint's answer";
}

/// <summary>A token endpoint's refusal (RFC 6749 §5.2), by its code alone: its description is the vendor's text.</summary>
internal sealed record OAuthRefusal(string Error);
