using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Levee.Identity;

/// <summary>
/// ASP.NET's scheme registry where the app supplies schemes as it runs: those added at start, then, by name, the source's,
/// resolved for the request asking. A provider's callback under <see cref="Prefix"/> is handled by its scheme, resolved from
/// the path, on any replica and after a restart, ahead of every other handler, so the prefix is Levee's: a name there that
/// resolves to nothing is sent to sign in again, never to another handler. Nothing is added once it's composed.
/// </summary>
internal sealed class SuppliedSchemeProvider : AuthenticationSchemeProvider
{
    public const string Prefix = "/signin-external";

    public static string Callback(string name) => Prefix + "/" + name;

    private readonly IHttpContextAccessor _accessor;

    // Set once the base has added the composition's schemes, through the same overrides.
    private readonly bool _composed;

    public SuppliedSchemeProvider(IOptions<AuthenticationOptions> options, IHttpContextAccessor accessor) : base(options)
    {
        _accessor = accessor;
        _composed = true;
    }

    public override async Task<AuthenticationScheme?> GetSchemeAsync(string name) =>
        await base.GetSchemeAsync(name) ?? (name == UnresolvedCallback.Name ? UnresolvedCallback.Scheme : await SuppliedAsync(name));

    public override async Task<IEnumerable<AuthenticationScheme>> GetRequestHandlerSchemesAsync()
    {
        var handlers = await base.GetRequestHandlerSchemesAsync();
        if (_accessor.HttpContext is not { } http || !http.Request.Path.StartsWithSegments(Prefix, out var rest))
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

/// <summary>A supplied provider's OpenID Connect handler, its options those built from what this request resolved.</summary>
internal sealed class SuppliedSchemeHandler(SuppliedSchemeOptions options, ILoggerFactory logger, HtmlEncoder html, UrlEncoder url)
    : OpenIdConnectHandler(options, logger, html, url);

/// <summary>
/// A supplied scheme's options, built from the answer the request resolved, never another request's: kept per name for its
/// latest answer, so an unchanged provider keeps its discovery, and a request already under way keeps the options it began with.
/// Built as ASP.NET builds a scheme's at start (the app's configuration of every OpenID Connect handler, then the answer's,
/// then its post-configuration), and validated.
/// </summary>
internal sealed partial class SuppliedSchemeOptions(IEnumerable<IConfigureOptions<OpenIdConnectOptions>> setups,
    IEnumerable<IPostConfigureOptions<OpenIdConnectOptions>> posts, IEnumerable<IValidateOptions<OpenIdConnectOptions>> validations,
    IHttpContextAccessor accessor, IHostEnvironment environment, ILogger<SuppliedSchemeOptions> log) : IOptionsMonitor<OpenIdConnectOptions>
{
    private readonly ConcurrentDictionary<string, (ExternalScheme Answer, OpenIdConnectOptions Options)> _built = new(StringComparer.Ordinal);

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
        // A secret the app configures for every OpenID Connect handler is another provider's: none is sent to this one.
        options.ClientSecret = null;
        options.Validate(answer.Name);
        _built[answer.Name] = (answer, options);
        return options;
    }

    private void Apply(ExternalScheme answer, OpenIdConnectOptions o)
    {
        var issuer = answer.Authority.OriginalString;
        var callback = SuppliedSchemeProvider.Callback(answer.Name);
        o.Authority = issuer;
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
        var redirecting = o.Events.OnRedirectToIdentityProvider;
        o.Events.OnRedirectToIdentityProvider = async context =>
        {
            if (!Uri.TryCreate(context.ProtocolMessage.IssuerAddress, UriKind.Absolute, out var endpoint) || !ExternalSchemes.Secure(endpoint, environment, query: true))
            {
                LogInsecureEndpoint(log, answer.Name, context.ProtocolMessage.IssuerAddress);
                context.HandleResponse();
                context.Response.Redirect(context.Request.PathBase + SignInPages.Login);
                return;
            }
            // Carried in the protected state, so the callback is answered only under the issuer the browser was sent to.
            context.Properties.Items[ExternalSchemes.AuthorityItem] = issuer;
            await redirecting(context);
        };
        var codeReceived = o.Events.OnAuthorizationCodeReceived;
        o.Events.OnAuthorizationCodeReceived = async context =>
        {
            Keep(context);
            if (context.Properties?.Items.TryGetValue(ExternalSchemes.AuthorityItem, out var sent) != true || sent != issuer)
            {
                context.Fail("The provider answering isn't the one the sign-in was sent to.");
                return;
            }
            await codeReceived(context);
        };
        var validated = o.Events.OnTokenValidated;
        o.Events.OnTokenValidated = async context =>
        {
            // The discovery document names the issuer the handler accepts; the scheme's name is bound to the one answered.
            if (context.SecurityToken?.Issuer != issuer)
            {
                context.Fail("The provider's token names another issuer than the scheme's.");
                return;
            }
            await validated(context);
        };
        var failed = o.Events.OnRemoteFailure;
        o.Events.OnRemoteFailure = async context =>
        {
            await failed(context);
            if (context.Result is not null)
            {
                return;
            }
            LogFailed(log, answer.Name, context.Failure?.Message);
            context.HandleResponse();
            // The page the challenge named reads the browser's external sign-in, and another flow's could still be there.
            await context.HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            // So the page the challenge named reads no external sign-in, and says so.
            var back = context.Properties?.RedirectUri ?? context.HttpContext.Items[Back] as string;
            context.Response.Redirect(back is ['/', not '/' and not '\\', ..] ? back : context.Request.PathBase + SignInPages.Login);
        };
    }

    private const string Back = "levee.external.back";

    // A refusal's result carries no ticket, so the page the challenge named is kept for the failure's redirect, at the first
    // event of the code's flow, before any handler of the app's: a refusal of theirs lands there too.
    private static void Keep(RemoteAuthenticationContext<OpenIdConnectOptions> context) => context.HttpContext.Items[Back] = context.Properties?.RedirectUri;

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
        _http!.Response.Redirect(_http.Request.PathBase + SignInPages.Login);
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
        + "Fix: supply it from the app's read, o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>)), or add it at start on what AddLeveeIdentity answers.");

    public static readonly RunTimeCheck VouchedInParentWrite = new("Security",
        "{0}, a write at a parent's level, read its caller's verified addresses, and an address a supplied scheme vouches for is judged by sending its source's read and {1}, "
        + "which a parent's write can't send: it could wait on a membership row the write holds until it commits. "
        + "Fix: read the caller's verified addresses (ICallerAddresses.MineAsync) in an operation that can send: a read, or a partition's write, an IScopedOperation.");
}
