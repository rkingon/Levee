using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;

namespace Levee.Identity;

/// <summary>
/// Under <c>dotnet levee dev</c>, Levee's dev provider in place of every external scheme's provider: composed only where
/// dev handed the Host its collector and the Host runs in Development, and only for a Host that declares external logins.
/// Nothing else of sign-in changes: each scheme's own handler runs, its claim mapping, its real callback and everything
/// after it, only its provider is this process, reached by no network.
/// </summary>
internal static class DevSignInComposition
{
    /// <summary>The setting naming the schemes that stay the real provider under dev.</summary>
    public const string RealSetting = "Identity:Dev:Real";

    public static void Add(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, SignInMethods methods,
        Func<string, string?> variable)
    {
        var collector = variable(DevShapes.CollectorVariable);
        var token = variable(DevShapes.TokenVariable);
        if (string.IsNullOrEmpty(collector) && string.IsNullOrEmpty(token))
        {
            return;
        }
        // Handed outside Development, or half handed, the Host refuses to start, whether or not it has a unit of work of its own.
        DevSinks.Register(services, variable, provider => provider.GetService<IHostEnvironment>()?.EnvironmentName);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, StartChecksHost>());
        if (!environment.IsDevelopment() || string.IsNullOrEmpty(token) || !DevShapes.Loopback(collector))
        {
            return;
        }
        // Before the external logins are asked for: a Host signing in by password alone is still served at the public URL, its issuer held there.
        var served = DevPublicUrl.Of(variable(DevShapes.PublicUrlVariable));
        if (served is not null)
        {
            services.AddSingleton(served);
            StartChecks.Add(services, DevPublicAtStart.Instance);
        }
        if (!methods.ExternalDeclared)
        {
            return;
        }
        HashSet<string> real = [.. configuration.GetSection(RealSetting).GetChildren().Select(c => c.Value).OfType<string>().Where(v => v.Length > 0)];
        services.AddSingleton(provider => new DevSignIn(real, configuration, provider.GetRequiredService<IOptions<AuthenticationOptions>>(),
            provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ILogger<DevSignIn>>()) { Served = served });
        services.TryAddSingleton(_ => new DevSignInCollector(new Uri(collector!), token));
        services.AddScoped<DevAccounts>();
        // The options pipeline's own last step before validation, whichever factory honours it; one that doesn't, the start check refuses.
        services.AddTransient(typeof(IPostConfigureOptions<>), typeof(DevStandIn<>));
        // A challenge's properties are seen here whatever events the scheme's handler is given: the app's service, decorated where it answers.
        // By its place, the last: the one registration may be in the collection more than once.
        var at = Enumerable.Range(0, services.Count).Last(i => services[i].ServiceType == typeof(IAuthenticationService) && !services[i].IsKeyedService);
        var authentication = services[at];
        services[at] = new ServiceDescriptor(typeof(IAuthenticationService), provider => new DevChallenges(
            provider.GetRequiredKeyedService<IAuthenticationService>(Under), provider.GetRequiredService<DevSignIn>(), provider.GetRequiredService<LeveeIdentityOptions>()),
            authentication.Lifetime);
        // Levee's own observer, where it's what is wrapped, wrapped as one that no longer records: the one added over this does.
        services.Add(LeveeEvidence.Keyed(authentication, Under,
            services.FirstOrDefault(d => d.ServiceType == typeof(EvidenceRegistration))?.ImplementationInstance as EvidenceRegistration));
        services.AddTransient<IStartupFilter, DevSignInRedirects>();
        StartChecks.Add(services, DevSignInAtStart.Instance);
    }

    /// <summary>The key the app's authentication service is registered again under, as it was, for dev's to decorate.</summary>
    internal const string Under = "Levee.DevSignIn.Under";
}

/// <summary>Who a stood-in provider says signed in: the subject its logins are kept by, and what else it says of them.</summary>
internal sealed record DevIdentity(string Subject, string? Email, string? Name, IReadOnlyList<KeyValuePair<string, string>> Claims)
{
    /// <summary>An arm's <c>as</c>: an email (its subject the email, lower-cased), or a subject alone.</summary>
    public static DevIdentity Of(string given) => given.Contains('@', StringComparison.Ordinal)
        ? new(given.ToLowerInvariant(), given, given[..given.IndexOf('@', StringComparison.Ordinal)], [])
        : new(given, null, given, []);

    public string Shown => Email is null || string.Equals(Email, Subject, StringComparison.OrdinalIgnoreCase) ? Email ?? Subject : $"{Email} ({Subject})";

    /// <summary>The same person, claims and all: the record's own equality compares its claims by reference.</summary>
    public bool Same(DevIdentity other) => Subject == other.Subject && Email == other.Email && Name == other.Name && Claims.SequenceEqual(other.Claims);
}

/// <summary>A challenge Levee's authentication service saw for a stood-in scheme, which the rewrite of its redirect requires.</summary>
/// <param name="Link">Adding a login to the account signed in (SignInManager's <c>XsrfId</c>), which never takes an armed identity.</param>
/// <param name="WebClient">The web's client whose sign-in this is, from the authorize request the challenge returns to.</param>
/// <param name="SendsTo">
/// Where that authorize request sends the browser on, as a policy's source the page's form must be allowed to reach: a web's
/// callback origin, a native app's scheme or its link's origin.
/// </param>
/// <param name="Return">The page's own <c>returnUrl</c>, a path of the Host's: where the sign-in goes once it's answered.</param>
internal sealed record DevChallenge(string Scheme, bool Link, string? WebClient, string? SendsTo, string? Return = null);

/// <summary>A challenge the browser was sent to the picker with: what the handler asked for, as it asked it.</summary>
internal sealed record DevPending(string Scheme, string Client, string RedirectUri, string? State, string? Nonce, string? Challenge, string? Method,
    string Binding, bool Link, string? WebClient, string? SendsTo, DateTimeOffset Expires)
{
    /// <summary>The recent identities the page offered, as it offered them: a pick names one by its place here.</summary>
    public IReadOnlyList<DevIdentity> Recent { get; init; } = [];

    /// <summary>The people the app declares, as the page offered them: a choice names one by its place here.</summary>
    public IReadOnlyList<DevIdentity> People { get; init; } = [];

    /// <summary>The app's accounts holding a login of the scheme, as the page offered them (<see cref="DevAccounts"/>).</summary>
    public IReadOnlyList<DevIdentity> Accounts { get; init; } = [];

    /// <summary>Whether the page has offered its choices, which a choice's place then names.</summary>
    public bool Offered { get; init; }

    /// <summary>Who the challenge said is expected (<c>login_hint</c>), the page's email filled with it: only ever a prefill.</summary>
    public string? Hint { get; init; }

    /// <summary>Where the sign-in goes once it's answered (<see cref="DevChallenge.Return"/>).</summary>
    public string? Return { get; init; }
}

