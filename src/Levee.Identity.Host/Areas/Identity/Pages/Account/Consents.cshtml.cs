using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>The signed-in person's consents to third-party clients, each revoked here at once, with every token issued under it.</summary>
[Authorize(AuthenticationSchemes = "Identity.Application")]
internal sealed class ConsentsModel(UserManager<IdentityUser> users, ConsentList consents, PartitionNames names, ParentNames parentNames) : PageModel, IStatedPage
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
        Names = await names.OfAsync(user.Id, Consents.Where(c => !c.Staff && c.Parent is null).Select(c => c.Scope), HttpContext.RequestAborted);
        Parents = await parentNames.OfAsync(user.Id, [.. Consents.Select(c => c.Parent).OfType<string>()], HttpContext.RequestAborted);
        return Page();
    }

    /// <summary>What each parent a consent acts across is called; one the app names none of is said plainly, never by its key.</summary>
    public IReadOnlyDictionary<string, string> Parents { get; private set; } = new Dictionary<string, string>();

    /// <summary>Where a consent acts, as the page says it.</summary>
    public string Where(Consent consent) =>
        consent.Staff ? "as staff"
        : consent.Parent is { } parent ? $"across all of {Parents.GetValueOrDefault(parent, ParentNames.Unnamed.ToLowerInvariant())}"
        : "in " + Names.GetValueOrDefault(consent.Scope, consent.Scope);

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
        [.. Consents.Select(c => new ConsentForm(c, c.Staff ? "as staff" : c.Parent is { } parent ? Parents.GetValueOrDefault(parent, ParentNames.Unnamed) : Names.GetValueOrDefault(c.Scope, c.Scope),
            AppPages.Form(HttpContext, Url.Page("Consents", "Revoke"), ("Id", c.Id.ToString()))))]);
}
