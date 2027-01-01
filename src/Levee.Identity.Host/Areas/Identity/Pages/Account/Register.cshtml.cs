using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// A new account, by the declared methods: a passkey (its address confirmed by a code first, where a code is declared) or a
/// password (its address confirmed by a code before it's kept, where one is declared).
/// </summary>
internal sealed class RegisterModel(SignInMethods methods, SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users, Accounts accounts,
    SignInCodeStore codes, CodeDeliveries deliveries, Registrations registrations, AddressRoutes routes, GuestStore guests, LeveeUsersDb db) : PageModel, IStatedPage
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

    public void OnGet() => ReturnUrl = Addresses.Local(HttpContext, ReturnUrl);

    public async Task<IActionResult> OnPostPasswordAsync()
    {
        if (!methods.PasswordsRegister)
        {
            return NotFound();
        }
        ReturnUrl = Addresses.Local(HttpContext, ReturnUrl);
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
                return AddressRoutes.Challenge(signIn, Url, scheme, ReturnUrl, channel == CodeChannel.Email ? address : null);
            case AddressRoute.Unavailable:
                Error = "Signing up with this address isn't possible just now. Try again in a few minutes.";
                return Page();
        }
        // Where a code is declared, the address is kept only once its code proves it: until then the account is the password alone.
        // Never made on a guest the browser holds: that's its web's to merge.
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
            var issue = await codes.IssueAsync(send, address!, CodePurpose.SignIn, IdentityEndpoints.Visitor(HttpContext),
                methods.CodesPerAddressPerHour, methods.CodesPerClientPerHour, ct, methods.Vendors(send));
            if (issue.VisitorRefused)
            {
                // No code will come to confirm it, so the registration has nothing to wait on.
                await registrations.DiscardAsync(user.Id, CancellationToken.None);
                Error = CodeModel.VisitorOut;
                return Page();
            }
            var issued = issue.Code;
            var challenge = issued?.Challenge ?? SignInCodeStore.Unissued();
            new CodeFlow(send, address!, CodePurpose.SignIn, challenge, ReturnUrl, user.Id).Keep(HttpContext);
            if (issued is not null)
            {
                await deliveries.SendAsync(send, issued, ct);
            }
            return RedirectToPage("Code", new { flow = challenge });
        }
        return Done(await accounts.SignInAsync(HttpContext, user, "pwd", ct));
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
        return Content(await signIn.MakePasskeyCreationOptionsAsync(new PasskeyUserEntity { Id = Guid.NewGuid().ToString(), Name = name, DisplayName = name }),
            "application/json", Encoding.UTF8);
    }

    public async Task<IActionResult> OnPostPasskeyAsync()
    {
        if (!methods.PasskeysDeclared || methods.Codes)
        {
            return NotFound();
        }
        ReturnUrl = Addresses.Local(HttpContext, ReturnUrl);
        var ct = HttpContext.RequestAborted;
        var attested = Credential is { Length: > 0 } credential ? await signIn.PerformPasskeyAttestationAsync(credential) : null;
        if (attested is not { Succeeded: true, Passkey: { } passkey, UserEntity: { } entity } || Name?.Trim() is not { Length: > 0 } name)
        {
            Error = "The passkey wasn't made. Try again.";
            return Page();
        }
        // Options 0.14 issued named the browser's guest: never an account that is, or was, anyone.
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
        return Done(await accounts.SignInAsync(HttpContext, user, "passkey", ct));
    }

    private IActionResult Done(SignedIn outcome)
    {
        switch (outcome)
        {
            case SignedIn.Yes:
                return LocalRedirect(Accounts.Next(HttpContext, Addresses.Local(HttpContext, ReturnUrl)));
            case SignedIn.LockedOut:
                return RedirectToPage("Lockout");
            case SignedIn.Unadmitted:
                Error = LoginModel.Unadmitted;
                return Page();
            default:
                Error = "This account can't sign in yet.";
                return Page();
        }
    }

    public object State() => new RegisterState(Error,
        methods.PasskeysDeclared && methods.Codes && methods.Email is not null ? PasskeyByCode("email") : null,
        methods.PasskeysDeclared && methods.Codes && methods.Email is null ? PasskeyByCode("sms") : null,
        methods.PasskeysDeclared && !methods.Codes
            ? AppPages.Passkey(HttpContext, Url.Page("Register", "Passkey"), "create", Url.Page("Register", "PasskeyOptions"), ("ReturnUrl", ReturnUrl))
            : null,
        methods.PasswordsRegister ? AppPages.Form(HttpContext, Url.Page("Register", "Password"), ("ReturnUrl", ReturnUrl)) : null,
        methods.Email is not null ? AccountName.Email : methods.Sms is not null ? AccountName.Phone : AccountName.Username,
        Url.Page("Login", new { returnUrl = ReturnUrl })!);

    // A passkey's account starts from an address its code confirms; the passkey is made once it's signed in.
    private Levee.Web.PostTarget PasskeyByCode(string via) =>
        AppPages.Form(HttpContext, Url.Page("Code", "Send"), ("Via", via), ("ReturnUrl", Url.Page("Passkeys", new { add = true, returnUrl = ReturnUrl })),
            (ExpiredForms.FormPage, Url.Page("Register", new { returnUrl = ReturnUrl })));
}