/// <summary>A challenge answered by approval, kept for the browser that holds its binding: the way back to where it was going.</summary>
internal sealed record DevApproved(string Binding, string? Return, DateTimeOffset Expires);

internal sealed record DevCode(string Scheme, string Client, string RedirectUri, string? Challenge, string? Method, string? Nonce, DevIdentity Identity,
    DateTimeOffset Expires);

internal sealed record DevToken(string Scheme, string Client, DevIdentity Identity, DateTimeOffset Expires);

/// <summary>What a stood-in scheme's challenge must carry: its client, its callback, and the issuer its tokens name.</summary>
internal sealed record DevExpected(string Client, string Callback, string Issuer);

/// <summary>
/// Levee's dev provider: one signing key per process, the challenges sent to its picker, the codes and access tokens it
/// issued, each short-lived, single-use where the protocol says so, and bounded, and the identities picked lately. Its
/// endpoints are under <see cref="Marker"/>'s host, which no resolver answers: only <see cref="Wire"/> reaches them.
/// </summary>
internal sealed partial class DevSignIn : IDisposable
{
    /// <summary>The provider's host: <c>.invalid</c>, so nothing but this process's own wire ever answers it.</summary>
    public const string Host = "sign-in.levee.invalid";

    /// <summary>The client id and secret a stood-in scheme is given where the app's are unset: nothing to keep in a <c>.env</c>.</summary>
    public const string Client = "levee-dev";

    private const string Secret = "levee-dev";

    internal const int Most = 256;

    internal const int MostClaims = 32;

    internal const int Longest = 256;

    internal const int LongestValue = 1024;

    private const int RecentKept = 8;

    private static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(10);

