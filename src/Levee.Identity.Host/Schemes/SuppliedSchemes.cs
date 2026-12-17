using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Levee.Identity;

/// <summary>
/// ASP.NET's scheme registry where the app supplies schemes as it runs: those added at start, then, by name, the source's,
/// resolved for the request asking. A provider's callback under <see cref="LeveeIdentityPaths.External"/> is handled by its scheme, resolved from
/// the path, on any replica and after a restart, ahead of every other handler, so the prefix is Levee's: a name there that
/// resolves to nothing is sent to sign in again, never to another handler. Nothing is added once it's composed.
/// </summary>
internal sealed class SuppliedSchemeProvider : AuthenticationSchemeProvider
{
    public static string Callback(LeveeIdentityPaths paths, string name) => paths.External + "/" + name;

    private readonly IHttpContextAccessor _accessor;
    private readonly string _external;

    // Set once the base has added the composition's schemes, through the same overrides.
    private readonly bool _composed;

    public SuppliedSchemeProvider(IOptions<AuthenticationOptions> options, IHttpContextAccessor accessor, LeveeIdentityOptions identity) : base(options)
    {
        _accessor = accessor;
        _external = identity.Paths.External;
        _composed = true;
    }

    public override async Task<AuthenticationScheme?> GetSchemeAsync(string name) =>
        await base.GetSchemeAsync(name) ?? (name == UnresolvedCallback.Name ? UnresolvedCallback.Scheme : await SuppliedAsync(name));

    public override async Task<IEnumerable<AuthenticationScheme>> GetRequestHandlerSchemesAsync()
    {
        var handlers = await base.GetRequestHandlerSchemesAsync();
        if (_accessor.HttpContext is not { } http || !http.Request.Path.StartsWithSegments(_external, out var rest))
        {
            return handlers;
        }
        var name = rest.Value is ['/', .. var segment] && !segment.Contains('/', StringComparison.Ordinal) ? segment : null;
        return [name is not null && await SuppliedAsync(name) is { } supplied ? supplied : UnresolvedCallback.Scheme, .. handlers];
    }

    public override void AddScheme(AuthenticationScheme scheme)
    {
        Composing(scheme.Name);
        base.AddScheme(scheme);
    }

    public override bool TryAddScheme(AuthenticationScheme scheme)
    {
        Composing(scheme.Name);
        return base.TryAddScheme(scheme);
    }

    public override void RemoveScheme(string name)
    {
        Composing(name);
        base.RemoveScheme(name);
    }

    private void Composing(string name)
    {
        if (_composed)
        {
            throw new InvalidOperationException(SignInRunTime.SchemeAddedAsItRuns.Format(name));
        }
    }

    private async Task<AuthenticationScheme?> SuppliedAsync(string name) =>
        _accessor.HttpContext is { } http && await http.RequestServices.GetRequiredService<ExternalSchemes>().FindAsync(name, http.RequestAborted) is { Supplied: not null } offered
            ? new AuthenticationScheme(offered.Name, offered.DisplayName, typeof(SuppliedSchemeHandler))
            : null;
}

