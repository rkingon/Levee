using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Levee.Identity;

/// <summary>
/// A browser signed in on the provider's pages, as a route of the Host's own acts for it: what a consent in a Host names
/// (<c>MapLeveeConsent&lt;TPage&gt;(..., LeveeIdentitySession.Scheme, LeveeSignIn.Principal)</c>), its form's page, begin and
/// callback each the session's, so the antiforgery token the page renders is the one the begin checks.
/// </summary>
public static class LeveeIdentitySession
{
    /// <summary>
    /// The scheme: Identity's cookie, held as a person's sign-in is held (its stamp as it is now, not locked out, not a guest's
    /// account), in a person's token's claims (<c>sub</c>, <c>levee_caller</c>, the sign-in's <c>sid</c>), so the app's generated
    /// <c>LeveeSignIn.Principal</c> makes its person from it, and in Identity's user id claim, so a page of the app's own in the Host
    /// finds the account by <c>UserManager.GetUserAsync(User)</c>. No one where none is; its challenge is the sign-in page. No route
    /// authenticates by it but one that names it.
    /// </summary>
    public const string Scheme = "Levee.Identity.Session";
}

internal sealed class IdentitySessionHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users, Accounts accounts)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    // Read as device approval reads its person: the cookie's own checks (an ended sign-in, a guest moved) and then the account
    // as it is now, since what this route sends is sent at once, never through a token exchange that would check it later.
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (await PresentedCookie.ReadAsync(Context) is not { Principal: var signedIn, Properties: var properties } || Accounts.IsGuest(properties))
        {
            return AuthenticateResult.NoResult();
        }
        if (await signIn.ValidateSecurityStampAsync(signedIn) is not { } user || (users.SupportsUserLockout && await users.IsLockedOutAsync(user))
            || !await signIn.CanSignInAsync(user) || await accounts.GuestAccountAsync(user.Id, Context.RequestAborted))
        {
            return AuthenticateResult.NoResult();
        }
        var claims = new List<Claim> { new(LeveeClaims.Subject, user.Id), new(LeveeClaims.Caller, LeveeClaims.Of(Caller.Person)) };
        if (properties.Items.TryGetValue(Accounts.SignInId, out var session) && session is { Length: > 0 })
        {
            claims.Add(new(LeveeClaims.SessionId, session));
        }
        // What Identity reads the account by (UserManager.GetUserAsync(User)) on the app's pages here; never a second of a claim
        // above, which LeveeSignIn.Principal refuses.
        if (claims.All(c => c.Type != users.Options.ClaimsIdentity.UserIdClaimType))
        {
            claims.Add(new(users.Options.ClaimsIdentity.UserIdClaimType, user.Id));
        }
        return AuthenticateResult.Success(new(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name, LeveeClaims.Subject, null)), Scheme.Name));
    }
}