    /// <summary>What a person's own claims can't say: the protocol's, and what the page's fields say.</summary>
    internal static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "sub", "id", "iss", "aud", "exp", "iat", "nbf", "nonce", "at_hash", "c_hash", "azp", "auth_time", "jti", "email", "name",
    };

    private readonly IReadOnlySet<string> _real;
    private readonly IConfiguration _configuration;
    private readonly IOptions<AuthenticationOptions> _authentication;
    private readonly TimeProvider _time;
    private readonly ILogger<DevSignIn> _log;
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsaSecurityKey _signing;
    private readonly ConcurrentDictionary<string, DevExpected> _expected = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DevPending> _pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DevApproved> _approved = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DevCode> _codes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DevToken> _tokens = new(StringComparer.Ordinal);
    private readonly Lock _recentGate = new();
    private readonly ConcurrentDictionary<(string Scheme, string Subject), DevIdentity> _answered = new();
    private readonly List<DevIdentity> _recent = [];

    public DevSignIn(IReadOnlySet<string> real, IConfiguration configuration, IOptions<AuthenticationOptions> authentication, TimeProvider time, ILogger<DevSignIn> log)
    {
        _real = real;
        _configuration = configuration;
        _authentication = authentication;
        _time = time;
        _log = log;
        _signing = new ECDsaSecurityKey(_key) { KeyId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)) };
        Wire = new DevSignInWire(this);
    }

    /// <summary>The in-process transport every stood-in handler's backchannel goes through: discovery, keys, token, userinfo.</summary>
    public HttpMessageHandler Wire { get; }

    public IReadOnlySet<string> Real => _real;

    /// <summary>The people the Host's settings declare now, and what of them it can't sign in.</summary>
    public (IReadOnlyList<DevIdentity> People, IReadOnlyList<string> Problems) People() => DevPeople.Read(_configuration);

    /// <summary>
    /// Whether a login of <paramref name="scheme"/> is a person the Host declares, as this provider signed them in: an account
    /// the app's fixtures mean to exist, so one no account holds yet is made at once, never asked "new here?".
    /// </summary>
    public bool Declares(string scheme, string providerKey) => StandsIn(scheme) && People().People.Any(p => p.Subject == providerKey);

    public static string Marker(string scheme, string what) => $"http://{Host}/{Uri.EscapeDataString(scheme)}/{what}";

    /// <summary>Whether the dev provider stands in for <paramref name="scheme"/>: every scheme but those the setting names real.</summary>
    public bool StandsIn(string scheme) => !_real.Contains(scheme);

    /// <summary>The external schemes added at start (Identity's mark: a display name), as the composition declared them.</summary>
    public IEnumerable<AuthenticationSchemeBuilder> External => _authentication.Value.Schemes.Where(s => OfferedSchemes.Offers(s.DisplayName));

    private bool StandsInAtStart(string name) => StandsIn(name) && External.Any(s => s.Name == name);

    public void Expect(string scheme, string client, string callback, string issuer) => _expected[scheme] = new(client, callback, issuer);

    /// <summary>
    /// What <see cref="StandIn(string?, RemoteAuthenticationOptions)"/> gave each options instance it stood in, by the instance:
    /// a monitor's and a snapshot's of one scheme are two, each given its own.
    /// </summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<RemoteAuthenticationOptions, Installed> _installed = new();

    private sealed record Installed(HttpClient Backchannel, object? Discovery);

    public DevExpected? Expected(string scheme) => _expected.GetValueOrDefault(scheme);

    /// <summary>
    /// A start scheme's options made to reach this provider, as they're post-configured: a scheme the setting names real, one
    /// added without a display name, and a supplied one (whose options Levee builds itself) are left as they are.
    /// </summary>
    public void StandIn(string? name, RemoteAuthenticationOptions options)
    {
        if (name is null || !StandsInAtStart(name))
        {
            return;
        }
        switch (options)
        {
            case OpenIdConnectOptions oidc:
                StandIn(name, oidc);
                break;
            case OAuthOptions oauth:
                StandIn(name, oauth);
                break;
        }
    }

    private void StandIn(string name, OAuthOptions o)
    {
        if (string.IsNullOrEmpty(o.ClientId))
        {
            o.ClientId = Client;
        }
        // Never the app's: it's sent nowhere but this process, and needn't be set at all.
        o.ClientSecret = Secret;
        o.AuthorizationEndpoint = Marker(name, "authorize");
        o.TokenEndpoint = Marker(name, "token");
        o.UserInformationEndpoint = Marker(name, "userinfo");
        o.BackchannelHttpHandler = null;
        o.Backchannel = Backchannel(o.BackchannelTimeout);
        _installed.AddOrUpdate(o, new(o.Backchannel, null));
        Lax(o.CorrelationCookie);
    }

    private void StandIn(string name, OpenIdConnectOptions o)
    {
        if (string.IsNullOrEmpty(o.ClientId))
        {
            o.ClientId = Client;
        }
        o.ClientSecret = Secret;
        var client = Backchannel(o.BackchannelTimeout);
        o.BackchannelHttpHandler = null;
        o.Backchannel = client;
        o.Configuration = null;
        o.MetadataAddress = Marker(name, ".well-known/openid-configuration");
        o.RequireHttpsMetadata = false;
        o.ConfigurationManager = Discovery(o.MetadataAddress, client);
        _installed.AddOrUpdate(o, new(client, o.ConfigurationManager));
        Code(o);
        Lax(o.CorrelationCookie);
        Lax(o.NonceCookie);
    }

    /// <summary>
    /// Whether <paramref name="options"/>, a stood-in scheme's as its handler is handed them, reach this provider alone and as
    /// it answers (<see cref="Unlike"/>).
    /// </summary>
    public bool StoodIn(string name, RemoteAuthenticationOptions options) => Unlike(name, options) is null;

    /// <summary>
    /// What of <paramref name="options"/>, a stood-in scheme's as its handler is handed them, isn't what this provider gave
    /// them or answers, or null: its endpoints, and the backchannel and discovery it installed in that instance; and, for
    /// OpenID Connect, the flow it speaks (a code, by query, asked for by a redirect, never pushed), and tokens it issues to
    /// the client the challenge names that the handler's audience check takes.
    /// </summary>
    public string? Unlike(string name, RemoteAuthenticationOptions options)
    {
        if (!_installed.TryGetValue(options, out var installed) || !ReferenceEquals(options.Backchannel, installed.Backchannel))
        {
            return "their backchannel isn't the one it gave them";
        }
        switch (options)
        {
            case OpenIdConnectOptions oidc:
                if (!ReferenceEquals(oidc.ConfigurationManager, installed.Discovery) || oidc.Configuration is not null
                    || oidc.MetadataAddress != Marker(name, ".well-known/openid-configuration"))
                {
                    return "their discovery isn't the one it gave them";
                }
                if (oidc.ResponseType != OpenIdConnectResponseType.Code || oidc.ResponseMode != OpenIdConnectResponseMode.Query)
                {
                    return $"they ask for a response of type {oidc.ResponseType} by {oidc.ResponseMode}, where it answers a code, by query";
                }
                if (oidc.AuthenticationMethod != OpenIdConnectRedirectBehavior.RedirectGet)
                {
                    return $"they send the authorization request by {oidc.AuthenticationMethod}, where it's asked by a redirect (RedirectGet)";
                }
                if (oidc.PushedAuthorizationBehavior == PushedAuthorizationBehavior.Require)
                {
                    return "they require pushed authorization, which it doesn't offer";
                }
                // The handler's own audience check, as it would run on a token issued to the client: its validator, its trailing
                // slash. A validator that took none, asked without a token, still does: who signs in, whose claims this token
                // can't carry, is the callback's to judge.
                Exception refused;
                try
                {
                    // Each probe on a copy, as the handler validates on one: a validator may change what it's handed.
                    Validators.ValidateAudience([oidc.ClientId!], Issued(name, oidc), oidc.TokenValidationParameters.Clone());
                    return null;
                }
                catch (Exception e)
                {
                    refused = e;
                }
                try
                {
                    Validators.ValidateAudience([oidc.ClientId!], null, oidc.TokenValidationParameters.Clone());
                    return null;
                }
                catch (Exception e) when (e is SecurityTokenException or ArgumentException)
                {
                    return $"the tokens it issues to their client ({oidc.ClientId}) fail their audience check ({(refused is SecurityTokenException or ArgumentException ? refused : e).Message})";
                }
            case OAuthOptions oauth:
                return oauth.AuthorizationEndpoint == Marker(name, "authorize") && oauth.TokenEndpoint == Marker(name, "token")
                    && oauth.UserInformationEndpoint == Marker(name, "userinfo") ? null : "their endpoints aren't the ones it gave them";
            default:
                return "they're neither OAuth 2.0's nor OpenID Connect's";
        }
    }

    /// <summary>
    /// What the picker holds a stood-in scheme's challenge to, from its options as its handler is handed them, once they're
    /// known to reach this provider: their client, their callback, and the issuer its tokens name (the one the app wrote, so
    /// an issuer validator of its own still holds; the provider's marker where it wrote none).
    /// </summary>
    public void Hold(string name, RemoteAuthenticationOptions options)
    {
        switch (options)
        {
            case OpenIdConnectOptions oidc:
                Expect(name, oidc.ClientId!, oidc.CallbackPath, string.IsNullOrEmpty(oidc.Authority) ? Marker(name, "") : oidc.Authority);
                break;
            case OAuthOptions oauth:
                Expect(name, oauth.ClientId, oauth.CallbackPath, Marker(name, ""));
                break;
        }
    }

    /// <summary>The one flow the dev provider speaks: the code, by a redirect, with PKCE, sent back by a GET.</summary>
    internal static void Code(OpenIdConnectOptions o)
    {
        o.ResponseType = OpenIdConnectResponseType.Code;
        o.ResponseMode = OpenIdConnectResponseMode.Query;
        o.AuthenticationMethod = OpenIdConnectRedirectBehavior.RedirectGet;
        o.UsePkce = true;
        o.PushedAuthorizationBehavior = PushedAuthorizationBehavior.Disable;
        var validation = o.TokenValidationParameters;
        // The framework's own post-configuration takes the audience from the client id the app set, which may have been none.
        if (string.IsNullOrEmpty(validation.ValidAudience) && !(validation.ValidAudiences?.Any() ?? false))
        {
            validation.ValidAudience = o.ClientId;
        }
    }

    // The picker sends the browser back by a top-level GET on the Host's own origin, over http as dev serves it.
    private static void Lax(CookieBuilder cookie)
    {
        cookie.SameSite = SameSiteMode.Lax;
        cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    }

    public HttpClient Backchannel(TimeSpan timeout) => new(Wire, disposeHandler: false) { Timeout = timeout };

    public static ConfigurationManager<OpenIdConnectConfiguration> Discovery(string metadata, HttpClient client) =>
        new(metadata, new OpenIdConnectConfigurationRetriever(), new HttpDocumentRetriever(client) { RequireHttps = false });

    /// <summary>
    /// The redirect a stood-in handler answered a challenge with, sent to the picker instead: only for a challenge Levee's
    /// authentication service marked, its scheme's, asking for what that scheme's handler asks (its client, its callback on
    /// this origin exactly, a code by query). Anything else is sent to the picker's refusal, with no handle made.
    /// </summary>
    public void Rewrite(HttpContext http)
    {
        var response = http.Response;
        if (response.StatusCode is not (StatusCodes.Status301MovedPermanently or StatusCodes.Status302Found or StatusCodes.Status303SeeOther or StatusCodes.Status307TemporaryRedirect)
            || !Uri.TryCreate(response.Headers.Location.ToString(), UriKind.Absolute, out var to)
            || !string.Equals(to.Host, Host, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        var root = http.Features.Get<IAuthenticationFeature>()?.OriginalPathBase ?? http.Request.PathBase;
        var picker = root.Add(IdentityEndpoints.Paths(http).DevSignIn);
        if (Refusal(http, to) is { } why)
        {
            LogRefused(_log, to.GetLeftPart(UriPartial.Path), why.ToString());
            response.Headers.Location = picker + "/refused?why=" + why;
            return;
        }
        var mark = (DevChallenge)http.Items[typeof(DevChallenge)]!;
        var query = QueryHelpers.ParseQuery(to.Query);
        var now = _time.GetUtcNow();
        var handle = Random();
        var pending = new DevPending(mark.Scheme, query["client_id"]!, query["redirect_uri"]!, One(query, "state"), One(query, "nonce"),
            One(query, "code_challenge"), One(query, "code_challenge_method"), Random(), mark.Link, mark.WebClient, mark.SendsTo, now + PendingLifetime)
        {
            Hint = One(query, "login_hint") is { Length: > 0 and <= Longest } hint ? hint : null,
            Return = mark.Return,
        };
        Keep(_pending, handle, pending, p => p.Expires, now);
        // Said where dev prints the Host's lines, so the code needn't be read off a phone.
        if (Served is not null && !pending.Link)
        {
            var code = Code(pending);
            LogAwaiting(_log, pending.Scheme, code[..4] + "-" + code[4..]);
        }
        response.Cookies.Append(BindingCookie(handle), pending.Binding, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = http.Request.IsHttps,
            Path = picker + "/" + handle,
            IsEssential = true,
            MaxAge = PendingLifetime,
        });
        response.Headers.Location = picker + "/" + handle;
    }

    /// <summary>Why the picker refuses a challenge's redirect, each the page's to say.</summary>
    internal enum Refused
    {
        Unmarked,
        Host,
        Scheme,
        Client,
        Callback,
        Flow,
        Expired,
        Unbound,
        Origin,
    }

    private Refused? Refusal(HttpContext http, Uri to)
    {
        if (http.Items[typeof(DevChallenge)] is not DevChallenge mark)
        {
            return Refused.Unmarked;
        }
        if (!Reaches(http.Request.Host))
        {
            return Refused.Host;
        }
        var segments = to.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments is not [var scheme, "authorize"] || Uri.UnescapeDataString(scheme) != mark.Scheme || Expected(mark.Scheme) is not { } expected)
        {
            return Refused.Scheme;
        }
        var query = QueryHelpers.ParseQuery(to.Query);
        if (One(query, "client_id") != expected.Client)
        {
            return Refused.Client;
        }
        var request = http.Request;
        var root = http.Features.Get<IAuthenticationFeature>()?.OriginalPathBase ?? request.PathBase;
        if (One(query, "redirect_uri") != request.Scheme + Uri.SchemeDelimiter + request.Host + root + expected.Callback)
        {
            return Refused.Callback;
        }
        return One(query, "response_type") == OpenIdConnectResponseType.Code && One(query, "response_mode") is null or OpenIdConnectResponseMode.Query
            ? null : Refused.Flow;
    }

    /// <summary>
    /// A name only this machine answers: <c>localhost</c>, a name under it, or a loopback address. The Host listens on
    /// loopback, so any other name reaching it is one an attacker rebound to it.
    /// </summary>
    internal static bool LocalHost(HostString host) =>
        host.Host is { Length: > 0 } name
        && (string.Equals(name, "localhost", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || IPAddress.TryParse(name.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));

    /// <summary>The public URL dev serves the Host at, where it names one: every sign-in is then answered by approval alone.</summary>
    public DevPublicUrl? Served { get; init; }

    /// <summary>Whether a request at <paramref name="host"/> is answered: this machine's name, or the public URL's own.</summary>
    public bool Reaches(HostString host) => LocalHost(host) || Served?.Answers(host) == true;

    /// <summary>
    /// The code the page shows for a challenge it answers by approval, which <c>dotnet levee dev signin --challenge</c> names:
    /// derived from its binding, so only the browser holding the challenge's cookie is shown it.
    /// </summary>
    internal static string Code(DevPending pending)
    {
        const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(pending.Binding), "Levee dev sign-in challenge"u8);
        return string.Concat(hash.Take(DevSignInArm.CodeLength).Select(b => Letters[b % Letters.Length]));
    }

    internal static string BindingCookie(string handle) => ".Levee.DevSignIn." + handle;

    /// <summary>
    /// Keeps <paramref name="handle"/>'s challenge as answered by approval, for as long as it was pending: a phone's browser may
    /// hold the redirect to the app, which only a tap of the person's own lets through, so its page shows the way back.
    /// </summary>
    public void Approved(string handle, DevPending pending)
    {
        var now = _time.GetUtcNow();
        Keep(_approved, handle, new DevApproved(pending.Binding, pending.Return, now + PendingLifetime), a => a.Expires, now);
    }

    /// <summary>The approval <paramref name="handle"/>'s challenge was answered by, to the browser holding its cookie alone.</summary>
    public DevApproved? Approval(HttpContext http, string handle) =>
        _approved.TryGetValue(handle, out var approved) && approved.Expires > _time.GetUtcNow() && http.Request.Cookies[BindingCookie(handle)] is { } cookie
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(cookie), Encoding.UTF8.GetBytes(approved.Binding)) ? approved : null;

    /// <summary>The challenge <paramref name="handle"/> names, while it's live and the browser holds its cookie.</summary>
    public (DevPending? Pending, Refused? Why) Find(HttpContext http, string handle)
    {
        if (!_pending.TryGetValue(handle, out var pending) || pending.Expires <= _time.GetUtcNow())
        {
            return (null, Refused.Expired);
        }
        var cookie = http.Request.Cookies[BindingCookie(handle)];
        return cookie is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(cookie), Encoding.UTF8.GetBytes(pending.Binding))
            ? (pending, null) : (null, Refused.Unbound);
    }

    /// <summary>
    /// The choices the page offers for <paramref name="handle"/>'s challenge, taken once: a choice names one by its place, so the
    /// page shown again offers what it offered first.
    /// </summary>
    public DevPending Offering(string handle, DevPending pending, IReadOnlyList<DevIdentity> people, IReadOnlyList<DevIdentity> accounts)
    {
        lock (_recentGate)
        {
            if (pending.Offered)
            {
                return pending;
            }
            var offered = pending with
            {
                Offered = true, People = people, Accounts = accounts, Recent = [.. _recent.Where(r => !people.Any(r.Same) && !accounts.Any(r.Same))],
            };
            return _pending.TryUpdate(handle, offered, pending) ? offered : _pending.GetValueOrDefault(handle) ?? offered;
        }
    }

    /// <summary>The challenge answered as <paramref name="who"/>: where the browser goes, or null when another request answered it first.</summary>
    public string? Answer(string handle, DevPending pending, DevIdentity who)
    {
        if (!_pending.TryRemove(handle, out _))
        {
            return null;
        }
        var now = _time.GetUtcNow();
        var code = Random();
        Keep(_codes, code, new DevCode(pending.Scheme, pending.Client, pending.RedirectUri, pending.Challenge, pending.Method, pending.Nonce, who, now + CodeLifetime),
            c => c.Expires, now);
        Remember(who);
        // Bounded as the page's other state is: one evicted keeps what was kept for its login, never erases it.
        if (_answered.Count >= Most)
        {
            _answered.Clear();
        }
        _answered[(pending.Scheme, who.Subject)] = who;
        LogSignedIn(_log, pending.Scheme);
        var back = new Dictionary<string, string?> { ["code"] = code };
        if (pending.State is not null)
        {
            back["state"] = pending.State;
        }
        return QueryHelpers.AddQueryString(pending.RedirectUri, back);
    }

    /// <summary>Who this provider last answered as <paramref name="subject"/> for <paramref name="scheme"/>, since it started.</summary>
    public DevIdentity? Answered(string scheme, string subject) => _answered.GetValueOrDefault((scheme, subject));

    private void Remember(DevIdentity who)
    {
        lock (_recentGate)
        {
            _recent.RemoveAll(who.Same);
            _recent.Insert(0, who);
            if (_recent.Count > RecentKept)
            {
                _recent.RemoveAt(_recent.Count - 1);
            }
        }
    }

    /// <summary>A code redeemed, once: by the client it was issued to, at the callback it was sent to, with its PKCE verifier.</summary>
    internal (DevCode? Code, string? Error) Redeem(string scheme, IReadOnlyDictionary<string, string> form, AuthenticationHeaderValue? basic)
    {
        if (form.GetValueOrDefault("grant_type") != "authorization_code")
        {
            return (null, "unsupported_grant_type");
        }
        if (form.GetValueOrDefault("code") is not { } given || !_codes.TryRemove(given, out var code) || code.Expires <= _time.GetUtcNow() || code.Scheme != scheme)
        {
            return (null, "invalid_grant");
        }
        var client = form.GetValueOrDefault("client_id") ?? BasicClient(basic);
        if (client != code.Client || form.GetValueOrDefault("redirect_uri") != code.RedirectUri)
        {
            return (null, "invalid_grant");
        }
        if (code.Challenge is { } challenge)
        {
            var verifier = form.GetValueOrDefault("code_verifier");
            var proved = verifier is not null && (code.Method is null or "plain"
                ? verifier == challenge
                : code.Method == "S256" && Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))) == challenge);
            if (!proved)
            {
                return (null, "invalid_grant");
            }
        }
        return (code, null);
    }

    private static string? BasicClient(AuthenticationHeaderValue? basic)
    {
        if (basic is not { Scheme: "Basic", Parameter: { } parameter })
        {
            return null;
        }
        try
        {
            var pair = Encoding.UTF8.GetString(Convert.FromBase64String(parameter));
            return pair.IndexOf(':', StringComparison.Ordinal) is var at and >= 0 ? Uri.UnescapeDataString(pair[..at]) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The token response for a redeemed code: an access token for userinfo, and the identity token, signed here.</summary>
    internal object Tokens(DevCode code)
    {
        var now = _time.GetUtcNow();
        var access = Random();
        Keep(_tokens, access, new DevToken(code.Scheme, code.Client, code.Identity, now + TokenLifetime), t => t.Expires, now);
        return new Dictionary<string, object>
        {
            ["access_token"] = access,
            ["token_type"] = "Bearer",
            ["expires_in"] = (int)TokenLifetime.TotalSeconds,
            ["scope"] = "openid email profile",
            ["id_token"] = IdentityToken(code, now),
        };
    }

    private string IdentityToken(DevCode code, DateTimeOffset now)
    {
        var claims = Owned(code.Identity);
        claims["sub"] = code.Identity.Subject;
        if (code.Nonce is not null)
        {
            claims["nonce"] = code.Nonce;
        }
        return Signed(Expected(code.Scheme)?.Issuer ?? Marker(code.Scheme, ""), code.Client, claims, now);
    }

    /// <summary>
    /// An identity token as this provider issues one to <paramref name="oidc"/>'s client, in the type its handler hands an
    /// audience validator, for one of the app's that reads the token as well as its audience.
    /// </summary>
    private SecurityToken Issued(string name, OpenIdConnectOptions oidc)
    {
        var token = Signed(string.IsNullOrEmpty(oidc.Authority) ? Marker(name, "") : oidc.Authority, oidc.ClientId!,
            new Dictionary<string, object> { ["sub"] = "levee-dev" }, _time.GetUtcNow());
        return oidc.UseSecurityTokenValidator ? new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(token) : new JsonWebToken(token);
    }

    private string Signed(string issuer, string audience, Dictionary<string, object> claims, DateTimeOffset now) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = (now + TokenLifetime).UtcDateTime,
            Claims = claims,
            SigningCredentials = new SigningCredentials(_signing, SecurityAlgorithms.EcdsaSha256),
        });

    /// <summary>What the identity token says of a person besides the protocol's: email, name, and their own claims.</summary>
    private static Dictionary<string, object> Owned(DevIdentity who)
    {
        var claims = new Dictionary<string, object>(StringComparer.Ordinal);
        if (who.Email is { } email)
        {
            claims["email"] = email;
            claims["email_verified"] = true;
        }
        if (who.Name is { } name)
        {
            claims["name"] = name;
            var (given, family) = Split(name);
            claims["given_name"] = given;
            if (family is not null)
            {
                claims["family_name"] = family;
            }
        }
        foreach (var group in who.Claims.GroupBy(c => c.Key, StringComparer.Ordinal))
        {
            var values = group.Select(c => Typed(c.Value)).ToList();
            claims[group.Key] = values.Count == 1 ? values[0] : values;
        }
        return claims;
    }

    private static (string Given, string? Family) Split(string name) =>
        name.Trim().IndexOf(' ', StringComparison.Ordinal) is var at and > 0 ? (name.Trim()[..at], name.Trim()[(at + 1)..].Trim()) : (name.Trim(), null);

    private static object Typed(string value) => value switch
    {
        "true" => true,
        "false" => false,
        _ => value,
    };

    /// <summary>
    /// What userinfo answers for an access token: the same person under each name a common handler's claim actions read
    /// (Google's, Microsoft's, Facebook's, GitHub's, OpenID Connect's), then their own claims.
    /// </summary>
    internal Dictionary<string, object>? UserInfo(string scheme, string? access)
    {
        if (access is null || !_tokens.TryGetValue(access, out var token) || token.Expires <= _time.GetUtcNow() || token.Scheme != scheme)
        {
            return null;
        }
        var who = token.Identity;
        var answer = Owned(who);
        answer["sub"] = who.Subject;
        answer["id"] = who.Subject;
        answer["login"] = who.Subject;
        answer["preferred_username"] = who.Email ?? who.Subject;
        if (who.Email is { } email)
        {
            answer["mail"] = email;
            answer["userPrincipalName"] = email;
            answer.TryAdd("verified_email", answer.GetValueOrDefault("email_verified") ?? true);
        }
        if (who.Name is { } name)
        {
            var (given, family) = Split(name);
            answer["displayName"] = name;
            answer["givenName"] = given;
            if (family is not null)
            {
                answer["surname"] = family;
            }
        }
        return answer;
    }

    internal object Configuration(string scheme) => new Dictionary<string, object>
    {
        ["issuer"] = Expected(scheme)?.Issuer ?? Marker(scheme, ""),
        ["authorization_endpoint"] = Marker(scheme, "authorize"),
        ["token_endpoint"] = Marker(scheme, "token"),
        ["userinfo_endpoint"] = Marker(scheme, "userinfo"),
        ["jwks_uri"] = Marker(scheme, "jwks"),
        ["response_types_supported"] = new[] { "code" },
        ["response_modes_supported"] = new[] { "query" },
        ["grant_types_supported"] = new[] { "authorization_code" },
        ["subject_types_supported"] = new[] { "public" },
        ["id_token_signing_alg_values_supported"] = new[] { SecurityAlgorithms.EcdsaSha256 },
        ["code_challenge_methods_supported"] = new[] { "S256", "plain" },
        ["scopes_supported"] = new[] { "openid", "email", "profile" },
        ["token_endpoint_auth_methods_supported"] = new[] { "client_secret_post", "client_secret_basic", "none" },
    };

    internal object Keys()
    {
        var p = _key.ExportParameters(includePrivateParameters: false);
        return new
        {
            keys = new[]
            {
                new Dictionary<string, string>
                {
                    ["kty"] = "EC",
                    ["crv"] = "P-256",
                    ["x"] = Base64UrlEncoder.Encode(p.Q.X!),
                    ["y"] = Base64UrlEncoder.Encode(p.Q.Y!),
                    ["kid"] = _signing.KeyId,
                    ["use"] = "sig",
                    ["alg"] = SecurityAlgorithms.EcdsaSha256,
                },
            },
        };
    }

    /// <summary>Kept, past expired entries and then the oldest when the store is full: a browser left open can't grow it.</summary>
    private static void Keep<T>(ConcurrentDictionary<string, T> store, string key, T value, Func<T, DateTimeOffset> expires, DateTimeOffset now)
    {
        if (store.Count >= Most)
        {
            foreach (var (old, kept) in store)
            {
                if (expires(kept) <= now)
                {
                    store.TryRemove(old, out _);
                }
            }
            while (store.Count >= Most && store.OrderBy(p => expires(p.Value)).Select(p => p.Key).FirstOrDefault() is { } oldest)
            {
                store.TryRemove(oldest, out _);
            }
        }
        store[key] = value;
    }

    private static string? One(Dictionary<string, Microsoft.Extensions.Primitives.StringValues> query, string name) =>
        query.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;

    private static string Random() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));

    public void Dispose() => _key.Dispose();

    [LoggerMessage(LogLevel.Information, "A sign-in with {Scheme} waits on this machine's approval: dotnet levee dev signin --challenge {Code} --as <your-email>")]
    private static partial void LogAwaiting(ILogger logger, string scheme, string code);

    [LoggerMessage(LogLevel.Information, "Signed in with {Scheme}, through Levee's dev provider.")]
    private static partial void LogSignedIn(ILogger logger, string scheme);

    [LoggerMessage(LogLevel.Warning, "A redirect to Levee's dev provider ({Endpoint}) was sent to its refusal ({Why}): it isn't a challenge Levee made, "
        + "as that scheme's handler makes it, on this machine's own name.")]
    private static partial void LogRefused(ILogger logger, string endpoint, string why);
}

