using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity.Areas.Identity.Pages.Account;

/// <summary>
/// Where a person approves a device (the device authorization grant): signed in by Identity's cookie, however the app signs
/// people in; the code the device shows, read through OpenIddict, names the device; approving signs the device in as the
/// person, with what the device asked for, and their memberships decide the rest.
/// </summary>
internal sealed class DeviceModel(UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, IOpenIddictApplicationManager applications,
    IOptions<IdentityOptions> identity, GuestStore guests, SignInDecisions decisions, GuestMoveFlow flow, GuestMoveStore store, GuestMoves moves) : PageModel
{
    /// <summary>The guest's move a sign-in that came here to approve carries: approving is its last step.</summary>
    [BindProperty(SupportsGet = true, Name = GuestMoveFlow.Parameter)]
    public string? Move { get; set; }

    /// <summary>The device's name, once its code is one pending approval.</summary>
    public string? Client { get; private set; }

    /// <summary>The code, as the device shows it.</summary>
    public string? UserCode { get; private set; }

    /// <summary>Why a code entered wasn't one to approve, said alike for every reason.</summary>
    public string? Refused { get; private set; }

    /// <summary>Why allowing didn't go through this time, the code still pending.</summary>
    public string? Unanswered { get; private set; }

    /// <summary>The approval's outcome.</summary>
    public string? Answered { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? answered)
    {
        if (await SignInFirstAsync() is { } challenge)
        {
            return challenge;
        }
        if (answered is not null)
        {
            Answered = answered == "allowed" ? "The device is signed in. You can close this page." : "The device wasn't signed in.";
            return Page();
        }
        if (!Tried())
        {
            Refused = "Too many tries. Wait a minute, then enter the code again.";
            return Page();
        }
        var request = HttpContext.GetOpenIddictServerRequest();
        if (string.IsNullOrEmpty(request?.UserCode))
        {
            return Page();
        }
        if (await PendingAsync() is { } pending)
        {
            (Client, UserCode) = (pending.Name, request.UserCode);
        }
        else
        {
            Refused = "That code isn't one waiting for approval. Check it, or start again on the device.";
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? approve)
    {
        if (await SignInFirstAsync() is { } challenge)
        {
            return challenge;
        }
        if (!Tried() || await PendingAsync() is not { } pending)
        {
            Refused = "That code isn't one waiting for approval. Check it, or start again on the device.";
            return Page();
        }
        AuthenticationProperties Answered(bool allowed) =>
            new() { RedirectUri = Request.PathBase + "/" + IdentityEndpoints.Verify + "?answered=" + (allowed ? "allowed" : "denied") };
        var ct = HttpContext.RequestAborted;
        var userCode = HttpContext.GetOpenIddictServerRequest()?.UserCode;
        var moving = userCode is null ? null : await flow.CallerAsync(HttpContext, "device:" + userCode, ct, Move);
        if (approve != "yes")
        {
            // Denied before the guest's work moved, it stays as it was; once a move for this code began (an Allow before this, this
            // tab's or another's), the Allow stands.
            if (moving is var (denied, _))
            {
                await store.CancelAsync(denied.Id, ct);
            }
            if (userCode is not null && await store.BegunForAsync("device:" + userCode, ct))
            {
                (Client, UserCode, Unanswered) = (pending.Name, userCode, "This device was allowed already.");
                return Page();
            }
            return Forbid(Answered(false), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
        if (moving is var (move, person))
        {
            return await MovedAsync(move, person, pending, userCode!, Answered, ct);
        }
        // Whoever the cookie says, as the account is now and as authorizing would hold them: a guest approves no device.
        var cookie = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (cookie.Principal is not { } principal || await signIn.ValidateSecurityStampAsync(principal) is not { } user
            || (users.SupportsUserLockout && await users.IsLockedOutAsync(user)) || !await signIn.CanSignInAsync(user)
            || await guests.FindAsync(user.Id, HttpContext.RequestAborted) is { Live: true })
        {
            return Forbid(Answered(false), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
        // The device is a session of its own, outliving the browser that approved it; how the person proved who they are is this browser's.
        var proof = Proof.Of(cookie, guest: false) with { Session = Guid.NewGuid().ToString("N") };
        var decided = await decisions.DecideAsync(proof.Attempt(user.Id, pending.Id), HttpContext.RequestAborted);
        if (decided.Unanswered)
        {
            // Not a refusal: the code stays pending, so the person can allow it again.
            (Client, UserCode, Unanswered) = (pending.Name, HttpContext.GetOpenIddictServerRequest()?.UserCode,
                "Whether the device may sign in as you couldn't be decided just now. Try again.");
            return Page();
        }
        if (decided.Kind is not { } kind)
        {
            return Forbid(Answered(false), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
        // What the device asked for, which OpenIddict doesn't carry over from the code itself.
        var signedIn = await IdentityEndpoints.PrincipalAsync(users, identity.Value, user, pending.Scopes, kind, proof, guestLifetime: null, decided.StaffGrant);
        return SignIn(signedIn, Answered(true), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    // A sign-in that carried a guest, ending at this approval: the device's admission asked, then the guest's work moved, then the
    // device signed in as the person, as they proved themselves; refused before the move, the guest stays as it was.
    private async Task<IActionResult> MovedAsync(GuestMove move, IdentityUser person, (string Id, string Name, IReadOnlyList<string> Scopes) pending, string userCode,
        Func<bool, AuthenticationProperties> answered, CancellationToken ct)
    {
        var proof = move.Proof with { Session = Guid.NewGuid().ToString("N") };
        Caller kind;
        Guid? staff;
        if (move.State == GuestMove.Pending)
        {
            var decided = await decisions.DecideAsync(proof.Attempt(person.Id, pending.Id), ct);
            if (decided.Unanswered)
            {
                (Client, UserCode, Unanswered) = (pending.Name, userCode, "Whether the device may sign in as you couldn't be decided just now. Try again.");
                return Page();
            }
            if (decided.Kind is not { } admitted)
            {
                await store.CancelAsync(move.Id, ct);
                GuestMoveFlow.End(HttpContext, move.Id);
                return Forbid(answered(false), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            }
            (kind, staff) = (admitted, decided.StaffGrant);
        }
        else
        {
            (kind, staff) = (LeveeClaims.Parse(move.Caller) ?? Caller.Person, Guid.TryParse(move.StaffGrant, out var grant) ? grant : null);
        }
        var (moved, _) = await moves.MoveAsync(move.Id, kind, staff, ct);
        switch (moved)
        {
            case Moved.Done or Moved.Gone:
                GuestMoveFlow.End(HttpContext, move.Id);
                var signedIn = await IdentityEndpoints.PrincipalAsync(users, identity.Value, person, pending.Scopes, kind, proof, guestLifetime: null, staff);
                return SignIn(signedIn, answered(true), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            case Moved.Unsettled:
                (Client, UserCode, Unanswered) = (pending.Name, userCode, "Your sign-in couldn't be finished just now. Try again.");
                return Page();
            default:
                GuestMoveFlow.End(HttpContext, move.Id);
                return Forbid(answered(false), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
    }

    // Signed in here, or carrying a sign-in that ends at this approval (its guest's cookie no longer signing anyone in once it moved).
    private async Task<IActionResult?> SignInFirstAsync() =>
        Move is null && !(await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Succeeded
            ? Challenge(IdentityConstants.ApplicationScheme)
            : null;

    /// <summary>The code's device (its client id and the name it shows) and what it asked for, when the code is one OpenIddict has pending.</summary>
    private async Task<(string Id, string Name, IReadOnlyList<string> Scopes)?> PendingAsync()
    {
        var code = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        if (code is not { Succeeded: true, Principal: { } principal } || principal.GetClaim(Claims.ClientId) is not { } id
            || await applications.FindByClientIdAsync(id) is not { } application)
        {
            return null;
        }
        return (id, await applications.GetLocalizedDisplayNameAsync(application) ?? id, [.. principal.GetScopes()]);
    }

    // Counted before OpenIddict read the code (DeviceCodeTries), so a guess past the limit costs no lookup.
    private bool Tried() => !DeviceCodeTries.TooMany(HttpContext);
}
