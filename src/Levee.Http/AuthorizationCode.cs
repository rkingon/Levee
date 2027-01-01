using System.Reflection;
using System.Net;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Http;

/// <summary>
/// The app's client at a vendor's OAuth 2.0 token endpoint, for the authorization-code grant (RFC 6749 §4.1), made from the
/// app's settings record, its secret marked <c>[property: Secret]</c> there: where the token endpoint is (https), who the client
/// is, and the redirect URI its authorization requests name, which the code's exchange names again. It never prints its secret.
/// </summary>
public sealed class AuthorizationCodeClient
{
    public AuthorizationCodeClient(Uri tokenEndpoint, string? clientId, string? clientSecret, Uri redirectUri)
        : this(null, tokenEndpoint, clientId, clientSecret, redirectUri, authorizes: false)
    {
    }

    /// <summary>
    /// The client, and the vendor's authorization endpoint its consents begin at (<see cref="AuthorizationCode{TClient}.BeginAsync"/>):
    /// absolute https, its own query kept as written.
    /// </summary>
    public AuthorizationCodeClient(Uri authorizeEndpoint, Uri tokenEndpoint, string? clientId, string? clientSecret, Uri redirectUri)
        : this(authorizeEndpoint, tokenEndpoint, clientId, clientSecret, redirectUri, authorizes: true)
    {
    }

    // The addresses are checked before the credentials, so a client whose credentials alone are missing still says where it
    // would send them (Missing), which Development checks as it starts without them.
    private AuthorizationCodeClient(Uri? authorizeEndpoint, Uri tokenEndpoint, string? clientId, string? clientSecret, Uri redirectUri, bool authorizes)
    {
        if (authorizes)
        {
            ArgumentNullException.ThrowIfNull(authorizeEndpoint);
        }
        ArgumentNullException.ThrowIfNull(tokenEndpoint);
        ArgumentNullException.ThrowIfNull(redirectUri);
        // The code's exchange names it as the authorization request did, absolute; a client that can't is refused before a code is spent on it.
        if (!redirectUri.IsAbsoluteUri)
        {
            throw new ArgumentException($"The redirect URI {redirectUri} isn't absolute, and a code's exchange names it as the authorization request did. "
                + "Fix: set it to the absolute URI your authorization requests send, https://<your-app>/<your-callback>.", nameof(redirectUri));
        }
        foreach (var (value, name) in new[] { (clientId, nameof(clientId)), (clientSecret, nameof(clientSecret)) })
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                ArgumentException missing = value is null ? new ArgumentNullException(name) : new ArgumentException("The value cannot be an empty string or composed entirely of whitespace.", name);
                missing.Data[MissingKey] = new Missing(authorizeEndpoint, tokenEndpoint, redirectUri);
                throw missing;
            }
        }
        AuthorizeEndpoint = authorizeEndpoint;
        TokenEndpoint = tokenEndpoint;
        ClientId = clientId!;
        Secret = clientSecret!;
        RedirectUri = redirectUri;
    }

    /// <summary>A client whose addresses held and whose credentials are missing: where it would send them.</summary>
    internal sealed record Missing(Uri? AuthorizeEndpoint, Uri TokenEndpoint, Uri RedirectUri);

    // An instance no code outside Levee holds, so only this constructor's refusal carries it.
    private static readonly object MissingKey = new();

    /// <summary>What a refusal of this constructor's says of a client whose credentials alone are missing; null for any other exception.</summary>
    internal static Missing? MissingOf(Exception e) => e.Data[MissingKey] as Missing;

    /// <summary>
    /// The vendor's authorization endpoint, where Levee sends the user to consent: <c>https://auth.acme.example/oauth/authorize</c>.
    /// Null for a client whose authorization requests aren't Levee's.
    /// </summary>
    public Uri? AuthorizeEndpoint { get; }

    /// <summary>The vendor's token endpoint, absolute and https, its path and query written into the token request as given: <c>https://auth.acme.example/oauth/token</c>.</summary>
    public Uri TokenEndpoint { get; }

    /// <summary>The app's client id at the vendor.</summary>
    public string ClientId { get; }

    /// <summary>
    /// Where the vendor sends the user back with a code, as the authorization request named it: absolute, and named again in the
    /// code's exchange exactly as written here, since a vendor compares it byte for byte.
    /// </summary>
    public Uri RedirectUri { get; }

    internal string Secret { get; }

    public override string ToString() => $"client {ClientId} at {ClientCredentials.Shown(TokenEndpoint)}";
}

/// <summary>How a provider's users' grants are exchanged, as the app's code decides it.</summary>
public sealed class AuthorizationCodeOptions
{
    /// <summary>How the client authenticates at the token endpoint: HTTP Basic, which RFC 6749 has every server take, unless the vendor says otherwise.</summary>
    public TokenEndpointAuthentication Authentication { get; set; } = TokenEndpointAuthentication.Basic;