/// <summary>
/// The dev provider's endpoints as a handler's backchannel reaches them, answered in this process: discovery, keys, the
/// token endpoint and userinfo, each under its scheme's name. Nothing it's asked goes to the network.
/// </summary>
internal sealed class DevSignInWire(DevSignIn provider) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var to = request.RequestUri;
        if (to is not { IsAbsoluteUri: true } || !string.Equals(to.Host, DevSignIn.Host, StringComparison.OrdinalIgnoreCase)
            || to.AbsolutePath.Split('/', 2, StringSplitOptions.RemoveEmptyEntries) is not [var escaped, var rest])
        {
            return Answer(HttpStatusCode.NotFound, new { error = "not_found" });
        }
        var scheme = Uri.UnescapeDataString(escaped);
        if (provider.Expected(scheme) is null)
        {
            return Answer(HttpStatusCode.NotFound, new { error = "not_found" });
        }
        switch (rest)
        {
            case ".well-known/openid-configuration" when request.Method == HttpMethod.Get:
                return Answer(HttpStatusCode.OK, provider.Configuration(scheme));
            case "jwks" when request.Method == HttpMethod.Get:
                return Answer(HttpStatusCode.OK, provider.Keys());
            case "token" when request.Method == HttpMethod.Post:
                var form = await FormAsync(request, cancellationToken);
                var (code, error) = provider.Redeem(scheme, form, request.Headers.Authorization);
                return code is null ? Answer(HttpStatusCode.BadRequest, new { error }) : Answer(HttpStatusCode.OK, provider.Tokens(code));
            case "userinfo":
                // A bearer, or Facebook's way, the token in the query.
                var access = request.Headers.Authorization is { Scheme: "Bearer", Parameter: { } bearer } ? bearer
                    : QueryHelpers.ParseQuery(to.Query).TryGetValue("access_token", out var queried) ? queried.ToString()
                    : request.Method == HttpMethod.Post ? (await FormAsync(request, cancellationToken)).GetValueOrDefault("access_token")
                    : null;
                return provider.UserInfo(scheme, access) is { } info ? Answer(HttpStatusCode.OK, info) : Answer(HttpStatusCode.Unauthorized, new { error = "invalid_token" });
            default:
                return Answer(HttpStatusCode.NotFound, new { error = "not_found" });
        }
    }

    private static async Task<IReadOnlyDictionary<string, string>> FormAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        return QueryHelpers.ParseQuery(body).Where(p => p.Value.Count == 1).ToDictionary(p => p.Key, p => p.Value.ToString(), StringComparer.Ordinal);
    }

    private static HttpResponseMessage Answer(HttpStatusCode status, object body) => new(status)
    {
        Content = JsonContent.Create(body, options: new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNamingPolicy = null }),
    };
}

