using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;

namespace Levee.Identity;

/// <summary>
/// The staff member the provider's own pages act for (approving a call, taking a credential), established one way for every such
/// page: signed in here within a fresh sign-in's minutes, their account as it is now still able to sign in, and staff under a live
/// grant of the platform's staff the Host keeps. Asked again on every request, so a revocation or a lockout ends it at the next.
/// </summary>
internal sealed class StaffOnPages(UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, Accounts accounts, StaffUnit staff,
    StaffOptions? kept = null)
{
    /// <summary>The staff member as these pages send for them; null where the request's sign-in doesn't hold all of it now.</summary>
    public async Task<StaffSignedIn?> SignedInAsync(HttpContext http)
    {
        var cookie = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (kept is not { Declared: true } || !accounts.Fresh(cookie) || cookie.Principal is not { } principal
            || await signIn.ValidateSecurityStampAsync(principal) is not { } user || !await signIn.CanSignInAsync(user)
            || users.SupportsUserLockout && await users.IsLockedOutAsync(user))
        {
            return null;
        }
        return await staff.MatchAsync(user.Id, [], http.RequestAborted) is not null ? new StaffSignedIn(user.Id) : null;
    }
}