/// <summary>
/// A supplied provider's OpenID Connect handler, its options those built from what this request resolved. Levee's checks wrap
/// whichever events the app's configuration made (its <c>Events</c> or its <c>EventsType</c>), and the code is redeemed by
/// Levee alone: at the token endpoint of the issuer's own discovery, through Levee's guarded client, a confidential scheme's
/// secret added to that request and nothing else.
/// </summary>
internal sealed partial class SuppliedSchemeHandler(SuppliedSchemeOptions options, ILoggerFactory logger, HtmlEncoder html, UrlEncoder url)
    : OpenIdConnectHandler(options, logger, html, url)
{
    private readonly ILogger _log = logger.CreateLogger<SuppliedSchemeHandler>();

    protected override async Task InitializeEventsAsync()
    {
        await base.InitializeEventsAsync();
        var held = options.HeldFor(Options);
        Events = new SuppliedSchemeEvents(Events, held.Answer, options, held.StoodIn);
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        try
        {
            await base.HandleChallengeAsync(properties);
        }
        // Discovery refused (a private address, no https) or unanswered: the person is sent back, never shown a 500.
        catch (Exception e) when (e is InvalidOperationException or HttpRequestException or IOException && !Response.HasStarted)
        {
            LogUnreached(_log, e, Scheme.Name, DestinationRefusedException.In(e)?.Message ?? e.Message);
            Response.Redirect(Request.PathBase + SignInPages.Of(Context).Login);
        }
    }

    protected override async Task<OpenIdConnectMessage> RedeemAuthorizationCodeAsync(OpenIdConnectMessage tokenEndpointRequest)
    {
        var held = options.HeldFor(Options);
        var ct = Context.RequestAborted;
        // Levee's own discovery, never the copy the events see, which they could point elsewhere.
        var configuration = await held.Discovery.GetConfigurationAsync(ct);
        var (issuer, endpoint) = (configuration.Issuer, configuration.TokenEndpoint);
        if (issuer != held.Answer.Authority.OriginalString)
        {
            throw new AuthenticationFailureException("The provider's discovery names another issuer than the scheme's, so its code isn't redeemed.");
        }
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var to))
        {
            throw new AuthenticationFailureException("The provider's discovery names no token endpoint, so its code isn't redeemed.");
        }
        var parameters = tokenEndpointRequest.Parameters.Where(p => p.Key != OpenIdConnectParameterNames.ClientSecret).ToDictionary(p => p.Key, p => p.Value);
        string? sent = null;
        // Stood in for, the dev provider is this process: no secret to send, and none to have.
        if (held.Answer.Confidential && !held.StoodIn)
        {
            if (Context.RequestServices.GetService<ExternalSchemes>()?.Offered(Scheme.Name) is not { } offered
                || Context.RequestServices.GetService<SchemeSecretsKept>() is null
                || Context.RequestServices.GetService<SchemeSecretOpener>() is not { } opener
                || await opener.OpenAsync(offered, ct) is not { IsSuccess: true } secret)
            {
                throw new AuthenticationFailureException("The scheme's client secret couldn't be sent, so its code isn't redeemed.");
            }
            parameters[OpenIdConnectParameterNames.ClientSecret] = sent = secret.Value;
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, to) { Content = new FormUrlEncodedContent(parameters) };
        using var response = await held.Client.SendAsync(request, ct);
        // The provider's own words are never logged or shown: one could echo what it was sent.
        if (!response.IsSuccessStatusCode)
        {
            throw new AuthenticationFailureException($"The provider refused the code's redemption (HTTP {(int)response.StatusCode}).");
        }
        var body = await response.Content.ReadAsStringAsync(ct);
        // Validating a token logs what it names (a key id), so one carrying the secret back is refused before it's read.
        if (sent is not null && Echoes(body, sent))
        {
            throw new AuthenticationFailureException("The provider's answer to the code's redemption carries the client secret back, so it isn't read.");
        }
        return Answered(body) ?? throw new AuthenticationFailureException("The provider's answer to the code's redemption isn't a token response.");
    }

    /// <summary>Whether <paramref name="body"/>, or the header or claims of any token in it, holds <paramref name="secret"/>.</summary>
    private static bool Echoes(string body, string secret)
    {
        if (body.Contains(secret, StringComparison.Ordinal))
        {
            return true;
        }
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.EnumerateObject()
                .Where(m => m.Value.ValueKind == JsonValueKind.String)
                .SelectMany(m => m.Value.GetString()!.Split('.').Take(2))
                .Any(part => Decoded(part)?.Contains(secret, StringComparison.Ordinal) == true);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? Decoded(string part)
    {
        try
        {
            return System.Text.Encoding.UTF8.GetString(Microsoft.IdentityModel.Tokens.Base64UrlEncoder.DecodeBytes(part));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>A token response's members, or null where it's no JSON object, or an error.</summary>
    private static OpenIdConnectMessage? Answered(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind != JsonValueKind.Object || json.RootElement.TryGetProperty(OpenIdConnectParameterNames.Error, out _))
            {
                return null;
            }
            var message = new OpenIdConnectMessage();
            foreach (var member in json.RootElement.EnumerateObject())
            {
                if (member.Value.ValueKind switch
                    {
                        JsonValueKind.String => member.Value.GetString(),
                        JsonValueKind.Number => member.Value.GetRawText(),
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        _ => null,
                    } is { } value)
                {
                    message.SetParameter(member.Name, value);
                }
            }
            return message;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [LoggerMessage(LogLevel.Error, "The external scheme {Name}'s provider wasn't reached, so no one is sent there: {Why}. "
        + "Fix: the provider's authority, and every endpoint its discovery names, an https address that resolves to no private one; or its scheme's authority is another provider's.")]
    private static partial void LogUnreached(ILogger logger, Exception e, string name, string why);
}

/// <summary>
/// Levee's checks on a supplied scheme's flow, around the events the app's configuration made, whose every other event is
/// its own: the browser sent only to an https endpoint and the issuer carried in the protected state, a callback answered
/// only under the issuer it was sent to, a token naming the scheme's issuer, and a failure sent back to the page it began on.
/// </summary>
internal sealed class SuppliedSchemeEvents(OpenIdConnectEvents app, ExternalScheme answer, SuppliedSchemeOptions options, bool standIn = false) : OpenIdConnectEvents
{
    private const string Back = "levee.external.back";

    private string Issuer => answer.Authority.OriginalString;

    public override async Task RedirectToIdentityProvider(RedirectContext context)
    {
        // The dev provider's endpoint, for its own scheme alone, is the one http address allowed: Levee sends the browser to its page instead as the response starts.
        if (!(standIn && context.ProtocolMessage.IssuerAddress == DevSignIn.Marker(answer.Name, "authorize"))
            && (!Uri.TryCreate(context.ProtocolMessage.IssuerAddress, UriKind.Absolute, out var endpoint) || !ExternalSchemes.Secure(endpoint, options.Environment, query: true)))
        {
            options.InsecureEndpoint(answer.Name, context.ProtocolMessage.IssuerAddress);
            context.HandleResponse();
            context.Response.Redirect(context.Request.PathBase + SignInPages.Of(context.HttpContext).Login);
            return;
        }
        // Carried in the protected state, so the callback is answered only under the issuer the browser was sent to.
        context.Properties.Items[ExternalSchemes.AuthorityItem] = Issuer;
        await app.RedirectToIdentityProvider(context);
    }

    public override async Task AuthorizationCodeReceived(AuthorizationCodeReceivedContext context)
    {
        // A refusal's result carries no ticket, so the page the challenge named is kept for the failure's redirect, at the first
        // event of the code's flow, before any of the app's: a refusal of theirs lands there too.
        context.HttpContext.Items[Back] = context.Properties?.RedirectUri;
        if (context.Properties?.Items.TryGetValue(ExternalSchemes.AuthorityItem, out var sent) != true || sent != Issuer)
        {
            context.Fail("The provider answering isn't the one the sign-in was sent to.");
            return;
        }
        await app.AuthorizationCodeReceived(context);
    }

    public override async Task TokenValidated(TokenValidatedContext context)
    {
        // The discovery document names the issuer the handler accepts; the scheme's name is bound to the one answered.
        if (context.SecurityToken?.Issuer != Issuer)
        {
            context.Fail("The provider's token names another issuer than the scheme's.");
            return;
        }
        await app.TokenValidated(context);
    }

    public override async Task RemoteFailure(RemoteFailureContext context)
    {
        await app.RemoteFailure(context);
        if (context.Result is not null)
        {
            return;
        }
        options.Failed(answer.Name, context.Failure?.Message);
        context.HandleResponse();
        // The page the challenge named reads the browser's external sign-in, and another flow's could still be there.
        await context.HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        // So the page the challenge named reads no external sign-in, and says so.
        var back = context.Properties?.RedirectUri ?? context.HttpContext.Items[Back] as string;
        context.Response.Redirect(back is not null && Addresses.Local(context.HttpContext, back) == back ? back : context.Request.PathBase + SignInPages.Of(context.HttpContext).Login);
    }

    public override Task AuthenticationFailed(AuthenticationFailedContext context) => app.AuthenticationFailed(context);

    public override Task MessageReceived(MessageReceivedContext context) => app.MessageReceived(context);

    public override Task RedirectToIdentityProviderForSignOut(RedirectContext context) => app.RedirectToIdentityProviderForSignOut(context);

    public override Task SignedOutCallbackRedirect(RemoteSignOutContext context) => app.SignedOutCallbackRedirect(context);

    public override Task RemoteSignOut(RemoteSignOutContext context) => app.RemoteSignOut(context);

    public override Task TokenResponseReceived(TokenResponseReceivedContext context) => app.TokenResponseReceived(context);

    public override Task UserInformationReceived(UserInformationReceivedContext context) => app.UserInformationReceived(context);

    public override Task PushAuthorization(PushedAuthorizationContext context) => app.PushAuthorization(context);

    public override Task AccessDenied(AccessDeniedContext context) => app.AccessDenied(context);

    public override Task TicketReceived(TicketReceivedContext context) => app.TicketReceived(context);
}

/// <summary>
/// The guarded transport a supplied scheme's discovery, keys and tokens go through, as a tenant's endpoint's do: each connection
/// vetted, no proxy, cookie or redirect. One for every provider, and one that also reaches this machine, for Development's.
/// </summary>
internal sealed class SuppliedSchemeWire(Func<bool, HttpMessageHandler> make)
{
    private readonly Lazy<HttpMessageHandler> _strict = new(() => make(false));
    private readonly Lazy<HttpMessageHandler> _local = new(() => make(true));

    public HttpMessageHandler Handler(bool localhost) => localhost ? _local.Value : _strict.Value;
}

/// <summary>
/// A supplied scheme's backchannel: https alone, through the guarded transport; this machine reached only where the Host
/// allows it (<c>localhost</c>, Development's) and only at the scheme's own authority, when that's on this machine.
/// </summary>
internal sealed class HeldToAuthority(Uri authority, bool localhost, SuppliedSchemeWire wire) : HttpMessageHandler
{
    private readonly HttpMessageInvoker _strict = new(wire.Handler(localhost: false), disposeHandler: false);
    private readonly HttpMessageInvoker? _local = localhost && authority.IsLoopback ? new(wire.Handler(localhost: true), disposeHandler: false) : null;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var to = request.RequestUri;
        if (_local is not null && to is { IsAbsoluteUri: true }
            && Uri.Compare(to, authority, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0)
        {
            return _local.SendAsync(request, cancellationToken);
        }
        if (to is not { IsAbsoluteUri: true } || to.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(to.UserInfo))
        {
            throw new HttpRequestException(HttpRequestError.ConnectionError, $"{to?.GetLeftPart(UriPartial.Authority)} isn't an https address, so nothing is sent there.");
        }
        return _strict.SendAsync(request, cancellationToken);
    }
}

/// <summary>
/// A supplied scheme's options, built from the answer the request resolved, never another request's: kept per name for its
/// latest answer, so an unchanged provider keeps its discovery, and a request already under way keeps the options it began with.
/// Built as ASP.NET builds a scheme's at start (the app's configuration of every OpenID Connect handler, then the answer's,
/// then its post-configuration), then held to Levee's own: no secret of the app's, and a backchannel and discovery of
/// Levee's, guarded, whatever the app's configuration set.
/// </summary>
internal sealed partial class SuppliedSchemeOptions(IEnumerable<IConfigureOptions<OpenIdConnectOptions>> setups,
    IEnumerable<IPostConfigureOptions<OpenIdConnectOptions>> posts, IEnumerable<IValidateOptions<OpenIdConnectOptions>> validations,
    IHttpContextAccessor accessor, IHostEnvironment environment, SignInMethods methods, LeveeIdentityOptions identity, SuppliedSchemeWire wire, ILogger<SuppliedSchemeOptions> log,
    DevSignIn? dev = null)
    : IOptionsMonitor<OpenIdConnectOptions>
{
    // ASP.NET's own bound on a backchannel's answer.
    private const int Largest = 10 * 1024 * 1024;

    /// <summary>What a scheme's options were built from and held to: the answer, Levee's client, and Levee's own discovery, which the events never see.</summary>
    /// <remarks><c>StoodIn</c>: reached through Levee's dev provider, under <c>dotnet levee dev</c>, its discovery answering the answer's own issuer.</remarks>
    internal sealed record Held(ExternalScheme Answer, OpenIdConnectOptions Options, HttpClient Client, ConfigurationManager<OpenIdConnectConfiguration> Discovery,
        bool StoodIn = false);

    private readonly ConcurrentDictionary<string, Held> _built = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<OpenIdConnectOptions, Held> _held = [];

    public IHostEnvironment Environment => environment;

    public OpenIdConnectOptions CurrentValue => Get(Options.DefaultName);

    public OpenIdConnectOptions Get(string? name) =>
        name is not null && accessor.HttpContext?.RequestServices.GetRequiredService<ExternalSchemes>().Resolved(name) is { } answer
            ? For(answer)
            : throw new InvalidOperationException($"The external scheme {name} wasn't resolved for this request, so it has no options.");

    public IDisposable? OnChange(Action<OpenIdConnectOptions, string?> listener) => null;

    public OpenIdConnectOptions For(ExternalScheme answer)
    {
        // The issuer is compared as written, as it's bound: Uri's equality takes a host's casing as the same.
        if (_built.TryGetValue(answer.Name, out var kept) && kept.Answer == answer && kept.Answer.Authority.OriginalString == answer.Authority.OriginalString)
        {
            return kept.Options;
        }
        var options = new OptionsFactory<OpenIdConnectOptions>([.. setups, new ConfigureNamedOptions<OpenIdConnectOptions>(answer.Name, o => Apply(answer, o))], posts,
            validations).Create(answer.Name);
        var held = Hold(answer, options);
        options.Validate(answer.Name);
        // Held before it's published: a request that finds these options finds what they were built from.
        _held.AddOrUpdate(options, held);
        _built[answer.Name] = held;
        return options;
    }

    /// <summary>What the handler's options were built from: its answer, client and discovery.</summary>
    public Held HeldFor(OpenIdConnectOptions options) =>
        _held.TryGetValue(options, out var held) ? held : throw new InvalidOperationException("A supplied scheme's handler was given options Levee didn't build.");

    private void Apply(ExternalScheme answer, OpenIdConnectOptions o)
    {
        var callback = SuppliedSchemeProvider.Callback(identity.Paths, answer.Name);
        o.Authority = answer.Authority.OriginalString;
        o.ClientId = answer.ClientId;
        o.CallbackPath = callback;
        // Never asked: under the callback, where only the scheme's callback itself is handled.
        o.SignedOutCallbackPath = callback + "/signed-out";
        o.RemoteSignOutPath = callback + "/signed-out/remote";
        o.ResponseType = OpenIdConnectResponseType.Code;
        o.ResponseMode = OpenIdConnectResponseMode.Query;
        o.UsePkce = true;
        o.SaveTokens = false;
        o.SignInScheme = IdentityConstants.ExternalScheme;
        o.RequireHttpsMetadata = answer.Authority.Scheme == Uri.UriSchemeHttps;
        if (!o.Scope.Contains("email"))
        {
            o.Scope.Add("email");
        }
        foreach (var cookie in new[] { o.CorrelationCookie, o.NonceCookie })
        {
            // The provider sends the browser back by a top-level GET (query response mode), which carries a Lax cookie.
            cookie.SameSite = SameSiteMode.Lax;
            if (environment.IsDevelopment())
            {
                // A browser keeps no Secure cookie from http://localhost.
                cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            }
        }
    }

    // After the app's post-configuration, so nothing it set for every OpenID Connect handler reaches this provider.
    private Held Hold(ExternalScheme answer, OpenIdConnectOptions o)
    {
        // A secret the app configures for every OpenID Connect handler is another provider's: none is sent to this one.
        o.ClientSecret = null;
        var issuer = answer.Authority.OriginalString;
        if (dev is not null && dev.StandsIn(answer.Name))
        {
            return StandIn(answer, o, dev, identity.Paths);
        }
        var metadata = (issuer.EndsWith('/') ? issuer : issuer + "/") + ".well-known/openid-configuration";
        var client = new HttpClient(new HeldToAuthority(answer.Authority, methods.Localhost && environment.IsDevelopment(), wire))
        {
            Timeout = o.BackchannelTimeout,
            MaxResponseContentBufferSize = Largest,
        };
        ConfigurationManager<OpenIdConnectConfiguration> Discovery() =>
            new(metadata, new OpenIdConnectConfigurationRetriever(), new HttpDocumentRetriever(client) { RequireHttps = answer.Authority.Scheme == Uri.UriSchemeHttps });
        o.BackchannelHttpHandler = null;
        o.Backchannel = client;
        o.Configuration = null;
        o.MetadataAddress = metadata;
        o.ConfigurationManager = Discovery();
        if (answer.Confidential)
        {
            // A pushed request authenticates as the token request does, and the secret goes to the token request alone.
            o.PushedAuthorizationBehavior = PushedAuthorizationBehavior.Disable;
        }
        return new(answer, o, client, Discovery());
    }

    /// <summary>
    /// The scheme's options reaching Levee's dev provider, both discovery views and the client over its in-process wire, for
    /// this answer alone: its issuer the answer's authority as written, so every issuer check and the name's binding hold as
    /// they would against the real provider; the one flow the dev provider speaks, after whatever the app's configuration set.
    /// </summary>
    private static Held StandIn(ExternalScheme answer, OpenIdConnectOptions o, DevSignIn dev, LeveeIdentityPaths paths)
    {
        dev.Expect(answer.Name, answer.ClientId, SuppliedSchemeProvider.Callback(paths, answer.Name), answer.Authority.OriginalString);
        var metadata = DevSignIn.Marker(answer.Name, ".well-known/openid-configuration");
        var client = dev.Backchannel(o.BackchannelTimeout);
        client.MaxResponseContentBufferSize = Largest;
        o.BackchannelHttpHandler = null;
        o.Backchannel = client;
        o.Configuration = null;
        o.MetadataAddress = metadata;
        o.RequireHttpsMetadata = false;
        o.ConfigurationManager = DevSignIn.Discovery(metadata, client);
        DevSignIn.Code(o);
        return new(answer, o, client, DevSignIn.Discovery(metadata, client), StoodIn: true);
    }

    public void InsecureEndpoint(string name, string endpoint) => LogInsecureEndpoint(log, name, endpoint);

    public void Failed(string name, string? why) => LogFailed(log, name, why);

    [LoggerMessage(LogLevel.Error, "The external scheme {Name}'s provider names {Endpoint} to send the browser to, which isn't an https address, so no one is sent there. "
        + "Fix: the provider's discovery document names an https authorization_endpoint; or its scheme's authority is another provider's.")]
    private static partial void LogInsecureEndpoint(ILogger logger, string name, string endpoint);

    [LoggerMessage(LogLevel.Warning, "A sign-in with the external scheme {Name} didn't finish: {Why}")]
    private static partial void LogFailed(ILogger logger, string name, string? why);
}

/// <summary>A callback under Levee's prefix whose scheme resolves to nothing (withdrawn, or never a scheme): sent to sign in again.</summary>
internal sealed class UnresolvedCallback : IAuthenticationRequestHandler
{
    public const string Name = "Levee.Identity.ExternalCallback";

    public static readonly AuthenticationScheme Scheme = new(Name, null, typeof(UnresolvedCallback));

    private HttpContext? _http;

    public Task InitializeAsync(AuthenticationScheme scheme, HttpContext context)
    {
        _http = context;
        return Task.CompletedTask;
    }

    public Task<bool> HandleRequestAsync()
    {
        _http!.Response.Redirect(_http.Request.PathBase + SignInPages.Of(_http).Login);
        return Task.FromResult(true);
    }

    public Task<AuthenticateResult> AuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());

    public Task ChallengeAsync(AuthenticationProperties? properties) => Task.CompletedTask;

    public Task ForbidAsync(AuthenticationProperties? properties) => Task.CompletedTask;
}

internal static class SignInRunTime
{
    public static readonly RunTimeCheck SchemeAddedAsItRuns = new("Security",
        "The sign-in scheme {0} was added to (or taken from) the Host's schemes as it runs, where AddLeveeIdentity's o.SignIn.ExternalLogins(...) supplies them: "
        + "a scheme added on one replica is unknown to the others and gone after a restart, and the sign-in pages never offer it. "
        + "Fix: supply it from the app's read, o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>)), or add it at start where the Host composes sign-in, builder.AddLeveeHost(o => o.Identity(i => i.SignIn.ExternalLogins(), auth => auth.Add<YourScheme>(<YourOptions>))).");

    public static readonly RunTimeCheck VouchedInParentWrite = new("Security",
        "{0}, a write at a parent's level, read its caller's verified addresses, and an address a supplied scheme vouches for is judged by sending its source's read and {1}, "
        + "which a parent's write can't send: it could wait on a membership row the write holds until it commits. "
        + "Fix: read the caller's verified addresses (ICallerAddresses.MineAsync) in an operation that can send: a read, or a partition's write, an IScopedOperation.");
}