    /// <summary>
    /// How long before an access token ends it's refreshed, so none is sent as it runs out: a minute. One the vendor issued no
    /// refresh token for is sent until it ends, since nothing would be had in its place.
    /// </summary>
    public TimeSpan ExpirySkew { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The scope a consent asks for, written into the authorization request as the vendor spells it: space-separated
    /// (<c>files.read offline_access</c>), comma-separated where the vendor's are (<c>read,write</c>). None by default.
    /// </summary>
    public string? Scope { get; set; }

    /// <summary>
    /// The vendor's own parameters on each authorization request, in order: Google's <c>access_type=offline</c> and
    /// <c>prompt=consent</c> for a refresh token, Linear's <c>actor=app</c>. Never a name Levee writes (<c>response_type</c>,
    /// <c>client_id</c>, <c>redirect_uri</c>, <c>scope</c>, <c>state</c>, <c>code_challenge</c>, <c>code_challenge_method</c>).
    /// </summary>
    public IDictionary<string, string> Parameters { get; } = new OrderedDictionary<string, string>(StringComparer.Ordinal);

    /// <summary>How long a begun consent waits for its callback before it ends: ten minutes, and a minute to an hour.</summary>
    public TimeSpan AttemptLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>The names an authorization request's parameters Levee writes: the vendor's extras and the endpoint's query name none of them.</summary>
    internal static readonly IReadOnlySet<string> Written = new HashSet<string>(StringComparer.Ordinal)
    {
        "response_type", "client_id", "redirect_uri", "scope", "state", "code_challenge", "code_challenge_method",
    };

    internal AuthorizationCodeOptions Checked(string provider)
    {
        if (Parameters.Keys.FirstOrDefault(k => string.IsNullOrWhiteSpace(k) || Written.Contains(k)) is { } taken)
        {
            throw new InvalidOperationException($"{provider}'s authorization request parameter '{taken}' is {(string.IsNullOrWhiteSpace(taken) ? "unnamed" : "one Levee writes")}. "
                + "Fix: leave it to Levee (the scope is options.Scope), and keep Parameters to the vendor's own, options.Parameters[\"<your-parameter>\"] = \"<your-value>\".");
        }
        if (Scope is { } scope && string.IsNullOrWhiteSpace(scope))
        {
            throw new InvalidOperationException($"{provider}'s consent scope is blank. Fix: leave Scope unset, or set it as the vendor spells it, options.Scope = \"<your-scope>\".");
        }
        if (AttemptLifetime < TimeSpan.FromMinutes(1) || AttemptLifetime > TimeSpan.FromHours(1))
        {
            throw new InvalidOperationException($"{provider}'s consent attempt lifetime is {AttemptLifetime}, and it's a minute to an hour. Fix: leave AttemptLifetime unset (ten minutes), or set it within that.");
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

/// <summary>
/// A user's consent at <typeparamref name="TClient"/>'s vendor, as an adapter takes and lets go of it: the code the vendor sent
/// the user back with exchanged once, its grant kept by Levee for the connection, and that grant disconnected. Registered by
/// <c>AddLeveeAuthorizationCode</c>; the sends themselves carry <c>ProviderCredential.Granted(connection.Grant)</c>.
/// </summary>
[Brief("A vendor that acts for each of the app's users by their consent (OAuth 2.0's authorization code, a refresh token kept and refreshed on every node)",
    Shape = "OAuthGrant.New() on the connection; AddLeveeAuthorizationCode<YourSettings>(s => new AuthorizationCodeClient(s.AuthorizeUrl, s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl), o => o.Scope = \"<your-scope>\"); the connect operation returns AuthorizationCode<YourApi>.BeginAsync(grant, ct) through the port; the browser's side one call, MapLeveeConsent<YourFormPage>(\"<your-form-path>\", (string <yourKey>) => new <YourConnect>(<yourKey>), \"<your-callback>\", callback => new <YourFinish>(callback)) (a Host's adds LeveeIdentitySession.Scheme, LeveeSignIn.Principal), the page a LeveePage<ConsentFormState>, the finish's handler FinishAsync(callback, ct); DisconnectAsync(grant, ct) before it goes; WithCredential(ProviderCredential.Granted(grant)). A consent the app checks first: FinishPendingAsync(callback, ct), who consented read by Acts.Reads actions marked ReadsWhoConsented = true (each once: a userinfo, a mailbox's profile) sent ProviderCredential.Pending(pending), then ConfirmAsync(pending, ct) last in the same handler (or RejectAsync); where the account read is the one the app kept with the connection's generation, ConfirmContinuingAsync(pending, ConsentGeneration.Parse(<keptGeneration>), ct), so its poll cursors carry over, and ConfirmAsync after it answers provider.consent_discontinued. An agent's, consented by a person: begin and finish both [Operation(..., \"<your-access>\", Holders = Holders.Consent)] on an IHeldOperation input, the finish pending, its caller an ISessionPrincipal holding none. Never an authorization URL, PKCE verifier or token exchange of the app's own.",
    Index = "a user's consent: `OAuthGrant` on the connection, `AddLeveeAuthorizationCode`, `BeginAsync`/`MapLeveeConsent`/`FinishAsync`, `ProviderCredential.Granted`; the app's check first, `FinishPendingAsync`/`ConfirmAsync`, `ProviderCredential.Pending`; the same account again, `ConfirmContinuingAsync`; an agent's, `Holders.Consent`",
    Doc = "docs/connections.md#A user's consent")]
[Brief("One consent of a user's sent to a vendor's several hosts (Google's mail, contacts and documents, each its own API host)",
    Shape = "A provider per host: the one whose consent it is registered AddLeveeAuthorizationCode<YourSettings>(...) as for a user's consent, each other host's AddLeveeProvider<YourOtherApi, YourOtherSettings>(s => s.Url).AddLeveeGrantOf<YourOwnerApi>(), its actions sending WithCredential(ProviderCredential.Granted(connection.Grant)); begun, finished and disconnected through AuthorizationCode<YourOwnerApi> alone. Never a second consent, client or token store for the other hosts.",
    Index = "`.AddLeveeGrantOf<TOwner>()` on each other host's provider, sending `ProviderCredential.Granted`",
    Doc = "docs/connections.md#One consent, several hosts")]
public sealed class AuthorizationCode<TClient>
    where TClient : class
{
    private readonly ProviderGrants _grants;

    internal AuthorizationCode(ProviderGrants grants) => _grants = grants;

    /// <summary>
    /// Exchanges <paramref name="code"/>, the one the vendor sent the user back with, for <paramref name="grant"/>'s tokens,
    /// once: the code recorded as spent before it leaves, so a callback delivered twice exchanges it once, and what it got kept
    /// only if no newer consent or disconnect came meanwhile (<c>provider.consent_superseded</c> otherwise). From the handler
    /// of an <see cref="Effects.External"/> operation that loaded the connection, never the one that made it.
    /// <paramref name="codeVerifier"/> is PKCE's, where the authorization request sent its challenge.
    /// </summary>
    public Task<Result<Unit>> ConsentAsync(OAuthGrant grant, string code, CancellationToken ct, string? codeVerifier = null)
    {
        ArgumentNullException.ThrowIfNull(grant);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return _grants.ConsentAsync(grant, code, codeVerifier, ct);
    }

    /// <summary>
    /// Begins the user's consent for <paramref name="grant"/>: the vendor's authorization request, made by Levee (its client,
    /// redirect URI, scope, the vendor's own parameters, a <c>state</c> and PKCE's challenge), and the attempt it starts kept in
    /// Levee's store with its verifier, in place of any begun before, which can no longer finish. From the handler of an
    /// <see cref="Effects.Write"/> operation that loaded the connection, as the one whose consent it is: the attempt commits, or
    /// rolls back, with it. The begin <c>MapLeveeConsent</c> maps sends the browser on.
    /// </summary>
    public Task<Result<OAuthConsentRequest>> BeginAsync(OAuthGrant grant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(grant);
        return _grants.BeginAsync(grant, ct);
    }

    /// <summary>
    /// Finishes the consent <paramref name="callback"/> came back for: the attempt its state names, begun by the caller in this
    /// scope and holding what it held, taken once, and its code exchanged with the attempt's verifier for the grant's tokens.
    /// <c>provider.consent_unknown</c> where no such attempt waits. From the handler of the callback's
    /// <see cref="Effects.External"/> operation, which <c>MapLeveeConsent</c> sends.
    /// </summary>
    public Task<Result<Unit>> FinishAsync(OAuthConsentCallback callback, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return _grants.FinishAsync(callback, ct);
    }

    /// <summary>
    /// Finishes the consent <paramref name="callback"/> came back for as <see cref="FinishAsync"/> does, and keeps what the
    /// vendor answered waiting for the app's decision: the consent that stands goes on being sent, and nothing is sent under
    /// this one but its reads of who consented, each once (<c>ProviderCredential.Pending</c>), until the app confirms it in its
    /// own write (<see cref="ConfirmAsync"/>) or rejects it (<see cref="RejectAsync"/>). From the handler of the callback's
    /// operation, declared <see cref="Effects.Write"/> and <see cref="Effects.External"/>; a holder's consent
    /// (<see cref="Holders.Consent"/>) is finished only so.
    /// </summary>
    public Task<Result<PendingConsent>> FinishPendingAsync(OAuthConsentCallback callback, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return _grants.FinishPendingAsync(callback, ct);
    }

    /// <summary>
    /// Makes <paramref name="pending"/> the consent that stands, in the operation's own transaction, so it commits, or rolls back,
    /// with the app's write: from then on its token is sent, and every send and refresh under the one before is fenced. Answers
    /// the generation it became; <c>provider.consent_superseded</c> where it no longer waits (a newer consent, a disconnect, a
    /// rejection, its lifetime past, its row given another holder). Last in the handler that finished it: the grant is held
    /// until that operation ends.
    /// </summary>
    public Task<Result<ConsentGeneration>> ConfirmAsync(PendingConsent pending, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pending);
        return _grants.ConfirmAsync(pending, ct);
    }

    /// <summary>
    /// Confirms <paramref name="pending"/> as <see cref="ConfirmAsync"/> does, declaring it continues the consent
    /// <paramref name="replaced"/>: the app's assertion, after its read of who consented, that it reached the same vendor account
    /// as the consent <paramref name="replaced"/> names, the generation the app kept with this connection's account. Levee can't
    /// check an account; it holds the declaration to the grant (<paramref name="replaced"/> another grant's is a bug, thrown) and
    /// to the consent standing. Continued, a poll cursor bound to the replaced consent carries over to the new one, atomically
    /// with the confirm, so a reconnect of the same account resumes its feed rather than reading it again from nothing.
    /// <c>provider.consent_discontinued</c>, nothing changed and the pending consent still waiting, where <paramref name="replaced"/>
    /// isn't the consent standing: the connection disconnected or its grant retired since, never consented to, or another
    /// consent standing. A confirm otherwise refused answers as <see cref="ConfirmAsync"/>'s.
    /// </summary>
    public Task<Result<ConsentGeneration>> ConfirmContinuingAsync(PendingConsent pending, ConsentGeneration replaced, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pending);
        return _grants.ConfirmContinuingAsync(pending, replaced, ct);
    }

    /// <summary>
    /// Forgets <paramref name="pending"/>, beside the operation, so it's forgotten whatever the operation answers after: the
    /// consent that stood goes on standing. Again, or after a confirm, it changes nothing.
    /// </summary>
    public Task RejectAsync(PendingConsent pending, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pending);
        return _grants.RejectAsync(pending, ct);
    }

    /// <summary>
    /// The consent of <paramref name="grant"/> that stands, as the operation's own transaction reads it, opening nothing: what an
    /// app compares with the generation it kept something under.
    /// </summary>
    public Task<ConsentGeneration> GenerationAsync(OAuthGrant grant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(grant);
        return _grants.GenerationAsync(grant, ct);
    }

    /// <summary>
    /// Forgets <paramref name="grant"/>'s tokens in the operation's own transaction, so it commits, or rolls back, with the
    /// operation's write: before the connection's grant is replaced or its row removed, which the save refuses otherwise.
    /// </summary>
    public Task DisconnectAsync(OAuthGrant grant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(grant);
        return _grants.DisconnectAsync(grant, ct);
    }
}

/// <summary>
/// A token Levee had for a send: under which consent and issuance, what a once marker of it is keyed by, and whether a 401 to
/// it is had again (one just refreshed isn't). Made only from the store's decision to send it.
/// </summary>
internal sealed record GrantToken
{
    private GrantToken(OAuthToken access, long generation, long issuance, string marker, bool again) =>
        (Access, Generation, Issuance, Marker, Again) = (access, generation, issuance, marker, again);

    public OAuthToken Access { get; }

    public long Generation { get; }

    public long Issuance { get; }

    public string Marker { get; }

    public bool Again { get; }

    public static GrantToken Of(OAuthVerdict.Send send, string marker, bool again) => new(send.Access, send.Generation, send.Issuance, marker, again);
}

/// <summary>
/// A provider's users' grants, as its sends and its adapter's consents have them: every read and refresh through Levee's
/// store (<see cref="OAuthGrants"/>), each exchange through the token endpoint's own pipeline, which no handler or
/// configuration of the app's reaches.
/// </summary>
internal sealed class ProviderGrants
{
    // The sender: its budget, its attribution, its logs and its origin. The owner: the grant's key, token endpoint and lease.
    private readonly ProviderRegistration _provider;
    private readonly ProviderRegistration _owner;
    private readonly ProviderRegistration _endpoint;
    private readonly AuthorizationCodeOptions _options;
    private readonly Func<AuthorizationCodeClient> _client;
    private readonly Uri _origin;
    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly Lazy<AuthorizationCodeEndpoint> _exchanges;

    public ProviderGrants(ProviderRegistration provider, AuthorizationCodeOptions options, ProviderRegistration endpoint, Func<IServiceProvider, AuthorizationCodeClient> client,
        IServiceProvider services)
    {
        _provider = provider;
        _owner = provider;
        _endpoint = endpoint;
        _options = options;
        _services = services;
        _client = () => client(services);
        AuthorizationCodeClient.Missing made;
        try
        {
            var whole = _client();
            made = new(whole.AuthorizeEndpoint, whole.TokenEndpoint, whole.RedirectUri);
        }
        // A developer without the vendor's registration starts in Development all the same: its addresses still checked, every consent refused.
        catch (ArgumentException e) when (AuthorizationCodeClient.MissingOf(e) is { } missing && ProviderDev.IsDevelopment(services))
        {
            made = missing;
            Missing = AuthorizationCodeChecks.Unmade.Format(provider.Name, $"its {e.ParamName} is empty");
        }
        if (made.TokenEndpoint is not { IsAbsoluteUri: true } address || address.Scheme != Uri.UriSchemeHttps)
        {
            throw new ClientCredentialsRefused(AuthorizationCodeChecks.EndpointCleartext.Format(provider.Name, ClientCredentials.Shown(made.TokenEndpoint)));
        }
        if (TokenEndpointPath.Written(address) is null)
        {
            throw new ClientCredentialsRefused(ClientCredentialsChecks.EndpointUnwritten.Format(provider.Name, ClientCredentials.Shown(address)));
        }
        if (made.AuthorizeEndpoint is { } authorize && !Authorizes(authorize))
        {
            throw new ClientCredentialsRefused(AuthorizationCodeChecks.AuthorizeCleartext.Format(provider.Name, ClientCredentials.Shown(authorize)));
        }
        Callback = made.AuthorizeEndpoint is null ? null : made.RedirectUri.AbsolutePath;
        _origin = ProviderClientCredentials.OriginOf(address);
        Resource = provider.Address?.Invoke(services) is { IsAbsoluteUri: true } registered && registered.Scheme == Uri.UriSchemeHttps
            ? registered
            : throw new ClientCredentialsRefused(AuthorizationCodeChecks.ResourceUnregistered.Format(provider.Name));
        _time = services.GetRequiredService<TimeProvider>();
        _log = services.GetRequiredService<ILoggerFactory>().CreateLogger("Levee.Http");
        _exchanges = new(Exchanges);
    }

    /// <summary>
    /// A provider of the same vendor at another of its hosts, sending under this one's grants (<c>AddLeveeGrantOf</c>): its own
    /// origin, budget and attribution; this one's key, token endpoint and refresh lease, so one consent and one refresh serve both.
    /// </summary>
    private ProviderGrants(ProviderGrants owner, ProviderRegistration sender, IServiceProvider services)
    {
        _provider = sender;
        _owner = owner._owner;
        _endpoint = owner._endpoint;
        _options = owner._options;
        _services = services;
        _client = owner._client;
        Missing = owner.Missing;
        _origin = owner._origin;
        _time = owner._time;
        _log = owner._log;
        _exchanges = owner._exchanges;
        Resource = sender.Address?.Invoke(services) is { IsAbsoluteUri: true } registered && registered.Scheme == Uri.UriSchemeHttps
            ? registered
            : throw new ClientCredentialsRefused(AuthorizationCodeChecks.ResourceUnregistered.Format(sender.Name));
    }

