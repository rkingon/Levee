using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// One-time codes: sent to an address (answered the same whether it has an account, is out of codes for the hour, or the
/// send failed), then verified once, here, in the browser that asked. A code signs into the account that confirmed the
/// address, or makes one; a guest on this browser becomes it, or is merged into it.
/// </summary>
internal sealed class CodeModel(SignInMethods methods, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, Accounts accounts, GuestStore guests,
    SignInCodeStore codes, CodeDeliveries deliveries, Registrations registrations, AddressRoutes routes) : PageModel
{
    private const string Kept = "This address is being kept for another sign-in just now. Try again in a minute.";

    private const string NoCode = "That code didn't sign you in: it expired, was used, or this account is locked for a while. Send a new one later.";

    private const string NotHere = "This address can't sign you in here. Sign in another way, or with another address.";

    private const string Unrouted = "Signing in with this address isn't possible just now. Try again in a few minutes, or sign in another way.";

    public CodeFlow? Flow { get; private set; }

    public int PerHour => methods.CodesPerAddressPerHour;

    public string? Error { get; private set; }

    /// <summary>The address proved can't sign in here at all: the page offers the way back to sign-in, not another code to it.</summary>
    public bool Refused { get; private set; }

    /// <summary>Where the way back to sign-in returns to, for a refusal with no code's flow.</summary>
    public string Back { get; private set; } = "/";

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
        switch (await routes.AskAsync(via, address, ct))
        {
            case AddressRoute.To(var scheme):
                return AddressRoutes.Challenge(signIn, Url, scheme, ReturnUrl);
            case AddressRoute.Unavailable:
                (Error, Refused, Back) = (Unrouted, true, Addresses.Local(ReturnUrl));
                return Page();
        }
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
        // Held spelled otherwise, the account isn't this mailbox's: until the code proves the mailbox, the address answers as one
        // with no account; once it has, it signs into no one.
        var otherwise = flow.Purpose == CodePurpose.SignIn && holder is not null && !Accounts.HeldAs(holder, flow.Channel, flow.Address);
        if (otherwise)
        {
            holder = null;
        }
        if (flow.Purpose == CodePurpose.SecondFactor && holder is null)
        {
            CodeFlow.End(HttpContext);
            return RedirectToPage("Login", new { returnUrl = flow.ReturnUrl });
        }
        // A code sent before its address was routed signs no one in, and isn't spent; one the route can't be read for waits for it.
        switch (await routes.AskAsync(flow.Channel, flow.Address, ct))
        {
            case AddressRoute.To(var scheme):
                CodeFlow.End(HttpContext);
                if (flow is { Purpose: CodePurpose.SignIn, Pending: { } routed })
                {
                    await DiscardAsync(routed, guest, ct);
                }
                (Error, Refused) = ($"This address signs in with {scheme.DisplayName} now. Sign in again to go there.", true);
                return Page();
            case AddressRoute.Unavailable:
                Error = "That code can't be checked just now. Try it again in a minute.";
                return Page();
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
        if (otherwise)
        {
            return await NotHereAsync(flow, guest, ct);
        }
        var proof = Accounts.Proof(flow.Channel, flow.Address);
        if (holder is not null)
        {
            if (flow.Pending is { } registering && registering != holder.Id && flow.Purpose == CodePurpose.SignIn)
            {
                // A registration whose address an account already confirmed: that account is who proved it; the registration goes.
                await DiscardAsync(registering, guest, ct);
            }
            await users.ResetAccessFailedCountAsync(holder);
            return Done(await accounts.SignInAsync(HttpContext, holder, guest, flow.Purpose == CodePurpose.SecondFactor ? "pwd+otp" : "otp", proof,
                Addresses.Local(flow.ReturnUrl), ct, existing: true), flow);
        }
        if (await guests.ReservedAsync(proof, guest?.Id, ct))
        {
            Error = Kept;
            return Page();
        }
        if (guest is not null && (flow.Pending is null || flow.Pending == guest.Id))
        {
            // A guest's password registration: the password it set is the account's too, beside the address this proves.
            return Done(await accounts.PromoteAsync(HttpContext, guest, "otp", proof, ct, keeps: flow.Pending is null ? null : "password"), flow);
        }
        // A registration's account goes on only while it's still a registration: removed since, or anyone else by now, it's no one's to confirm.
        var registered = flow.Pending is { } pending && await registrations.PendingAsync(pending, ct) ? await users.FindByIdAsync(pending) : null;
        if (flow.Pending is not null && registered is null)
        {
            return Done(SignedIn.NotAllowed, flow);
        }
        var claimed = await accounts.ClaimAsync(flow.Channel, flow.Address, registered, ct);
        switch (claimed)
        {
            case { Outcome: ClaimOutcome.Made, User: { } made }:
                if (registered is not null)
                {
                    await registrations.EndAsync(made.Id, ct);
                }
                return Done(await accounts.SignInAsync(HttpContext, made, guest: null, "otp", proof, Addresses.Local(flow.ReturnUrl), ct), flow);
            case { Outcome: ClaimOutcome.Held, User: { } held } when !Accounts.HeldAs(held, flow.Channel, flow.Address):
                return await NotHereAsync(flow, guest, ct);
            case { Outcome: ClaimOutcome.Held, User: { } held }:
                // Confirmed by another account since this page first looked (the Tool's person, another browser's code).
                if (flow.Pending is { } losing)
                {
                    await DiscardAsync(losing, guest, ct);
                }
                return Done(await accounts.SignInAsync(HttpContext, held, guest, "otp", proof, Addresses.Local(flow.ReturnUrl), ct, existing: true), flow);
            case { Outcome: ClaimOutcome.Reserved }:
                Error = Kept;
                return Page();
            default:
                return Done(SignedIn.NotAllowed, flow);
        }
    }

    private async Task<IActionResult> NotHereAsync(CodeFlow flow, IdentityUser? guest, CancellationToken ct)
    {
        // No account will ever hold this spelling while the other does, so a registration waiting on it has nothing to confirm.
        if (flow.Pending is { } registering)
        {
            await DiscardAsync(registering, guest, ct);
        }
        (Error, Refused) = (NotHere, true);
        return Page();
    }

    private async Task DiscardAsync(string registering, IdentityUser? guest, CancellationToken ct)
    {
        if (registering != guest?.Id)
        {
            await registrations.DiscardAsync(registering, ct);
        }
    }

    private IActionResult Done(SignedIn outcome, CodeFlow flow)
    {
        switch (outcome)
        {
            case SignedIn.Yes:
                return LocalRedirect(Accounts.Next(HttpContext, Addresses.Local(flow.ReturnUrl)));
            case SignedIn.LockedOut:
                Error = NoCode;
                return Page();
            case SignedIn.Unpromoted or SignedIn.Lost or SignedIn.Undecided:
                Error = "What you made couldn't be kept just now, so you weren't signed in. Send a new code to try again.";
                return Page();
            case SignedIn.Unadmitted:
                Error = LoginModel.Unadmitted;
                return Page();
            default:
                Error = "This account can't sign in yet.";
                return Page();
        }
    }
}
