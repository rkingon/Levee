using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// An external login: off to the provider, and back to the account that login belongs to, or a new one of its own. An
/// address the provider names is never matched to an account here: only a code confirms one.
/// </summary>
internal sealed class ExternalLoginModel(SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users, Accounts accounts) : PageModel
{
    public string? Error { get; private set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    [BindProperty]
    public string? Provider { get; set; }

    public IActionResult OnGet() => RedirectToPage("Login", new { returnUrl = Addresses.Local(ReturnUrl) });

    public async Task<IActionResult> OnPostAsync()
    {
        ReturnUrl = Addresses.Local(ReturnUrl);
        if (Provider is null || !(await signIn.GetExternalAuthenticationSchemesAsync()).Any(s => s.Name == Provider))
        {
            return RedirectToPage("Login", new { returnUrl = ReturnUrl });
        }
        var back = Url.Page("ExternalLogin", "Callback", new { returnUrl = ReturnUrl });
        return new ChallengeResult(Provider, signIn.ConfigureExternalAuthenticationProperties(Provider, back));
    }

    public async Task<IActionResult> OnGetCallbackAsync()
    {
        ReturnUrl = Addresses.Local(ReturnUrl);
        var ct = HttpContext.RequestAborted;
        var guest = await accounts.GuestAsync(HttpContext, ct);
        if (await signIn.GetExternalLoginInfoAsync() is not { } info)
        {
            Error = "The sign-in with that provider didn't finish. Try again.";
            return Page();
        }
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        var proof = $"login:{info.LoginProvider}:{info.ProviderKey}";
        SignedIn outcome;
        if (await users.FindByLoginAsync(info.LoginProvider, info.ProviderKey) is { } user)
        {
            outcome = await accounts.SignInAsync(HttpContext, user, guest, "external", proof, ct);
        }
        else if (guest is not null)
        {
            outcome = (await users.AddLoginAsync(guest, info)).Succeeded
                ? await accounts.PromoteAsync(HttpContext, guest, "external", proof, ct)
                : SignedIn.NotAllowed;
        }
        else
        {
            outcome = await accounts.CreateAsync(channel: null, address: null, ct) is { } made && (await users.AddLoginAsync(made, info)).Succeeded
                ? await accounts.SignInAsync(HttpContext, made, guest: null, "external", proof, ct)
                : SignedIn.NotAllowed;
        }
        switch (outcome)
        {
            case SignedIn.Yes:
                return LocalRedirect(ReturnUrl);
            case SignedIn.LockedOut:
                return RedirectToPage("Lockout");
            default:
                Error = outcome == SignedIn.Unpromoted
                    ? "What you made couldn't be kept just now, so you weren't signed in. Try again in a moment."
                    : "That account can't sign in yet.";
                return Page();
        }
    }
}
