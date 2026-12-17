using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OpenIddict.Abstractions;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// Where a staff member approves a destructive call their caller asked for (a client they connected, or a session of theirs):
/// each named by what it does, through which client, where, and its whole input, from what was kept as it was asked, never
/// from what the client says; approved by them alone, signed in on these pages within a fresh sign-in's minutes, and then
/// spent once by the very call sent again.
/// </summary>
[Authorize(AuthenticationSchemes = "Identity.Application")]
internal sealed class ApprovalsModel(UserManager<IdentityUser> users, StaffApprovalUnit approvals, Accounts accounts, OperationCatalog catalog,
    IOpenIddictApplicationManager applications) : PageModel, IStatedPage
{
    public IReadOnlyList<ApprovalForm> Approvals { get; private set; } = [];

    /// <summary>What happened to the last approval asked, shown once.</summary>
    public string? Answered { get; private set; }

    [BindProperty]
    public Guid Id { get; set; }

    public async Task<IActionResult> OnGetAsync(string? answered = null)
    {
        Response.Headers.XFrameOptions = "DENY";
        Response.Headers.ContentSecurityPolicy = "frame-ancestors 'none'";
        if (await FreshAsync() is not { } user)
        {
            return Challenge(IdentityConstants.ApplicationScheme);
        }
        Answered = answered switch { "approved" => "Approved: send the call again to run it.", "unanswerable" => Unanswerable, _ => null };
        var pending = await approvals.PendingAsync(user.Id, HttpContext.RequestAborted);
        List<ApprovalForm> forms = [];
        foreach (var asked in pending)
        {
            forms.Add(new ApprovalForm(asked.Id.ToString("N"), asked.Operation, catalog.Find(asked.Operation)?.Summary ?? "", await ClientAsync(asked.Client), Where(asked.Scope),
                asked.Input, asked.AskedAt, AppPages.Form(HttpContext, Url.Page("Approvals", "Approve"), ("Id", asked.Id.ToString()))));
        }
        Approvals = forms;
        return Page();
    }

    public async Task<IActionResult> OnPostApproveAsync()
    {
        if (await FreshAsync() is not { } user)
        {
            return Challenge(IdentityConstants.ApplicationScheme);
        }
        var approved = await approvals.ApproveAsync(Id, user.Id, HttpContext.RequestAborted);
        return RedirectToPage(new { answered = approved ? "approved" : "unanswerable" });
    }

    private const string Unanswerable = "That call isn't one waiting for your approval: it was approved already, it expired, or you're no longer staff.";

    // Approved only by someone who signed in on these pages a moment ago, never by a cookie kept from long before.
    private async Task<IdentityUser?> FreshAsync()
    {
        var cookie = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        return accounts.Fresh(cookie) && cookie.Principal is { } principal ? await users.GetUserAsync(principal) : null;
    }

    private async Task<string> ClientAsync(string? client) =>
        client is null ? "a session of yours"
            : await applications.FindByClientIdAsync(client, HttpContext.RequestAborted) is { } application
                ? $"{await applications.GetDisplayNameAsync(application, HttpContext.RequestAborted) ?? client} ({client})"
                : client;

    private static string Where(string scope) => scope switch
    {
        "platform" => "the platform",
        "unscoped" => "no one's scope",
        _ when scope.StartsWith("parent:", StringComparison.Ordinal) => "the organization " + scope["parent:".Length..],
        _ when scope.StartsWith("scope:", StringComparison.Ordinal) => scope["scope:".Length..],
        _ => scope,
    };

    public object State() => new ApprovalsState(Approvals, Answered);
}
