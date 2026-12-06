using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// The Host's sign-in endpoints: Identity's pages, and OpenIddict's authorization, token and end-session endpoints, each
/// issuing Levee's claims (<see cref="LeveeClaims"/>) and nothing of the app's, so the generated mapping reads every token
/// the same way.
/// </summary>
public static class IdentityEndpoints
{
    internal const string Authorize = "connect/authorize";
    internal const string Token = "connect/token";
    internal const string EndSession = "connect/endsession";
    internal const string Revoke = "connect/revoke";
    internal const string Introspect = "connect/introspect";
    internal const string Device = "connect/device";

    /// <summary>Where a device's user approves it: a page of the Identity area, signed in by Identity's cookie.</summary>
    internal const string Verify = "Identity/Account/Device";

    /// <summary>A client's application property naming the scope key it was registered for.</summary>
    internal const string ScopeProperty = "levee_scope";

    /// <summary>A client's application property marking it the platform's own.</summary>
    internal const string PlatformProperty = "levee_platform";

    /// <summary>A client's application property naming the access words it was registered for.</summary>
    internal const string AccessProperty = "levee_access";

    /// <summary>A client's application property marking it a resource server, which introspects tokens and gets none.</summary>
    internal const string ResourceServerProperty = "levee_resource_server";

    /// <summary>Whether a request is for Identity's own pages (its area), or the endpoints that hand a browser to them: authenticated by Identity's cookie.</summary>
    internal static bool Pages(PathString path) =>
        path.StartsWithSegments("/Identity", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/" + Authorize, StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/" + EndSession, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Maps Identity's pages and the token endpoints' handlers, after <c>app.UseAuthentication()</c> and
    /// <c>app.UseAuthorization()</c>, so Identity's own pages read their cookie before they're authorized. An app restyles a page
    /// by adding its own at the same path under <c>Areas/Identity/Pages</c>, as Identity documents.
    /// </summary>
    public static IEndpointRouteBuilder MapLeveeIdentity(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapRazorPages();
        endpoints.MapMethods("/" + Authorize, ["GET", "POST"], (Delegate)AuthorizeAsync);
        endpoints.MapPost("/" + Token, (Delegate)TokenAsync);
        endpoints.MapMethods("/" + EndSession, ["GET", "POST"], (Delegate)EndSessionAsync);
        return endpoints;
    }

    // Who Identity's cookie says signed in, as recently as the client asks, becomes a person's token; anyone else signs in
    // first, unless the client asked that no one be asked.
    private static async Task<IResult> AuthorizeAsync(HttpContext http, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("Not an OpenID Connect request.");
        var cookie = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        var recent = !request.HasPromptValue(PromptValues.Login)
            && (request.MaxAge is not { } maxAge || cookie.Properties?.IssuedUtc is { } issued && DateTimeOffset.UtcNow - issued <= TimeSpan.FromSeconds(maxAge));
        if (cookie.Principal is { } signedIn && recent && await users.GetUserAsync(signedIn) is { } user && await signIn.CanSignInAsync(user))
        {
            return await PersonAsync(users, http.RequestServices.GetRequiredService<IOptions<IdentityOptions>>().Value, user, request.GetScopes());
        }
        if (request.HasPromptValue(PromptValues.None))
        {
            return Refused(Errors.LoginRequired, "No one is signed in, and the client asked that no one be asked.");
        }
        // Back here once signed in, with every parameter it came with (a form's too) but the prompt to sign in again, now answered.
        var parameters = (http.Request.HasFormContentType ? http.Request.Form.AsEnumerable() : http.Request.Query.AsEnumerable())
            .Where(p => p.Key != Parameters.Prompt);
        return Results.Challenge(new() { RedirectUri = http.Request.PathBase + http.Request.Path + QueryString.Create(parameters) },
            [IdentityConstants.ApplicationScheme]);
    }

    private static async Task<IResult> TokenAsync(HttpContext http, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
        IOpenIddictApplicationManager applications, IOptions<IdentityOptions> identity)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("Not an OpenID Connect request.");
        if (request.IsClientCredentialsGrantType())
        {
            return await ClientAsync(applications, request);
        }
        if (request.IsAuthorizationCodeGrantType() || request.IsRefreshTokenGrantType() || request.IsDeviceCodeGrantType())
        {
            // The code or refresh token's own claims, as they were issued: whoever they name must still be able to sign in, and
            // still be who they were (a password changed or a sign-out everywhere since moves the security stamp).
            var issued = (await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)).Principal;
            if (issued?.GetClaim(Claims.Subject) is not { } subject
                || await users.FindByIdAsync(subject) is not { } user
                || !await signIn.CanSignInAsync(user)
                || (users.SupportsUserLockout && await users.IsLockedOutAsync(user))
                || (users.SupportsUserSecurityStamp && issued.GetClaim(identity.Value.ClaimsIdentity.SecurityStampClaimType) != await users.GetSecurityStampAsync(user)))
            {
                return Refused(Errors.InvalidGrant, "The sign-in this token carries no longer holds.");
            }
            return await PersonAsync(users, identity.Value, user, issued.GetScopes());
        }
        return Refused(Errors.UnsupportedGrantType, "The grant type isn't one this server issues tokens for.");
    }

    private static async Task<IResult> PersonAsync(UserManager<IdentityUser> users, IdentityOptions identity, IdentityUser user, IEnumerable<string> scopes) =>
        Results.SignIn(await PersonPrincipalAsync(users, identity, user, scopes), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);

    /// <summary>A person's token's claims: who they are, and that they're a person; where they belong is their memberships.</summary>
    internal static async Task<ClaimsPrincipal> PersonPrincipalAsync(UserManager<IdentityUser> users, IdentityOptions identity, IdentityUser user,
        IEnumerable<string> scopes)
    {
        var claims = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role)
            .SetClaim(Claims.Subject, await users.GetUserIdAsync(user))
            .SetClaim(LeveeClaims.Caller, LeveeClaims.Of(Caller.Person));
        if (users.SupportsUserSecurityStamp)
        {
            // Kept in the code and refresh token alone, never an access token: what a refresh is checked against.
            claims.SetClaim(identity.ClaimsIdentity.SecurityStampClaimType, await users.GetSecurityStampAsync(user));
        }
        claims.SetScopes(scopes).SetResources(LeveeIdentityServiceCollectionExtensions.Audience);
        claims.SetDestinations(c => c.Type switch
        {
            Claims.Subject => [Destinations.AccessToken, Destinations.IdentityToken],
            LeveeClaims.Caller => [Destinations.AccessToken],
            _ => [],
        });
        return new ClaimsPrincipal(claims);
    }

    // A server's client: OpenIddict verified its secret; what it was registered as (a scope's, the platform's) is its token.
    private static async Task<IResult> ClientAsync(IOpenIddictApplicationManager applications, OpenIddictRequest request)
    {
        if (request.ClientId is not { } id || await applications.FindByClientIdAsync(id) is not { } application)
        {
            return Refused(Errors.InvalidClient, "The client isn't registered.");
        }
        var properties = await applications.GetPropertiesAsync(application);
        var scope = properties.TryGetValue(ScopeProperty, out var key) && key.ValueKind == JsonValueKind.String ? key.GetString() : null;
        var platform = properties.TryGetValue(PlatformProperty, out var flag) && flag.ValueKind == JsonValueKind.True;
        string[] access = properties.TryGetValue(AccessProperty, out var words) && words.ValueKind == JsonValueKind.Array
            ? [.. words.EnumerateArray().Where(w => w.ValueKind == JsonValueKind.String).Select(w => w.GetString()!).Where(w => !string.IsNullOrWhiteSpace(w))]
            : [];
        if (string.IsNullOrWhiteSpace(scope) == !platform || access.Length == 0)
        {
            return Refused(Errors.UnauthorizedClient, "The client is registered for neither one scope nor the platform, or for no access.");
        }
        var claims = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role)
            .SetClaim(Claims.Subject, id)
            .SetClaim(LeveeClaims.Caller, LeveeClaims.Of(platform ? Caller.Platform : Caller.Client));
        if (!platform)
        {
            claims.SetClaim(LeveeClaims.Scope, scope);
        }
        foreach (var word in access)
        {
            claims.AddClaim(LeveeClaims.Access, word);
        }
        claims.SetScopes(request.GetScopes()).SetResources(LeveeIdentityServiceCollectionExtensions.Audience);
        claims.SetDestinations(c => c.Type is Claims.Subject or LeveeClaims.Caller or LeveeClaims.Scope or LeveeClaims.Access ? [Destinations.AccessToken] : []);
        return Results.SignIn(new ClaimsPrincipal(claims), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static async Task<IResult> EndSessionAsync(HttpContext http)
    {
        await http.SignOutAsync(IdentityConstants.ApplicationScheme);
        return Results.SignOut(new() { RedirectUri = "/" }, [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }

    private static IResult Refused(string error, string description) =>
        Results.Forbid(new(new Dictionary<string, string?>
        {
            [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
        }), [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
}
