using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace Levee.Identity.Pages.Account;

/// <summary>Signing out, asked first: a link another site sends signs no one out. Confirmed, the cookie's sign-in ends for every client.</summary>
internal sealed class LogoutModel(SessionEnds sessions, Accounts accounts, IOptions<IdentityOptions> identity) : PageModel, IStatedPage
{
    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public void OnGet() => ReturnUrl = Addresses.Local(HttpContext, ReturnUrl);

    public async Task<IActionResult> OnPostAsync()
    {
        var cookie = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (cookie.Principal?.FindFirst(identity.Value.ClaimsIdentity.UserIdClaimType)?.Value is { Length: > 0 } subject
            && cookie.Properties?.Items.TryGetValue(Accounts.SignInId, out var session) == true && session is { Length: > 0 })
        {
            await accounts.EndSessionAsync(subject, session, HttpContext.RequestAborted);
            await sessions.SignedOutAsync(subject, session, HttpContext.RequestAborted);
        }
        // Only a person's cookie this sign-out ended is deleted. A guest's (an earlier release's) or one that signs no one in may
        // have been sent before a person's sign-in replaced it, and its deletion, answered after, would sign that person out.
        if (cookie.Principal is not null && !Accounts.IsGuest(cookie.Properties!))
        {
            await HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
        }
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        CodeFlow.EndAll(HttpContext);
        PendingLogin.End(HttpContext);
        return LocalRedirect(Addresses.Local(HttpContext, ReturnUrl));
    }

    public object State() => new LogoutState(AppPages.Form(HttpContext, Url.Page("Logout"), ("ReturnUrl", ReturnUrl)));
}