/// <summary>
/// The collector's armed identity, taken as a Host's dev provider is about to show its page: over loopback, with the
/// credential dev handed the Host, never through a proxy or a redirect, and never waited on long. A collector gone, slow
/// or refusing arms nothing.
/// </summary>
internal class DevSignInCollector(Uri collector, string token)
{
    private readonly Lazy<HttpClient> _http = new(() =>
    {
        var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(1) })
        {
            BaseAddress = collector,
            Timeout = TimeSpan.FromSeconds(2),
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    });

    public virtual async Task<DevSignInArm?> TakeAsync(DevSignInTake take, CancellationToken ct)
    {
        try
        {
            using var response = await _http.Value.PostAsJsonAsync(DevShapes.SignInTake.TrimStart('/'), take, DevJson.Wire, ct);
            return response.StatusCode == HttpStatusCode.OK ? await response.Content.ReadFromJsonAsync<DevSignInArm>(DevJson.Served, ct) : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }
}

/// <summary>
/// A start scheme's OAuth or OpenID Connect handler's options pointed at the dev provider, by the options pipeline's own
/// post-configuration: after the app's configuration, before validation, so a scheme with no client id or secret set
/// validates as stood in. Every other options type passes untouched.
/// </summary>
internal sealed class DevStandIn<TOptions>(IServiceProvider services) : IPostConfigureOptions<TOptions>
    where TOptions : class
{
    private static readonly bool Remote = DevStandIn.Remote(typeof(TOptions));

    // Resolved only for a handler's options, so building AuthenticationOptions, which the provider reads, never comes back here.
    public void PostConfigure(string? name, TOptions options)
    {
        if (Remote)
        {
            services.GetRequiredService<DevSignIn>().StandIn(name, (RemoteAuthenticationOptions)(object)options);
        }
    }
}

