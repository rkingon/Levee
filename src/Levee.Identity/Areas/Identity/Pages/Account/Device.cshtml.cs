using System.Threading.RateLimiting;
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
    IOptions<IdentityOptions> identity) : PageModel
{
    // Per person: a guessed code teaches nothing past a few tries a minute.
    private static readonly PartitionedRateLimiter<string> Tries = PartitionedRateLimiter.Create<string, string>(person =>
        RateLimitPartition.GetTokenBucketLimiter(person, _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = 10, TokensPerPeriod = 5, ReplenishmentPeriod = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true,
        }));

    /// <summary>The device's name, once its code is one pending approval.</summary>
    public string? Client { get; private set; }

    /// <summary>The code, as the device shows it.</summary>
    public string? UserCode { get; private set; }

    /// <summary>Why a code entered wasn't one to approve, said alike for every reason.</summary>
    public string? Refused { get; private set; }

    /// <summary>The approval's outcome.</summary>
    public string? Answered { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? answered)
    {
        if (answered is not null)
        {
            Answered = answered == "allowed" ? "The device is signed in. You can close this page." : "The device wasn't signed in.";
            return Page();
        }
        var request = HttpContext.GetOpenIddictServerRequest();
        if (string.IsNullOrEmpty(request?.UserCode))
        {
            return Page();
        }
        if (!Tried())
        {
            Refused = "Too many tries. Wait a minute, then enter the code again.";
            return Page();
        }
        if (await PendingAsync() is { } pending)
        {
            (Client, UserCode) = (pending.Client, request.UserCode);
        }
        else
        {
            Refused = "That code isn't one waiting for approval. Check it, or start again on the device.";
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? approve)
    {
        if (!Tried() || await PendingAsync() is not { } pending)
        {
            Refused = "That code isn't one waiting for approval. Check it, or start again on the device.";
            return Page();
        }
        var properties = new AuthenticationProperties { RedirectUri = Request.PathBase + "/" + IdentityEndpoints.Verify + "?answered=" + (approve == "yes" ? "allowed" : "denied") };
        if (approve != "yes")
        {
            return Forbid(properties, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
        if (await users.GetUserAsync(User) is not { } user || !await signIn.CanSignInAsync(user))
        {
            return Forbid(properties, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
        // What the device asked for, which OpenIddict doesn't carry over from the code itself.
        var person = await IdentityEndpoints.PersonPrincipalAsync(users, identity.Value, user, pending.Scopes);
        return SignIn(person, properties, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>The code's device and what it asked for, when the code is one OpenIddict has pending.</summary>
    private async Task<(string Client, IReadOnlyList<string> Scopes)?> PendingAsync()
    {
        var code = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        if (code is not { Succeeded: true, Principal: { } principal } || principal.GetClaim(Claims.ClientId) is not { } id
            || await applications.FindByClientIdAsync(id) is not { } application)
        {
            return null;
        }
        return (await applications.GetLocalizedDisplayNameAsync(application) ?? id, [.. principal.GetScopes()]);
    }

    private bool Tried()
    {
        using var lease = Tries.AttemptAcquire(users.GetUserId(User) ?? HttpContext.Connection.RemoteIpAddress?.ToString() ?? "");
        return lease.IsAcquired;
    }
}
