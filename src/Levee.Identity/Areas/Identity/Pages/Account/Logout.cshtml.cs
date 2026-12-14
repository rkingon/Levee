using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace Levee.Identity.Pages.Account;

/// <summary>Signing out, asked first: a link another site sends signs no one out. Confirmed, the cookie's sign-in ends for every client.</summary>
internal sealed class LogoutModel(SessionEnds sessions, Accounts accounts, IOptions<IdentityOptions> identity) : PageModel
{
    private const string Unsigned = "You couldn't be signed out just now. Try again in a moment.";

    public string? Error { get; private set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public void OnGet() => ReturnUrl = Addresses.Local(ReturnUrl);

    public async Task<IActionResult> OnPostAsync()
    {
        var cookie = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (cookie.Principal?.FindFirst(identity.Value.ClaimsIdentity.UserIdClaimType)?.Value is { Length: > 0 } subject
            && cookie.Properties?.Items.TryGetValue(Accounts.SignInId, out var session) == true && session is { Length: > 0 })
        {
            // A guest whose merge is unresolved stays this browser's: refused, it's the guest's again.
            if (await accounts.EndSessionAsync(subject, session, HttpContext.RequestAborted) == SessionEnd.Pending)
            {
                (Error, ReturnUrl) = (Unsigned, Addresses.Local(ReturnUrl));
                return Page();
            }
            await sessions.SignedOutAsync(subject, session, HttpContext.RequestAborted);
        }
        // An earlier release's registration flow is its guest's only credential here: kept while that guest's merge is unresolved.
        else if ((await accounts.CarriedAsync(new BrowserGuest.None(), CodeFlow.Read(HttpContext), HttpContext.RequestAborted)).Guest is BrowserGuest.Pending)
        {
            (Error, ReturnUrl) = (Unsigned, Addresses.Local(ReturnUrl));
            return Page();
        }
        await HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        CodeFlow.End(HttpContext);
        PendingLogin.End(HttpContext);
        return LocalRedirect(Addresses.Local(ReturnUrl));
    }
}
