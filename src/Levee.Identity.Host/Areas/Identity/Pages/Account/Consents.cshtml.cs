using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>The signed-in person's consents to third-party clients, each revoked here at once, with every token issued under it.</summary>
[Authorize(AuthenticationSchemes = "Identity.Application")]
internal sealed class ConsentsModel(UserManager<IdentityUser> users, ConsentList consents, PartitionNames names) : PageModel, IStatedPage
{
    public IReadOnlyList<Consent> Consents { get; private set; } = [];

    public IReadOnlyDictionary<string, string> Names { get; private set; } = new Dictionary<string, string>();

    [BindProperty]
    public Guid Id { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        Response.Headers.XFrameOptions = "DENY";
        if (await PresentedCookie.AccountAsync(HttpContext, users) is not { } user)
        {
            return Challenge();
        }
        Consents = await consents.OfAsync(user.Id, HttpContext.RequestAborted);
        Names = await names.OfAsync(user.Id, Consents.Where(c => !c.Staff).Select(c => c.Scope), HttpContext.RequestAborted);
        return Page();
    }

    public async Task<IActionResult> OnPostRevokeAsync()
    {
        if (await PresentedCookie.AccountAsync(HttpContext, users) is not { } user)
        {
            return Challenge();
        }
        await consents.RevokeAsync(user.Id, Id, HttpContext.RequestAborted);
        return RedirectToPage();
    }

    public object State() => new ConsentsState(
        [.. Consents.Select(c => new ConsentForm(c, c.Staff ? "as staff" : Names.GetValueOrDefault(c.Scope, c.Scope), AppPages.Form(HttpContext, Url.Page("Consents", "Revoke"), ("Id", c.Id.ToString()))))]);
}
