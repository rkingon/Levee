using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Levee.Identity.Pages.Account;

/// <summary>Sign-in, offering exactly the declared methods, a passkey first.</summary>
internal sealed class LoginModel(SignInMethods methods, SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users, Accounts accounts,
    SignInCodeStore codes, CodeDeliveries deliveries, ExternalSchemes schemes, AddressRoutes routes) : PageModel
{
    public SignInMethods Methods => methods;

    public IReadOnlyList<OfferedScheme> External { get; private set; } = [];

    public bool Guest { get; private set; }

    /// <summary>The provider of a login this browser chose to add to the account it signs into, if one waits.</summary>
    public string? Linking { get; private set; }

    public string? Error { get; private set; }

    /// <summary>
    /// The address the client that sent the person here hinted (<c>login_hint</c>), for the code field of its kind alone: only
    /// ever a prefill, sending nothing and saying nothing of whether it has an account.
    /// </summary>
    public string? EmailHint { get; private set; }

    /// <inheritdoc cref="EmailHint"/>
    public string? PhoneHint { get; private set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    [BindProperty]
    public string? Name { get; set; }

    [BindProperty]
    public string? Password { get; set; }

    [BindProperty]
    public string? Credential { get; set; }

    public async Task OnGetAsync() => await ShowAsync(null);

    private const string Kept = "What you made couldn't be kept just now, so you weren't signed in. Try again in a moment.";

    public async Task<IActionResult> OnPostPasswordAsync()
    {
        if (!methods.PasswordsDeclared)
        {
            return NotFound();
        }
        var ct = HttpContext.RequestAborted;
        var guest = await accounts.GuestAsync(HttpContext, ct);
        // Before the password is checked: no code is sent and no failure counted for a sign-in that can't go on yet.
        if (guest is BrowserGuest.Pending)
        {
            return await DoneAsync(SignedIn.Unpromoted, guest);
        }
        var user = Name is { Length: > 0 } name
            ? (Addresses.Normalize(CodeChannel.Email, name) is { } mailbox ? await accounts.HolderAsync(CodeChannel.Email, mailbox, ct) : null)
                ?? (methods.Sms is not null && Addresses.Normalize(CodeChannel.Sms, name) is { } number ? await accounts.HolderAsync(CodeChannel.Sms, number, ct) : null)
                ?? await users.FindByNameAsync(name.Trim())
            : null;
        // A guest is no one's account to sign into: a password an earlier release set on one is checked against nothing, so no
        // failure is counted on the guest.
        if (user is null || Password is not { Length: > 0 } password || await accounts.GuestAccountAsync(user.Id, ct))
        {
            await ShowAsync("That username or password isn't right.", guest);
            return Page();
        }
        var checkedPassword = await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        if (checkedPassword.IsLockedOut)
        {
            return RedirectToPage("Lockout");
        }
        if (!checkedPassword.Succeeded)
        {
            await ShowAsync("That username or password isn't right.", guest);
            return Page();
        }
        if (methods.SecondFactor)
        {
            // The password is one factor: a code to the account's own confirmed address is the other, before any cookie; never
            // to an address its provider holds, where that provider is the way in.
            (CodeChannel Channel, string? Address)[] confirmed =
            [
                (CodeChannel.Email, methods.Email is not null && user.EmailConfirmed ? user.Email : null),
                (CodeChannel.Sms, methods.Sms is not null && user.PhoneNumberConfirmed ? user.PhoneNumber : null),
            ];
            var (channel, address, routed, unknown) = (CodeChannel.Email, (string?)null, (OfferedScheme?)null, false);
            foreach (var (via, held) in confirmed.Where(c => c.Address is not null))
            {
                var route = await routes.AskAsync(via, held, ct);
                if (route is AddressRoute.None)
                {
                    (channel, address) = (via, held);
                    break;
                }
                (routed, unknown) = (routed ?? (route as AddressRoute.To)?.Scheme, unknown || route is AddressRoute.Unavailable);
            }
            if (address is null)
            {
                if (routed is not null)
                {
                    return AddressRoutes.Challenge(signIn, Url, routed, ReturnUrl);
                }
                await ShowAsync(unknown
                    ? "This account's second code can't be sent just now. Try again in a few minutes."
                    : "This account has no confirmed address to send its second code to. Sign in with a code instead.", guest);
                return Page();
            }
            var stamp = await users.GetSecurityStampAsync(user);
            // Its guest held undecided until the code and its flow are made, as a code asked for is: a merge decided since the
            // check above would otherwise find the code it may yet be given back to superseded.
            // An earlier release's registration flow this one replaces carries its guest as a cookie would.
            var (carried, _) = await accounts.CarriedAsync(guest, CodeFlow.Read(HttpContext), ct);
            var (turn, pending) = carried switch
            {
                BrowserGuest.Live live => await accounts.HoldAsync(live, ct),
                BrowserGuest.Pending => (null, true),
                _ => (null, false),
            };
            IssuedCode? issued;
            await using (turn)
            {
                if (pending)
                {
                    return await DoneAsync(SignedIn.Unpromoted, guest);
                }
                issued = await codes.IssueAsync(channel, address, CodePurpose.SecondFactor, HttpContext.Connection.RemoteIpAddress?.ToString(),
                    methods.CodesPerAddressPerHour, methods.CodesPerClientPerHour, ct, turn);
                new CodeFlow(channel, address, CodePurpose.SecondFactor, issued?.Challenge ?? Guid.NewGuid(), Addresses.Local(ReturnUrl), user.Id, stamp).Keep(HttpContext);
            }
            if (issued is not null)
            {
                await deliveries.SendAsync(channel, issued.Code, ct);
            }
            return RedirectToPage("Code");
        }
        return await DoneAsync(await accounts.SignInAsync(HttpContext, user, guest, "pwd", "password:" + user.Id, Addresses.Local(ReturnUrl), ct, existing: true), guest);
    }

    public async Task<IActionResult> OnPostPasskeyOptionsAsync() =>
        methods.PasskeysDeclared ? Content(await signIn.MakePasskeyRequestOptionsAsync(user: null), "application/json", Encoding.UTF8) : NotFound();

    public async Task<IActionResult> OnPostPasskeyAsync()
    {
        if (!methods.PasskeysDeclared)
        {
            return NotFound();
        }
        var ct = HttpContext.RequestAborted;
        var guest = await accounts.GuestAsync(HttpContext, ct);
        // Before the assertion: its signature count isn't moved by a sign-in that can't go on yet.
        if (guest is BrowserGuest.Pending)
        {
            return await DoneAsync(SignedIn.Unpromoted, guest);
        }
        var asserted = Credential is { Length: > 0 } credential ? await signIn.PerformPasskeyAssertionAsync(credential) : null;
        if (asserted is not { Succeeded: true, User: { } user, Passkey: { } passkey } || await accounts.GuestAccountAsync(user.Id, ct))
        {
            await ShowAsync("That passkey didn't sign you in. Try again, or another way.", guest);
            return Page();
        }
        // Its signature count and state, kept as Identity's own sign-in keeps them.
        if (!(await users.AddOrUpdatePasskeyAsync(user, passkey)).Succeeded)
        {
            await ShowAsync("That passkey didn't sign you in. Try again, or another way.", guest);
            return Page();
        }
        return await DoneAsync(await accounts.SignInAsync(HttpContext, user, guest, "passkey", "passkey:" + Convert.ToBase64String(passkey.CredentialId), Addresses.Local(ReturnUrl), ct,
            existing: true), guest);
    }

    /// <summary>A sign-in the app refused, a guest on the browser kept as it was.</summary>
    public const string Unadmitted = "That sign-in isn't admitted here, so you weren't signed in.";

    /// <summary>A sign-in whose guest's work the app refused to move, the guest on the browser kept as it was.</summary>
    public const string Unmerged = "What you made here couldn't be moved to that account, so you weren't signed in.";

    private async Task<IActionResult> DoneAsync(SignedIn outcome, BrowserGuest guest)
    {
        switch (outcome)
        {
            case SignedIn.Yes:
                return LocalRedirect(Accounts.Next(HttpContext, Addresses.Local(ReturnUrl)));
            case SignedIn.LockedOut:
                return RedirectToPage("Lockout");
            case SignedIn.Unpromoted or SignedIn.Undecided:
                await ShowAsync(Kept, guest);
                return Page();
            case SignedIn.Unadmitted:
                await ShowAsync(Unadmitted, guest);
                return Page();
            case SignedIn.Unmerged:
                await ShowAsync(Unmerged, guest);
                return Page();
            default:
                await ShowAsync("This account can't sign in yet.", guest);
                return Page();
        }
    }

    // The authorization request the person is on their way back to, as the provider's challenge carried it here, and one hint
    // in it: an address of neither form, a second hint or another return is no hint at all.
    private (CodeChannel, string)? Hinted(string returnUrl)
    {
        var query = returnUrl.IndexOf('?', StringComparison.Ordinal);
        if (query < 0 || returnUrl[..query] != $"{Request.PathBase}/{IdentityEndpoints.Authorize}")
        {
            return null;
        }
        return QueryHelpers.ParseQuery(returnUrl[query..]).TryGetValue(OpenIddict.Abstractions.OpenIddictConstants.Parameters.LoginHint, out var hints)
            && hints.Count == 1 ? Addresses.Classify(hints[0]) : null;
    }

    // A sign-in passes the guest it read: reading it again would wait on an unresolved promotion's turn once more.
    private async Task ShowAsync(string? error, BrowserGuest? guest = null)
    {
        Error = error;
        ReturnUrl = Addresses.Local(ReturnUrl);
        (EmailHint, PhoneHint) = Hinted(ReturnUrl) switch
        {
            (CodeChannel.Email, var email) when methods.Email is not null => (email, null),
            (CodeChannel.Sms, var phone) when methods.Sms is not null => ((string?)null, phone),
            _ => (null, null),
        };
        Guest = (guest ?? await accounts.GuestAsync(HttpContext, HttpContext.RequestAborted)) is BrowserGuest.Live;
        Linking = PendingLogin.Read(HttpContext) is { Subject: null } pending ? pending.Display : null;
        External = methods.ExternalDeclared ? await schemes.ListedAsync(HttpContext.RequestAborted) : [];
    }
}