    /// <summary>The grants as <paramref name="sender"/>, a provider sharing them, sends with them.</summary>
    public ProviderGrants For(ProviderRegistration sender, IServiceProvider services) => new(this, sender, services);

    public string Provider => _provider.Name;

    /// <summary>
    /// Why no consent is begun or exchanged and no grant refreshed, in Development alone: the client's credentials are missing
    /// from its settings. Null where the client was made.
    /// </summary>
    public string? Missing { get; }

    /// <summary>
    /// The path of the redirect URI its client named as the Host started, where Levee begins its consents: where their callback is
    /// mapped. Null where the app's own code makes its authorization requests.
    /// </summary>
    public string? Callback { get; }

    /// <summary>An authorization endpoint Levee writes a request onto: absolute https, no fragment, its query naming nothing Levee writes.</summary>
    private static bool Authorizes(Uri authorize) =>
        authorize is { IsAbsoluteUri: true, Fragment.Length: 0 } && authorize.Scheme == Uri.UriSchemeHttps
        && !authorize.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Any(p => AuthorizationCodeOptions.Written.Contains(Uri.UnescapeDataString(p.Split('=')[0])));

    /// <summary>The provider's base address as its registration made it, https: where a grant's token may go.</summary>
    public Uri Resource { get; }

    /// <summary>A refresh's claim outlives its exchange and the two tries of its end, so a live claimer's end is never refused for its lease.</summary>
    private TimeSpan Lease => _endpoint.Options.TotalTimeout + 3 * OAuthGrants.StoreTimeout;

    private OAuthGrants Grants => _services.GetService<OAuthGrants>()
        ?? throw new InvalidOperationException(OAuthGrantChecks.NoStore.Format($"{_provider.Name} authenticates", _provider.Name));

    /// <summary>
    /// The pipeline of the token endpoint, built here rather than by the factory: Levee's retries and wire, and Levee's own
    /// transport, or the test's fake wire of the endpoint, so the answer read is the wire's and a form is written once.
    /// </summary>
    private AuthorizationCodeEndpoint Exchanges()
    {
        var transport = _services.GetKeyedService<HttpMessageHandler>(GrantTransport.FakeKey(_endpoint.Name)) ?? GrantTransport.Make();
        var pipeline = new ProviderRetries(ProviderPipeline.Resilience(_endpoint.Options, _time)) { InnerHandler = new ProviderWire { InnerHandler = transport } };
        var http = new HttpClient(pipeline) { BaseAddress = _origin, Timeout = Timeout.InfiniteTimeSpan };
        return new AuthorizationCodeEndpoint(new ProviderClient<AuthorizationCodeEndpoint>(http, _endpoint, _log, _time, events: ObservedEvents.In(_services)));
    }

