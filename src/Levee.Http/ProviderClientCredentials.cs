using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Http;

/// <summary>
/// A provider's OAuth 2.0 client-credentials token (RFC 6749 §4.4), as every send of it has it: exchanged at the token
/// endpoint registered for the provider, kept in this process until a skew before it expires, and had by one exchange at a
/// time however many sends wait on it. An exchange runs on no caller's time, so a caller that stops waiting never fails
/// it for the others waiting on it. A token is a cache entry, never kept anywhere else: the client's credentials have
/// another whenever one's needed.
/// </summary>
internal sealed class ProviderClientCredentials
{
    private readonly ClientCredentials _client;
    private readonly ClientCredentialsOptions _options;
    private readonly ProviderRegistration _endpoint;
    private readonly Uri _origin;
    private readonly IHttpClientFactory _http;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private Token? _held;
    private Task<Result<Token>>? _exchange;

    public ProviderClientCredentials(ProviderRegistration provider, ClientCredentialsOptions options, ProviderRegistration endpoint, ClientCredentials client,
        IServiceProvider services)
    {
        if (client.TokenEndpoint is not { IsAbsoluteUri: true } address || address.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(ClientCredentialsChecks.EndpointCleartext.Format(provider.Name, ClientCredentials.Shown(client.TokenEndpoint)));
        }
        Provider = provider.Name;
        _client = client;
        _options = options;
        _endpoint = endpoint;
        _origin = OriginOf(client.TokenEndpoint);
        _http = services.GetRequiredService<IHttpClientFactory>();
        _log = services.GetRequiredService<ILoggerFactory>().CreateLogger("Levee.Http");
        _time = services.GetRequiredService<TimeProvider>();
    }

    /// <summary>The provider whose calls it authenticates, by its name.</summary>
    public string Provider { get; }

    /// <summary>The origin a token endpoint's client is addressed at, and held to: its scheme, host and port.</summary>
    public static Uri OriginOf(Uri endpoint) => new(endpoint.GetLeftPart(UriPartial.Authority) + "/");

    /// <summary>
    /// The token to send: the one held while it's fresh, or one had again. Not <paramref name="refused"/>, the token the vendor
    /// answered 401 to, unless that's all the token endpoint answers.
    /// </summary>
    public async Task<Result<string>> TokenAsync(string? refused, CancellationToken ct)
    {
        for (var exchanges = 0; ; exchanges++)
        {
            Task<Result<Token>> exchange;
            lock (_lock)
            {
                if (_held is { } held && held.Value != refused && held.RefreshAt > _time.GetUtcNow())
                {
                    return held.Value;
                }
                exchange = _exchange ??= Exchange();
            }
            var had = await exchange.WaitAsync(ct);
            // Joined an exchange started before the 401: it may have answered the token refused. Once more, then that answer.
            if (!had.IsSuccess || had.Value.Value != refused || exchanges > 0)
            {
                return had.Map(t => t.Value);
            }
        }
    }

    /// <summary>The exchange, on no caller's time: held as the token, and let go, once it ends whatever its callers did.</summary>
    private Task<Result<Token>> Exchange()
    {
        var ended = new TaskCompletionSource<Result<Token>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = AmbientOperation.Detached(async () =>
        {
            try
            {
                var had = await ExchangeAsync();
                lock (_lock)
                {
                    if (had.IsSuccess)
                    {
                        _held = had.Value;
                    }
                    _exchange = null;
                }
                ended.SetResult(had);
            }
            catch (Exception e)
            {
                lock (_lock)
                {
                    _exchange = null;
                }
                ended.SetException(e);
            }
        });
        return ended.Task;
    }

