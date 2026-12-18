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
[Authorize(AuthenticationSchemes = "Identity.Application")]
internal sealed class DeviceModel(UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, IOpenIddictApplicationManager applications,
    IOptions<IdentityOptions> identity, GuestStore guests, SignInDecisions decisions) : PageModel, IStatedPage
{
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
        if (await GuestAsync())
        {
            return Challenge(IdentityConstants.ApplicationScheme);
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
        if (await GuestAsync())
        {
            return Challenge(IdentityConstants.ApplicationScheme);
        }
        if (!Tried() || await PendingAsync() is not { } pending)
        {
            Refused = "That code isn't one waiting for approval. Check it, or start again on the device.";
            return Page();
        }
        AuthenticationProperties Answered(bool allowed) =>
            new() { RedirectUri = Request.PathBase + SignInPages.Of(HttpContext).Device + "?answered=" + (allowed ? "allowed" : "denied") };
        if (approve != DeviceState.Allow)
        {
            return Forbid(Answered(false), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
        // Whoever the cookie says, as the account is now and as authorizing would hold them: a guest approves no device.
        var cookie = await PresentedCookie.ReadAsync(HttpContext);
        if (cookie is null || await signIn.ValidateSecurityStampAsync(cookie.Principal) is not { } user
            || (users.SupportsUserLockout && await users.IsLockedOutAsync(user)) || !await signIn.CanSignInAsync(user)
            || await guests.FindAsync(user.Id, HttpContext.RequestAborted) is { Live: true })
        {
            return Forbid(Answered(false), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
        // The device is a session of its own, outliving the browser that approved it; how the person proved who they are is this browser's.
        var proof = Proof.Of(cookie.Properties, guest: false) with { Session = Guid.NewGuid().ToString("N") };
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

    /// <summary>The code's device (its client id and the name it shows) and what it asked for, when the code is one OpenIddict has pending.</summary>
    private async Task<(string Id, string Name, IReadOnlyList<string> Scopes)?> PendingAsync()
    {
        // As the server validated the code, never as the app's claims transformation makes it: its scopes are what's issued.
        if (IssuedGrant.Of(HttpContext) is not { } principal || principal.GetClaim(Claims.ClientId) is not { } id
            || await applications.FindByClientIdAsync(id) is not { } application)
        {
            return null;
        }
        return (id, await applications.GetLocalizedDisplayNameAsync(application) ?? id, [.. principal.GetScopes()]);
    }

    // A guest approves no device: its browser signs in as a person first, back here with the device's code, the guest left as it is.
    private async Task<bool> GuestAsync() =>
        (await PresentedCookie.ReadAsync(HttpContext))?.Principal.FindFirst(identity.Value.ClaimsIdentity.UserIdClaimType)?.Value is { } subject && await guests.FindAsync(subject, HttpContext.RequestAborted) is { Live: true };

    // Counted before OpenIddict read the code (DeviceCodeTries), so a guess past the limit costs no lookup.
    private bool Tried() => !DeviceCodeTries.TooMany(HttpContext);

    public object State()
    {
        var page = Request.PathBase + SignInPages.Of(HttpContext).Device;
        return new DeviceState(Answered, Client, UserCode, Unanswered, Refused,
            Answered is null && Client is not null ? AppPages.Form(HttpContext, page, (DeviceState.CodeField, UserCode)) : null, page);
    }
}
