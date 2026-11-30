using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Levee.AspNetCore;

[Brief("Signing in while developing, before the app's identity provider is wired",
    Shape = "In Development only: the Host's AddAuthentication().AddLeveeDevelopment(), and each web's AddAuthentication().AddLeveeDevelopmentSignIn() with app.MapLeveeDevelopmentSignIn(): pick a subject and a tenant at /_levee/sign-in, no password; the web holds the token in its cookie and ForwardCredentials forwards it as a bearer token the Host authenticates (claims sub and tenant). Either refuses to start outside Development; there the web's cookie with OpenID Connect (SaveTokens) and the Host's JwtBearer take the same places.",
    Index = "`AddLeveeDevelopment()` on the Host, `AddLeveeDevelopmentSignIn()` on a web, Development only",
    Doc = "docs/web.md#Signing in")]
public static class LeveeDevelopmentAuthentication
{
    /// <summary>The scheme's name, the default one in Development unless the app names another.</summary>
    public const string Scheme = "LeveeDevelopment";

    /// <summary>
    /// Development's stand-in for the Host's own authentication: a request whose bearer token a web's Development sign-in made
    /// (<c>AddLeveeDevelopmentSignIn</c>) is its caller, with the claims <c>sub</c> and <c>tenant</c> the token names; any other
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
            if (DevelopmentCredential.Read(authorization["Bearer ".Length..]) is not var (subject, tenant))
            {
                return Task.FromResult(AuthenticateResult.Fail("The Development token isn't one a web's Development sign-in makes."));
            }
            List<Claim> claims = [new(DevelopmentCredential.SubjectClaim, subject)];
            if (tenant is not null)
            {
                claims.Add(new(DevelopmentCredential.TenantClaim, tenant));
            }
            var user = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name, DevelopmentCredential.SubjectClaim, "role"));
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
