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
internal sealed class CodeModel(SignInMethods methods, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, Accounts accounts, GuestStore guests,
    SignInCodeStore codes, CodeDeliveries deliveries, Registrations registrations, AddressRoutes routes) : PageModel
{
    private const string Kept = "This address is being kept for another sign-in just now. Try again in a minute.";

    private const string NoCode = "That code didn't sign you in: it expired, was used, or this account is locked for a while. Send a new one later.";

    private const string NotHere = "This address can't sign you in here. Sign in another way, or with another address.";

    private const string NotSent = "What you made couldn't be kept just now, so no code was sent. Try again in a moment.";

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
        var kept = CodeFlow.Read(HttpContext);
        // A guest whose promotion is unresolved keeps this browser's flow, and its code, as they are: no code sent, none superseded.
        var (carried, _) = await GuestAsync(kept, ct);
        if (carried is BrowserGuest.Pending)
        {
            return Unkept(kept);
        }
        switch (await routes.AskAsync(via, address, ct))
        {
            case AddressRoute.To(var scheme):
                return AddressRoutes.Challenge(signIn, Url, scheme, ReturnUrl);
            case AddressRoute.Unavailable:
                (Error, Refused, Back) = (Unrouted, true, Addresses.Local(ReturnUrl));
                return Page();
        }
        // Its guest held undecided until the code and its flow are made: a merge decided since the check above would otherwise find
        // the code it may yet be given back to superseded. Nothing in the turn takes a connection but the turn's.
        var (turn, pending) = carried is BrowserGuest.Live(var guest) ? await accounts.HoldAsync(guest.Id, ct) : (null, false);
        IssuedCode? issued;
        await using (turn)
        {
            if (pending)
            {
                return Unkept(kept);
            }
            issued = await codes.IssueAsync(via, address, CodePurpose.SignIn, HttpContext.Connection.RemoteIpAddress?.ToString(),
                methods.CodesPerAddressPerHour, methods.CodesPerClientPerHour, ct, turn);
            // The same flow whether a code went or not: what the page shows says nothing of the address. A registration's account
            // goes on only to a new code for its own address; a password's second factor never becomes a sign-in's.
            var registering = kept is { Purpose: CodePurpose.SignIn, Pending: { } registrant } && kept.Channel == via && kept.Address == address
                ? registrant : null;
            new CodeFlow(via, address, CodePurpose.SignIn, issued?.Challenge ?? Guid.NewGuid(), Addresses.Local(ReturnUrl), registering).Keep(HttpContext);
        }
        if (issued is not null)
        {
            await deliveries.SendAsync(via, issued.Code, ct);
        }
        return RedirectToPage("Code");
    }

    private PageResult Unkept(CodeFlow? kept)
    {
        (Flow, Error, Refused, Back) = (kept, NotSent, kept is null, Addresses.Local(ReturnUrl));
        return Page();
    }

    /// <summary>
    /// The guest a sign-in by this browser's code carries: the browser's own, or, where it has none, the one an earlier release's
    /// password registration left <paramref name="flow"/> naming (<c>Earlier</c>). That registration set the password on the
    /// guest itself, which ended its cookie: the flow, which only this browser holds, still names the guest, and isn't a
    /// registration of its own.
    /// </summary>
    private async Task<(BrowserGuest Guest, IdentityUser? Earlier)> GuestAsync(CodeFlow? flow, CancellationToken ct)
    {
        var guest = await accounts.GuestAsync(HttpContext, ct);
        // Read before its row, so a promotion that lands in between leaves a cookie made from it with a stamp that's no longer the account's.
        if (guest is BrowserGuest.None && flow is { Purpose: CodePurpose.SignIn, Pending: { } registrant } && await users.FindByIdAsync(registrant) is { } earlier
            && await guests.FindAsync(registrant, ct) is { Live: true } row && await accounts.GuestAsync(earlier, row, ct) is var carried and not BrowserGuest.None)
        {
            return (carried, earlier);
        }
        return (guest, null);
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
        var (guest, earlier) = await GuestAsync(flow, ct);
        if (earlier is not null)
        {
            // Where no one's signed in, the browser is the guest's again for this sign-in, as a native app's handoff is, so one
            // refused or failed leaves it there; a person signed in keeps their cookie until the code signs in someone else.
            if ((await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Principal is not { } principal
                || await signIn.ValidateSecurityStampAsync(principal) is null)
            {
                await accounts.HandoffCookieAsync(HttpContext, earlier);
            }
        }
        // Before the code is redeemed, so it still signs in once the guest's promotion is resolved.
        if (guest is BrowserGuest.Pending)
        {
            Error = "What you made couldn't be kept just now, so you weren't signed in. Enter the code again in a moment.";
            return Page();
        }
        var registering = flow.Purpose == CodePurpose.SignIn && flow.Pending != guest.LiveUser?.Id ? flow.Pending : null;
        // Who the address names: for a second factor, the account the password proved, its address unchanged since.
        var holder = flow.Purpose == CodePurpose.SecondFactor
            ? await users.FindByIdAsync(flow.Pending!) is { } proved && await users.GetSecurityStampAsync(proved) == flow.Stamp ? proved : null
            : await accounts.HolderAsync(flow.Channel, flow.Address, ct);
        // An earlier release's promotion in place confirms its guest's address before it finishes: the address is that promotion's.
        if (holder is not null && await accounts.GuestAccountAsync(holder.Id, ct))
        {
            Error = Kept;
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
            CodeFlow.End(HttpContext);
            return RedirectToPage("Login", new { returnUrl = flow.ReturnUrl });
        }
        // A code sent before its address was routed signs no one in, and isn't spent; one the route can't be read for waits for it.
        switch (await routes.AskAsync(flow.Channel, flow.Address, ct))
        {
            case AddressRoute.To(var scheme):
                CodeFlow.End(HttpContext);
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
        CodeFlow.End(HttpContext);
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
                Addresses.Local(flow.ReturnUrl), ct, existing: true), flow);
        }
        if (await guests.ReservedAsync(proof, guest.LiveUser?.Id, ct))
        {
            Error = Kept;
            return Page();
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
                return Done(await accounts.SignInAsync(HttpContext, made, guest, "otp", proof, Addresses.Local(flow.ReturnUrl), ct), flow);
            case { Outcome: ClaimOutcome.Held, User: { } held } when !Accounts.HeldAs(held, flow.Channel, flow.Address):
                return await NotHereAsync(registering, ct);
            case { Outcome: ClaimOutcome.Held, User: { } held }:
                // Confirmed by another account since this page first looked (the Tool's person, another browser's code).
                if (registering is not null)
                {
                    await registrations.DiscardAsync(registering, ct);
                }
                return Done(await accounts.SignInAsync(HttpContext, held, guest, "otp", proof, Addresses.Local(flow.ReturnUrl), ct, existing: true), flow);
            case { Outcome: ClaimOutcome.Reserved }:
                Error = Kept;
                return Page();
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

    private IActionResult Done(SignedIn outcome, CodeFlow flow)
    {
        switch (outcome)
        {
            case SignedIn.Yes:
                return LocalRedirect(Accounts.Next(HttpContext, Addresses.Local(flow.ReturnUrl)));
            case SignedIn.LockedOut:
                Error = NoCode;
                return Page();
            case SignedIn.Unpromoted or SignedIn.Undecided:
                Error = "What you made couldn't be kept just now, so you weren't signed in. Send a new code to try again.";
                return Page();
            case SignedIn.Unadmitted:
                Error = LoginModel.Unadmitted;
                return Page();
            case SignedIn.Unmerged:
                Error = LoginModel.Unmerged;
                return Page();
            default:
                Error = "This account can't sign in yet.";
                return Page();
        }
    }
}
