using Levee.Admin;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// Where a staff member takes a credential (an API key, a registered client) a client of theirs asked for: each named by what
/// it is, where it's bound, its words and the client that asked, from what was kept as it was asked; taken, its secret shown
/// here once and kept nowhere, or declined. Only by them, signed in on these pages within a fresh sign-in's minutes under a live
/// staff grant: a client never sees the secret.
/// </summary>
[Authorize(AuthenticationSchemes = "Identity.Application")]
internal sealed class CredentialsModel(UserManager<IdentityUser> users, Accounts accounts, StaffUnit staff, Dispatcher dispatcher,
    OpenIddict.Abstractions.IOpenIddictApplicationManager applications) : PageModel, IStatedPage
{
    public IReadOnlyList<CredentialPending> Pending { get; private set; } = [];

    /// <summary>Each asking client by the name it gave and its id, the person's own asking by "you".</summary>
    public IReadOnlyDictionary<Guid, string> AskedBy { get; private set; } = new Dictionary<Guid, string>();

    /// <summary>The credential just taken, its secret shown on this answer alone.</summary>
    public CredentialTaken? Taken { get; private set; }

    /// <summary>Why nothing was taken or declined; null otherwise.</summary>
    public string? Refused { get; private set; }

    [BindProperty]
    public Guid Receipt { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        Response.Headers.XFrameOptions = "DENY";
        Response.Headers.ContentSecurityPolicy = "frame-ancestors 'none'";
        if (await StaffAsync() is not { } person)
        {
            return Challenge(IdentityConstants.ApplicationScheme);
        }
        await ListAsync(person);
        return Page();
    }

    public async Task<IActionResult> OnPostTakeAsync()
    {
        Response.Headers.XFrameOptions = "DENY";
        // A secret shown once is kept by no cache on its way.
        Response.Headers.CacheControl = "no-store";
        if (await StaffAsync() is not { } person)
        {
            return Challenge(IdentityConstants.ApplicationScheme);
        }
        var taken = await dispatcher.SendAsync(new RedeemCredential(Receipt), person, HttpContext.RequestAborted);
        Taken = taken.IsSuccess ? taken.Value : null;
        Refused = taken.IsSuccess ? null : Unanswerable;
        await ListAsync(person);
        return Page();
    }

    public async Task<IActionResult> OnPostDeclineAsync()
    {
        if (await StaffAsync() is not { } person)
        {
            return Challenge(IdentityConstants.ApplicationScheme);
        }
        var declined = await dispatcher.SendAsync(new CancelCredential(Receipt), person, HttpContext.RequestAborted);
        if (!declined.IsSuccess || !declined.Value)
        {
            Refused = Unanswerable;
        }
        await ListAsync(person);
        return Page();
    }

    private const string Unanswerable = "That credential isn't one waiting for you to take: it was taken or declined already, or it lapsed.";

    private async Task ListAsync(StaffSignedIn person)
    {
        var pending = await dispatcher.SendAsync(new PendingCredentials(), person, HttpContext.RequestAborted);
        Pending = pending.IsSuccess ? pending.Value : [];
        Dictionary<Guid, string> askedBy = [];
        foreach (var asked in Pending)
        {
            askedBy[asked.Receipt] = asked.Client is not { } client ? "you"
                : await applications.FindByClientIdAsync(client, HttpContext.RequestAborted) is { } application
                    ? $"{await applications.GetDisplayNameAsync(application, HttpContext.RequestAborted) ?? client} ({client})"
                    : client;
        }
        AskedBy = askedBy;
    }

    // The staff member as these pages send for them: signed in here a moment ago, and staff under a live grant now.
    private async Task<StaffSignedIn?> StaffAsync()
    {
        var cookie = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (!accounts.Fresh(cookie) || cookie.Principal is not { } principal || await users.GetUserAsync(principal) is not { } user)
        {
            return null;
        }
        return await staff.MatchAsync(user.Id, [], HttpContext.RequestAborted) is not null ? new StaffSignedIn(user.Id) : null;
    }

    public object State() => new CredentialsState(
        [.. Pending.Select(p => new CredentialForm(p, AskedBy.GetValueOrDefault(p.Receipt, p.Client ?? "you"), AppPages.Form(HttpContext, Url.Page("Credentials", "Take"), ("Receipt", p.Receipt.ToString())),
            AppPages.Form(HttpContext, Url.Page("Credentials", "Decline"), ("Receipt", p.Receipt.ToString()))))],
        Taken, Refused);
}