internal static class DevStandIn
{
    /// <summary>Options of an OAuth or OpenID Connect handler, the dev provider's to stand in for.</summary>
    public static bool Remote(Type options) => typeof(OAuthOptions).IsAssignableFrom(options) || typeof(OpenIdConnectOptions).IsAssignableFrom(options);
}

/// <summary>
/// The Host's authentication service, the app's own where it registered one, which also marks a challenge of a stood-in
/// scheme as Levee's: whatever page made it (Levee's or one an app put in its place), adding a login to an account or
/// signing in, and for which web's sign-in.
/// </summary>
internal sealed class DevChallenges(IAuthenticationService inner, DevSignIn provider, LeveeIdentityOptions identity) : IAuthenticationService
{
    // SignInManager's mark on the properties of a challenge that adds a login to the account signed in.
    private const string LinkItem = "XsrfId";

    public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) => inner.AuthenticateAsync(context, scheme);

    public async Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
    {
        if (scheme is not null && provider.StandsIn(scheme))
        {
            var client = WebClient(properties?.RedirectUri, identity.Paths.Authorize);
            // The authorize request exactly where it's mounted, so no page whose path ends as it does stands in for it.
            var mounted = (context.Features.Get<IAuthenticationFeature>()?.OriginalPathBase ?? context.Request.PathBase).Add(identity.Paths.Authorize);
            var sendsTo = await RegisteredDestinationAsync(context, Authorize(properties?.RedirectUri, path => SignInPages.Is(path, mounted)));
            context.Items[typeof(DevChallenge)] = new DevChallenge(scheme, properties?.Items.ContainsKey(LinkItem) == true, client, sendsTo, ReturnOf(properties?.RedirectUri));
        }
        await inner.ChallengeAsync(context, scheme, properties);
    }

    public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => inner.ForbidAsync(context, scheme, properties);

    public Task SignInAsync(HttpContext context, string? scheme, System.Security.Claims.ClaimsPrincipal principal, AuthenticationProperties? properties) =>
        inner.SignInAsync(context, scheme, principal, properties);

    public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => inner.SignOutAsync(context, scheme, properties);

    /// <summary>The page a challenge returns to's own <c>returnUrl</c>, where it's a path of the Host's; null for any other.</summary>
    internal static string? ReturnOf(string? redirect) =>
        redirect?.IndexOf('?', StringComparison.Ordinal) is >= 0 and var mark
        && QueryHelpers.ParseQuery(redirect[mark..]).TryGetValue("returnUrl", out var back) && back.Count == 1 && back[0] is { Length: > 0 } local
        && local.StartsWith('/') && !local.StartsWith("//", StringComparison.Ordinal) && !local.StartsWith("/\\", StringComparison.Ordinal)
            ? local : null;

    /// <summary>The client of the authorize request a challenge returns to, through the page it returns to's <c>returnUrl</c>.</summary>
    internal static string? WebClient(string? redirect, string authorize) =>
        One(Authorize(redirect, path => path.TrimEnd('/').EndsWith(authorize.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)), "client_id");

    /// <summary>
    /// The origin of the authorize request's <c>redirect_uri</c>, a name only this machine answers: the web's callback, where the
    /// sign-in's redirects leave the Host. Null for any other, and for an IPv6 address, which a policy's source can't name.
    /// </summary>
    internal static string? WebOrigin(string? redirect, PathString authorize) => WebOrigin(Authorize(redirect, path => SignInPages.Is(path, authorize)));

    /// <summary>
    /// Where the authorize request's redirect leaves the Host, as a policy's source, where its client registered that redirect
    /// as written: a web's callback on this machine (the confidential client <c>WebClientAsync</c> registers), or a native
    /// app's own address (<c>NativeClientAsync</c>'s public client: its private-use scheme, or its claimed link's origin). A
    /// third party's client, its loopback callback answered on any port and its https one its own to name, leads the page's
    /// form nowhere but the Host.
    /// </summary>
    private static async Task<string?> RegisteredDestinationAsync(HttpContext context, Dictionary<string, Microsoft.Extensions.Primitives.StringValues>? authorize)
    {
        var ct = context.RequestAborted;
        if (One(authorize, "redirect_uri") is not { } back || !Uri.TryCreate(back, UriKind.Absolute, out var redirect)
            || One(authorize, "client_id") is not { Length: > 0 } id
            || context.RequestServices.GetService<IOpenIddictApplicationManager>() is not { } applications
            || await applications.FindByClientIdAsync(id, ct) is not { } application
            || !(await applications.GetRedirectUrisAsync(application, ct)).Contains(back, StringComparer.Ordinal))
        {
            return null;
        }
        if (await applications.HasClientTypeAsync(application, OpenIddictConstants.ClientTypes.Confidential, ct))
        {
            return WebOrigin(authorize);
        }
        return ThirdParty.Kind(await applications.GetPropertiesAsync(application, ct)) is null ? NativeSource(redirect) : null;
    }

    /// <summary>
    /// A native app's redirect as a policy's source: its private-use scheme (<c>com.example.app:</c>), or a claimed https
    /// link's origin. Null for anything else, a loopback or IPv6 address among them.
    /// </summary>
    internal static string? NativeSource(Uri redirect) =>
        redirect.Scheme == Uri.UriSchemeHttps
            ? redirect.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 && !DevSignIn.LocalHost(HostString.FromUriComponent(redirect))
                ? redirect.Scheme + Uri.SchemeDelimiter + redirect.Authority : null
            : redirect.Scheme != Uri.UriSchemeHttp && redirect.Scheme.Contains('.', StringComparison.Ordinal) ? redirect.Scheme + ":" : null;

    private static string? WebOrigin(Dictionary<string, Microsoft.Extensions.Primitives.StringValues>? authorize) =>
        One(authorize, "redirect_uri") is { } back && Uri.TryCreate(back, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && uri.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4
        && DevSignIn.LocalHost(HostString.FromUriComponent(uri))
            ? uri.Scheme + Uri.SchemeDelimiter + uri.Authority
            : null;

    private static string? One(Dictionary<string, Microsoft.Extensions.Primitives.StringValues>? query, string key) =>
        query is not null && query.TryGetValue(key, out var value) && value.Count == 1 ? value[0] : null;

    /// <summary>The query of the authorize request a challenge returns to, through the page it returns to's <c>returnUrl</c>.</summary>
    private static Dictionary<string, Microsoft.Extensions.Primitives.StringValues>? Authorize(string? redirect, Func<string, bool> isAuthorize)
    {
        for (var (at, depth) = (redirect, 0); at is not null && depth < 3; depth++)
        {
            var mark = at.IndexOf('?', StringComparison.Ordinal);
            var query = mark >= 0 ? QueryHelpers.ParseQuery(at[mark..]) : [];
            var path = mark >= 0 ? at[..mark] : at;
            if (isAuthorize(path))
            {
                return query;
            }
            at = query.TryGetValue("returnUrl", out var back) || query.TryGetValue("ReturnUrl", out back) ? back.ToString() : null;
        }
        return null;
    }
}

