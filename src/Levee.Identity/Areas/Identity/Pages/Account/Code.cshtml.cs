using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// One-time codes: sent to an address (answered the same whether it has an account, is out of codes for the hour, or the
/// send failed), then verified once, here, in the browser that asked. A code signs into the account that confirmed the
/// address, or makes one; a guest on this browser is merged into it.
/// </summary>
internal sealed class CodeModel(SignInMethods methods, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, Accounts accounts,
    SignInCodeStore codes, CodeDeliveries deliveries, Registrations registrations, AddressRoutes routes) : PageModel
{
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
        // Sent again from the page of the flow it names: a fresh send begins another, beside any other tab's.
        var kept = CodeFlow.Read(HttpContext, named: true);
        switch (await routes.AskAsync(via, address, ct))
        {
            case AddressRoute.To(var scheme):
                return await AddressRoutes.Challenge(signIn, Url, scheme, ReturnUrl);
            case AddressRoute.Unavailable:
                (Error, Refused, Back) = (Unrouted, true, Addresses.Local(ReturnUrl));
                return Page();
        }
        var issued = await codes.IssueAsync(via, address, CodePurpose.SignIn, HttpContext.Connection.RemoteIpAddress?.ToString(),
            methods.CodesPerAddressPerHour, methods.CodesPerClientPerHour, ct);
        // The same flow whether a code went or not: what the page shows says nothing of the address. A registration's account
        // goes on only to a new code for its own address; a password's second factor never becomes a sign-in's.
        var registering = kept is { Purpose: CodePurpose.SignIn, Pending: { } registrant } && kept.Channel == via && kept.Address == address
            ? registrant : null;
        // A code sent again is this flow's next: the one it supersedes goes with its cookie.
        kept?.End(HttpContext);
        var challenge = issued?.Challenge ?? Guid.NewGuid();
        new CodeFlow(via, address, CodePurpose.SignIn, challenge, Addresses.Local(ReturnUrl), registering).Keep(HttpContext);
        if (issued is not null)
        {
            await deliveries.SendAsync(via, issued.Code, ct);
        }
        return RedirectToPage("Code", new { flow = challenge });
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
        // Before the code is spent: a proof the browser can't carry to its sign-in's last step is never taken.
        if (guest is BrowserGuest.Live && GuestMoveFlow.Full(HttpContext))
        {
            Error = LoginModel.Crowded;
            return Page();
        }
        var registering = flow.Purpose == CodePurpose.SignIn ? flow.Pending : null;
        // Who the address names: for a second factor, the account the password proved, its address unchanged since.
        var holder = flow.Purpose == CodePurpose.SecondFactor
            ? await users.FindByIdAsync(flow.Pending!) is { } proved && await users.GetSecurityStampAsync(proved) == flow.Stamp ? proved : null
            : await accounts.HolderAsync(flow.Channel, flow.Address, ct);
        // A guest is no one's account to sign into, whatever it holds.
        if (holder is not null && await accounts.GuestAccountAsync(holder.Id, ct))
        {
            (Error, Refused) = (NotHere, true);
            return Page();
        }
        // Held spelled otherwise, the account isn't this mailbox's: until the code proves the mailbox, the address answers as one
        // with no account; once it has, it signs into no one.
        var otherwise = flow.Purpose == CodePurpose.SignIn && holder is not null && !Accounts.HeldAs(holder, flow.Channel, flow.Address);
        if (otherwise)
        {
            holder = null;
        }
        if (flow.Purpose == CodePurpose.SecondFactor && holder is null)
        {
            flow.End(HttpContext);
            return RedirectToPage("Login", new { returnUrl = flow.ReturnUrl });
        }
        // A code sent before its address was routed signs no one in, and isn't spent; one the route can't be read for waits for it.
        switch (await routes.AskAsync(flow.Channel, flow.Address, ct))
        {
            case AddressRoute.To(var scheme):
                flow.End(HttpContext);
                if (registering is not null)
                {
                    await registrations.DiscardAsync(registering, ct);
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
        if (otherwise)
        {
            return await NotHereAsync(registering, ct);
        }
        var proof = Accounts.Proof(flow.Channel, flow.Address);
        if (holder is not null)
        {
            if (registering is not null && registering != holder.Id)
            {
                // A registration whose address an account already confirmed: that account is who proved it; the registration goes.
                await registrations.DiscardAsync(registering, ct);
            }
            await users.ResetAccessFailedCountAsync(holder);
            return Done(await accounts.SignInAsync(HttpContext, holder, guest, flow.Purpose == CodePurpose.SecondFactor ? "pwd+otp" : "otp", proof,
                Addresses.Local(flow.ReturnUrl), ct, existing: true, move: Moving(flow)), flow);
        }
        // A registration's account goes on only while it's still a registration: removed since, or anyone else by now, it's no one's to confirm.
        var registered = registering is not null && await registrations.PendingAsync(registering, ct) ? await users.FindByIdAsync(registering) : null;
        if (registering is not null && registered is null)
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
                return Done(await accounts.SignInAsync(HttpContext, made, guest, "otp", proof, Addresses.Local(flow.ReturnUrl), ct, move: Moving(flow)), flow);
            case { Outcome: ClaimOutcome.Held, User: { } held } when !Accounts.HeldAs(held, flow.Channel, flow.Address):
                return await NotHereAsync(registering, ct);
            case { Outcome: ClaimOutcome.Held, User: { } held }:
                // Confirmed by another account since this page first looked (the Tool's person, another browser's code).
                if (registering is not null)
                {
                    await registrations.DiscardAsync(registering, ct);
                }
                return Done(await accounts.SignInAsync(HttpContext, held, guest, "otp", proof, Addresses.Local(flow.ReturnUrl), ct, existing: true, move: Moving(flow)), flow);
            default:
                return Done(SignedIn.NotAllowed, flow);
        }
    }

    private async Task<IActionResult> NotHereAsync(string? registering, CancellationToken ct)
    {
        // No account will ever hold this spelling while the other does, so a registration waiting on it has nothing to confirm.
        if (registering is not null)
        {
            await registrations.DiscardAsync(registering, ct);
        }
        (Error, Refused) = (NotHere, true);
        return Page();
    }

    /// <summary>
    /// The move a guest on this browser makes with this code's sign-in, named by its flow, which only this browser holds: so a
    /// verification asked again (its answer lost, or its sign-in stopped after the code was spent) finds the same one.
    /// </summary>
    private static (string Id, byte[] Secret) Moving(CodeFlow flow) =>
        (GuestMoveStore.Keyed("code", flow.Challenge.ToString()),
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("levee.guest-move\n" + flow.Challenge.ToString())));

    // A flow ends only once its sign-in is made: until then, its code verifies again for it.
    private IActionResult Done(SignedIn outcome, CodeFlow flow)
    {
        switch (outcome)
        {
            case SignedIn.Yes:
                flow.End(HttpContext);
                return LocalRedirect(Accounts.Next(HttpContext, Addresses.Local(flow.ReturnUrl)));
            case SignedIn.LockedOut:
                Error = NoCode;
                return Page();
            case SignedIn.Unpromoted:
                Error = LoginModel.Crowded;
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