    /// <summary>
    /// The app's client as its settings say now, read once for an exchange: where the form goes and who it says the client is
    /// come from the one read, and that's the origin the token endpoint's pipeline was made for, or nothing is spent.
    /// </summary>
    private AuthorizationCodeClient Client()
    {
        if (Missing is not null)
        {
            throw new InvalidOperationException(Missing);
        }
        var client = _client();
        if (client.TokenEndpoint is not { IsAbsoluteUri: true } address || address.Scheme != Uri.UriSchemeHttps || !ProviderSnapshot.OnOrigin(address, _origin))
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.OriginMoved.Format(_owner.Name, ClientCredentials.Shown(_origin), ClientCredentials.Shown(client.TokenEndpoint)));
        }
        if (TokenEndpointPath.Written(address) is null)
        {
            throw new InvalidOperationException(ClientCredentialsChecks.EndpointUnwritten.Format(_owner.Name, ClientCredentials.Shown(address)));
        }
        return client;
    }

    /// <summary>
    /// The grant's key for a send or a consent: loaded by this operation's unit, from a row it didn't make, in a scope that
    /// keeps grants.
    /// </summary>
    public OAuthGrantKey Key(OAuthGrant grant, string action, OperationContext? call, bool madeHere = false)
    {
        if (grant.Slot is not { } slot)
        {
            throw new InvalidOperationException(OAuthGrantChecks.GrantBeforeSaved.Format(_provider.Name, action, grant.Root?.Name ?? "a connection"));
        }
        if (call?.Unit is not { } unit || !ReferenceEquals(grant.LoadedBy, unit))
        {
            throw new InvalidOperationException(OAuthGrantChecks.GrantOutsideItsOperation.Format(_provider.Name, action, slot.Connection));
        }
        if (!madeHere && SealedHere.In(unit, slot))
        {
            throw new InvalidOperationException(OAuthGrantChecks.GrantWhereItWasMade.Format(_provider.Name, action, slot.Connection));
        }
        if (call.Scope.Consenting)
        {
            // A person consenting for a holder begins and finishes that holder's grant alone: never one held by another, nor unheld.
            ConsentingFor(call, grant.Holder, action, slot.Connection);
        }
        // Consenting, beginning and sending use a grant; disconnecting manages it, which every holder's call may (DisconnectAsync).
        else if (HeldOpen.Refusal(call.Scope, grant.Holder) is { } elsewhere)
        {
            throw new InvalidOperationException(SealedChecks.OpenedByAnotherHolder.Format($"{_provider.Name} {action}", $"{slot.Connection}'s OAuth grant", elsewhere));
        }
        return grant.Key(_owner.Name);
    }

    /// <summary>A consenting call's step on a grant: only one held by exactly the holder it consents for.</summary>
    private void ConsentingFor(OperationContext call, string? rowHolder, string action, string connection)
    {
        if (rowHolder is null || rowHolder != call.Scope.Holder)
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.ConsentForAnotherRow.Format(call.Descriptor.Name, _provider.Name, action, connection,
                call.Scope.Holder ?? "none", rowHolder is null ? "held by no one" : $"held by {rowHolder}"));
        }
    }

    /// <summary>
    /// The token a send carries, as the store decides it: the one way a grant's token is had. A call's first
    /// (<paramref name="refused"/> null) holds no consent yet; after the vendor's 401, the consent the first was sent under is
    /// held and the issuance refused is never sent again. Every verdict is acted on in one place, each its own way. Bounded,
    /// with the call's other acquisition, by the provider's total timeout from <paramref name="started"/>; a refresh claimed
    /// within it runs on, and is ended, on no caller's time.
    /// </summary>
    public async Task<Result<GrantToken?>> HaveAsync(OAuthGrant grant, OAuthGrantKey key, OperationContext call, GrantToken? refused, long started, string action,
        CancellationToken ct, ConsentGeneration? fence = null)
    {
        var budget = _provider.Options.TotalTimeout;
        TimeSpan Left() => budget - _time.GetElapsedTime(started);
        // Whether the call's first send was refused: kept apart from the consent held, which a wait doesn't change.
        var afterRefusal = refused is not null;
        if (refused is null && fence is { } named && !named.Of(key, _owner.Name))
        {
            return Superseded(key, action);
        }
        // A send naming its consent holds it from the start, as one after a 401 holds the one it was sent under.
        OAuthAsk ask = refused is not null ? new OAuthAsk.Held(refused.Generation, refused.Issuance)
            : fence is { } kept ? new OAuthAsk.Held(kept.Value, null)
            : new OAuthAsk.Fresh();
        var wait = TimeSpan.FromMilliseconds(50);
        AuthorizationCodeClient? client = null;
        while (true)
        {
            if (Left() <= TimeSpan.Zero)
            {
                return Unavailable(key, action, "another node's refresh of it didn't end within the call");
            }
            ct.ThrowIfCancellationRequested();
            // Read before anything is claimed: a client refused here spends nothing.
            client ??= Client();
            OAuthVerdict verdict;
            // Never the caller's token: a decision may claim, and a claim cancelled at its commit would be one no one ends.
            using (var store = new CancellationTokenSource(Min(Left(), OAuthGrants.StoreTimeout)))
            {
                try
                {
                    verdict = await Grants.DecideAsync(key, ask, Lease, _options.ExpirySkew, call, store.Token);
                }
                catch (Exception e) when (e is OperationCanceledException or TimeoutException or System.Data.Common.DbException)
                {
                    // A claim may have committed with its answer lost: nothing is sent under it, and its lease runs out to spent.
                    return StoreSilent(key, action, "its store didn't answer whether its token may be sent in time");
                }
            }
            var held = ask;
            var next = await verdict.Match<Task<Next>>(
                send: sent =>
                {
                    Tell(grant, call, action, SealedOutcome.Opened);
                    // Ended while the store's answer reached here: asked again, never sent past its end.
                    return Task.FromResult(sent.AccessFor is { } left && left - _time.GetElapsedTime(sent.AskedAt) <= TimeSpan.Zero
                        ? Next.Ask(new OAuthAsk.Held(sent.Generation, held is OAuthAsk.Held { Refused: var no } ? no : null))
                        : Next.Done(GrantToken.Of(sent, Marker(key, sent.Generation), again: true)));
                },
                claimed: claimed => RefreshAsync(grant, key, claimed.Claim, client, call, action, afterRefusal, Left, ct),
                unopened: unopened =>
                {
                    Tell(grant, call, action, unopened.Opened);
                    return Task.FromResult(Next.Done(Unopened(unopened.Opened, key, action) ?? Unavailable(key, action, "its token didn't open")));
                },
                wait: async waiting =>
                {
                    await Task.Delay(Min(wait, Left()), _time, ct);
                    wait = Min(wait * 2, TimeSpan.FromSeconds(1));
                    return Next.Ask(new OAuthAsk.Held(waiting.Generation, held is OAuthAsk.Held { Refused: var no } ? no : null));
                },
                released: _ => throw new System.Diagnostics.UnreachableException("A send's decision is never released."),
                superseded: _ => Task.FromResult(Next.Done(Changed(key, action, afterRefusal))),
                required: _ => Task.FromResult(Next.Done(afterRefusal ? Result<GrantToken?>.Success(null) : Required(key, action, "not consented to, disconnected, or spent"))),
                unanswered: _ => Task.FromResult(Next.Done(StoreSilent(key, action, "its store didn't answer whether its token may be sent"))));
            if (next.Result is { } done)
            {
                return done;
            }
            ask = next.Asked!;
        }
    }

    /// <summary>Whether the consent <paramref name="token"/> is under still stands as an attempt carrying it is handed to the wire.</summary>
    public Task<OAuthHanded> HandsAsync(OAuthGrantKey key, GrantToken token, OperationContext call, CancellationToken ct) =>
        Grants.HandsAsync(key, token.Generation, call, ct);

    /// <summary>A step of <see cref="HaveAsync"/>: the call's answer, or what it asks the store next.</summary>
    private sealed record Next(Result<GrantToken?>? Result, OAuthAsk? Asked)
    {
        public static Next Done(Result<GrantToken?> result) => new(result, null);

        public static Next Ask(OAuthAsk ask) => new(null, ask);
    }

    /// <summary>
    /// A claimed refresh, handed to its owner: exchanged and ended on no caller's time, in the operation's context entered
    /// again (its job's deadline, its caller), with nothing of its unit, so a caller that stops waiting, or whose budget runs
    /// out, never leaves its refresh token spent. The caller waits what's left of its budget.
    /// </summary>
    private async Task<Next> RefreshAsync(OAuthGrant grant, OAuthGrantKey key, OAuthRefreshClaim claim, AuthorizationCodeClient client, OperationContext call, string action,
        bool afterRefusal, Func<TimeSpan> left, CancellationToken ct)
    {
        var metered = AmbientOperation.Metered;
        Next? ended = null;
        var owner = AmbientOperation.Detached(async () =>
        {
            using (AmbientOperation.Enter(call, metered))
            {
                ended = await SettleAsync(grant, key, claim, client, call, action, afterRefusal);
            }
        });
        try
        {
            await owner.WaitAsync(Max(left(), TimeSpan.Zero), _time, ct);
        }
        catch (TimeoutException)
        {
            Observe(owner, key);
            return Next.Done(Unavailable(key, action, "its refresh is still being ended past the call's time, and the next call sends what it gets"));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Observe(owner, key);
            throw;
        }
        return ended!;
    }

    /// <summary>
    /// The claim's owner: its exchange, its end, and its connection let go, on every exit. Put back unsent only where nothing
    /// of it was written to a connection, or the wire's own answer refused the client, which is judged before the grant;
    /// anything else handed over is spent, never sent again. What may be sent after is the store's answer to its end alone.
    /// </summary>
    private async Task<Next> SettleAsync(OAuthGrant grant, OAuthGrantKey key, OAuthRefreshClaim claim, AuthorizationCodeClient client, OperationContext call,
        string action, bool afterRefusal)
    {
        await using var end = claim.End;
        var seen = new WireSeen();
        var form = new RefreshTokenForm("refresh_token", claim.Refresh.Value,
            _options.Authentication == TokenEndpointAuthentication.Body ? client.ClientId : null,
            _options.Authentication == TokenEndpointAuthentication.Body ? client.Secret : null);
        Result<GrantAnswer> answer;
        try
        {
            answer = await _exchanges.Value.RefreshAsync(Request(client, form).Watched(seen).Holding(end.HandAsync), CancellationToken.None);
        }
        catch
        {
            await (seen.Reached ? Grants.SpentAsync(claim, call) : Grants.UnsentAsync(claim, call));
            throw;
        }
        if (answer.IsSuccess)
        {
            var refreshed = await Grants.RefreshedAsync(claim, Issued(answer.Value), call);
            return refreshed.Match(
                // A token just refreshed is refused for good: no other is had for the call. Judged by its life alone, never the skew.
                send: sent => Next.Done(sent.AccessFor is { } life && life - _time.GetElapsedTime(sent.AskedAt) <= TimeSpan.Zero
                    ? Unavailable(key, action, "the token its refresh had ended before it could be sent")
                    : GrantToken.Of(sent, Marker(key, sent.Generation), again: false)),
                claimed: _ => throw new System.Diagnostics.UnreachableException("A refresh's end never claims."),
                unopened: unopened =>
                {
                    Tell(grant, call, action, unopened.Opened);
                    return Next.Done(Unopened(unopened.Opened, key, action) ?? Unavailable(key, action, "its token didn't open"));
                },
                wait: _ => throw new System.Diagnostics.UnreachableException("A refresh's end never waits."),
                released: _ => Next.Done(Unavailable(key, action, "nothing its refresh had can be sent now: its token ended, or another refresh holds the grant")),
                superseded: _ => Next.Done(Changed(key, action, afterRefusal)),
                required: _ => Next.Done(Required(key, action, "spent: its refresh's claim ran out before it was ended")),
                unanswered: _ => Next.Done(StoreSilent(key, action, "its store didn't answer the refresh's end, so nothing proves its consent stands")));
        }
        var clientRefused = answer.Error.Code == LeveeErrors.ProviderCredentialRefused && seen.Status is 400 or 401;
        var unsent = !seen.Reached || clientRefused;
        var settled = await (unsent ? Grants.UnsentAsync(claim, call) : Grants.SpentAsync(claim, call));
        var failed = unsent ? answer.Error : Required(key, action, "spent: its refresh may have reached the vendor with no answer that could be kept, or the vendor refused it");
        return settled.Match(
            send: _ => throw new System.Diagnostics.UnreachableException("A refresh that sent nothing or spent its token is never sent."),
            claimed: _ => throw new System.Diagnostics.UnreachableException("A refresh's end never claims."),
            unopened: _ => throw new System.Diagnostics.UnreachableException("A refresh that sent nothing or spent its token opens nothing."),
            wait: _ => throw new System.Diagnostics.UnreachableException("A refresh's end never waits."),
            released: _ => Next.Done(failed),
            superseded: _ => Next.Done(Changed(key, action, afterRefusal)),
            required: _ => Next.Done(failed),
            unanswered: _ => Next.Done(StoreSilent(key, action, "its store didn't answer the refresh's end")));
    }

    /// <summary>An owner whose caller has left: what it throws is logged, never unobserved.</summary>
    private void Observe(Task owner, OAuthGrantKey key) => owner.ContinueWith(t => ProviderCall.Unended(_log, _provider.Name, key.Row.Connection, t.Exception!),
        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    public async Task<Result<Unit>> ConsentAsync(OAuthGrant grant, string code, string? verifier, CancellationToken ct)
    {
        const string action = "consent";
        var call = Consenting(action);
        if (call.Scope.Consenting)
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.PendingRequired.Format(call.Descriptor.Name, _provider.Name, "ConsentAsync"));
        }
        var key = Key(grant, action, call);
        var client = Client();
        ct.ThrowIfCancellationRequested();
        // Before the code is recorded spent: a job past its deadline sends nothing, and spends nothing either.
        if (call.Deadline is { } due && _time.GetUtcNow() > due)
        {
            return ProviderCall.DeadlinePassed(_provider.Name, action);
        }
        OAuthConsentBegun begun;
        try
        {
            using var store = new CancellationTokenSource(OAuthGrants.StoreTimeout);
            begun = await Grants.BeginConsentAsync(key, code, call, store.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return StoreSilent(key);
        }
        return await ExchangeAsync(key, begun, client, client.RedirectUri.OriginalString, code, verifier, call);
    }

    /// <summary>The operation a consent is exchanged from: an External one's handler, outside Development's stand-in and a reconcile.</summary>
    private OperationContext Consenting(string action)
    {
        var call = AmbientOperation.Current as OperationContext;
        // Before the code is recorded spent: a consent Development would answer for the provider is one it can't keep.
        _services.GetService<ProviderDev>()?.HoldReal(_provider, action);
        if (_services.GetService<ProviderDev>() is { } dev && (dev.InProcess(_provider) || dev.Captures(_provider)))
        {
            throw new InvalidOperationException(ProviderDevChecks.GrantStoodIn.Format(_provider.Name, action, $"DevUses.{dev.Way(_provider)}"));
        }
        if (Reconciling.Active)
        {
            throw new InvalidOperationException(EffectChecks.WhileReconciling.Format($"{_provider.Name}'s consent"));
        }
        if (call is null || !call.Descriptor.Effects.HasFlag(Effects.External))
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.ConsentOutsideExternal.Format(_provider.Name,
                call is null ? "outside any operation's handler" : $"from {call.Descriptor.Name}, which doesn't declare Effects.External"));
        }
        if (call.Discarding)
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.ConsentOutsideExternal.Format(_provider.Name, $"from {call.Descriptor.Name}'s discard"));
        }
        return call;
    }

    /// <summary>A consent's turn, as recording its code answered it, exchanged at the vendor and kept: the one way a code is spent.</summary>
    private async Task<Result<Unit>> ExchangeAsync(OAuthGrantKey key, OAuthConsentBegun begun, AuthorizationCodeClient client, string redirectUri, string code, string? verifier,
        OperationContext call)
    {
        var exchanged = await ExchangedAsync(key, begun, client, redirectUri, code, verifier);
        if (!exchanged.IsSuccess)
        {
            return exchanged.Error;
        }
        return await Grants.EndConsentAsync(key, exchanged.Value.Turn, Issued(exchanged.Value.Answer), call) switch
        {
            OAuthKept.Kept => Unit.Value,
            OAuthKept.Superseded => Error.Conflict(LeveeErrors.ProviderConsentSuperseded,
                $"{_provider.Name}'s consent for {key.Row.Connection} wasn't kept: a newer consent or a disconnect came while it was exchanged."),
            var unkept => Unkept(key, unkept),
        };
    }

    /// <summary>A consent's turn exchanged and kept waiting for the app's decision, for as long as an attempt waits.</summary>
    private async Task<Result<PendingConsent>> StageAsync(OAuthGrantKey key, OAuthConsentBegun begun, AuthorizationCodeClient client, string redirectUri, string code,
        string? verifier, OperationContext call)
    {
        var exchanged = await ExchangedAsync(key, begun, client, redirectUri, code, verifier);
        if (!exchanged.IsSuccess)
        {
            return exchanged.Error;
        }
        var (turn, answer) = exchanged.Value;
        return await Grants.StageConsentAsync(key, turn, Issued(answer), _options.AttemptLifetime, call) switch
        {
            OAuthKept.Kept => new PendingConsent(key, turn.Turn, call.Unit!, Scopes(answer.Scope)),
            OAuthKept.Superseded => Error.Conflict(LeveeErrors.ProviderConsentSuperseded,
                $"{_provider.Name}'s consent for {key.Row.Connection} wasn't kept: a newer consent or a disconnect came while it was exchanged."),
            var unkept => Unkept(key, unkept),
        };
    }

    /// <summary>The scopes a token answer says it granted, space-separated as RFC 6749 §3.3 writes them, or comma-separated where the vendor's are.</summary>
    private static string[] Scopes(string? scope) => scope?.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    private async Task<Result<(OAuthConsentTurn Turn, GrantAnswer Answer)>> ExchangedAsync(OAuthGrantKey key, OAuthConsentBegun begun, AuthorizationCodeClient client,
        string redirectUri, string code, string? verifier)
    {
        if (begun is OAuthConsentBegun.Retired)
        {
            return Error.Conflict(LeveeErrors.ProviderConsentSuperseded,
                $"{_provider.Name}'s consent for {key.Row.Connection} wasn't taken: the connection was removed, or given another grant, after this operation loaded it. Its code is spent.");
        }
        if (begun.Turn is not { } taken)
        {
            return Error.Conflict(LeveeErrors.ProviderConsentSuperseded, $"{_provider.Name}'s consent for {key.Row.Connection} wasn't taken: its code was delivered before, and exchanged then.");
        }
        var form = new AuthorizationCodeForm("authorization_code", code, redirectUri, verifier,
            _options.Authentication == TokenEndpointAuthentication.Body ? client.ClientId : null,
            _options.Authentication == TokenEndpointAuthentication.Body ? client.Secret : null);
        // The code is spent as the begin commits: the exchange runs whatever its caller does now.
        var answer = await _exchanges.Value.CodeAsync(Request(client, form), CancellationToken.None);
        if (!answer.IsSuccess)
        {
            return answer.Error.Code == LeveeErrors.ProviderConsentRequired
                ? Error.Forbidden(LeveeErrors.ProviderCredentialRefused, $"{_provider.Name} refused the code it was handed for {key.Row.Connection} (invalid_grant): the user consents again.")
                : answer.Error;
        }
        return (taken, answer.Value);
    }

    private Error StoreSilent(OAuthGrantKey key) => Error.Unavailable(LeveeErrors.StoreUnavailable,
        $"{_provider.Name}'s consent for {key.Row.Connection} wasn't taken: its store didn't answer in time, and the code may be recorded spent.");

    /// <summary>The consent's tokens, exchanged, that weren't kept for want of the store or the key ring: its code is spent either way.</summary>
    private Error Unkept(OAuthGrantKey key, OAuthKept why) => why == OAuthKept.Unsealed
        ? Error.Unavailable(LeveeErrors.ProviderCredentialUnavailable,
            $"{_provider.Name}'s consent for {key.Row.Connection} wasn't kept: the key ring couldn't seal its tokens, and its code is spent. The user consents again.")
        : Error.Unavailable(LeveeErrors.StoreUnavailable,
            $"{_provider.Name}'s consent for {key.Row.Connection} may not have been kept: its store didn't answer, and its code is spent. The user consents again.");

    public async Task<Result<OAuthConsentRequest>> BeginAsync(OAuthGrant grant, CancellationToken ct)
    {
        const string action = "begin";
        var call = AmbientOperation.Current as OperationContext;
        _services.GetService<ProviderDev>()?.HoldReal(_provider, action);
        if (_services.GetService<ProviderDev>() is { } dev && (dev.InProcess(_provider) || dev.Captures(_provider)))
        {
            throw new InvalidOperationException(ProviderDevChecks.GrantStoodIn.Format(_provider.Name, action, $"DevUses.{dev.Way(_provider)}"));
        }
        if (call is null || !call.DeclaresWrite)
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.BeginOutsideAWrite.Format(_provider.Name,
                call is null ? "outside any operation's handler" : $"from {call.Descriptor.Name}, which doesn't declare Effects.Write"));
        }
        if (grant.Slot is null)
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.BeginBeforeSaved.Format(_provider.Name, grant.Root?.Name ?? "the connection"));
        }
        // Made by this operation and flushed is begun too: the attempt is written in this operation's transaction, and goes with the row.
        var key = Key(grant, action, call, madeHere: true);
        var client = Client();
        if (client.AuthorizeEndpoint is not { } authorize)
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.AuthorizeUnregistered.Format(_provider.Name));
        }
        if (!Authorizes(authorize))
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.AuthorizeCleartext.Format(_provider.Name, ClientCredentials.Shown(authorize)));
        }
        var state = Random();
        var verifier = Random();
        var id = Guid.CreateVersion7(_time.GetUtcNow());
        // Microseconds, as the store keeps it: the until the verifier is sealed under is the one read back.
        var ends = _time.GetUtcNow() + _options.AttemptLifetime;
        var until = new DateTimeOffset(ends.UtcTicks - ends.UtcTicks % 10, TimeSpan.Zero);
        var redirect = client.RedirectUri.OriginalString;
        ct.ThrowIfCancellationRequested();
        if (!await Grants.BeginAttemptAsync(key, id, OAuthGrants.StateDigest(state), client.ClientId, redirect, verifier, until, call, ct))
        {
            return Error.Conflict(LeveeErrors.ProviderConsentSuperseded,
                $"{_provider.Name}'s consent for {key.Row.Connection} wasn't begun: the connection was removed, or given another grant, after this operation loaded it.");
        }
        var challenge = Base64Url(System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return new OAuthConsentRequest(AuthorizeRequest(authorize, client.ClientId, redirect, state, challenge), state, client.RedirectUri, call.Scope.Key ?? "", until)
        {
            Holder = call.Scope.Consenting ? call.Scope.Holder : null,
        };
    }

    /// <summary>
    /// The authorization request (RFC 6749 §4.1.1, RFC 7636 §4.3): the endpoint as written, its own query kept, then Levee's
    /// parameters and the vendor's, each form-encoded; the redirect URI as the code's exchange names it again.
    /// </summary>
    private Uri AuthorizeRequest(Uri authorize, string clientId, string redirect, string state, string challenge)
    {
        var written = new StringBuilder(authorize.OriginalString);
        if (authorize.Query.Length <= 1 && !authorize.OriginalString.EndsWith('?'))
        {
            written.Append('?');
        }
        void Add(string name, string value)
        {
            if (written[^1] is not ('?' or '&'))
            {
                written.Append('&');
            }
            written.Append(Uri.EscapeDataString(name)).Append('=').Append(Uri.EscapeDataString(value));
        }
        Add("response_type", "code");
        Add("client_id", clientId);
        Add("redirect_uri", redirect);
        if (_options.Scope is { } scope)
        {
            Add("scope", scope);
        }
        Add("state", state);
        Add("code_challenge", challenge);
        Add("code_challenge_method", "S256");
        foreach (var (name, value) in _options.Parameters)
        {
            Add(name, value);
        }
        return new Uri(written.ToString(), UriKind.Absolute);
    }

    public async Task<Result<Unit>> FinishAsync(OAuthConsentCallback callback, CancellationToken ct)
    {
        var call = Consenting("finish");
        if (call.Scope.Consenting)
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.PendingRequired.Format(call.Descriptor.Name, _provider.Name, "FinishAsync"));
        }
        var taken = await TakeAsync(callback, staged: false, call, ct);
        return taken.IsSuccess ? await ExchangeAsync(taken.Value.Key, taken.Value.Begun, taken.Value.Client, taken.Value.RedirectUri, callback.Code, taken.Value.Verifier, call)
            : taken.Error;
    }

    public async Task<Result<PendingConsent>> FinishPendingAsync(OAuthConsentCallback callback, CancellationToken ct)
    {
        var call = Consenting("finish");
        if (!call.DeclaresWrite)
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.PendingOutsideAWrite.Format(_provider.Name, call.Descriptor.Name));
        }
        var taken = await TakeAsync(callback, staged: true, call, ct);
        return taken.IsSuccess ? await StageAsync(taken.Value.Key, taken.Value.Begun, taken.Value.Client, taken.Value.RedirectUri, callback.Code, taken.Value.Verifier, call)
            : taken.Error;
    }

    /// <summary>A callback's attempt, taken and its code recorded spent with a turn: what its exchange needs, or why nothing was taken.</summary>
    private sealed record Taken(OAuthGrantKey Key, OAuthConsentBegun Begun, AuthorizationCodeClient Client, string RedirectUri, string Verifier);

    private async Task<Result<Taken>> TakeAsync(OAuthConsentCallback callback, bool staged, OperationContext call, CancellationToken ct)
    {
        const string action = "finish";
        ArgumentException.ThrowIfNullOrWhiteSpace(callback.State);
        ArgumentException.ThrowIfNullOrWhiteSpace(callback.Code);
        if (callback.Scope != (call.Scope.Key ?? ""))
        {
            return Unknown("it names another scope than the one it's sent in");
        }
        if (callback.Holder != (call.Scope.Consenting ? call.Scope.Holder : null))
        {
            return Unknown(callback.Holder is null ? "it was begun for no holder, and is finished for one" : "it was begun for another holder than the one it's finished for");
        }
        ct.ThrowIfCancellationRequested();
        var untilDue = call.Deadline - _time.GetUtcNow();
        if (untilDue < TimeSpan.Zero)
        {
            return ProviderCall.DeadlinePassed(_provider.Name, action);
        }
        // Nothing is spent until the attempt is taken: the lookup is the caller's, bounded by its deadline and the store's time.
        var byDeadline = untilDue <= OAuthGrants.StoreTimeout;
        var bound = byDeadline ? untilDue!.Value : OAuthGrants.StoreTimeout;
        (OAuthAttemptFound Found, string? Verifier, SealedOutcome Opened)? read;
        try
        {
            using var timer = new CancellationTokenSource(bound, _time);
            using var lookup = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token);
            read = await Grants.ReadAttemptAsync(_owner.Name, callback.State, call, lookup.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return byDeadline
                ? ProviderCall.DeadlinePassed(_provider.Name, action)
                : Error.Unavailable(LeveeErrors.StoreUnavailable,
                    $"{_provider.Name}'s consent wasn't finished: its store didn't answer the attempt's lookup in time. Nothing was spent; the same callback may be tried again.");
        }
        if (read is not { } waiting)
        {
            return Unknown("none of the caller's waits for it here");
        }
        var key = OAuthGrantKey.Of(_owner.Name, waiting.Found.Row, waiting.Found.RowHolder);
        if (call.Scope.Consenting)
        {
            ConsentingFor(call, key.Holder, action, key.Row.Connection);
        }
        else if (HeldOpen.Refusal(call.Scope, key.Holder) is { } elsewhere)
        {
            throw new InvalidOperationException(SealedChecks.OpenedByAnotherHolder.Format($"{_provider.Name} {action}", $"{key.Row.Connection}'s OAuth grant", elsewhere));
        }
        if (waiting.Verifier is not { } verifier)
        {
            // Nothing is taken yet: the attempt waits for a key ring that answers, or for its end.
            return Unopened(waiting.Opened, key, action) ?? Unavailable(key, action, "its attempt's verifier didn't open");
        }
        var client = Client();
        if (client.ClientId != waiting.Found.ClientId || client.RedirectUri.OriginalString != waiting.Found.RedirectUri)
        {
            ProviderCall.AttemptMoved(_log, _provider.Name, key.Row.Connection);
            return Unknown("the app's client or redirect URI at the vendor changed since it was begun");
        }
        ct.ThrowIfCancellationRequested();
        if (call.Deadline is { } spendBy && _time.GetUtcNow() > spendBy)
        {
            return ProviderCall.DeadlinePassed(_provider.Name, action);
        }
        // From here the code may be recorded spent: the spend and its exchange run whatever the caller does now.
        OAuthAttemptFinished finished;
        try
        {
            using var store = new CancellationTokenSource(OAuthGrants.StoreTimeout);
            finished = await Grants.FinishAttemptAsync(key, waiting.Found, callback.Code, staged, call, store.Token);
        }
        catch (OperationCanceledException)
        {
            return StoreSilent(key);
        }
        return finished switch
        {
            OAuthAttemptFinished.Taken taken => new Taken(key, taken.Begun, client, waiting.Found.RedirectUri, verifier),
            OAuthAttemptFinished.Busy => Error.Unavailable(LeveeErrors.StoreUnavailable,
                $"{_provider.Name}'s consent wasn't finished: its attempt is held by another request (its connection begun again, or another callback). Nothing was spent; the same callback may be tried again."),
            _ => Unknown("it ended, was begun again, its connection was disconnected or changed hands, or another callback finished it"),
        };

        Error Unknown(string why) => Error.NotFound(LeveeErrors.ProviderConsentUnknown,
            $"{_provider.Name}'s consent wasn't finished: no attempt of this caller's waits for that callback ({why}). Nothing was spent; begin again.");
    }

    /// <summary>The operation deciding on <paramref name="pending"/>: the one that finished it, a write, for this provider's grant.</summary>
    private OperationContext Deciding(PendingConsent pending, string action)
    {
        var call = AmbientOperation.Current as OperationContext;
        if (call is null || !call.DeclaresWrite)
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.PendingOutsideAWrite.Format(_provider.Name,
                call is null ? "outside any operation's handler" : call.Descriptor.Name));
        }
        HoldPending(pending, action, call);
        return call;
    }

    /// <summary>
    /// <paramref name="pending"/> held to what it's for: this provider's grants, the operation that finished it, and (for its
    /// read) the action that reads who consented.
    /// </summary>
    public void HoldPending(PendingConsent pending, ProviderAction action, OperationContext? call)
    {
        if (!action.ReadsWhoConsented)
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.PendingToAnotherAction.Format(_provider.Name, action.Name, pending.Key.Row.Connection));
        }
        HoldPending(pending, action.Name, call);
    }

    private void HoldPending(PendingConsent pending, string action, OperationContext? call)
    {
        if (pending.Key.Provider != _owner.Name)
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.PendingOfAnother.Format(_provider.Name, action, pending.Key.Row.Connection, pending.Key.Provider));
        }
        if (call?.Unit is not { } unit || !ReferenceEquals(pending.Unit, unit))
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.PendingElsewhere.Format(_provider.Name, action, pending.Key.Row.Connection));
        }
    }

    public Task<Result<ConsentGeneration>> ConfirmAsync(PendingConsent pending, CancellationToken ct) => ConfirmAsync(pending, null, ct);

    public Task<Result<ConsentGeneration>> ConfirmContinuingAsync(PendingConsent pending, ConsentGeneration replaced, CancellationToken ct)
    {
        if (!replaced.Of(pending.Key, _owner.Name))
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.ContinuesAnotherGrant.Format(_provider.Name, pending.Key.Row.Connection));
        }
        return ConfirmAsync(pending, replaced.Value, ct);
    }

    private async Task<Result<ConsentGeneration>> ConfirmAsync(PendingConsent pending, long? continues, CancellationToken ct)
    {
        var call = Deciding(pending, "confirm");
        using (await pending.EnterAsync(ct))
        {
            if (pending.State is PendingState.Confirmed or PendingState.Rejected)
            {
                throw new InvalidOperationException(AuthorizationCodeChecks.PendingDecidedTwice.Format(_provider.Name, pending.Key.Row.Connection,
                    pending.State == PendingState.Confirmed ? "confirmed" : "rejected, or its confirm refused"));
            }
            var confirmed = await Grants.ConfirmAsync(pending, continues, call, ct);
            switch (confirmed)
            {
                case OAuthConfirmed.Confirmed:
                    pending.State = PendingState.Confirmed;
                    return pending.Generation;
                case OAuthConfirmed.Discontinued:
                    return Error.Conflict(LeveeErrors.ProviderConsentDiscontinued,
                        $"{_provider.Name}'s consent for {pending.Key.Row.Connection} wasn't confirmed: it was declared to continue consent {continues}, and that isn't "
                        + "the consent standing (the connection was disconnected, its grant retired, it was never consented to, or another consent stands). "
                        + "Nothing changed, and it still waits. Fix: confirm it with ConfirmAsync(pending, ct), whose poll cursors start afresh, or reject it; "
                        + "declare a continuation only of the generation the app kept with this connection's account.");
                default:
                    pending.State = PendingState.Rejected;
                    return Error.Conflict(LeveeErrors.ProviderConsentSuperseded,
                        $"{_provider.Name}'s consent for {pending.Key.Row.Connection} wasn't confirmed: a newer consent, a disconnect or a rejection came since it was "
                        + "finished, its lifetime passed, or its row was given another holder. The consent that stood still stands; the user consents again.");
            }
        }
    }

    public async Task RejectAsync(PendingConsent pending, CancellationToken ct)
    {
        var call = Deciding(pending, "reject");
        using (await pending.EnterAsync(ct))
        {
            if (pending.State is PendingState.Confirmed or PendingState.Rejected)
            {
                return;
            }
            pending.State = PendingState.Rejected;
            await Grants.RejectAsync(pending, call);
        }
    }

    public async Task<ConsentGeneration> GenerationAsync(OAuthGrant grant, CancellationToken ct)
    {
        const string action = "generation";
        var call = AmbientOperation.Current as OperationContext;
        if (grant.Slot is not { } slot)
        {
            throw new InvalidOperationException(OAuthGrantChecks.GrantBeforeSaved.Format(_provider.Name, action, grant.Root?.Name ?? "a connection"));
        }
        if (call?.Unit is not { } unit || !ReferenceEquals(grant.LoadedBy, unit))
        {
            throw new InvalidOperationException(OAuthGrantChecks.GrantOutsideItsOperation.Format(_provider.Name, action, slot.Connection));
        }
        if (call.Scope.Consenting)
        {
            ConsentingFor(call, grant.Holder, action, slot.Connection);
        }
        try
        {
            return await Grants.GenerationAsync(grant.Key(_owner.Name), call, ct);
        }
        catch (TimeoutException e)
        {
            // The store's silence as nothing else maps it (a database's own failure is the unit's to map): the handler that lets it go answers it.
            throw new OperationFailedException(Error.Unavailable(LeveeErrors.StoreUnavailable,
                $"{_provider.Name}'s consent for {slot.Connection} wasn't read: its store didn't answer."), e);
        }
    }

    /// <summary>A pending consent's access token, for a read of who consented: had now, or why not.</summary>
    public async Task<Result<string>> StagedAsync(PendingConsent pending, OperationContext call, string action, CancellationToken ct)
    {
        (OAuthToken? Access, SealedOutcome Opened) staged;
        try
        {
            using var store = new CancellationTokenSource(OAuthGrants.StoreTimeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, store.Token);
            staged = await Grants.StagedAsync(pending, call, linked.Token);
        }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException or System.Data.Common.DbException && !ct.IsCancellationRequested)
        {
            return StoreSilent(pending.Key, action, "its store didn't answer whether its pending consent's token may be sent in time");
        }
        if (staged.Access is { } access)
        {
            return access.Value;
        }
        return staged.Opened == SealedOutcome.Opened
            ? Superseded(pending.Key, action)
            : Unopened(staged.Opened, pending.Key, action) ?? Unavailable(pending.Key, action, "its token didn't open");
    }

    /// <summary>Whether a pending consent still waits as its read is handed to the wire.</summary>
    public async Task<OAuthHanded> StagedHandsAsync(PendingConsent pending, OperationContext call, CancellationToken ct) =>
        await Grants.StagedHandsAsync(pending, call, ct) ? OAuthHanded.Stands : OAuthHanded.Superseded;

    private static string Random() => Base64Url(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public Task DisconnectAsync(OAuthGrant grant, CancellationToken ct)
    {
        const string action = "disconnect";
        var call = AmbientOperation.Current as OperationContext;
        if (call is null || !call.DeclaresWrite)
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.DisconnectOutsideAWrite.Format(_provider.Name,
                call is null ? "outside any operation's handler" : $"from {call.Descriptor.Name}, which doesn't declare Effects.Write"));
        }
        if (grant.Slot is not { } slot)
        {
            throw new InvalidOperationException(OAuthGrantChecks.GrantBeforeSaved.Format(_provider.Name, action, grant.Root?.Name ?? "a connection"));
        }
        if (call.Unit is not { } unit || !ReferenceEquals(grant.LoadedBy, unit))
        {
            throw new InvalidOperationException(OAuthGrantChecks.GrantOutsideItsOperation.Format(_provider.Name, action, slot.Connection));
        }
        if (call.Scope.Consenting)
        {
            ConsentingFor(call, grant.Holder, action, slot.Connection);
        }
        return Grants.DisconnectAsync(grant.Key(_owner.Name), call, ct);
    }

    private static ProviderRequest Request<TForm>(AuthorizationCodeClient client, TForm form)
        where TForm : notnull
    {
        var request = ProviderRequest.PostFormTo(TokenEndpointPath.Written(client.TokenEndpoint)
            ?? throw new System.Diagnostics.UnreachableException("Client() refuses an endpoint that can't be sent as written, before anything is spent."), form);
        return form switch
        {
            AuthorizationCodeForm { ClientId: null } or RefreshTokenForm { ClientId: null } => request.WithHeader("Authorization",
                // RFC 6749 §2.3.1: each form-encoded before they're joined, so a colon in either is the client's own.
                $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{FormEncoded(client.ClientId)}:{FormEncoded(client.Secret)}"))}"),
            _ => request,
        };
    }

    private static string FormEncoded(string text) => Uri.EscapeDataString(text).Replace("%20", "+", StringComparison.Ordinal);

    private OAuthIssued Issued(GrantAnswer answer) => new(new OAuthToken(answer.AccessToken), Lifetime(answer.ExpiresIn),
        answer.RefreshToken is { Length: > 0 } refresh ? new OAuthToken(refresh) : null, _time.GetTimestamp());

    /// <summary>
    /// The vendor's <c>expires_in</c> as it said it. One past a century is read as none stated (sent until refused): no token is
    /// renewed on that scale, and a clock adding a longer one overflows.
    /// </summary>
    private static TimeSpan? Lifetime(long? expiresIn) => expiresIn is { } seconds && seconds <= Unbounded ? TimeSpan.FromSeconds(seconds) : null;

    private const long Unbounded = 100L * 366 * 24 * 60 * 60;

    /// <summary>What a once marker of a send under this consent is keyed by: a reconnect to another account is another marker's.</summary>
    private static string Marker(OAuthGrantKey key, long generation) => $"{key.Connection}@{generation}";

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => TimeSpan.FromTicks(Math.Max(0, Math.Min(a.Ticks, b.Ticks)));

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private Error? Unopened(SealedOutcome opened, OAuthGrantKey key, string action) => opened switch
    {
        SealedOutcome.Opened => null,
        SealedOutcome.Unreachable => Logged(Error.Unavailable(LeveeErrors.ProviderCredentialUnavailable,
            $"{_provider.Name} {action} wasn't sent: the key ring couldn't reach the key {key.Row.Connection}'s grant is sealed under. It may be tried again."), key, action),
        _ => Logged(Error.Forbidden(LeveeErrors.ProviderCredentialUnreadable,
            $"{_provider.Name} {action} wasn't sent: {key.Row.Connection}'s grant doesn't open (its key gone from the ring, its ciphertext changed, or its database restored or renamed). The user consents again."), key, action),
    };

    private Error Logged(Error error, OAuthGrantKey key, string action)
    {
        ProviderCall.Unopened(_log, null, _provider.Name, action, key.Row.Connection, error.Code);
        return error;
    }

    private Error Required(OAuthGrantKey key, string action, string why) =>
        Error.Forbidden(LeveeErrors.ProviderConsentRequired, $"{_provider.Name} {action} wasn't sent: {key.Row.Connection}'s consent is {why}. The user consents again.");

    /// <summary>The consent changed during the call: after a 401 its answer stands, before one nothing was sent.</summary>
    private Result<GrantToken?> Changed(OAuthGrantKey key, string action, bool afterRefusal) =>
        afterRefusal ? Result<GrantToken?>.Success(null) : Superseded(key, action);

    private Error Superseded(OAuthGrantKey key, string action) =>
        Error.Conflict(LeveeErrors.ProviderConsentSuperseded,
            $"{_provider.Name} {action} wasn't sent: {key.Row.Connection}'s consent changed during the call, and nothing is sent under the new one.");

    private Error Unavailable(OAuthGrantKey key, string action, string why) =>
        Error.Unavailable(LeveeErrors.ProviderUnavailable, $"{_provider.Name} {action} wasn't sent for {key.Row.Connection}: {why}.");

    /// <summary>Levee's grant store, not the vendor, didn't answer: apart from <see cref="Unavailable"/>, so a vendor's outage is told from it.</summary>
    private Error StoreSilent(OAuthGrantKey key, string action, string why) =>
        Error.Unavailable(LeveeErrors.StoreUnavailable, $"{_provider.Name} {action} wasn't sent for {key.Row.Connection}: {why}.");

    private void Tell(OAuthGrant grant, OperationContext call, string action, SealedOutcome opened)
    {
        if (_services.GetService<CredentialOpeningsTold>() is not { } told || grant.Slot is not { } slot)
        {
            return;
        }
        told.Tell(new CredentialOpening(grant.Root!, slot.Schema, slot.Table, slot.Key, slot.Column,
            opened switch { SealedOutcome.Opened => CredentialOpened.Opened, SealedOutcome.Unreachable => CredentialOpened.Unavailable, _ => CredentialOpened.Unreadable },
            told.Time.GetUtcNow())
        {
            Operation = call.Descriptor, Scope = call.Scope, Caller = call.Principal, Provider = _provider.Name, Action = action,
        });
    }
}

