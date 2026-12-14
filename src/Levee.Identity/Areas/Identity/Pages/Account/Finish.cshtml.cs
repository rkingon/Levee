using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// The last step of a sign-in on the provider's own pages that carries a guest: the guest's work moved into the person, then,
/// in a step of its own the browser asks for after, their cookie, written only while the browser still presents the guest's
/// sign-in the move carried, so one sent before another tab's sign-out or replacement, and answered after, writes nothing.
/// Asked again (its answer lost, or a failure that may pass), it's the same move, settled as it was.
/// </summary>
internal sealed class FinishModel(GuestMoveStore store, GuestMoves moves, GuestMoveFlow flow, Accounts accounts, UserManager<IdentityUser> users,
    SignInManager<IdentityUser> signIn, SessionEnds sessions) : PageModel
{
    public string? Error { get; private set; }

    public string? Retry { get; private set; }

    [BindProperty(SupportsGet = true, Name = GuestMoveFlow.Parameter)]
    public string? Move { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (await HeldAsync(ct) is not var (move, person))
        {
            return Page();
        }
        var (moved, _) = await moves.MoveAsync(move.Id, Caller.Person, null, ct);
        switch (moved)
        {
            case Moved.Done:
                return LocalRedirect($"{SignInPages.Finish}?handler=Complete&{GuestMoveFlow.Parameter}={Uri.EscapeDataString(move.Id)}&returnUrl={Uri.EscapeDataString(ReturnUrl!)}");
            case Moved.Gone:
                // Moved by another sign-in, or removed: the person signs in without it.
                GuestMoveFlow.End(HttpContext, move.Id);
                await accounts.EndRawGuestAsync(HttpContext, ct);
                await accounts.FinishedCookieAsync(HttpContext, person, move, ct);
                return LocalRedirect(Accounts.Next(HttpContext, ReturnUrl!));
            case Moved.Abandoned:
                GuestMoveFlow.End(HttpContext, move.Id);
                Error = LoginModel.Unmerged;
                return Page();
            case Moved.Unsettled:
                (Error, Retry) = ("Your sign-in couldn't be finished just now. Try again in a moment.", Request.PathBase + Request.Path + Request.QueryString);
                return Page();
            default:
                GuestMoveFlow.End(HttpContext, move.Id);
                Error = Changed;
                return Page();
        }
    }

    /// <summary>A sign-in's last step that couldn't be settled just now: asked again from here, with the same proof.</summary>
    public IActionResult OnGetWait()
    {
        (Error, Retry) = ("Your sign-in couldn't be finished just now. Try again in a moment.", Addresses.Local(ReturnUrl));
        return Page();
    }

    public async Task<IActionResult> OnGetCompleteAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (await HeldAsync(ct) is not var (move, person))
        {
            return Page();
        }
        GuestMoveFlow.End(HttpContext, move.Id);
        // The guest's sign-in this browser presents is still the one the move carried, and neither it nor the person's has ended:
        // a sign-out or another guest put here since keeps the browser as that left it, the work the person's.
        if (move.State != GuestMove.Done || await sessions.EndedAsync(move.GuestSession, ct) || await sessions.EndedAsync(move.MemberSession, ct))
        {
            Error = Changed;
            return Page();
        }
        await accounts.FinishedCookieAsync(HttpContext, person, move, ct);
        return LocalRedirect(Accounts.Next(HttpContext, ReturnUrl!));
    }

    private const string Changed = "This browser was signed out, or holds another guest, since you signed in, so you weren't signed in here. Sign in again.";

    // The move this browser holds, for this page's return, carried by the guest's sign-in it still presents, its person still
    // able to sign in as they proved themselves.
    private async Task<(GuestMove, IdentityUser)?> HeldAsync(CancellationToken ct)
    {
        ReturnUrl = Addresses.Local(ReturnUrl);
        if (Move is null || await store.FindAsync(Move, ct) is not { } move || !flow.Holds(HttpContext, move) || move.Destination != "local:" + ReturnUrl
            || await GuestMoveFlow.PresentedAsync(HttpContext) != move.GuestSession)
        {
            Error = "That sign-in isn't one waiting on this browser. Sign in again.";
            return null;
        }
        if (await users.FindByIdAsync(move.Member) is not { } person || await users.GetSecurityStampAsync(person) != move.MemberStamp
            || users.SupportsUserLockout && await users.IsLockedOutAsync(person) || !await signIn.CanSignInAsync(person))
        {
            await store.CancelAsync(move.Id, ct);
            GuestMoveFlow.End(HttpContext, move.Id);
            Error = "That account can't sign in now. Sign in again.";
            return null;
        }
        return (move, person);
    }
}
