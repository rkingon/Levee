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
internal sealed class GuestReturnModel(Accounts accounts, GuestStore guests, GuestReturns returns, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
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
        BrowserGuest.Live? outgoing = null;
        // The link's own guest too: its new cookie is a new session, and the one it replaces ends with it.
        if (cookie.Principal is { } principal && await signIn.ValidateSecurityStampAsync(principal) is { } someone)
        {
            switch (await accounts.GuestAsync(HttpContext, ct))
            {
                case BrowserGuest.Live live:
                    outgoing = live;
                    break;
                case BrowserGuest.None when someone.Id != Key?.Split('.')[0]:
                    Error = "Someone's signed in on this browser. Sign out first, then open the link again.";
                    return Page();
            }
        }
        // The guest this browser holds, as this replacement first reads it: a move of it begun since (refused or not), or under way,
        // makes this write nothing.
        var observed = outgoing is null ? null : await guests.FindAsync(outgoing.User.Id, ct);
        if (observed is { Moving: true })
        {
            return Unkept();
        }
        // Read before the link is used, so a move that lands in between leaves this cookie with a stamp that's no longer the account's.
        if (Key is null || await returns.OpenAsync(Key, ct) is not { } link || await GuestWeb.Async(applications, link.Client, link.ReturnUrl, ct) is not { } back
            || await users.FindByIdAsync(link.Guest) is not { } guest)
        {
            return Unopened();
        }
        var ready = await accounts.ReadyGuestCookieAsync(guest, methods.GuestLifetime);
        // The link used and the outgoing guest's session ended together, over the revision first read (above): one failing leaves
        // the link for another try and the browser as it is.
        await using (var both = await guests.BeginAsync(ct))
        {
            if (!await returns.UseAsync(link, both, ct))
            {
                return Unopened();
            }
            if (outgoing is { Session: { } replaced }
                && await guests.EndSessionAsync(outgoing.User.Id, replaced, ready.Session, ct, observed?.Revision ?? -1, both) != SessionEnd.Ended)
            {
                return Unkept();
            }
            // A guest's cookie that signs no one in any more (its guest moved): ended too, so its sign-in's last step, sent before this, writes nothing over it.
            if (outgoing is null && RawSignIn.Guest(HttpContext) is var (rawGuest, rawSession) && rawGuest != link.Guest)
            {
                await guests.EndSessionAsync(rawGuest, rawSession, ready.Session, ct, within: both);
            }
            await both.CommitAsync(ct);
        }
        await ready.WriteAsync(HttpContext);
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
