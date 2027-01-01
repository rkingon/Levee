using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// One-time codes: sent to an address (answered the same whether it has an account, is out of codes for the hour, or the
/// send failed), then verified once, here, in the browser that asked. A code signs into the account that confirmed the
/// address, or makes one.
/// </summary>
internal sealed class CodeModel(SignInMethods methods, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, Accounts accounts,
    SignInCodeStore codes, CodeDeliveries deliveries, Registrations registrations, AddressRoutes routes, LeveeUsersDb db) : PageModel, IStatedPage
{
    private const string NoCode = "That code didn't sign you in: it expired, was used, or this account is locked for a while. Send a new one later.";

    // Said whatever became of a code the app's vendor checks (wrong, expired, never sent, the vendor unreachable): each told apart
    // would say whether the address was sent one.
    private const string Unconfirmed = "That code wasn't confirmed. Check it and try again, or send a new one.";

    private const string SecondUnconfirmed = "That code wasn't confirmed. Check it and try again, or start signing in again for a new one.";

    private const string NotHere = "This address can't sign you in here. Sign in another way, or with another address.";

    private const string Unrouted = "Signing in with this address isn't possible just now. Try again in a few minutes, or sign in another way.";

    private const string VisitorCapped = "No new code was sent: codes were asked for here too many times this hour. Enter the code already sent, or try again later.";

    /// <summary>A first code asked for past the visitor's own hour's codes, from a page with no code's flow to keep.</summary>
    internal const string VisitorOut = "No code was sent: codes were asked for here too many times this hour. Try again later.";

    public CodeFlow? Flow { get; private set; }

    /// <summary>Whether the code is one Levee made, six digits, and not one in its vendor's own form.</summary>
    public bool SixDigits => Flow is { Channel: not CodeChannel.Authenticator } sent && !methods.Vendors(sent.Channel);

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
            return RedirectToPage("Login", new { returnUrl = Addresses.Local(HttpContext, ReturnUrl) });
        }
        var ct = HttpContext.RequestAborted;
        // Sent again from the page of the flow it names: a fresh send begins another, beside any other tab's.
        var kept = CodeFlow.Read(HttpContext, named: true);
        switch (await routes.AskAsync(via, address, ct))
        {
            case AddressRoute.To(var scheme):
                return AddressRoutes.Challenge(signIn, Url, scheme, ReturnUrl, via == CodeChannel.Email ? address : null);
            case AddressRoute.Unavailable:
                (Error, Refused, Back) = (Unrouted, true, Addresses.Local(HttpContext, ReturnUrl));
                return Page();
        }
        var issue = await codes.IssueAsync(via, address, CodePurpose.SignIn, IdentityEndpoints.Visitor(HttpContext),
            methods.CodesPerAddressPerHour, methods.CodesPerClientPerHour, ct, methods.Vendors(via));
        if (issue.VisitorRefused)
        {
            // The visitor's own count, read before the address's, so saying so says nothing of the address; the flow it sent from
            // goes on, its code still the live one.
            if (kept is not null)
            {
                (Flow, Error) = (kept, VisitorCapped);
                return Page();
            }
            (Error, Refused, Back) = (VisitorCapped, true, Addresses.Local(HttpContext, ReturnUrl));
            return Page();
        }
        var issued = issue.Code;
        // The same flow whether a code went or not: what the page shows says nothing of the address. A registration's account
        // goes on only to a new code for its own address; a password's second factor never becomes a sign-in's.
        var registering = kept is { Purpose: CodePurpose.SignIn, Pending: { } registrant } && kept.Channel == via && kept.Address == address
            ? registrant : null;
        // A code sent again is this flow's next: the one it supersedes goes with its cookie.
        kept?.End(HttpContext);
        var challenge = issued?.Challenge ?? SignInCodeStore.Unissued();
        new CodeFlow(via, address, CodePurpose.SignIn, challenge, Addresses.Local(HttpContext, ReturnUrl), registering).Keep(HttpContext);
        if (issued is not null)
        {
            await deliveries.SendAsync(via, issued, ct);
        }
        return RedirectToPage("Code", new { flow = challenge });
    }

    private async Task<IActionResult> RoutedAsync(CodeFlow flow, OfferedScheme scheme, string? registering, CancellationToken ct)
    {
        flow.End(HttpContext);
        if (registering is not null)
        {
            await registrations.DiscardAsync(registering, ct);
        }
        (Error, Refused) = ($"This address signs in with {scheme.DisplayName} now. Sign in again to go there.", true);
        return Page();
    }

    public async Task<IActionResult> OnPostVerifyAsync()
    {
        if (!methods.Codes && methods.SecondFactorProvider is null)
        {
            return NotFound();
        }
        Flow = CodeFlow.Read(HttpContext);
        if (Flow is not { } flow || Code is not { Length: > 0 } code)
        {
            return Page();
        }
        // A flow of a way the Host no longer declares (its code sent, or its provider named, before a deploy) goes back to sign-in.
        if (flow.Channel switch
            {
                CodeChannel.Email => methods.Email is null,
                CodeChannel.Sms => methods.Sms is null,
                _ => flow.Purpose != CodePurpose.SecondFactor || flow.Provider is null || flow.Provider != methods.SecondFactorProvider,
            })
        {
            flow.End(HttpContext);
            return RedirectToPage("Login", new { returnUrl = flow.ReturnUrl });
        }
        var ct = HttpContext.RequestAborted;
        if (flow.Channel == CodeChannel.Authenticator)
        {
            return await AuthenticatorAsync(flow, flow.Provider!, code, ct);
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
        // A code sent before the account's authenticator became its second factor (a deploy that named the provider) is no way
        // round it: the password is asked again.
        if (flow.Purpose == CodePurpose.SecondFactor && (holder is null || await accounts.EnrolledAsync(holder)))
        {
            flow.End(HttpContext);
            return RedirectToPage("Login", new { returnUrl = flow.ReturnUrl });
        }
        // A code sent before its address was routed signs no one in, and isn't spent; one the route can't be read for waits for it.
        switch (await routes.AskAsync(flow.Channel, flow.Address, ct))
        {
            case AddressRoute.To(var scheme):
                return await RoutedAsync(flow, scheme, registering, ct);
            case AddressRoute.Unavailable:
                Error = "That code can't be checked just now. Try it again in a minute.";
                return Page();
        }
        // Locked out or not, an address answers as any other: whether it has an account is never the page's to say.
        if (holder is not null && users.SupportsUserLockout && await users.IsLockedOutAsync(holder))
        {
            Error = !methods.Vendors(flow.Channel) ? NoCode : flow.Purpose == CodePurpose.SecondFactor ? SecondUnconfirmed : Unconfirmed;
            return Page();
        }
        // A wrong code for an account counts towards its lockout, as a wrong password does; a second factor's, at the account as
        // its password proved it, and spent only while it still is.
        var secondFactor = flow.Purpose == CodePurpose.SecondFactor;
        var guess = holder is null ? null : secondFactor ? accounts.GuessAtProved(holder, flow.Stamp) : accounts.GuessAt(holder, flow.Channel);
        (string, string)? bound = secondFactor ? (holder!.Id, flow.Stamp!) : null;
        AddressRoute? after = null;
        var redeemed = methods.Delivery(flow.Channel) is SignInMethods.VendorCodes vendors
            ? await codes.RedeemAsync(flow.Challenge, flow.Channel, flow.Address, flow.Purpose,
                async reference => SignInCodeStore.TypedForVendor(code) is { } typed ? await deliveries.JudgeAsync(vendors, flow.Address, reference, typed) : null,
                async () => (after = await routes.AskAsync(flow.Channel, flow.Address, CancellationToken.None)) is AddressRoute.None, guess, bound, ct)
            : await codes.RedeemAsync(flow.Challenge, flow.Channel, flow.Address, flow.Purpose, code, ct, guess, bound);
        switch (redeemed)
        {
            // Routed while its vendor was asked, and the vendor said right.
            case Redeemed.Unjudged when after is AddressRoute.To(var scheme):
                return await RoutedAsync(flow, scheme, registering, ct);
            case Redeemed.Unjudged when after is AddressRoute.Unavailable:
                Error = Unrouted;
                return Page();
            // The password proved whose account it is, so its lockout is no secret; an address's code answers as any other.
            case Redeemed.Locked when secondFactor:
                flow.End(HttpContext);
                return RedirectToPage("Lockout");
            case not Redeemed.Yes when methods.Vendors(flow.Channel):
                Error = secondFactor ? SecondUnconfirmed : Unconfirmed;
                return Page();
            case Redeemed.Wrong or Redeemed.Locked:
                Error = "That code isn't right.";
                return Page();
            case not Redeemed.Yes:
                Error = NoCode;
                return Page();
        }
        // Spent: a flow's code signs in once.
        flow.End(HttpContext);
        if (secondFactor)
        {
            return await SecondFactorDoneAsync(holder!, flow, ct);
        }
        if (otherwise)
        {
            return await NotHereAsync(registering, ct);
        }
        if (holder is not null)
        {
            if (registering is not null && registering != holder.Id)
            {
                // A registration whose address an account already confirmed: that account is who proved it; the registration goes.
                await registrations.DiscardAsync(registering, ct);
            }
            return Done(await accounts.SignInAsync(HttpContext, holder, "otp", ct, existing: true, spentAt: flow.Channel), flow);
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
                return Done(await accounts.SignInAsync(HttpContext, made, "otp", ct, spentAt: flow.Channel), flow);
            case { Outcome: ClaimOutcome.Uninvited }:
                Error = InviteOnlyAdmission.Refusal(flow.Address);
                return Page();
            case { Outcome: ClaimOutcome.Held, User: { } held } when !Accounts.HeldAs(held, flow.Channel, flow.Address):
                return await NotHereAsync(registering, ct);
            case { Outcome: ClaimOutcome.Held, User: { } held }:
                // Confirmed by another account since this page first looked (the Tool's person, another browser's code).
                if (registering is not null)
                {
                    await registrations.DiscardAsync(registering, ct);
                }
                return Done(await accounts.SignInAsync(HttpContext, held, "otp", ct, existing: true, spentAt: flow.Channel), flow);
            default:
                return Done(SignedIn.NotAllowed, flow);
        }
    }

    /// <summary>
    /// The second factor the account's token provider answers, for the account the password proved, its stamp unchanged since:
    /// no address is asked of the router, since none was sent to.
    /// </summary>
    private async Task<IActionResult> AuthenticatorAsync(CodeFlow flow, string provider, string code, CancellationToken ct)
    {
        if (await users.FindByIdAsync(flow.Pending!) is not { } holder || await users.GetSecurityStampAsync(holder) != flow.Stamp)
        {
            flow.End(HttpContext);
            return RedirectToPage("Login", new { returnUrl = flow.ReturnUrl });
        }
        if (users.SupportsUserLockout && await users.IsLockedOutAsync(holder))
        {
            Error = NoCode;
            return Page();
        }
        // Identity's own pages take its authenticator's code as a person may type it; an app's provider is given it as typed.
        var typed = Accounts.IdentitysAuthenticator(users.Options, HttpContext.RequestServices, provider) ? code.Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal) : code;
        switch (await codes.RedeemAsync(flow.Challenge, holder.Id, flow.Stamp!, () => users.VerifyTwoFactorTokenAsync(holder, provider, typed), ct))
        {
            case Redeemed.Wrong:
                if (await accounts.CountAsync(accounts.GuessAtProved(holder, flow.Stamp)))
                {
                    flow.End(HttpContext);
                    return RedirectToPage("Lockout");
                }
                Error = "That code isn't right.";
                return Page();
            case not Redeemed.Yes:
                Error = NoCode;
                return Page();
        }
        flow.End(HttpContext);
        return await SecondFactorDoneAsync(holder, flow, ct);
    }

    /// <summary>
    /// A password's second factor spent while the account held the flow's stamp, unlocked: it's signed in as it is now, and only
    /// if it still is. The count of wrong passwords and codes before it ends with the sign-in they were tries at.
    /// </summary>
    private async Task<IActionResult> SecondFactorDoneAsync(IdentityUser holder, CodeFlow flow, CancellationToken ct)
    {
        await db.Entry(holder).ReloadAsync(ct);
        if (db.Entry(holder).State == EntityState.Detached || holder.SecurityStamp != flow.Stamp)
        {
            Error = NoCode;
            return Page();
        }
        return Done(await accounts.SignInAsync(HttpContext, holder, "pwd+otp", ct, existing: true, endsTries: true), flow);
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
                return LocalRedirect(Accounts.Next(HttpContext, Addresses.Local(HttpContext, flow.ReturnUrl)));
            case SignedIn.LockedOut or SignedIn.Changed:
                Error = NoCode;
                return Page();
            case SignedIn.Unadmitted:
                Error = LoginModel.Unadmitted;
                return Page();
            default:
                Error = "This account can't sign in yet.";
                return Page();
        }
    }

    public object State() => new CodeState(Refused || Flow?.Channel == CodeChannel.Authenticator ? null : Flow?.Address, PerHour, Error, Refused,
        Flow?.Channel == CodeChannel.Authenticator && !Refused,
        Flow is { } flow && !Refused ? AppPages.Form(HttpContext, Url.Page("Code", "Verify"), ("flow", flow.Challenge.ToString())) : null,
        Flow is { Purpose: CodePurpose.SignIn } again && !Refused
            ? AppPages.Form(HttpContext, Url.Page("Code", "Send"), ("Via", again.Channel == CodeChannel.Email ? "email" : "sms"), ("Address", again.Address),
                ("ReturnUrl", again.ReturnUrl), ("flow", again.Challenge.ToString()))
            : null,
        SixDigits && !Refused,
        Flow is { } back ? Url.Page("Login", new { returnUrl = back.ReturnUrl })! : Refused ? Url.Page("Login", new { returnUrl = Back })! : Url.Page("Login")!);
}
