using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OpenIddict.Abstractions;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// A native app's guest, carried into its sign-in on the system browser: opened at this page with the app's authorization
/// request as its query and the guest's proof after the <c>#</c>, which the page's script posts. The post spends the proof,
/// signs this browser in as the guest for the sign-in alone, and goes on to the authorization, where the sign-in pages
/// promote it as they promote a web's guest. A person signed in here is asked first, and nothing is spent until they go on.
/// </summary>
internal sealed class GuestHandoffModel(Accounts accounts, GuestStore guests, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
    IOpenIddictApplicationManager applications) : PageModel
{
    public string? Error { get; private set; }

    /// <summary>The app's name, when a person signed in here is asked whether to go on.</summary>
    public string? App { get; private set; }

    /// <summary>The proof, as the form posted it: never read from the address, which a link another site sent could set.</summary>
    public string? Key { get; private set; }

    public IActionResult OnGet()
    {
        Private();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Private();
        var ct = HttpContext.RequestAborted;
        Key = Request.Form["Key"];
        // Going on past the question is the question's own form alone: a value in the address doesn't answer it.
        var go = Request.Form["Continue"] == "true";
        var client = (string?)Request.Query[OpenIddictConstants.Parameters.ClientId];
        // The authorization it goes on to must be one the client can finish, before the proof is spent or the browser changes hands.
        if (!await IdentityEndpoints.GuestClientAsync(applications, client, ct) || await applications.FindByClientIdAsync(client!, ct) is not { } application
            || Request.Query[OpenIddictConstants.Parameters.ResponseType] != OpenIddictConstants.ResponseTypes.Code
            || Request.Query[OpenIddictConstants.Parameters.CodeChallengeMethod] != OpenIddictConstants.CodeChallengeMethods.Sha256
            || string.IsNullOrEmpty(Request.Query[OpenIddictConstants.Parameters.CodeChallenge])
            || (string?)Request.Query[OpenIddictConstants.Parameters.RedirectUri] is not { Length: > 0 } redirect
            || !await applications.ValidateRedirectUriAsync(application, redirect, ct))
        {
            Error = "This sign-in can't keep what you made. Go back to the app and try again.";
            return Page();
        }
        var outgoing = await accounts.GuestAsync(HttpContext, ct);
        // The guest this browser holds, as this replacement first reads it: a move of it begun since (refused or not), or under way,
        // makes this write nothing, so a sign-in's refusal never finds its guest replaced by a page that began before it.
        var observed = outgoing is BrowserGuest.Live seen ? await guests.FindAsync(seen.User.Id, ct) : null;
        if (observed is { Moving: true })
        {
            return Unkept();
        }
        var cookie = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (!go && outgoing is not BrowserGuest.Live && cookie.Principal is { } principal && await signIn.ValidateSecurityStampAsync(principal) is not null)
        {
            App = await applications.GetDisplayNameAsync(application, ct) ?? client;
            return Page();
        }
        // Read before the proof is spent, so a promotion that lands in between leaves this cookie with a stamp that's no longer the account's.
        if (GuestStore.Handoff(Key) is not var (subject, _) || await users.FindByIdAsync(subject) is not { } guest)
        {
            return Expired();
        }
        var ready = await accounts.ReadyHandoffCookieAsync(guest);
        // The proof spent and the outgoing guest's session ended together, over the revision first read: one failing leaves the
        // proof for another try and the browser as it is.
        await using (var both = await guests.BeginAsync(ct))
        {
            if (!await guests.SpendAsync(Key!, client!, ct, both))
            {
                return Expired();
            }
            if (outgoing is BrowserGuest.Live(var held, { } replaced, _)
                && await guests.EndSessionAsync(held.Id, replaced, ready.Session, ct, observed?.Revision ?? -1, both) != SessionEnd.Ended)
            {
                return Unkept();
            }
            // A guest's cookie that signs no one in any more (its guest moved): ended too, so its sign-in's last step, sent before this, writes nothing over it.
            if (outgoing is not BrowserGuest.Live && RawSignIn.Guest(HttpContext) is var (rawGuest, rawSession))
            {
                await guests.EndSessionAsync(rawGuest, rawSession, ready.Session, ct, within: both);
            }
            await both.CommitAsync(ct);
        }
        await ready.WriteAsync(HttpContext);
        return Redirect(Request.PathBase + "/" + IdentityEndpoints.Authorize + Request.QueryString);
    }

    private PageResult Expired()
    {
        Error = "That sign-in has expired, or was already used. Go back to the app and try again.";
        return Page();
    }

    private PageResult Unkept()
    {
        Error = "What you made here couldn't be kept just now. Go back to the app and try again in a moment.";
        return Page();
    }

    private void Private()
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
    }
}