/// <summary>
/// A token endpoint's transport, Levee's own: no connection reused, so none closes under a form already written and .NET's
/// handler never writes it again on another; no credentials, so no challenge is answered by sending it again; no redirect,
/// cookie or trace.
/// </summary>
internal static class GrantTransport
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<HttpMessageHandler, object> Made = [];

    public static HttpMessageHandler Make()
    {
        var made = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.Zero,
            Credentials = null,
            PreAuthenticate = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            ActivityHeadersPropagator = null,
        };
        Made.Add(made, Made);
        return made;
    }

    /// <summary>Whether <paramref name="transport"/> is Levee's own for a token endpoint.</summary>
    public static bool Is(HttpMessageHandler transport) => Made.TryGetValue(transport, out _);

    /// <summary>The key a test's fake wire of a token endpoint is registered under, in its place.</summary>
    public static string FakeKey(string endpoint) => $"Levee.Http.Grant:{endpoint}";

    /// <summary>A connection never made (its name unresolved, refused, its TLS handshake failed): nothing of the request was written.</summary>
    public static bool NeverConnected(Exception failure) =>
        failure is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError };
}

/// <summary>
/// A token endpoint as Levee exchanges a user's consent at it (RFC 6749 §4.1.3, §6): each exchange spends what it carries, so
/// each is sent once, never again past the wire. Its calls are logged and traced as <c>{provider}_authorization_code</c>.
/// </summary>
[Provider("authorization_code", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AuthorizationCodeEndpoint(ProviderClient<AuthorizationCodeEndpoint> endpoint)
{
    [ProviderAction("code", Acts.Reads)]
    [UnrepeatableAction]
    public Task<Result<GrantAnswer>> CodeAsync(ProviderRequest request, CancellationToken ct) => endpoint.SendAsync(request, Read, ct);

    [ProviderAction("refresh", Acts.Reads)]
    [UnrepeatableAction]
    public Task<Result<GrantAnswer>> RefreshAsync(ProviderRequest request, CancellationToken ct) => endpoint.SendAsync(request, Read, ct);

    private static Result<GrantAnswer> Read(ProviderReply reply) => reply.Status switch
    {
        HttpStatusCode.OK => reply.Read<GrantAnswer>().Bind(answer => answer switch
        {
            _ when !string.Equals(answer.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase) => reply.Unexpected("its token isn't a bearer token"),
            _ when string.IsNullOrWhiteSpace(answer.AccessToken) => reply.Unexpected("its token is empty"),
            { ExpiresIn: <= 0 } => reply.Unexpected("its token's lifetime is none"),
            _ => Result<GrantAnswer>.Success(answer),
        }),
        HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized => reply.Read<TokenEndpointRefusal>().Bind<GrantAnswer>(refusal => refusal.Error switch
        {
            "invalid_client" or "unauthorized_client" => reply.CredentialRefused($"the token endpoint refused the app's client, {refusal.Error}"),
            // The grant itself refused (a code used or ended, a refresh token revoked): told apart from the client refused.
            "invalid_grant" => Error.Forbidden(LeveeErrors.ProviderConsentRequired, "the token endpoint refused the grant, invalid_grant"),
            "invalid_scope" or "invalid_request" or "unsupported_grant_type" => reply.Unexpected($"it refused the exchange, {refusal.Error}"),
            _ => reply.Unexpected("a refusal RFC 6749 doesn't name"),
        }),
        _ => reply.Unexpected(),
    };
}

/// <summary>An authorization code's exchange (RFC 6749 §4.1.3, RFC 7636 §4.5): a null member is left out.</summary>
internal sealed record AuthorizationCodeForm(string GrantType, string Code, string RedirectUri, string? CodeVerifier, string? ClientId, string? ClientSecret)
{
    public override string ToString() => "an authorization code's exchange";
}

/// <summary>A refresh token's exchange (RFC 6749 §6): a null member is left out.</summary>
internal sealed record RefreshTokenForm(string GrantType, string RefreshToken, string? ClientId, string? ClientSecret)
{
    public override string ToString() => "a refresh token's exchange";
}

/// <summary>A token endpoint's answer to a grant's exchange (RFC 6749 §5.1): a refresh token where the vendor issued or rotated one.</summary>
internal sealed record GrantAnswer(string AccessToken, string TokenType, long? ExpiresIn = null, string? RefreshToken = null, string? Scope = null)
{
    public override string ToString() => "a token endpoint's answer";
}

/// <summary>What a provider's users' grants refuse: as the Host starts, and as a consent or a send is made.</summary>
internal static class AuthorizationCodeChecks
{
    private const string Area = "Vendor calls";

    public static readonly StartupCheck EndpointCleartext = new(Area,
        "{0}'s token endpoint is {1}, and the client's secret and every user's refresh token are sent to it: it's an absolute https address. "
        + "Fix: set the setting the AuthorizationCodeClient's token endpoint is read from to the vendor's https address, https://<your-vendor>/<your-token-path>.");

    public static readonly StartupCheck ResourceUnregistered = new(Area,
        "{0} authenticates by its users' grants, and its registration makes no https base address: their tokens go only to the vendor it was "
        + "registered for. Fix: set the provider's address where it's registered, AddLeveeProvider<YourApi, YourSettings>(settings => settings.Url), its setting https.");

    public static readonly StartupCheck Unmade = new(Area,
        "{0}'s authorization-code client couldn't be made from its settings: {1}. Fix: set the token endpoint, client id, secret and redirect URI "
        + "in the settings AddLeveeAuthorizationCode reads them from, new AuthorizationCodeClient(<yourSettings>.TokenUrl, <yourSettings>.ClientId, "
        + "<yourSettings>.ClientSecret, <yourSettings>.RedirectUrl).");

    public static readonly StartupCheck GrantsBeside = new(Area,
        "{0} is registered with both its users' grants (AddLeveeAuthorizationCode) and client credentials, so a send couldn't be told which "
        + "token it carries. Fix: one per provider; a second typed client, a provider of its own, for the vendor's calls made as the app.");

    public static readonly StartupCheck ShareBeside = new(Area,
        "{0} sends under another provider's users' grants (AddLeveeGrantOf) and is registered with {1} too, so a send couldn't be told which "
        + "credential it carries. Fix: one per provider; send the owner's grant with ProviderCredential.Granted(<yourConnection>.Grant), and give the vendor's calls made as the app a provider of their own.");

    public static readonly StartupCheck ShareOwnSelf = new(Area,
        "{0} is registered to send under its own users' grants by AddLeveeGrantOf, which names another provider's. Fix: register {0} with "
        + ".AddLeveeAuthorizationCode<YourSettings>(s => new AuthorizationCodeClient(...)), and AddLeveeGrantOf on each other host of the vendor.");

    public static readonly StartupCheck ShareOwnerUnregistered = new(Area,
        "{0} sends under {1}'s users' grants (AddLeveeGrantOf<{1}>), and {1} isn't a provider registered here. Fix: register it where its adapter "
        + "is set up, services.AddLeveeProvider<{1}, YourSettings>(settings => settings.<YourUrl>).AddLeveeAuthorizationCode<YourSettings>(s => new AuthorizationCodeClient(...)).");

    public static readonly StartupCheck ShareOwnerUngranted = new(Area,
        "{0} sends under {1}'s users' grants (AddLeveeGrantOf<{2}>), and {1} isn't registered with them. Fix: register {1}'s grants, "
        + ".AddLeveeAuthorizationCode<YourSettings>(s => new AuthorizationCodeClient(...)) on what AddLeveeProvider<{2}> returns.");

    public static readonly StartupCheck ShareChained = new(Area,
        "{0} sends under {1}'s users' grants, and {1} sends under another provider's itself: a grant has one owner, whose name keys it. "
        + "Fix: name the owner, the provider registered with AddLeveeAuthorizationCode, in every sharer's AddLeveeGrantOf.");

    public static readonly RunTimeCheck ConsentForAnotherRow = new(Area,
        "{0} consents for {4} (Holders = Holders.Consent), and asked {1} to {2} for {3}'s OAuth grant, {5}: a person consenting for a holder begins, finishes "
        + "and disconnects that holder's own grant alone. Fix: load the connection held by {4}, and begin its consent from it; a connection that isn't the "
        + "holder's is consented to by its own caller, or managed (Holders = Holders.Any).");

    public static readonly RunTimeCheck PendingRequired = new(Area,
        "{0} consents for a holder (Holders = Holders.Consent), and finished {1}'s consent with {2}, which keeps what the vendor answered at once: a holder's "
        + "consent is the app's to confirm before anything is sent under it. Fix: finish it pending, var pending = await <yourAuthorizationCode>.FinishPendingAsync(<yourCallback>, ct), "
        + "then await <yourAuthorizationCode>.ConfirmAsync(pending, ct) in the same handler once the app has checked it.");

    public static readonly RunTimeCheck PendingOutsideAWrite = new(Area,
        "{0}'s pending consent was finished or decided on from {1}, which doesn't declare Effects.Write, and its confirm commits with the operation's own write. "
        + "Fix: declare the callback's operation Effects = Effects.Write | Effects.External, and finish, confirm and reject in its handler.");

    public static readonly RunTimeCheck PendingToAnotherAction = new(Area,
        "{0} {1} was sent with the token of {2}'s pending consent, which goes only to the reads of who consented. Fix: mark each such read "
        + "[ProviderAction(\"<your-action>\", Acts.Reads, ReadsWhoConsented = true)] and send the pending consent with them alone; send everything else once it's confirmed.");

    public static readonly RunTimeCheck PendingOfAnother = new(Area,
        "{0} {1} was sent with the token of {2}'s pending consent at {3}, which is another provider's grant. Fix: read who consented with {3}'s own action, "
        + "or a provider sharing its grant (AddLeveeGrantOf<YourOwnerApi>()).");

    public static readonly RunTimeCheck PendingElsewhere = new(Area,
        "{0} {1} was handed {2}'s pending consent outside the operation that finished it. Fix: read who consented, then confirm or reject it, in the handler "
        + "that called FinishPendingAsync; keep what you learned, never the pending consent.");

    public static readonly RunTimeCheck PendingReadTwice = new(Area,
        "{0} {1} was sent with the token of {2}'s pending consent, and {3}: each read of who consented is sent once, before the app decides on it. "
        + "Fix: send each read once, keep what it answered, and confirm or reject after them.");

    public static readonly RunTimeCheck ContinuesAnotherGrant = new(Area,
        "{0}'s pending consent for {1} was confirmed as continuing a generation of another grant (another provider's, row's, or a grant made again on the row): "
        + "a consent continues only the one it replaces on its own grant. Fix: pass the ConsentGeneration the app kept with this connection's account "
        + "(ConsentGeneration.Parse of what it stored when it last confirmed or read it), or ConfirmAsync(pending, ct) where it kept none.");

    public static readonly RunTimeCheck PendingDecidedTwice = new(Area,
        "{0}'s pending consent for {1} was confirmed after it was {2}: a pending consent is decided on once. Fix: confirm or reject it once, in the handler that finished it.");

    public static readonly RunTimeCheck IdentityNotARead = new(Area,
        "{0}.{1} reads who consented (ReadsWhoConsented = true) and acts as Acts.{2}, and a pending consent's token is sent only to a read, before the app "
        + "decides on it. Fix: [ProviderAction(\"<your-action>\", Acts.Reads, ReadsWhoConsented = true)] on the vendor's read of its own user.");

    public static readonly RunTimeCheck OriginMoved = new(Area,
        "{0}'s token endpoint was at {1} as the Host started, and its settings now put it at {2}: the client's secret and every user's code and refresh "
        + "token would go there. Fix: keep the token endpoint's origin as the Host started with it, and restart the Host to move it.");

    public static readonly RunTimeCheck TransportUnheld = new(Area,
        "{0}'s exchanges went through {1}, which isn't Levee's own transport for a token endpoint: one that reuses a connection, or answers a "
        + "challenge, may write a refresh token twice. Fix: leave the token endpoint's transport to Levee; a test fakes it with AddLeveeVendorWire(\"{0}\").");

    public static readonly RunTimeCheck ConsentOutsideExternal = new(Area,
        "{0}'s consent was exchanged {1}: it spends the user's code at the vendor. Fix: exchange it from the handler of the callback's operation, "
        + "declared Effects.External, through the adapter's port.");

    public static readonly RunTimeCheck BeginOutsideAWrite = new(Area,
        "{0}'s consent was begun {1}, and its attempt is written in the operation's own transaction. Fix: begin it from the operation that "
        + "starts connecting (Effects.Write), return await <yourAuthorizationCode>.BeginAsync(<yourConnection>.Grant, ct) through the adapter's port.");

    public static readonly RunTimeCheck BeginBeforeSaved = new(Area,
        "{0}'s consent was begun for {1}'s OAuth grant before the connection was saved, so no row names it yet. Fix: load the connection "
        + "and begin from the operation that does, or flush the one it made first, await <yourFlush>.FlushAsync(ct).");

    public static readonly RunTimeCheck AuthorizeUnregistered = new(Area,
        "{0}'s consent was begun, and its AuthorizationCodeClient names no authorization endpoint for Levee to send the user to. Fix: make the "
        + "client with it, new AuthorizationCodeClient(<yourSettings>.AuthorizeUrl, <yourSettings>.TokenUrl, <yourSettings>.ClientId, "
        + "<yourSettings>.ClientSecret, <yourSettings>.RedirectUrl).");

    public static readonly StartupCheck AuthorizeCleartext = new(Area,
        "{0}'s authorization endpoint is {1}, and a consent's state and the user's sign-in at the vendor go through it: it's an absolute https "
        + "address with no fragment, its query naming none of response_type, client_id, redirect_uri, scope, state, code_challenge, code_challenge_method. "
        + "Fix: set the setting the AuthorizationCodeClient's authorization endpoint is read from to the vendor's, https://<your-vendor>/<your-authorize-path>.");

    public static readonly StartupCheck CallbackShared = new(Area,
        "{0} and {1} name the same redirect URI path, {2}, so a consent's callback couldn't be told which provider's it is. Fix: give each "
        + "provider a callback of its own, https://<your-app>/<your-provider>/callback, and map each with MapLeveeConsent.");

    public static readonly RunTimeCheck DisconnectOutsideAWrite = new(Area,
        "{0}'s grant was disconnected {1}, and a disconnect is written in the operation's own transaction. Fix: disconnect it from an operation "
        + "that writes (Effects.Write), the one that replaces the connection's grant or removes the connection.");

    public static readonly RunTimeCheck GrantMissing = new(Area,
        "{0} {1} carries no OAuth grant, and {0} authenticates by its users' grants. Fix: send it WithCredential(ProviderCredential.Granted(<yourConnection>.Grant)), "
        + "the connection loaded by the operation that sends.");

    public static readonly RunTimeCheck GrantUnregistered = new(Area,
        "{0} {1} carries an OAuth grant, and {0} isn't registered to send with one. Fix: register it .AddLeveeAuthorizationCode<YourSettings>(s => new AuthorizationCodeClient(...)) "
        + "on what AddLeveeProvider returns.");

    public static readonly RunTimeCheck CredentialOfItsOwn = new(Area,
        "{0} {1} carries a credential of its own beside its OAuth grant (an Authorization header by WithHeader): the grant's token is Levee's to send. "
        + "Fix: send the request without it.");
}

/// <summary>Each provider's authorization-code client as a Host starts: read from the app's settings, its token endpoint held to https.</summary>
internal sealed partial class AuthorizationCodeAtStart : ILeveeStartCheck
{
    public static readonly AuthorizationCodeAtStart Instance = new();

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "Every provider's problem is named at once, none in words it may not repeat.")]
    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var problems = new List<string>();
        var callbacks = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var registered in services.GetServices<AuthorizationCodeRegistration>())
        {
            try
            {
                var grants = services.GetRequiredKeyedService<ProviderGrants>(registered.ClientName);
                if (grants.Missing is { } missing)
                {
                    LogMissing(services.GetRequiredService<ILoggerFactory>().CreateLogger("Levee.Http"), missing);
                }
                if (grants.Callback is { } callback && !callbacks.TryAdd(callback, grants.Provider))
                {
                    problems.Add(AuthorizationCodeChecks.CallbackShared.Format(callbacks[callback], grants.Provider, callback));
                }
            }
            catch (ClientCredentialsRefused refused)
            {
                problems.Add(refused.Message);
            }
            catch (ArgumentException e) when (e.ParamName is "tokenEndpoint" or "clientId" or "clientSecret" or "redirectUri")
            {
                problems.Add(AuthorizationCodeChecks.Unmade.Format(registered.Provider, $"its {e.ParamName} is empty"));
            }
            catch (Exception e)
            {
                problems.Add(AuthorizationCodeChecks.Unmade.Format(registered.Provider, $"making it threw {e.GetType().Name}"));
            }
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }

    [LoggerMessage(LogLevel.Warning, "{Missing} In Development the Host starts without it, and every consent is refused with this until it's set.")]
    private static partial void LogMissing(ILogger logger, string missing);
}