    private async Task<Result<Token>> ExchangeAsync()
    {
        var http = _http.CreateClient(_endpoint.ClientName);
        http.Timeout = Timeout.InfiniteTimeSpan;
        // The address the client's secret goes to is the one registered, checked as https there: a configuration of the named
        // client after AddLeveeClientCredentials's can't move it.
        if (http.BaseAddress is not { } address || address.Scheme != Uri.UriSchemeHttps || !ProviderSnapshot.OnOrigin(address, _origin))
        {
            throw new InvalidOperationException(ClientCredentialsChecks.EndpointMoved.Format(Provider, ClientCredentials.Shown(_origin),
                http.BaseAddress is { } moved ? ClientCredentials.Shown(moved) : "none"));
        }
        var client = new ProviderClient<ClientCredentialsEndpoint>(http, _endpoint, _log, _time);
        var form = _options.Authentication == TokenEndpointAuthentication.Body
            ? new ClientCredentialsForm("client_credentials", _client.ClientId, _client.Secret, _options.Scope)
            : new ClientCredentialsForm("client_credentials", null, null, _options.Scope);
        // An endpoint at its origin's root is the base address itself.
        var request = ProviderRequest.PostForm(_client.TokenEndpoint.PathAndQuery.TrimStart('/') is { Length: > 0 } under ? under : ".", form);
        if (_options.Authentication == TokenEndpointAuthentication.Basic)
        {
            // RFC 6749 §2.3.1: each form-encoded before they're joined, so a colon in either is the client's own.
            request = request.WithHeader("Authorization",
                $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{FormEncoded(_client.ClientId)}:{FormEncoded(_client.Secret)}"))}");
        }
        return (await new ClientCredentialsEndpoint(client).TokenAsync(request, CancellationToken.None)).Map(Issued);
    }

    private static string FormEncoded(string text) => Uri.EscapeDataString(text).Replace("%20", "+", StringComparison.Ordinal);

    /// <summary>
    /// The token as issued, to be had again a skew before it expires, or halfway through a lifetime shorter than two skews;
    /// one the vendor gives no lifetime is sent until it's refused.
    /// </summary>
    private Token Issued(ClientCredentialsAnswer answer)
    {
        var refreshAt = answer.ExpiresIn is { } seconds
            ? _time.GetUtcNow() + TimeSpan.FromSeconds(Math.Max(seconds - _options.ExpirySkew.TotalSeconds, seconds / 2.0))
            : DateTimeOffset.MaxValue;
        return new Token(answer.AccessToken, refreshAt);
    }

    /// <summary>A token as this process holds it. Never printed: a record's own <c>ToString</c> would write it whole.</summary>
    private sealed class Token(string value, DateTimeOffset refreshAt)
    {
        public string Value { get; } = value;

        public DateTimeOffset RefreshAt { get; } = refreshAt;

        public override string ToString() => $"a token to have again at {RefreshAt:O}";
    }
}

