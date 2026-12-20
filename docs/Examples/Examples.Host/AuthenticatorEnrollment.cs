using Levee;
using Levee.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;

namespace Examples.Host;

// begin-snippet: authenticator-enrollment
// The app's page in the Host where a signed-in person sets up their authenticator app, over Identity's own store: the shared
// key shown (and its otpauth URI, which the page draws as a QR code), then the first code it shows confirms it.
internal sealed class AuthenticatorEnrollment(UserManager<IdentityUser> users, IUserStore<IdentityUser> store)
{
    /// <summary>The key to enter, or null once one is set up: a set-up key is never shown again, nor replaced here.</summary>
    public async Task<(string Key, Uri Uri)?> ShowAsync(IdentityUser user)
    {
        if (await users.GetTwoFactorEnabledAsync(user))
        {
            return null;
        }
        // One waiting from an earlier visit is shown again, so a page left half-way goes on. Kept through the store, which moves
        // no security stamp: Levee asks for it only once two-factor is enabled, so until then it signs no one in.
        if (await users.GetAuthenticatorKeyAsync(user) is not { Length: > 0 } key)
        {
            key = users.GenerateNewAuthenticatorKey();
            await ((IUserAuthenticatorKeyStore<IdentityUser>)store).SetAuthenticatorKeyAsync(user, key, CancellationToken.None);
        }
        // Written over the account as it was read, even with nothing new: Identity refuses it once another request has changed
        // the account since (enabled it), so a key in use is never shown.
        if (!(await users.UpdateAsync(user)).Succeeded)
        {
            return null;
        }
        // Labelled as the person knows the account, its email; its user name may be an id no one reads.
        var account = Uri.EscapeDataString(await users.GetEmailAsync(user) ?? await users.GetUserNameAsync(user) ?? user.Id);
        return (key, new Uri($"otpauth://totp/Examples:{account}?secret={key}&issuer=Examples&digits=6"));
    }

    /// <summary>
    /// Whether <paramref name="code"/>, from the app the key was entered in, set it up. Enabling it moves the account's stamp, so
    /// every sign-in of the account ends, this one too, and the person signs in again: their password, then this code.
    /// </summary>
    public async Task<bool> ConfirmAsync(IdentityUser user, string code) =>
        !await users.GetTwoFactorEnabledAsync(user)
        && await users.VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, code.Replace(" ", "", StringComparison.Ordinal))
        && (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded;
}
// end-snippet

// begin-snippet: authenticator-enrollment-routes
// The page's two steps, as the browser's session on the provider's pages: its principal is the person's token's claims, the
// account's id its sub (Identity's GetUserAsync reads a claim it doesn't carry). The key goes out with the antiforgery token
// the confirmation carries, which keeps the response from caches itself.
internal static class AuthenticatorEnrollmentRoutes
{
    public static IEndpointRouteBuilder MapAuthenticatorEnrollment(this IEndpointRouteBuilder app, string path)
    {
        var signedIn = new AuthorizeAttribute { AuthenticationSchemes = LeveeIdentitySession.Scheme };
        app.MapGet(path, async (HttpContext http, UserManager<IdentityUser> users, AuthenticatorEnrollment enrollment, IAntiforgery antiforgery) =>
        {
            if (await AccountAsync(http, users) is { } user && await enrollment.ShowAsync(user) is { } shown)
            {
                return Results.Ok(new { shown.Key, Uri = shown.Uri.AbsoluteUri, antiforgery.GetAndStoreTokens(http).RequestToken });
            }
            // No token marks this one, and a later visit may be shown a key.
            http.Response.Headers.CacheControl = "no-store";
            return Results.NotFound();
        }).RequireAuthorization(signedIn);
        app.MapPost(path, async (HttpContext http, UserManager<IdentityUser> users, AuthenticatorEnrollment enrollment, IAntiforgery antiforgery) =>
            http.Request.HasFormContentType && await antiforgery.IsRequestValidAsync(http) && await AccountAsync(http, users) is { } user
                && await enrollment.ConfirmAsync(user, (await http.Request.ReadFormAsync(http.RequestAborted))["code"].ToString())
                ? Results.NoContent()
                : Results.BadRequest()).RequireAuthorization(signedIn);
        return app;
    }

    private static async Task<IdentityUser?> AccountAsync(HttpContext http, UserManager<IdentityUser> users) =>
        http.User.FindFirst(LeveeClaims.Subject)?.Value is { } subject ? await users.FindByIdAsync(subject) : null;
}
// end-snippet
