using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;

namespace Levee.Identity;

/// <summary>
/// The staff member the provider's own pages act for (approving a call, taking a credential), established one way for every such
/// page: signed in here within a fresh sign-in's minutes, that sign-in not ended, its security stamp still the account's, their
/// account as it is now still able to sign in, and staff the pages serve (<see cref="StaffServed"/>). Asked again on every
/// request, so a revocation, a sign-out elsewhere or a lockout ends it at the next. Read from the cookie as its handler read it,
/// and checked here rather than left to the cookie's validation event, which a Host may replace with one that checks nothing.
/// </summary>
internal sealed class StaffOnPages(UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, Accounts accounts, SessionEnds ends, StaffServed served)
{
    /// <summary>The staff member as these pages send for them; null where the request's sign-in doesn't hold all of it now.</summary>
    public async Task<StaffSignedIn?> SignedInAsync(HttpContext http)
    {
        if (!served.Kept || await PresentedCookie.ReadAsync(http) is not { } cookie || !accounts.Fresh(cookie.Properties)
            || !cookie.Properties.Items.TryGetValue(Accounts.SignInId, out var session) || session is not { Length: > 0 }
            || await ends.EndedAsync(session, http.RequestAborted)
            || await signIn.ValidateSecurityStampAsync(cookie.Principal) is not { } user || !await signIn.CanSignInAsync(user)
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

    public async Task<bool> ServesAsync(string subject, CancellationToken ct, bool bounded = false) =>
        Kept && await staff.MatchAsync(subject, await VerifiedAddresses.OfAsync(services, new Dispatcher.Member(subject), "The staff pages", ct), ct, bounded) is not null;
}