/// <summary>The rewrite of a stood-in challenge's redirect, registered ahead of the app's pipeline so every response passes it.</summary>
internal sealed class DevSignInRedirects : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        var provider = app.ApplicationServices.GetRequiredService<DevSignIn>();
        app.Use((http, after) =>
        {
            http.Response.OnStarting(() =>
            {
                provider.Rewrite(http);
                return Task.CompletedTask;
            });
            return after(http);
        });
        next(app);
    };
}

/// <summary>
/// The dev provider's start: a start external scheme it can't stand in for (neither OAuth 2.0 nor OpenID Connect) refuses it,
/// unless the setting names it real, and so does a person the Host declares that it can't sign in; and which schemes stand
/// in, and which are real, said once.
/// </summary>
internal sealed partial class DevSignInAtStart : ILeveeStartCheck
{
    public static readonly DevSignInAtStart Instance = new();

    public static readonly StartupCheck CantStandIn = new("Security",
        "Under dotnet levee dev, Levee's dev provider stands in for every external scheme, and {0}'s handler ({1}) is neither OAuth 2.0 nor OpenID Connect, "
        + "so it can't, and nothing is guessed. Fix: sign in with the real provider under dev, its name in the Host's appsettings.Development.json, "
        + "\"Identity\": {{ \"Dev\": {{ \"Real\": [ \"{0}\" ] }} }}, with its own settings; or add it as an OAuth or OpenID Connect handler.");

