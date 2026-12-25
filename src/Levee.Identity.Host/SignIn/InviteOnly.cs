using System.Security.Claims;

namespace Levee.Identity;

/// <summary>
/// Whether a new account may be made, under <c>o.SignIn.InviteOnly()</c>: only for an address just proved (a code's, or the email
/// an external login's provider vouches for) that a pending invitation names, a partition's or a parent's, or, where Levee keeps
/// staff, that a live grant would match as they sign in, read as the system before anything is made. Undeclared, every account
/// may be.
/// </summary>
internal sealed class InviteOnlyAdmission(SignInMethods methods, Dispatcher dispatcher, LoginEvidence evidence, StaffUnit staff, StaffOptions? staffKept = null)
{
    public bool Holds => methods.InviteOnlyDeclared;

    public async Task<bool> AdmitsAsync(string? address, CancellationToken ct)
    {
        if (!methods.InviteOnlyDeclared)
        {
            return true;
        }
        if (Levee.Addresses.Canonical(address) is not { } canonical)
        {
            return false;
        }
        // Read as a person no one is, so their own memberships are none and only what's pending to the address counts.
        var standing = await dispatcher.MemberStandingAsync(Guid.NewGuid().ToString(), [canonical], ct);
        // The grant itself is matched once the account exists, as anyone's is.
        return standing.Invitations.Count > 0 || staffKept?.Declared == true && await staff.AdmitsAsync([canonical], ct);
    }

    /// <summary>
    /// The address a new account by <paramref name="scheme"/>'s login would bring: the email its provider vouches for in
    /// <paramref name="answer"/>, by the app's trust as it is now (<c>EmailVouchedBy</c>). Null where the scheme vouches for none.
    /// </summary>
    public string? Vouched(OfferedScheme scheme, ClaimsPrincipal? answer) =>
        scheme.Supplied is null && answer is not null ? evidence.Vouched(scheme.Name, answer) : null;

    /// <summary>What a person told no account was made is told: who they proved they are, and where to go.</summary>
    public static string Refusal(string? who) =>
        (who is null ? "That sign-in" : who) + " has no invitation here, so no account was made. Sign in with the address your invitation was sent to.";
}
