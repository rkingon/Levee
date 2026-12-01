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
/// operation's scope), kept in this process until a skew before they expire, had by one exchange per key at a time, and,
/// for a refresh grant, kept in the grant store, where one node refreshes and the rest read what it got. An exchange runs to
/// its end whatever its caller does, so a refresh token the vendor rotated is never lost to a caller that stopped waiting.
/// </summary>
internal sealed partial class ProviderOAuth
{
    private readonly ProviderRegistration _endpoint;
    private readonly IHttpClientFactory _http;
    private readonly IServiceProvider _services;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<ProviderGrantKey, Token> _tokens = new();
    private readonly ConcurrentDictionary<ProviderGrantKey, Task<Result<Token>>> _exchanges = new();

    public ProviderOAuth(string provider, ProviderOAuthOptions options, ProviderRegistration endpoint, IServiceProvider services)
    {
        Provider = provider;
        Options = options;
        _endpoint = endpoint;
        _services = services;
        _http = services.GetRequiredService<IHttpClientFactory>();
        _log = services.GetRequiredService<ILoggerFactory>().CreateLogger("Levee.Http");
        _time = services.GetRequiredService<TimeProvider>();
    }

    /// <summary>The provider whose calls it authenticates, by its name.</summary>
    public string Provider { get; }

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
        (_, { } named) => new(Provider, named, running!.Scope.Key ?? ""),
    };

    /// <summary>
    /// The token to send under <paramref name="key"/>: the one this process holds while it's fresh, or one had again. Not
    /// <paramref name="refused"/>, the token the vendor answered 401 to, unless that's all there is.
    /// </summary>
    public async Task<Result<string>> TokenAsync(ProviderGrantKey key, string? refused, CancellationToken ct)
    {
        if (_tokens.TryGetValue(key, out var held) && Fresh(held, refused))
        {
            return held.Value;
        }
        if (refused is not null)
        {
            _tokens.TryRemove(new(key, held!));
        }
        for (var exchanges = 0; ; exchanges++)
        {
            var had = await Exchange(key, refused).WaitAsync(ct);
            // Joined an exchange started before the 401: it may have answered the token refused. Once more, then that answer.
            if (!had.IsSuccess || had.Value.Value != refused || exchanges > 0)
            {
                return had.Map(t => t.Value);
            }
        }
    }

    /// <summary>The one exchange under way for <paramref name="key"/>, joined, or started on no caller's time.</summary>
    private Task<Result<Token>> Exchange(ProviderGrantKey key, string? refused)
    {
        var started = new TaskCompletionSource<Result<Token>>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_exchanges.TryAdd(key, started.Task))
        {
            return _exchanges.TryGetValue(key, out var running) ? running : Exchange(key, refused);
        }
        _ = AmbientOperation.Detached(async () =>
        {
            Result<Token> had;
            try
            {
                had = Options.Grant == OAuthGrant.ClientCredentials ? await ClientsOwnAsync() : await RefreshedAsync(key, refused);
                if (had.IsSuccess)
                {
                    _tokens[key] = had.Value;
                }
            }
            catch (Exception e) when (Unreached(e))
            {
                had = Error.Unavailable(LeveeErrors.StoreUnavailable, $"{key}'s grant couldn't be read or kept: its store wasn't reached. Try again.");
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

    private bool Fresh(Token token, string? refused) => token.Value != refused && token.RefreshAt > _time.GetUtcNow();

    private async Task<Result<Token>> ClientsOwnAsync() =>
        (await EndpointAsync(Form("client_credentials") with { Scope = Options.Scope }, connection: null)).Map(a => Issued(a).Token);

    /// <summary>A connection's token: the store's while it's fresh, or refreshed under its lease, by one node.</summary>
    private async Task<Result<Token>> RefreshedAsync(ProviderGrantKey key, string? refused)
    {
        var store = Store(key);
        return await ProviderGrantLeases.FreshAsync<Token>(store, key, Hold, kept => Grant.Read(kept) is { Access: { } token } && Fresh(token, refused) ? token : null,
            async kept =>
            {
                if (Grant.Read(kept) is not { } grant)
                {
                    return (NotConnected(key), null, false);
                }
                var answered = await EndpointAsync(Form("refresh_token") with { RefreshToken = grant.RefreshToken }, key.Connection);
                if (!answered.IsSuccess)
                {
                    // A grant the vendor refused is forgotten, so the next send answers at once rather than asking again.
                    return answered.Error.Code == LeveeErrors.ProviderNotConnected ? (answered.Error, null, true) : (answered.Error, null, false);
                }
                var (token, rotated) = Issued(answered.Value);
                return (token, new Grant(rotated ?? grant.RefreshToken, token).Written(), true);
            }, CancellationToken.None);
    }

    /// <summary>A connection's grant, had by the authorization code its owner's consent was answered with, kept under its lease.</summary>
    public async Task<Result<Unit>> ConnectAsync(ProviderGrantKey key, string code, Uri redirectUri, string? codeVerifier)
    {
        var store = Store(key);
        var answered = await EndpointAsync(Form("authorization_code") with { Code = code, RedirectUri = redirectUri.AbsoluteUri, CodeVerifier = codeVerifier },
            key.Connection);
        if (!answered.IsSuccess)
        {
            return answered.Error;
        }
        var (token, refresh) = Issued(answered.Value);
        if (refresh is null)
        {
            return Error.Conflict(LeveeErrors.ProviderUnexpectedResponse,
                $"{Provider}'s token endpoint answered the authorization code with no refresh token, so the connection can't be kept: ask for the scope the vendor grants one with (offline access, say).");
        }
        return await KeepAsync(store, key, new Grant(refresh, token));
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
        if (!await lease.WriteAsync(grant?.Written(), CancellationToken.None))
        {
            return Error.Unavailable(LeveeErrors.StoreUnavailable, $"{key}'s grant wasn't kept: its lease ran out before it was written. Try again.");
        }
        if (grant?.Access is { } token)
        {
            _tokens[key] = token;
        }
        else
        {
            _tokens.TryRemove(key, out _);
        }
        return Unit.Value;
    }

    private IProviderGrantStore Store(ProviderGrantKey key) =>
        _services.GetService<IProviderGrantStore>() ?? throw new InvalidOperationException(OAuthChecks.NoStore.Format(Provider, key.Connection));

    private Error NotConnected(ProviderGrantKey key) =>
        Error.Conflict(LeveeErrors.ProviderNotConnected, $"{Provider} has no grant for connection {key.Connection}: it's connected once its owner consents.");

    private OAuthTokenForm Form(string grant) => Options.ClientAuthentication == OAuthClientAuthentication.Body
        ? new(grant, Options.Client(Provider).Id, Options.Client(Provider).Secret)
        : new(grant, null, null);

    private async Task<Result<OAuthTokenAnswer>> EndpointAsync(OAuthTokenForm form, string? connection)
    {
        var http = _http.CreateClient(_endpoint.ClientName);
        http.Timeout = Timeout.InfiniteTimeSpan;
        var client = new ProviderClient<OAuthTokenEndpoint>(http, _endpoint, _log, _time);
        var request = ProviderRequest.PostForm(Options.TokenEndpoint!.PathAndQuery.TrimStart('/'), form);
        if (Options.ClientAuthentication == OAuthClientAuthentication.Basic)
        {
            var (id, secret) = Options.Client(Provider);
            // RFC 6749 §2.3.1: each form-encoded before they're joined, so a colon in either is the client's own.
            var basic = $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{FormEncoded(id)}:{FormEncoded(secret)}"))}";
            // A connection's refresh names it on the exchange's span, as its sends do.
            request = connection is null ? request.WithHeader("Authorization", basic) : request.WithCredential(ProviderCredential.Header(connection, "Authorization", basic));
        }
        return await new OAuthTokenEndpoint(client).TokenAsync(request, CancellationToken.None);
    }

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

    /// <summary>A connection's grant as the store keeps it: its refresh token, and the access token last had by it.</summary>
    private sealed class Grant(string refreshToken, Token? access)
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

        public string RefreshToken { get; } = refreshToken;

        public Token? Access { get; } = access;

        public byte[] Written() => JsonSerializer.SerializeToUtf8Bytes(new Kept(RefreshToken, Access?.Value, Access?.RefreshAt), Json);

        public static Grant? Read(byte[]? kept)
        {
            if (kept is null)
            {
                return null;
            }
            var read = JsonSerializer.Deserialize<Kept>(kept, Json)
                ?? throw new InvalidOperationException("A provider's grant was kept as null: the store holds what Levee wrote.");
            return new(read.RefreshToken, read.AccessToken is { } access && read.RefreshAt is { } at ? new Token(access, at) : null);
        }

        public override string ToString() => "a provider's grant";

        private sealed record Kept(string RefreshToken, string? AccessToken, DateTimeOffset? RefreshAt)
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
    // Sent again, it issues another token; a rotated refresh token is the one exchange that's kept, under its lease.
    [ProviderAction("token", Acts.Reads)]
    public Task<Result<OAuthTokenAnswer>> TokenAsync(ProviderRequest request, CancellationToken ct) =>
        endpoint.SendAsync(request, reply => reply.Status switch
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
        }, ct);

    /// <summary>
    /// The endpoint's wire: snake_case, as RFC 6749 names its members, and a lifetime taken as a number written as a string
    /// too, as some vendors send it.
    /// </summary>
    public static JsonSerializerOptions Wire(JsonSerializerOptions provider)
    {
        var wire = new JsonSerializerOptions(provider) { NumberHandling = JsonNumberHandling.AllowReadingFromString };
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
