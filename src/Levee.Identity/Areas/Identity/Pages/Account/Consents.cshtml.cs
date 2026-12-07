using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>The signed-in person's consents to third-party clients, each revoked here at once, with every token issued under it.</summary>
[Authorize(AuthenticationSchemes = "Identity.Application")]
internal sealed class ConsentsModel(UserManager<IdentityUser> users, ConsentList consents) : PageModel
{
    public IReadOnlyList<Consent> Consents { get; private set; } = [];

    [BindProperty]
    public Guid Id { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        Response.Headers.XFrameOptions = "DENY";
        if (await users.GetUserAsync(User) is not { } user)
        {
            return Challenge();
        }
        Consents = await consents.OfAsync(user.Id, HttpContext.RequestAborted);
        return Page();
    }

    public async Task<IActionResult> OnPostRevokeAsync()
    {
        if (await users.GetUserAsync(User) is not { } user)
        {
            return Challenge();
        }
        await consents.RevokeAsync(user.Id, Id, HttpContext.RequestAborted);
        return RedirectToPage();
    }
}
