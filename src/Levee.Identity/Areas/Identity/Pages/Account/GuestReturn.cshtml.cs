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
        IdentityUser? outgoing = null;
        if (cookie.Principal is { } principal && await signIn.ValidateSecurityStampAsync(principal) is { } someone && someone.Id != Key?.Split('.')[0])
        {
            switch (await accounts.GuestAsync(HttpContext, ct))
            {
                // Its guest's promotion unresolved, the browser stays that guest's: refused, it's the guest's again.
                case BrowserGuest.Pending:
                    return Unkept();
                case BrowserGuest.Live(var live):
                    outgoing = live;
                    break;
                default:
                    Error = "Someone's signed in on this browser. Sign out first, then open the link again.";
                    return Page();
            }
        }
        // Read before the link is used, so a promotion that lands in between leaves this cookie with a stamp that's no longer the account's.
        if (Key is null || await returns.OpenAsync(Key, ct) is not { } link || await GuestWeb.Async(applications, link.Client, link.ReturnUrl, ct) is not { } back
            || await users.FindByIdAsync(link.Guest) is not { } guest)
        {
            return Unopened();
        }
        var ready = await accounts.ReadyGuestCookieAsync(guest, methods.GuestLifetime);
        // The guest this browser holds stays undecided until its cookie is replaced: a merge decided since the check above would
        // otherwise give it back, refused, to a browser holding another. Nothing in the turn takes a connection but the turn's.
        var (turn, pending) = outgoing is null ? (null, false) : await accounts.HoldAsync(outgoing.Id, ct);
        await using (turn)
        {
            if (pending)
            {
                return Unkept();
            }
            if (!await returns.UseAsync(link, turn, ct))
            {
                return Unopened();
            }
            await ready.WriteAsync(HttpContext);
        }
        return Redirect(back);
    }

    private PageResult Unopened()
    {
        Error = "That link doesn't open anything any more.";
        return Page();
    }

    private PageResult Unkept()
    {
        Error = "What you made here couldn't be kept just now. Open the link again in a moment.";
        return Page();
    }

    private void Private()
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
    }
}