/// <summary>That a provider authenticates by its users' grants: what refuses a second registration, and a client of another kind.</summary>
internal sealed record AuthorizationCodeRegistration(string ClientName, string Provider);

/// <summary>That a provider sends under another's users' grants (<c>AddLeveeGrantOf</c>): what refuses a credential of its own.</summary>
internal sealed record GrantShareRegistration(string ClientName, string Provider, Type Owner);

/// <summary>Each provider sharing another's grants as a Host starts: its owner registered with them, itself no owner's sharer, its address https.</summary>
internal sealed class GrantShareAtStart : ILeveeStartCheck
{
    public static readonly GrantShareAtStart Instance = new();

    /// <summary>The owner's grants a sharer sends under: refused where the owner isn't registered with them, or shares another's itself.</summary>
    public static ProviderGrants Owner(IServiceProvider services, ProviderRegistration sharer, Type owner)
    {
        var registered = services.GetServices<ProviderRegistration>().FirstOrDefault(p => p.Client == owner)
            ?? throw new ClientCredentialsRefused(AuthorizationCodeChecks.ShareOwnerUnregistered.Format(sharer.Name, owner.Name));
        if (services.GetServices<GrantShareRegistration>().Any(r => r.ClientName == registered.ClientName))
        {
            throw new ClientCredentialsRefused(AuthorizationCodeChecks.ShareChained.Format(sharer.Name, registered.Name));
        }
        if (!services.GetServices<AuthorizationCodeRegistration>().Any(r => r.ClientName == registered.ClientName))
        {
            throw new ClientCredentialsRefused(AuthorizationCodeChecks.ShareOwnerUngranted.Format(sharer.Name, registered.Name, owner.Name));
        }
        return services.GetRequiredKeyedService<ProviderGrants>(registered.ClientName);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "Every provider's problem is named at once, none in words it may not repeat.")]
    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var problems = new List<string>();
        foreach (var sharing in services.GetServices<GrantShareRegistration>())
        {
            try
            {
                _ = services.GetRequiredKeyedService<ProviderGrants>(sharing.ClientName);
            }
            catch (ClientCredentialsRefused refused)
            {
                problems.Add(refused.Message);
            }
            catch (Exception e)
            {
                // The owner's own problem is the owner's start check's to name.
                if (e is not ArgumentException)
                {
                    problems.Add(AuthorizationCodeChecks.Unmade.Format(sharing.Provider, $"making it threw {e.GetType().Name}"));
                }
            }
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }
}

/// <summary>
/// Levee's start checks (and <see cref="StartedChecks"/>) run where a provider keeps its users' grants, whether or not the
/// unit of work's package runs them too: whichever runner starts first runs them, once.
/// </summary>
internal sealed class ProviderStartChecks(IServiceProvider services) : Microsoft.Extensions.Hosting.IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken) => StartChecks.RunAsync(services, cancellationToken);

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => StartedChecks.RunAsync(services);

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
