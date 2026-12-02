using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using Examples.Adapters;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Examples.Host;

internal static class Identity
{
    // begin-snippet: separate-context-registration
    public static IServiceCollection AddIdentityStore(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment) =>
        services
            .AddKeyedSingleton("identity", (_, _) => LeveeDataSource.Create(configuration, environment, "identity")) // a role of its own
            .AddLeveeSeparateContext<IdentityDb>((provider, o) => o.UseNpgsql(provider.GetRequiredKeyedService<NpgsqlDataSource>("identity")))
            .AddLeveeSeparateContext<UsersDb>((provider, o) => o.UseNpgsql(provider.GetRequiredKeyedService<NpgsqlDataSource>("identity")));
    // end-snippet

    // begin-snippet: identity-provider
    // Identity checks the password on its own sign-in page; OpenIddict issues the web its tokens and validates each one
    // the web forwards.
    public static IServiceCollection AddIdentityProvider(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddIdentity<IdentityUser, IdentityRole>().AddEntityFrameworkStores<UsersDb>().AddDefaultUI().AddDefaultTokenProviders();
        services.AddRazorPages();
        services.AddOpenIddict()
            .AddCore(o => o.UseEntityFrameworkCore().UseDbContext<IdentityDb>())
            .AddServer(o =>
            {
                o.SetAuthorizationEndpointUris("connect/authorize").SetTokenEndpointUris("connect/token");
                o.AllowAuthorizationCodeFlow().RequireProofKeyForCodeExchange();
                o.RegisterScopes(Scopes.Profile);
                o.AddSigningCertificate(X509CertificateLoader.LoadPkcs12FromFile(configuration["Identity:Signing:Path"]!, configuration["Identity:Signing:Password"]))
                    .AddEncryptionCertificate(X509CertificateLoader.LoadPkcs12FromFile(configuration["Identity:Encryption:Path"]!, configuration["Identity:Encryption:Password"]));
                o.UseAspNetCore().EnableAuthorizationEndpointPassthrough();
            })
            .AddValidation(o =>
            {
                o.UseLocalServer();
                o.UseAspNetCore();
            });
        // AddIdentity makes its cookie the default; an operation's caller is the bearer token a web forwards, and the
        // cookie is the sign-in page's alone.
        services.AddAuthentication(o =>
        {
            o.DefaultAuthenticateScheme = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;
            o.DefaultChallengeScheme = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;
        });
        return services;
    }
    // end-snippet

    // begin-snippet: identity-authorize
    // The sign-in endpoint is the Host's: who Identity's cookie says signed in becomes the claims the access token carries,
    // named as the Host's principal factory reads them.
    public static void MapIdentityProvider(this WebApplication app)
    {
        app.MapRazorPages();
        app.MapMethods("connect/authorize", ["GET", "POST"], async (HttpContext http, UserManager<IdentityUser> users) =>
        {
            var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("Not an OpenID Connect request.");
            if ((await http.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Principal is not { } signedIn
                || await users.GetUserAsync(signedIn) is not { } user)
            {
                return Results.Challenge(new() { RedirectUri = http.Request.PathBase + http.Request.Path + http.Request.QueryString },
                    [IdentityConstants.ApplicationScheme]);
            }
            var identity = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role)
                .SetClaim(Claims.Subject, await users.GetUserIdAsync(user))
                .SetClaim("tenant", (await users.GetClaimsAsync(user)).FirstOrDefault(c => c.Type == "tenant")?.Value)
                .SetClaims(Claims.Role, [.. await users.GetRolesAsync(user)])
                .SetScopes(request.GetScopes())
                .SetDestinations(_ => [Destinations.AccessToken]);
            return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        });
    }
    // end-snippet
}
