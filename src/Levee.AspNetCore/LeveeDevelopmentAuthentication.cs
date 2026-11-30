using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Levee.AspNetCore;

[Brief("Signing in while developing, before the app's identity provider is wired",
    Shape = "In Development only: each web's AddAuthentication().AddLeveeDevelopmentSignIn(new(\"sub\", \"Subject\"), new(\"tenant\", \"Tenant\")) with app.MapLeveeDevelopmentSignIn(), its fields the app's (the claims its identity provider's tokens carry); /_levee/sign-in asks for them, no password, the web holds the token in its cookie and ForwardCredentials forwards it, only for a caller who signed in, as a bearer token. The Host's AddAuthentication().AddLeveeDevelopment() makes each field a claim of its name, so the one delegate MapLeveeOperations takes makes the principal in Development and in production alike. Either refuses to start outside Development; there the web's cookie with OpenID Connect (SaveTokens) and the Host's JwtBearer (MapInboundClaims = false) take the same places.",
    Index = "`AddLeveeDevelopment()` on the Host, `AddLeveeDevelopmentSignIn(fields)` on a web, Development only",
    Doc = "docs/web.md#Signing in")]
public static class LeveeDevelopmentAuthentication
{
    /// <summary>The scheme's name, the default one in Development unless the app names another.</summary>
    public const string Scheme = "LeveeDevelopment";

    /// <summary>
    /// Development's stand-in for the Host's own authentication: a request whose bearer token a web's Development sign-in made
    /// (<c>AddLeveeDevelopmentSignIn</c>) is its caller, each value the web's form asked a claim of its name, as the identity
    /// provider's token would carry it; the delegate <c>MapLeveeOperations</c> takes makes the principal from them. Any other
    /// request is left to the app's schemes. The Host refuses to start outside Development with it registered.
    /// </summary>
    public static AuthenticationBuilder AddLeveeDevelopment(this AuthenticationBuilder authentication)
    {
        ArgumentNullException.ThrowIfNull(authentication);
        authentication.Services.AddHostedService<OnlyInDevelopment>();
        authentication.Services.PostConfigure<AuthenticationOptions>(o => o.DefaultScheme ??= Scheme);
        return authentication.AddScheme<AuthenticationSchemeOptions, DevelopmentHandler>(Scheme, null);
    }

    private sealed class DevelopmentHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var authorization = Request.Headers.Authorization.ToString();
            if (!authorization.StartsWith("Bearer " + DevelopmentCredential.Prefix, StringComparison.Ordinal))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }
            if (DevelopmentCredential.Read(authorization["Bearer ".Length..]) is not { } values)
            {
                return Task.FromResult(AuthenticateResult.Fail("The Development token isn't one a web's Development sign-in makes."));
            }
            // The first value is who signed in, as the sign-in's form asks it first.
            var user = new ClaimsPrincipal(new ClaimsIdentity(values.Select(v => new Claim(v.Key, v.Value)), Scheme.Name, values[0].Key, "role"));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(user, Scheme.Name)));
        }
    }

    private sealed class OnlyInDevelopment(IHostEnvironment environment) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => environment.IsDevelopment() ? Task.CompletedTask
            : throw new InvalidOperationException(DevelopmentCredential.OutsideDevelopment.Format("The Host's Development authentication (AddLeveeDevelopment)", environment.EnvironmentName));

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
