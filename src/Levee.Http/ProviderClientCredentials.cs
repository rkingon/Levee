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
    private readonly ClientCredentials? _client;
    private readonly ClientCredentialsOptions _options;
    private readonly ProviderRegistration _endpoint;
    private readonly Uri _origin;
    private readonly string _path;
    private readonly IHttpClientFactory _http;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private readonly ObservedEvents? _events;
    private readonly Lock _lock = new();
    private ClientCredentialsToken? _held;
    private Task<Result<ClientCredentialsToken>>? _exchange;

    public ProviderClientCredentials(ProviderRegistration provider, ClientCredentialsOptions options, ProviderRegistration endpoint, ClientCredentials client,
        IServiceProvider services)
        : this(provider, options, endpoint, client.TokenEndpoint, client, services)
    {
    }

    /// <param name="client">The provider's one client; null where each connection is a client of its own, handed to each exchange.</param>
    public ProviderClientCredentials(ProviderRegistration provider, ClientCredentialsOptions options, ProviderRegistration endpoint, Uri tokenEndpoint,
        ClientCredentials? client, IServiceProvider services)
    {
        if (tokenEndpoint is not { IsAbsoluteUri: true } address || address.Scheme != Uri.UriSchemeHttps)
        {
            throw new ClientCredentialsRefused(ClientCredentialsChecks.EndpointCleartext.Format(provider.Name, ClientCredentials.Shown(tokenEndpoint)));
        }
        _path = TokenEndpointPath.Written(address)
            ?? throw new ClientCredentialsRefused(ClientCredentialsChecks.EndpointUnwritten.Format(provider.Name, ClientCredentials.Shown(address)));
        // The token is the vendor's its provider was registered for: an address only a later configuration sets isn't that.
        Resource = provider.Address?.Invoke(services) is { IsAbsoluteUri: true } registered && registered.Scheme == Uri.UriSchemeHttps
            ? registered
            : throw new ClientCredentialsRefused(ClientCredentialsChecks.ResourceUnregistered.Format(provider.Name));
        Provider = provider.Name;
        _client = client;
        _options = options;
        _endpoint = endpoint;
        _origin = OriginOf(tokenEndpoint);
        _http = services.GetRequiredService<IHttpClientFactory>();
        _log = services.GetRequiredService<ILoggerFactory>().CreateLogger("Levee.Http");
        _time = services.GetRequiredService<TimeProvider>();
        _events = ObservedEvents.In(services);
    }

    /// <summary>
    /// The provider's one client read from its key record as an exchange starts (<c>AddLeveeClientCredentials&lt;TSettings, TKey&gt;</c>),
    /// so a token held fresh, or a provider Development answers itself, never reads it.
    /// </summary>
    public Func<ClientCredentials>? Keyed { get; init; }

    /// <summary>The provider whose calls it authenticates, by its name.</summary>
    public string Provider { get; }

    /// <summary>The provider's base address as its registration made it, https: where its token may go.</summary>
    public Uri Resource { get; }

    /// <summary>The origin a token endpoint's client is addressed at, and held to: its scheme, host and port.</summary>
    public static Uri OriginOf(Uri endpoint) => new(endpoint.GetLeftPart(UriPartial.Authority) + "/");

    /// <summary>
    /// The token to send: the one held while it's fresh, or one had again. Never <paramref name="refused"/>, the issuance the
    /// vendor answered 401 to: it's let go as it's refused, so no caller takes it while its replacement is had, or after
    /// that fails.
    /// </summary>
    /// <param name="client">
    /// The connection's client, read only when an exchange starts, so a token held fresh is sent without its secret being had;
    /// null for the provider's one client.
    /// </param>
    public async Task<Result<ClientCredentialsToken>> TokenAsync(ClientCredentialsToken? refused, CancellationToken ct, Func<ClientCredentials>? client = null)
    {
        Task<Result<ClientCredentialsToken>> exchange;
        lock (_lock)
        {
            if (refused is not null && ReferenceEquals(_held, refused))
            {
                _held = null;
            }
            if (_held is { } held && held.Fresh(_time))
            {
                return held;
            }
            exchange = _exchange ??= Exchange(client?.Invoke() ?? _client ?? Keyed!());
        }
        return await exchange.WaitAsync(ct);
    }

    /// <summary>Lets <paramref name="refused"/> go, the vendor having answered 401 to it, so no send takes it from here.</summary>
    public void Refuse(ClientCredentialsToken refused)
    {
        lock (_lock)
        {
            if (ReferenceEquals(_held, refused))
            {
                _held = null;
            }
        }
    }

    /// <summary>The exchange, on no caller's time: held as the token, and let go, once it ends whatever its callers did.</summary>
    private Task<Result<ClientCredentialsToken>> Exchange(ClientCredentials client)
    {
        var ended = new TaskCompletionSource<Result<ClientCredentialsToken>>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Metered as the send that started it, the one whose wait it began.
        var caller = AmbientOperation.Metered ?? LongStep.Current?.Metered;
        _ = AmbientOperation.Detached(async () =>
        {
            try
            {
                var had = await ExchangeAsync(client, caller);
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

    private async Task<Result<ClientCredentialsToken>> ExchangeAsync(ClientCredentials credentials, ProviderCaller? caller)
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
        var client = new ProviderClient<ClientCredentialsEndpoint>(http, _endpoint, _log, _time, events: _events, caller: caller);
        var form = _options.Authentication == TokenEndpointAuthentication.Body
            ? new ClientCredentialsForm("client_credentials", credentials.ClientId, credentials.Secret, _options.Scope)
            : new ClientCredentialsForm("client_credentials", null, null, _options.Scope);
        // Every client's endpoint is the one this was made for: a connection's is made from it.
        var request = ProviderRequest.PostFormTo(_path, form);
        if (_options.Authentication == TokenEndpointAuthentication.Basic)
        {
            // RFC 6749 §2.3.1: each form-encoded before they're joined, so a colon in either is the client's own.
            request = request.WithHeader("Authorization",
                $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{FormEncoded(credentials.ClientId)}:{FormEncoded(credentials.Secret)}"))}");
        }
        return (await new ClientCredentialsEndpoint(client).TokenAsync(request, CancellationToken.None)).Map(Issued);
    }

    private static string FormEncoded(string text) => Uri.EscapeDataString(text).Replace("%20", "+", StringComparison.Ordinal);

    /// <summary>
    /// The token as issued, to be had again a skew before it expires, or halfway through a lifetime shorter than two skews, on
    /// this process's own clock of elapsed time, which a wall clock set back can't stretch; a lifetime longer than a day is
    /// taken as a day. One the vendor gives no lifetime is sent until it's refused.
    /// </summary>
    private ClientCredentialsToken Issued(ClientCredentialsAnswer answer)
    {
        TimeSpan? refreshAfter = answer.ExpiresIn is { } seconds
            ? TimeSpan.FromSeconds(Math.Max(Math.Min(seconds, MaxLifetime) - _options.ExpirySkew.TotalSeconds, Math.Min(seconds, MaxLifetime) / 2.0))
            : null;
        return new ClientCredentialsToken(answer.AccessToken, _time.GetTimestamp(), refreshAfter);
    }

    private const double MaxLifetime = 24 * 60 * 60;
}

/// <summary>A client-credentials token as this process holds it, one issuance of it. Never printed: a record's own <c>ToString</c> would write it whole.</summary>
internal sealed class ClientCredentialsToken(string value, long issued, TimeSpan? refreshAfter)
{
    public string Value { get; } = value;

    public bool Fresh(TimeProvider time) => refreshAfter is not { } after || time.GetElapsedTime(issued) < after;

    public override string ToString() => "a client-credentials token";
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
        HttpStatusCode.OK => reply.Read<ClientCredentialsAnswer>().Bind(answer => answer switch
        {
            _ when !string.Equals(answer.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase) => reply.Unexpected("its token isn't a bearer token"),
            _ when string.IsNullOrWhiteSpace(answer.AccessToken) => reply.Unexpected("its token is empty"),
            // A token issued already expired is none to send, and handed to no caller waiting on it.
            { ExpiresIn: <= 0 } => reply.Unexpected("its token's lifetime is none"),
            _ => Result<ClientCredentialsAnswer>.Success(answer),
        }),
        // A client refused is refused next time too: never transient, so no retry sends it again.
        HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized => reply.Read<TokenEndpointRefusal>().Bind<ClientCredentialsAnswer>(refusal => refusal.Error switch
        {
            "invalid_client" or "unauthorized_client" => reply.CredentialRefused($"the token endpoint refused the app's client, {refusal.Error}"),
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

    public static readonly StartupCheck EndpointUnwritten = new("Vendor calls",
        "{0}'s token endpoint is {1}, and Levee writes its path and query into the token request exactly as given, since a vendor may match them byte for byte: one with a fragment, "
        + "or a character a request carries only escaped (a space, a letter outside ASCII, a % that begins no escape), can't be. "
        + "Fix: write the token endpoint as the vendor documents it, percent-encoded and with no fragment, https://<your-vendor>/<your-token-path>.");

    public static readonly StartupCheck Unmade = new("Vendor calls",
        "{0}'s client credentials couldn't be made from its settings: {1}. "
        + "Fix: set the token endpoint, client id and secret in the settings AddLeveeClientCredentials reads them from, new ClientCredentials(<yourSettings>.TokenUrl, <yourSettings>.ClientId, <yourSettings>.ClientSecret).");

    public static readonly RunTimeCheck EndpointMoved = new("Vendor calls",
        "{0}'s token endpoint is registered at {1}, and its client would send to {2}: a configuration of its named client after AddLeveeClientCredentials moved it, and the client's secret would go there. "
        + "Fix: set the token endpoint once, in the settings the ClientCredentials are made from, and configure no base address of its client.");

    public static readonly StartupCheck ResourceUnregistered = new("Vendor calls",
        "{0} authenticates by client credentials, and its registration makes no https base address: its token goes only to the vendor it was registered for, which a configuration after it can't name. "
        + "Fix: set the provider's address where it's registered, AddLeveeProvider<YourApi, YourSettings>(settings => settings.Url), its setting https.");

    public static readonly RunTimeCheck ResourceMoved = new("Vendor calls",
        "{0} {1} would carry its client-credentials token to {3}, and {0} is registered at {2}: a configuration of its named client after AddLeveeProvider moved it, and the token would go there. "
        + "Fix: set the provider's base address once, where AddLeveeProvider is, and configure no base address of its client after.");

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
internal sealed class ClientCredentialsAtStart : ILeveeStartCheck
{
    public static readonly ClientCredentialsAtStart Instance = new();

    /// <remarks>
    /// Only Levee's own refusals are told in their words: what the app's settings projection throws may quote the secret, so
    /// it's told by its kind alone (the settings' own start check names a missing key).
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "Every provider's problem is named at once, none in words it may not repeat.")]
    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var problems = new List<string>();
        var registrations = services.GetServices<ClientCredentialsRegistration>().Select(r => (r.ClientName, r.Provider, Connected: false))
            .Concat(services.GetServices<ConnectionClientsRegistration>().Select(r => (r.ClientName, r.Provider, Connected: true)));
        var dev = services.GetService<ProviderDev>();
        var providers = services.GetServices<ProviderRegistration>().ToList();
        foreach (var registered in registrations)
        {
            // The sandbox asks for no client of a provider it stands in for or captures: what it refuses is one configured.
            if (dev is { Sandbox: true } && providers.FirstOrDefault(p => p.Name == registered.Provider) is { } provider && (dev.InProcess(provider) || dev.Captures(provider)))
            {
                continue;
            }
            try
            {
                _ = registered.Connected
                    ? services.GetRequiredKeyedService<ConnectionClients>(registered.ClientName)
                    : (object)services.GetRequiredKeyedService<ProviderClientCredentials>(registered.ClientName);
            }
            catch (ClientCredentialsRefused refused)
            {
                problems.Add(refused.Message);
            }
            catch (ArgumentException e) when (e.ParamName is "tokenEndpoint" or "clientId" or "clientSecret")
            {
                problems.Add(ClientCredentialsChecks.Unmade.Format(registered.Provider, $"its {e.ParamName} is empty"));
            }
            catch (Exception e)
            {
                problems.Add(ClientCredentialsChecks.Unmade.Format(registered.Provider, $"making them threw {e.GetType().Name}"));
            }
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }
}

/// <summary>A refusal of Levee's own, told in its own words at the start: it names nothing the settings hold but the endpoint's shown part.</summary>
internal sealed class ClientCredentialsRefused(string message) : InvalidOperationException(message)
{
}

/// <summary>That a provider authenticates by client credentials, by its registration's client: what refuses a second registration of it.</summary>
internal sealed record ClientCredentialsRegistration(string ClientName, string Provider);
