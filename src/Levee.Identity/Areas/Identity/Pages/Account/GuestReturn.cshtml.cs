using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OpenIddict.Abstractions;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// A guest's link, opened: its key rides after the <c>#</c>, which the page's script moves into this form and out of the
/// address before posting it, so no server, log or referrer ever sees it. The post signs this browser in as that guest and
/// goes straight back to its web; a browser a person is signed into stays theirs.
/// </summary>
internal sealed class GuestReturnModel(Accounts accounts, GuestReturns returns, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
    SignInMethods methods, IOpenIddictApplicationManager applications) : PageModel
{
    public string? Error { get; private set; }

    [BindProperty]
    public string? Key { get; set; }

    public IActionResult OnGet()
    {
        Private();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Private();
        var ct = HttpContext.RequestAborted;
        var cookie = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (cookie.Principal is { } principal && await signIn.ValidateSecurityStampAsync(principal) is { } someone && someone.Id != Key?.Split('.')[0])
        {
            switch (await accounts.GuestAsync(HttpContext, ct))
            {
                // Its guest's promotion unresolved, the browser stays that guest's: refused, it's the guest's again.
                case BrowserGuest.Pending:
                    Error = "What you made here couldn't be kept just now. Open the link again in a moment.";
                    return Page();
                case BrowserGuest.None:
                    Error = "Someone's signed in on this browser. Sign out first, then open the link again.";
                    return Page();
            }
        }
        // Read before the link is used, so a promotion that lands in between leaves this cookie with a stamp that's no longer the account's.
        var guest = Key?.Split('.')[0] is { Length: > 0 } subject ? await users.FindByIdAsync(subject) : null;
        if (guest is null || Key is null || await returns.RedeemAsync(Key, ct) is not var (_, client, returnUrl)
            || await GuestWeb.Async(applications, client, returnUrl, ct) is not { } back)
        {
            Error = "That link doesn't open anything any more.";
            return Page();
        }
        await accounts.GuestCookieAsync(HttpContext, guest, methods.GuestLifetime);
        return Redirect(back);
    }

    private void Private()
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
    }
}