    public static readonly StartupCheck NotStoodIn = new("Security",
        "Under dotnet levee dev, Levee's dev provider stands in for {0}, and the {1} its handler is handed don't reach it alone, as it answers: "
        + "{2}. An options factory or monitor of the app's own builds them without each "
        + "IPostConfigureOptions<{1}>, or a post-configuration of {0} the app registered after AddLeveeHost changes them again. "
        + "Fix: let the app's IOptionsFactory<{1}> run every IPostConfigureOptions<{1}> it's given (OptionsFactory<{1}> does), and register a "
        + "post-configuration of {0} that sets its endpoints, backchannel, discovery, client, audience or flow before AddLeveeHost; or sign in with the real provider under dev, its name "
        + "in the Host's appsettings.Development.json, \"Identity\": {{ \"Dev\": {{ \"Real\": [ \"{0}\" ] }} }}.");

    public static readonly StartupCheck PersonUnfit = new("Sign-in",
        "Under dotnet levee dev, the dev provider's page offers each person the Host's settings declare, and one it can't sign in refuses the start: {0} "
        + "Fix: each person in the Host's appsettings.Development.json an email or a subject at least, a name, and claims the provider doesn't say itself, "
        + "\"Identity\": {{ \"Dev\": {{ \"People\": [ {{ \"Email\": \"<email>\", \"Name\": \"<name>\", \"Claims\": {{ \"<type>\": \"<value>\" }} }} ] }} }}, "
        + "each subject (the email lower-cased, unless Subject names another) once.");

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var provider = services.GetRequiredService<DevSignIn>();
        List<string> problems = [.. provider.People().Problems.Select(p => DevSignInAtStart.PersonUnfit.Format(p))];
        List<string> standing = [];
        foreach (var scheme in provider.External)
        {
            if (!provider.StandsIn(scheme.Name))
            {
                continue;
            }
            if (scheme.HandlerType is { } handler && OptionsOf(handler) is { } options && DevStandIn.Remote(options))
            {
                var effective = Effective(services, options, scheme.Name);
                if (provider.Unlike(scheme.Name, effective) is { } unlike)
                {
                    problems.Add(DevSignInAtStart.NotStoodIn.Format(scheme.Name, options.Name, unlike));
                }
                else
                {
                    provider.Hold(scheme.Name, effective);
                }
                standing.Add(scheme.Name);
            }
            else
            {
                problems.Add(DevSignInAtStart.CantStandIn.Format(scheme.Name, scheme.HandlerType?.Name ?? "none"));
            }
        }
        if (problems.Count == 0)
        {
            var log = services.GetRequiredService<ILoggerFactory>().CreateLogger<DevSignIn>();
            LogStanding(log, standing.Count == 0 ? "none added at start" : string.Join(", ", standing),
                provider.Real.Count == 0 ? "none" : string.Join(", ", provider.Real.Order(StringComparer.Ordinal)));
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }

    /// <summary>A scheme's options as its handler is handed them: through the monitor's interface, however the monitor implements it.</summary>
    private static RemoteAuthenticationOptions Effective(IServiceProvider services, Type options, string scheme)
    {
        var monitor = typeof(IOptionsMonitor<>).MakeGenericType(options);
        return (RemoteAuthenticationOptions)monitor.GetMethod(nameof(IOptionsMonitor<object>.Get), [typeof(string)])!.Invoke(services.GetRequiredService(monitor), [scheme])!;
    }

    /// <summary>The options a remote handler is made with, or null for a handler that isn't one.</summary>
    internal static Type? OptionsOf(Type handler)
    {
        for (var type = handler; type is not null; type = type.BaseType)
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(RemoteAuthenticationHandler<>))
            {
                return type.GetGenericArguments()[0];
            }
        }
        return null;
    }

    [LoggerMessage(LogLevel.Information, "Under dotnet levee dev, Levee's dev provider stands in for the external schemes ({Standing}) and every one the app supplies; "
        + "real: {Real} (Identity:Dev:Real).")]
    private static partial void LogStanding(ILogger logger, string standing, string real);
}
