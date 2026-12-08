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
    public AuthorizationCodeClient(Uri tokenEndpoint, string clientId, string clientSecret, Uri redirectUri)
    {
        ArgumentNullException.ThrowIfNull(tokenEndpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientSecret);
        ArgumentNullException.ThrowIfNull(redirectUri);
        // The code's exchange names it as the authorization request did, absolute; a client that can't is refused before a code is spent on it.
        if (!redirectUri.IsAbsoluteUri)
        {
            throw new ArgumentException($"The redirect URI {redirectUri} isn't absolute, and a code's exchange names it as the authorization request did. "
                + "Fix: set it to the absolute URI your authorization requests send, https://<your-app>/<your-callback>.", nameof(redirectUri));
        }
        TokenEndpoint = tokenEndpoint;
        ClientId = clientId;
        Secret = clientSecret;
        RedirectUri = redirectUri;
    }

    /// <summary>The vendor's token endpoint, absolute and https: <c>https://auth.acme.example/oauth/token</c>.</summary>
    public Uri TokenEndpoint { get; }

    /// <summary>The app's client id at the vendor.</summary>
    public string ClientId { get; }

    /// <summary>Where the vendor sends the user back with a code, as the authorization request named it: absolute.</summary>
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

    internal AuthorizationCodeOptions Checked(string provider)
    {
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
    Shape = "An OAuthGrant on the connection aggregate (Grant = OAuthGrant.New() as it's made); the provider registered .AddLeveeAuthorizationCode<YourSettings>(s => new AuthorizationCodeClient(s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl)); the adapter takes AuthorizationCode<YourApi>: ConsentAsync(connection.Grant, code, ct, verifier) from the callback's External operation, DisconnectAsync(connection.Grant, ct) before the grant's replaced or its row removed; actions send WithCredential(ProviderCredential.Granted(connection.Grant)). Never a refresh token or code exchanged by hand (LEVEE150, LEVEE151).",
    Index = "a user's consent: `OAuthGrant` on the connection, `AddLeveeAuthorizationCode`, `ProviderCredential.Granted`",
    Doc = "docs/connections.md#A user's consent")]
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
    /// Forgets <paramref name="grant"/>'s tokens in the operation's own transaction, so it commits, or rolls back, with the
    /// operation's write: before the connection's grant is replaced or its row removed, which the save refuses otherwise.
    /// </summary>
    public Task DisconnectAsync(OAuthGrant grant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(grant);
        return _grants.DisconnectAsync(grant, ct);
    }
}

/// <summary>A token Levee had for a send: under which consent and issuance, and what a once marker of it is keyed by.</summary>
internal sealed record GrantToken(OAuthToken Access, long Generation, long Issuance, string Marker);

