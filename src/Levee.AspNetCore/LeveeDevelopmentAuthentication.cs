using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Levee.AspNetCore;

[Brief("Signing in while developing (a web, curl, an MCP client, a test over HTTP)",
    Shape = "Each web: AddAuthentication().AddLeveeDevelopmentSignIn(new DevelopmentSignInField(\"sub\", \"Subject\")), app.MapLeveeDevelopmentSignIn() at /sign-in and /sign-out (o.Paths moves them), its page o.Pages.DevelopmentSignIn<YourDevelopmentSignInPage>() (@inherits LeveePage<DevelopmentSignInState>); the Host: AddAuthentication().AddLeveeDevelopment(), one MapLeveeOperations delegate for Development and production. Development only. Never beside Levee.Identity, which takes its own tokens alone: there a command line signs a person in as a device does (LeveeDeviceSignIn).",
    Index = "`AddLeveeDevelopment()` on the Host, `AddLeveeDevelopmentSignIn(fields)` on a web, Development only",
    Doc = "docs/web.md#Signing in")]
public static class LeveeDevelopmentAuthentication
{
    /// <summary>The scheme's name, the default one in Development unless the app names another.</summary>
    public const string Scheme = "LeveeDevelopment";

    /// <summary>
    /// Development's stand-in for the Host's own authentication: a request whose bearer token a web's Development sign-in made
    /// (<c>AddLeveeDevelopmentSignIn</c>) is its caller, each value the web's form asked a claim of its name, as the identity
    /// provider's token would carry it; the delegate <c>MapLeveeOperations</c> takes makes the principal from them. A token with
    /// Development's prefix that it can't read fails; any other request it answers no result and forwards nowhere, so where
    /// it's the default scheme no other scheme reads it. A Host on Levee.Identity takes the provider's tokens alone, and a
    /// person signs in to it from a command line as a device does (Levee.Client's <c>LeveeDeviceSignIn</c>). The Host refuses
    /// to start outside Development with it registered.
    /// </summary>
    public static AuthenticationBuilder AddLeveeDevelopment(this AuthenticationBuilder authentication)
    {
        ArgumentNullException.ThrowIfNull(authentication);
        authentication.Services.AddHostedService<OnlyInDevelopment>();
        // MCP, which has no HTTP of its own, maps the request's caller as /ops does.
        authentication.Services.AddHttpContextAccessor();
        authentication.Services.TryAddScoped<IRequestCredential, HttpRequestCredential>();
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
            var token = authorization["Bearer ".Length..];
            var properties = new AuthenticationProperties();
            properties.StoreTokens([new AuthenticationToken { Name = "access_token", Value = token }]);
            // Development's staff, as 0.17's mapping read staff of these claims and the identity provider's validation keeps a
            // staff token's: the mapping makes staff of this alone, kept by the token the result carries.
            if (StaffClaims.Of(user) is { } staff)
            {
                CredentialMappings.Add(Context, token, new(Scheme.Name, Caller.Staff, staff.Subject, staff.Session, null,
                    System.Collections.Frozen.FrozenSet<string>.Empty, null));
            }
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(user, properties, Scheme.Name)));
        }
    }

    private sealed class OnlyInDevelopment(IHostEnvironment environment) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => environment.IsDevelopment() ? Task.CompletedTask
            : throw new InvalidOperationException(DevelopmentCredential.OutsideDevelopment.Format("The Host's Development authentication (AddLeveeDevelopment)", environment.EnvironmentName));

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