/// <summary>
/// A token endpoint, as Levee's own typed client of it (RFC 6749 §4.4.2, §5): its form sent, its token read, its refusals
/// mapped. Each provider's is registered under a name of its own, <c>{provider}_client_credentials</c>, which its calls are
/// logged and traced under.
/// </summary>
[Provider("client_credentials", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class ClientCredentialsEndpoint(ProviderClient<ClientCredentialsEndpoint> endpoint)
{
    // Sent again, it issues another token and changes nothing else.
    [ProviderAction("token", Acts.Reads)]
    public Task<Result<ClientCredentialsAnswer>> TokenAsync(ProviderRequest request, CancellationToken ct) => endpoint.SendAsync(request, Read, ct);

    private static Result<ClientCredentialsAnswer> Read(ProviderReply reply) => reply.Status switch
    {
        HttpStatusCode.OK => reply.Read<ClientCredentialsAnswer>().Bind(answer => string.Equals(answer.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase)
            ? Result<ClientCredentialsAnswer>.Success(answer)
            : reply.Unexpected("its token isn't a bearer token")),
        // A client refused is refused next time too: never transient, so no retry sends it again.
        HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized => reply.Read<TokenEndpointRefusal>().Bind<ClientCredentialsAnswer>(refusal => refusal.Error switch
        {
            "invalid_client" or "unauthorized_client" => reply.Unexpected("it refused the app's client id or secret"),
            "invalid_scope" or "invalid_request" or "invalid_grant" or "unsupported_grant_type" => reply.Unexpected($"it refused the exchange, {refusal.Error}"),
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

/// <summary>A client-credentials exchange's form (RFC 6749 §4.4.2): a null member is left out, so Basic sends no client's fields.</summary>
internal sealed record ClientCredentialsForm(string GrantType, string? ClientId, string? ClientSecret, string? Scope)
{
    public override string ToString() => "a client-credentials exchange";
}

/// <summary>A token endpoint's answer (RFC 6749 §5.1).</summary>
internal sealed record ClientCredentialsAnswer(string AccessToken, string TokenType, long? ExpiresIn = null)
{
    public override string ToString() => "a token endpoint's answer";
}

/// <summary>A token endpoint's refusal (RFC 6749 §5.2), by its code alone: its description is the vendor's text.</summary>
internal sealed record TokenEndpointRefusal(string Error);

/// <summary>What client credentials refuse: as a Host starts, and as a request is sent, before anything leaves.</summary>
internal static class ClientCredentialsChecks
{
    public static readonly StartupCheck EndpointCleartext = new("Vendor calls",
        "{0}'s token endpoint is {1}, and the client's secret is sent to it: it's an absolute https address, to the machine itself too, since the address is configuration every environment is deployed with. "
        + "Fix: set the setting the ClientCredentials' token endpoint is read from to the vendor's https address, https://<your-vendor>/<your-token-path>.");

    public static readonly RunTimeCheck EndpointMoved = new("Vendor calls",
        "{0}'s token endpoint is registered at {1}, and its client would send to {2}: a configuration of its named client after AddLeveeClientCredentials moved it, and the client's secret would go there. "
        + "Fix: set the token endpoint once, in the settings the ClientCredentials are made from, and configure no base address of its client.");

    public static readonly RunTimeCheck BearerCleartext = new("Vendor calls",
        "{0} {1} would carry its client-credentials token to {2}, which isn't https: a bearer token on the network in the clear is anyone's who reads it. "
        + "Fix: set the provider's base address to the vendor's https address, in the settings AddLeveeProvider<{3}, <YourSettings>> reads it from.");

    public static readonly RunTimeCheck CredentialOfItsOwn = new("Vendor calls",
        "{0} {1} carries a credential of its own (WithCredential, or an Authorization header by WithHeader), and {0} authenticates by client credentials: its token is Levee's to send. "
        + "Fix: send the request without it.");

    public static readonly RunTimeCheck TokenChanged = new("Vendor calls",
        "{0} {1}'s client-credentials token was changed or added to by a handler of the provider's before it was sent: the token is Levee's. "
        + "Fix: take the authentication handler off the provider's registration; AddLeveeClientCredentials sends its token.");
}

/// <summary>
/// Each provider's client credentials as a Host starts: read from the app's settings record, the token endpoint held to
/// https, so a deployment that would send a secret in the clear stops at the start, not at its first call.
/// </summary>
internal sealed class ClientCredentialsAtStart : IStartCheck
{
    public static readonly ClientCredentialsAtStart Instance = new();

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "Every provider's problem is named at once; the settings' own refusal reads the same.")]
    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var problems = new List<string>();
        foreach (var registered in services.GetServices<ClientCredentialsRegistration>())
        {
            try
            {
                _ = services.GetRequiredKeyedService<ProviderClientCredentials>(registered.ClientName);
            }
            catch (Exception e)
            {
                problems.Add(e.Message);
            }
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }
}

/// <summary>That a provider authenticates by client credentials, by its registration's client: what refuses a second registration of it.</summary>
internal sealed record ClientCredentialsRegistration(string ClientName);
