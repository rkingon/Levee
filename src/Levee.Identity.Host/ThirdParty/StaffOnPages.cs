using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;

namespace Levee.Identity;

/// <summary>
/// The staff member the provider's own pages act for (approving a call, taking a credential), established one way for every such
/// page: signed in here within a fresh sign-in's minutes, their account as it is now still able to sign in, and staff the pages
/// serve (<see cref="StaffServed"/>). Asked again on every request, so a revocation or a lockout ends it at the next.
/// </summary>
internal sealed class StaffOnPages(UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, Accounts accounts, StaffServed served)
{
    /// <summary>The staff member as these pages send for them; null where the request's sign-in doesn't hold all of it now.</summary>
    public async Task<StaffSignedIn?> SignedInAsync(HttpContext http)
    {
        var cookie = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        // The account and its stamp are the protected cookie's own, as it was presented, as its freshness is: never the principal
        // the app's claims transformation returns for it, which may name anyone.
        if (!served.Kept || !cookie.Succeeded || !accounts.Fresh(cookie) || PresentedCookie.Of(http) is not { } presented
            || await signIn.ValidateSecurityStampAsync(presented) is not { } user || !await signIn.CanSignInAsync(user)
            || users.SupportsUserLockout && await users.IsLockedOutAsync(user))
        {
            return null;
        }
        return await served.ServesAsync(user.Id, http.RequestAborted) ? new StaffSignedIn(user.Id) : null;
    }
}

/// <summary>
/// Whether the provider's pages serve a person as staff now: the app keeps the platform's staff (<c>o.Staff()</c>), and a live
/// grant of it holds them, matched as signing in matches them, by the addresses the Host verifies for them now. Asked by the
/// pages for their person and by the approvals as a call is asked for, so an approval is kept only for someone who can give it.
/// </summary>
internal sealed class StaffServed(StaffUnit staff, IServiceProvider services, StaffOptions? kept = null)
{
    /// <summary>Whether the app keeps the platform's staff at all; without it, these pages serve no one.</summary>
    public bool Kept => kept is { Declared: true };

    public async Task<bool> ServesAsync(string subject, CancellationToken ct) =>
        Kept && await staff.MatchAsync(subject, await VerifiedAddresses.OfAsync(services, new Dispatcher.Member(subject), "The staff pages", ct), ct) is not null;
}
