using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// One-time codes: sent to an address (answered the same whether it has an account, is out of codes for the hour, or the
/// send failed), then verified once, here, in the browser that asked. A code signs into the account that confirmed the
/// address, or makes one; a guest on this browser becomes it, or is merged into it.
/// </summary>
internal sealed class CodeModel(SignInMethods methods, UserManager<IdentityUser> users, Accounts accounts, GuestStore guests, SignInCodeStore codes,
    CodeDeliveries deliveries) : PageModel
{
    private const string NoCode = "That code didn't sign you in: it expired, was used, or this account is locked for a while. Send a new one later.";

    public CodeFlow? Flow { get; private set; }

    public string? Error { get; private set; }

    [BindProperty]
    public string? Via { get; set; }

    [BindProperty]
    public string? Address { get; set; }

    [BindProperty]
    public string? ReturnUrl { get; set; }

    [BindProperty]
    public string? Code { get; set; }

    public void OnGet() => Flow = CodeFlow.Read(HttpContext);

    public async Task<IActionResult> OnPostSendAsync()
    {
        CodeChannel? channel = Via switch
        {
            "email" when methods.Email is not null => CodeChannel.Email,
            "sms" when methods.Sms is not null => CodeChannel.Sms,
            _ => null,
        };
        if (channel is not { } via)
        {
            return NotFound();
        }
        if (Addresses.Normalize(via, Address) is not { } address)
        {
            return RedirectToPage("Login", new { returnUrl = Addresses.Local(ReturnUrl) });
        }
        var ct = HttpContext.RequestAborted;
        var issued = await codes.IssueAsync(via, address, CodePurpose.SignIn, HttpContext.Connection.RemoteIpAddress?.ToString(),
            methods.CodesPerAddressPerHour, methods.CodesPerClientPerHour, ct);
        if (issued is not null)
        {
            await deliveries.SendAsync(via, issued.Code, ct);
        }
        // The same flow whether a code went or not: what the page shows says nothing of the address. A registration's account
        // goes on only to a new code for its own address; a password's second factor never becomes a sign-in's.
        var registering = CodeFlow.Read(HttpContext) is { Purpose: CodePurpose.SignIn, Pending: { } pending } kept && kept.Channel == via && kept.Address == address
            ? pending : null;
        new CodeFlow(via, address, CodePurpose.SignIn, issued?.Challenge ?? Guid.NewGuid(), Addresses.Local(ReturnUrl), registering).Keep(HttpContext);
        return RedirectToPage("Code");
    }

    public async Task<IActionResult> OnPostVerifyAsync()
    {
        if (!methods.Codes)
        {
            return NotFound();
        }
        Flow = CodeFlow.Read(HttpContext);
        if (Flow is not { } flow || Code is not { Length: > 0 } code)
        {
            return Page();
        }
        var ct = HttpContext.RequestAborted;
        var guest = await accounts.GuestAsync(HttpContext, ct);
        // A guest registering with a password: its stamp moved as the password was set, so its cookie is gone, and the flow,
        // which only this browser holds, is what still says which guest it is.
        if (guest is null && flow is { Purpose: CodePurpose.SignIn, Pending: { } registrant } && await guests.FindAsync(registrant, ct) is { Live: true, Member: null })
        {
            guest = await users.FindByIdAsync(registrant);
        }
        // Who the address names: for a second factor, the account the password proved, its address unchanged since.
        var holder = flow.Purpose == CodePurpose.SecondFactor
            ? await users.FindByIdAsync(flow.Pending!) is { } proved && await users.GetSecurityStampAsync(proved) == flow.Stamp ? proved : null
            : await accounts.HolderAsync(flow.Channel, flow.Address, ct);
        if (flow.Purpose == CodePurpose.SecondFactor && holder is null)
        {
            CodeFlow.End(HttpContext);
            return RedirectToPage("Login", new { returnUrl = flow.ReturnUrl });
        }
        // Locked out or not, an address answers as any other: whether it has an account is never the page's to say.
        if (holder is not null && users.SupportsUserLockout && await users.IsLockedOutAsync(holder))
        {
            Error = NoCode;
            return Page();
        }
        switch (await codes.RedeemAsync(flow.Challenge, flow.Channel, flow.Address, flow.Purpose, code, ct))
        {
            case Redeemed.Wrong:
                // A wrong code for an account counts towards its lockout, as a wrong password does.
                if (holder is not null && users.SupportsUserLockout)
                {
                    await users.AccessFailedAsync(holder);
                }
                Error = "That code isn't right.";
                return Page();
            case Redeemed.NoLiveCode:
                Error = NoCode;
                return Page();
        }
        CodeFlow.End(HttpContext);
        var proof = Accounts.Proof(flow.Channel, flow.Address);
        if (holder is not null)
        {
            if (flow.Pending is { } registering && registering != holder.Id && flow.Purpose == CodePurpose.SignIn)
            {
                // A registration whose address an account already confirmed: that account is who proved it; the registration goes.
                await DiscardAsync(registering, guest);
            }
            await users.ResetAccessFailedCountAsync(holder);
            return Done(await accounts.SignInAsync(HttpContext, holder, guest, flow.Purpose == CodePurpose.SecondFactor ? "pwd+otp" : "otp", proof, ct), flow);
        }
        if (await guests.ReservedAsync(proof, guest?.Id, ct))
        {
            Error = "This address is being kept for another sign-in just now. Try again in a minute.";
            return Page();
        }
        if (guest is not null && (flow.Pending is null || flow.Pending == guest.Id))
        {
            return Done(await accounts.PromoteAsync(HttpContext, guest, "otp", proof, ct), flow);
        }
        var user = flow.Pending is { } pending ? await users.FindByIdAsync(pending) : null;
        user = user is not null ? await accounts.ConfirmedAsync(user, flow.Channel, flow.Address) : await accounts.CreateAsync(flow.Channel, flow.Address, ct);
        user ??= await accounts.HolderAsync(flow.Channel, flow.Address, ct);
        return user is null
            ? Done(SignedIn.NotAllowed, flow)
            : Done(await accounts.SignInAsync(HttpContext, user, guest: null, "otp", proof, ct), flow);
    }

    private async Task DiscardAsync(string registering, IdentityUser? guest)
    {
        if (registering != guest?.Id && await users.FindByIdAsync(registering) is { EmailConfirmed: false, PhoneNumberConfirmed: false } abandoned)
        {
            await users.DeleteAsync(abandoned);
        }
    }

    private IActionResult Done(SignedIn outcome, CodeFlow flow)
    {
        switch (outcome)
        {
            case SignedIn.Yes:
                return LocalRedirect(flow.ReturnUrl);
            case SignedIn.LockedOut:
                Error = NoCode;
                return Page();
            case SignedIn.Unpromoted:
                Error = "What you made couldn't be kept just now, so you weren't signed in. Send a new code to try again.";
                return Page();
            default:
                Error = "This account can't sign in yet.";
                return Page();
        }
    }
}
