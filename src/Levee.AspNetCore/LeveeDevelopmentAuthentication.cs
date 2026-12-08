using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Levee.AspNetCore;

[Brief("Signing in while developing (a web, curl, an MCP client, a test over HTTP)",
    Shape = "Each web's AddAuthentication().AddLeveeDevelopmentSignIn(new(\"sub\", \"Subject\"), new(\"tenant\", \"Tenant\")) and app.MapLeveeDevelopmentSignIn(), the fields the identity provider's token claims: /_levee/sign-in asks for them (no password), the cookie keeps the token, ForwardCredentials sends it as a bearer. The Host's AddAuthentication().AddLeveeDevelopment() makes each a claim, so one MapLeveeOperations delegate serves Development and production. Both refuse to start outside Development.",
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
            if (!authorization.StartsWith("Bearer " + DevelopmentToken.Prefix, StringComparison.Ordinal))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }
            if (DevelopmentToken.Read(authorization["Bearer ".Length..]) is not { } values)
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
