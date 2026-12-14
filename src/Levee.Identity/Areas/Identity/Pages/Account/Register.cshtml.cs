using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// A new account, by the declared methods: a passkey (its address confirmed by a code first, where a code is declared) or a
/// password (its address confirmed by a code before it's kept, where one is declared). A guest on this browser is merged into it.
/// </summary>
internal sealed class RegisterModel(SignInMethods methods, SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users, Accounts accounts,
    SignInCodeStore codes, CodeDeliveries deliveries, Registrations registrations, AddressRoutes routes, GuestStore guests, LeveeUsersDb db) : PageModel
{
    public SignInMethods Methods => methods;

    public string? Error { get; private set; }

    public string NameLabel => methods.Email is not null ? "Email" : methods.Sms is not null ? "Phone number, with its country code" : "Username";

    // Never type="email": the browser's own check refuses a mailbox not in ASCII, which the server takes.
    public string NameType => methods.Email is null && methods.Sms is not null ? "tel" : "text";

    public string? NameInputMode => methods.Email is not null ? "email" : null;

    public string NameAutocomplete => methods.Email is not null ? "email" : methods.Sms is not null ? "tel" : "username";

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    [BindProperty]
    public string? Name { get; set; }

    [BindProperty]
    public string? Password { get; set; }

    [BindProperty]
    public string? Credential { get; set; }

    public void OnGet() => ReturnUrl = Addresses.Local(ReturnUrl);

    public async Task<IActionResult> OnPostPasswordAsync()
    {
        if (!methods.PasswordsDeclared)
        {
            return NotFound();
        }
        ReturnUrl = Addresses.Local(ReturnUrl);
        var ct = HttpContext.RequestAborted;
        CodeChannel? channel = methods.Email is not null ? CodeChannel.Email : methods.Sms is not null ? CodeChannel.Sms : null;
        var address = channel is { } via ? Addresses.Normalize(via, Name) : null;
        if (channel is not null && address is null || channel is null && string.IsNullOrWhiteSpace(Name) || Password is not { Length: > 0 } password)
        {
            Error = $"Enter a {NameLabel.ToLowerInvariant()} and a password.";
            return Page();
        }
        // Asked before anything is made: an address its provider holds is that provider's to sign up, and one whose route can't
        // be read gets no code to confirm it.
        switch (channel is { } routed ? await routes.AskAsync(routed, address, ct) : AddressRoute.Open)
        {
            case AddressRoute.To(var scheme):
                return AddressRoutes.Challenge(signIn, Url, scheme, ReturnUrl);
            case AddressRoute.Unavailable:
                Error = "Signing up with this address isn't possible just now. Try again in a few minutes.";
                return Page();
        }
        // Read before anything is made or sent: an account made for a sign-in that can't go on yet would hold its name against the retry.
        var guest = await accounts.GuestAsync(HttpContext, ct);
        if (guest is BrowserGuest.Pending)
        {
            return Done(SignedIn.Unpromoted);
        }
        // Where a code is declared, the address is kept only once its code proves it: until then the account is the password alone.
        // Never made on the guest: a sign-up refused leaves the guest as it was, and one admitted merges it.
        var user = new IdentityUser();
        user.UserName = channel is null ? Name!.Trim() : user.Id;
        // Waiting on its code, it's a registration until the code comes, and removed if it never does.
        var made = channel is not null ? await registrations.CreateAsync(user, password, ct) : await users.CreateAsync(user, password);
        if (!made.Succeeded)
        {
            Error = string.Join(" ", made.Errors.Select(e => e.Description));
            return Page();
        }
        if (channel is { } send)
        {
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
                    await registrations.DiscardAsync(user.Id, ct);
                    return Done(SignedIn.Unpromoted);
                }
                issued = await codes.IssueAsync(send, address!, CodePurpose.SignIn, HttpContext.Connection.RemoteIpAddress?.ToString(),
                    methods.CodesPerAddressPerHour, methods.CodesPerClientPerHour, ct, turn);
                new CodeFlow(send, address!, CodePurpose.SignIn, issued?.Challenge ?? Guid.NewGuid(), ReturnUrl, user.Id).Keep(HttpContext);
            }
            if (issued is not null)
            {
                await deliveries.SendAsync(send, issued.Code, ct);
            }
            return RedirectToPage("Code");
        }
        return Done(await accounts.SignInAsync(HttpContext, user, guest, "pwd", "password:" + user.Id, ReturnUrl, ct));
    }

    public async Task<IActionResult> OnPostPasskeyOptionsAsync()
    {
        if (!methods.PasskeysDeclared || methods.Codes)
        {
            return NotFound();
        }
        if (Name?.Trim() is not { Length: > 0 } name || await users.FindByNameAsync(name) is not null)
        {
            return BadRequest("That username is taken, or empty.");
        }
        // Before the authenticator makes a credential the sign-up would then refuse to keep.
        if (await accounts.GuestAsync(HttpContext, HttpContext.RequestAborted) is BrowserGuest.Pending)
        {
            return BadRequest("What you made couldn't be kept just now. Try again in a moment.");
        }
        return Content(await signIn.MakePasskeyCreationOptionsAsync(new PasskeyUserEntity { Id = Guid.NewGuid().ToString(), Name = name, DisplayName = name }),
            "application/json", Encoding.UTF8);
    }

    public async Task<IActionResult> OnPostPasskeyAsync()
    {
        if (!methods.PasskeysDeclared || methods.Codes)
        {
            return NotFound();
        }
        ReturnUrl = Addresses.Local(ReturnUrl);
        var ct = HttpContext.RequestAborted;
        var guest = await accounts.GuestAsync(HttpContext, ct);
        if (guest is BrowserGuest.Pending)
        {
            return Done(SignedIn.Unpromoted);
        }
        var attested = Credential is { Length: > 0 } credential ? await signIn.PerformPasskeyAttestationAsync(credential) : null;
        if (attested is not { Succeeded: true, Passkey: { } passkey, UserEntity: { } entity } || Name?.Trim() is not { Length: > 0 } name)
        {
            Error = "The passkey wasn't made. Try again.";
            return Page();
        }
        // Options an earlier release issued name the guest as the passkey's user: never an account that is, or was, anyone.
        if (await users.FindByIdAsync(entity.Id) is not null || await guests.FindAsync(entity.Id, ct) is not null)
        {
            Error = "The passkey wasn't made. Try again.";
            return Page();
        }
        var user = new IdentityUser { Id = entity.Id, UserName = name };
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var made = await users.CreateAsync(user);
            if (made.Succeeded)
            {
                made = await users.AddOrUpdatePasskeyAsync(user, passkey);
            }
            if (!made.Succeeded)
            {
                Error = string.Join(" ", made.Errors.Select(e => e.Description));
                return Page();
            }
            await transaction.CommitAsync(ct);
        }
        return Done(await accounts.SignInAsync(HttpContext, user, guest, "passkey", "passkey:" + Convert.ToBase64String(passkey.CredentialId),
            ReturnUrl, ct));
    }

    private IActionResult Done(SignedIn outcome)
    {
        switch (outcome)
        {
            case SignedIn.Yes:
                return LocalRedirect(Addresses.Local(ReturnUrl));
            case SignedIn.LockedOut:
                return RedirectToPage("Lockout");
            case SignedIn.Unpromoted or SignedIn.Undecided:
                Error = "What you made couldn't be kept just now, so you weren't signed in. Try again in a moment.";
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
