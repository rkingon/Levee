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
    IOpenIddictApplicationManager applications, IOpenIddictAuthorizationManager authorizations) : PageModel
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
        // A guest whose promotion is unresolved keeps this browser, the question answered or not: refused, it's that guest's again.
        if (await accounts.GuestAsync(HttpContext, ct) is BrowserGuest.Pending)
        {
            Error = "What you made here couldn't be kept just now. Go back to the app and try again in a moment.";
            return Page();
        }
        var cookie = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (!go && cookie.Principal is { } principal && await signIn.ValidateSecurityStampAsync(principal) is { } someone
            && await guests.FindAsync(someone.Id, ct) is not { Live: true, Member: null })
        {
            App = await applications.GetDisplayNameAsync(application, ct) ?? client;
            return Page();
        }
        // Read before the proof is spent, so a promotion that lands in between leaves this cookie with a stamp that's no longer the account's.
        var guest = GuestStore.Handoff(Key) is var (subject, _) ? await users.FindByIdAsync(subject) : null;
        if (guest is null || await guests.SpendAsync(Key!, client!, ct) is not (true, var session) || !await IdentityEndpoints.HoldsAsync(authorizations, session, ct))
        {
            Error = "That sign-in has expired, or was already used. Go back to the app and try again.";
            return Page();
        }
        await accounts.HandoffCookieAsync(HttpContext, guest);
        return Redirect(Request.PathBase + "/" + IdentityEndpoints.Authorize + Request.QueryString);
    }

    private void Private()
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
    }
}