/// <summary>
/// A provider's users' grants, as its sends and its adapter's consents have them: every read and refresh through Levee's
/// store (<see cref="OAuthGrants"/>), each exchange through the token endpoint's own pipeline, which no handler or
/// configuration of the app's reaches.
/// </summary>
internal sealed class ProviderGrants
{
    private readonly ProviderRegistration _provider;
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
        _endpoint = endpoint;
        _options = options;
        _services = services;
        _client = () => client(services);
        var made = _client();
        if (made.TokenEndpoint is not { IsAbsoluteUri: true } address || address.Scheme != Uri.UriSchemeHttps)
        {
            throw new ClientCredentialsRefused(AuthorizationCodeChecks.EndpointCleartext.Format(provider.Name, ClientCredentials.Shown(made.TokenEndpoint)));
        }
        _origin = ProviderClientCredentials.OriginOf(address);
        Resource = provider.Address?.Invoke(services) is { IsAbsoluteUri: true } registered && registered.Scheme == Uri.UriSchemeHttps
            ? registered
            : throw new ClientCredentialsRefused(AuthorizationCodeChecks.ResourceUnregistered.Format(provider.Name));
        _time = services.GetRequiredService<TimeProvider>();
        _log = services.GetRequiredService<ILoggerFactory>().CreateLogger("Levee.Http");
        _exchanges = new(Exchanges);
    }

    public string Provider => _provider.Name;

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
        var client = _client();
        if (client.TokenEndpoint is not { IsAbsoluteUri: true } address || address.Scheme != Uri.UriSchemeHttps || !ProviderSnapshot.OnOrigin(address, _origin))
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.OriginMoved.Format(_provider.Name, ClientCredentials.Shown(_origin), ClientCredentials.Shown(client.TokenEndpoint)));
        }
        return client;
    }

    /// <summary>
    /// The grant's key for a send or a consent: loaded by this operation's unit, from a row it didn't make, in a scope that
    /// keeps grants.
    /// </summary>
    public OAuthGrantKey Key(OAuthGrant grant, string action, OperationContext? call)
    {
        if (grant.Slot is not { } slot)
        {
            throw new InvalidOperationException(OAuthGrantChecks.GrantBeforeSaved.Format(_provider.Name, action, grant.Root?.Name ?? "a connection"));
        }
        if (call?.Unit is not { } unit || !ReferenceEquals(grant.LoadedBy, unit))
        {
            throw new InvalidOperationException(OAuthGrantChecks.GrantOutsideItsOperation.Format(_provider.Name, action, slot.Connection));
        }
        if (SealedHere.In(unit, slot))
        {
            throw new InvalidOperationException(OAuthGrantChecks.GrantWhereItWasMade.Format(_provider.Name, action, slot.Connection));
        }
        return grant.Key(_provider.Name);
    }

    /// <summary>
    /// The token a send carries. A call's first (<paramref name="refused"/> null) reads the grant, and refreshes it where it
    /// isn't usable; after the vendor's 401, the refused issuance is what's refreshed, never read again. Every step after the
    /// first read is under that read's consent: a consent changed meanwhile sends nothing more, and a refused one answers
    /// null, the first send's answer standing. Bounded by the provider's total timeout as a whole.
    /// </summary>
    public async Task<Result<GrantToken?>> HaveAsync(OAuthGrant grant, OAuthGrantKey key, OperationContext call, GrantToken? refused, string action, CancellationToken ct)
    {
        var started = _time.GetTimestamp();
        var budget = _provider.Options.TotalTimeout;
        TimeSpan Left() => budget - _time.GetElapsedTime(started);
        OAuthGrantRead pinned;
        if (refused is null)
        {
            using var reading = Within(Left(), ct);
            try
            {
                pinned = await Grants.ReadAsync(key, call, reading.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Unavailable(key, action, "its store didn't answer the grant's read in time");
            }
            if (pinned.Access is not null || pinned.Opened != SealedOutcome.Opened)
            {
                Tell(grant, call, action, pinned.Opened);
            }
            if (Unopened(pinned.Opened, key, action) is { } unopened)
            {
                return unopened;
            }
            if (pinned.State is OAuthGrantState.None or OAuthGrantState.Spent)
            {
                return Required(key, action, pinned.State == OAuthGrantState.None ? "not consented to, or disconnected" : "spent");
            }
            // A grant read mid-refresh waits for it: the refresh may be another call's after a 401 to this very token.
            if (pinned is { State: OAuthGrantState.Connected, Access: { } access } && pinned.Usable(_time, _options.ExpirySkew))
            {
                return new GrantToken(access, pinned.Generation, pinned.Issuance, Marker(key, pinned.Generation));
            }
        }
        else
        {
            pinned = new OAuthGrantRead(key, refused.Generation, refused.Issuance, OAuthGrantState.Connected, null, null, started, SealedOutcome.Opened);
        }
        // Whether the call's first send was refused: kept apart from the issuance pinned, which a newer one may replace.
        var afterRefusal = refused is not null;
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
            OAuthRefresh found;
            // Never the caller's token: a begin may claim, and a claim cancelled at its commit would be one no one ends.
            using (var store = new CancellationTokenSource(Min(Left(), OAuthGrants.StoreTimeout)))
            {
                try
                {
                    found = await Grants.BeginRefreshAsync(pinned, Lease, call, store.Token, refused: refused is not null);
                }
                catch (Exception e) when (e is OperationCanceledException or TimeoutException or System.Data.Common.DbException)
                {
                    // A claim may have committed with its answer lost: nothing is sent under it, and its lease runs out to spent.
                    return Unavailable(key, action, "its store didn't answer a refresh's claim in time");
                }
            }
            switch (found)
            {
                case OAuthRefresh.Claimed { Claim: var claim }:
                    return await RefreshAsync(grant, key, claim, client, call, action, afterRefusal);
                case OAuthRefresh.Unopened { Opened: var opened }:
                    Tell(grant, call, action, opened);
                    return Unopened(opened, key, action) ?? Unavailable(key, action, "its refresh token didn't open");
                case OAuthRefresh.Newer { Read: var newer }:
                    Tell(grant, call, action, newer.Opened);
                    if (Unopened(newer.Opened, key, action) is { } closed)
                    {
                        return closed;
                    }
                    if (newer is { Access: { } access } && newer.Usable(_time, newer.Refreshable ? _options.ExpirySkew : TimeSpan.Zero))
                    {
                        return new GrantToken(access, newer.Generation, newer.Issuance, Marker(key, newer.Generation));
                    }
                    pinned = newer;
                    refused = null;
                    continue;
                case OAuthRefresh.InFlight when Left() > TimeSpan.Zero:
                    await Task.Delay(Min(wait, Left()), _time, ct);
                    wait = Min(wait * 2, TimeSpan.FromSeconds(1));
                    continue;
                case OAuthRefresh.InFlight:
                    continue;
                case OAuthRefresh.Changed:
                    return Changed(key, action, afterRefusal);
                default:
                    return afterRefusal ? Result<GrantToken?>.Success(null) : Required(key, action, "spent, or disconnected");
            }
        }
    }

    /// <summary>
    /// A claimed refresh, exchanged and ended on no caller's time: a caller that stops waiting never leaves its refresh token
    /// spent. Put back unsent only where nothing of it was written to a connection, or the wire's own answer refused the
    /// client, which is judged before the grant; anything else handed over is spent, never sent again. What it had is sent
    /// only while the consent it was claimed under stands.
    /// </summary>
    private async Task<Result<GrantToken?>> RefreshAsync(OAuthGrant grant, OAuthGrantKey key, OAuthRefreshClaim claim, AuthorizationCodeClient client, OperationContext call,
        string action, bool afterRefusal)
    {
        var seen = new WireSeen();
        var form = new RefreshTokenForm("refresh_token", claim.Refresh.Value,
            _options.Authentication == TokenEndpointAuthentication.Body ? client.ClientId : null,
            _options.Authentication == TokenEndpointAuthentication.Body ? client.Secret : null);
        Result<GrantAnswer> answer;
        try
        {
            answer = await _exchanges.Value.RefreshAsync(Request(client, form).Watched(seen), CancellationToken.None);
        }
        catch
        {
            await Grants.EndRefreshAsync(claim, seen.Reached ? OAuthRefreshOutcome.Spent : OAuthRefreshOutcome.Unsent, null, call);
            throw;
        }
        if (answer.IsSuccess)
        {
            var issued = Issued(answer.Value);
            if (await Grants.EndRefreshAsync(claim, OAuthRefreshOutcome.Refreshed, issued, call) == OAuthRefreshEnd.Changed)
            {
                return Changed(key, action, afterRefusal);
            }
            // Measured from its answer: one ended while its write was kept is none to send.
            if (issued.Lifetime is { } lifetime && lifetime - _time.GetElapsedTime(issued.AnsweredAt) <= TimeSpan.Zero)
            {
                return Unavailable(key, action, "the token its refresh had ended before it could be sent");
            }
            // Its issuance isn't known here, and isn't needed: a 401 to a token just had is the call's answer.
            return new GrantToken(issued.Access, claim.Generation, -1, Marker(key, claim.Generation));
        }
        var clientRefused = answer.Error.Code == LeveeErrors.ProviderCredentialRefused && seen.Status is 400 or 401;
        var unsent = !seen.Reached || clientRefused;
        await Grants.EndRefreshAsync(claim, unsent ? OAuthRefreshOutcome.Unsent : OAuthRefreshOutcome.Spent, null, call);
        return unsent ? answer.Error : Required(key, action, "spent: its refresh may have reached the vendor with no answer that could be kept, or the vendor refused it");
    }

    public async Task<Result<Unit>> ConsentAsync(OAuthGrant grant, string code, string? verifier, CancellationToken ct)
    {
        const string action = "consent";
        var call = AmbientOperation.Current as OperationContext;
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
        var key = Key(grant, action, call);
        var client = Client();
        ct.ThrowIfCancellationRequested();
        // Before the code is recorded spent: a job past its deadline sends nothing, and spends nothing either.
        if (call.Deadline is { } due && _time.GetUtcNow() > due)
        {
            return ProviderCall.DeadlinePassed(_provider.Name, action);
        }
        long? turn;
        try
        {
            using var store = new CancellationTokenSource(OAuthGrants.StoreTimeout);
            turn = await Grants.BeginConsentAsync(key, code, call, store.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Error.Unavailable(LeveeErrors.ProviderUnavailable,
                $"{_provider.Name}'s consent for {key.Row.Connection} wasn't taken: its store didn't answer in time, and the code may be recorded spent.");
        }
        if (turn is not { } taken)
        {
            return Error.Conflict(LeveeErrors.ProviderConsentSuperseded, $"{_provider.Name}'s consent for {key.Row.Connection} wasn't taken: its code was delivered before, and exchanged then.");
        }
        var form = new AuthorizationCodeForm("authorization_code", code, client.RedirectUri.AbsoluteUri, verifier,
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
        return await Grants.EndConsentAsync(key, taken, Issued(answer.Value), call)
            ? Unit.Value
            : Error.Conflict(LeveeErrors.ProviderConsentSuperseded,
                $"{_provider.Name}'s consent for {key.Row.Connection} wasn't kept: a newer consent or a disconnect came while it was exchanged, or its store didn't answer.");
    }

    public Task DisconnectAsync(OAuthGrant grant, CancellationToken ct)
    {
        const string action = "disconnect";
        var call = AmbientOperation.Current as OperationContext;
        if (call is null || !call.Descriptor.Effects.HasFlag(Effects.Write))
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
        return Grants.DisconnectAsync(grant.Key(_provider.Name), call, ct);
    }

    private static ProviderRequest Request<TForm>(AuthorizationCodeClient client, TForm form)
        where TForm : notnull
    {
        // An endpoint at its origin's root is the base address itself.
        var request = ProviderRequest.PostForm(client.TokenEndpoint.PathAndQuery.TrimStart('/') is { Length: > 0 } under ? under : ".", form);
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

    private static CancellationTokenSource Within(TimeSpan left, CancellationToken ct)
    {
        var within = CancellationTokenSource.CreateLinkedTokenSource(ct);
        within.CancelAfter(Min(left, OAuthGrants.StoreTimeout));
        return within;
    }

    private Error? Unopened(SealedOutcome opened, OAuthGrantKey key, string action) => opened switch
    {
        SealedOutcome.Opened => null,
        SealedOutcome.Unreachable => Logged(Error.Unavailable(LeveeErrors.ProviderCredentialUnavailable,
            $"{_provider.Name} {action} wasn't sent: the key ring couldn't reach the key {key.Row.Connection}'s grant is sealed under. It may be tried again."), key, action),
        _ => Logged(Error.Forbidden(LeveeErrors.ProviderCredentialUnreadable,
            $"{_provider.Name} {action} wasn't sent: {key.Row.Connection}'s grant doesn't open (its key gone from the ring, or its ciphertext changed). The user consents again."), key, action),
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
internal sealed record GrantAnswer(string AccessToken, string TokenType, long? ExpiresIn = null, string? RefreshToken = null)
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
        + "registered for. Fix: set the provider's address where it's registered, AddLeveeProvider<<YourApi>, <YourSettings>>(settings => settings.Url), its setting https.");

    public static readonly StartupCheck Unmade = new(Area,
        "{0}'s authorization-code client couldn't be made from its settings: {1}. Fix: set the token endpoint, client id, secret and redirect URI "
        + "in the settings AddLeveeAuthorizationCode reads them from, new AuthorizationCodeClient(<yourSettings>.TokenUrl, <yourSettings>.ClientId, "
        + "<yourSettings>.ClientSecret, <yourSettings>.RedirectUrl).");

    public static readonly StartupCheck GrantsBeside = new(Area,
        "{0} is registered with both its users' grants (AddLeveeAuthorizationCode) and client credentials, so a send couldn't be told which "
        + "token it carries. Fix: one per provider; a second typed client, a provider of its own, for the vendor's calls made as the app.");

    public static readonly RunTimeCheck OriginMoved = new(Area,
        "{0}'s token endpoint was at {1} as the Host started, and its settings now put it at {2}: the client's secret and every user's code and refresh "
        + "token would go there. Fix: keep the token endpoint's origin as the Host started with it, and restart the Host to move it.");

    public static readonly RunTimeCheck TransportUnheld = new(Area,
        "{0}'s exchanges went through {1}, which isn't Levee's own transport for a token endpoint: one that reuses a connection, or answers a "
        + "challenge, may write a refresh token twice. Fix: leave the token endpoint's transport to Levee; a test fakes it with AddLeveeVendorWire(\"{0}\").");

    public static readonly RunTimeCheck ConsentOutsideExternal = new(Area,
        "{0}'s consent was exchanged {1}: it spends the user's code at the vendor. Fix: exchange it from the handler of the callback's operation, "
        + "declared Effects.External, through the adapter's port.");

    public static readonly RunTimeCheck DisconnectOutsideAWrite = new(Area,
        "{0}'s grant was disconnected {1}, and a disconnect is written in the operation's own transaction. Fix: disconnect it from an operation "
        + "that writes (Effects.Write), the one that replaces the connection's grant or removes the connection.");

    public static readonly RunTimeCheck GrantMissing = new(Area,
        "{0} {1} carries no OAuth grant, and {0} authenticates by its users' grants. Fix: send it WithCredential(ProviderCredential.Granted(<yourConnection>.Grant)), "
        + "the connection loaded by the operation that sends.");

    public static readonly RunTimeCheck GrantUnregistered = new(Area,
        "{0} {1} carries an OAuth grant, and {0} isn't registered to send with one. Fix: register it .AddLeveeAuthorizationCode<<YourSettings>>(s => new AuthorizationCodeClient(...)) "
        + "on what AddLeveeProvider returns.");

    public static readonly RunTimeCheck CredentialOfItsOwn = new(Area,
        "{0} {1} carries a credential of its own beside its OAuth grant (an Authorization header by WithHeader): the grant's token is Levee's to send. "
        + "Fix: send the request without it.");
}

/// <summary>Each provider's authorization-code client as a Host starts: read from the app's settings, its token endpoint held to https.</summary>
internal sealed class AuthorizationCodeAtStart : IStartCheck
{
    public static readonly AuthorizationCodeAtStart Instance = new();

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "Every provider's problem is named at once, none in words it may not repeat.")]
    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var problems = new List<string>();
        foreach (var registered in services.GetServices<AuthorizationCodeRegistration>())
        {
            try
            {
                _ = services.GetRequiredKeyedService<ProviderGrants>(registered.ClientName);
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
}

/// <summary>That a provider authenticates by its users' grants: what refuses a second registration, and a client of another kind.</summary>
internal sealed record AuthorizationCodeRegistration(string ClientName, string Provider);

/// <summary>
/// Levee's start checks run where a provider keeps its users' grants, whether or not the unit of work's package runs them
/// too: whichever runner starts first runs them, once.
/// </summary>
internal sealed class ProviderStartChecks(IServiceProvider services) : Microsoft.Extensions.Hosting.IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken) => StartChecks.RunAsync(services, cancellationToken);

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
