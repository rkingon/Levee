using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// A new account, by the declared methods: a passkey (its address confirmed by a code first, where a code is declared) or a
/// password (its address confirmed by a code before it's kept, where one is declared). A guest on this browser becomes it.
/// </summary>
internal sealed class RegisterModel(SignInMethods methods, SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users, Accounts accounts,
    SignInCodeStore codes, CodeDeliveries deliveries, Registrations registrations, AddressRoutes routes) : PageModel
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
        var guest = await accounts.GuestAsync(HttpContext, ct);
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
        // Where a code is declared, the address is kept only once its code proves it: until then the account is the password alone.
        var user = guest ?? new IdentityUser();
        if (guest is null)
        {
            user.UserName = channel is null ? Name!.Trim() : user.Id;
        }
        else if (channel is null)
        {
            user.UserName = Name!.Trim();
        }
        // Waiting on its code, it's a registration until the code comes, and removed if it never does.
        var made = guest is not null ? await users.UpdateAsync(user)
            : channel is not null ? await registrations.CreateAsync(user, password, ct)
            : await users.CreateAsync(user, password);
        if (guest is not null && made.Succeeded)
        {
            made = await users.AddPasswordAsync(user, password);
        }
        if (!made.Succeeded)
        {
            Error = string.Join(" ", made.Errors.Select(e => e.Description));
            return Page();
        }
        if (channel is { } send)
        {
            var issued = await codes.IssueAsync(send, address!, CodePurpose.SignIn, HttpContext.Connection.RemoteIpAddress?.ToString(),
                methods.CodesPerAddressPerHour, methods.CodesPerClientPerHour, ct);
            if (issued is not null)
            {
                await deliveries.SendAsync(send, issued.Code, ct);
            }
            new CodeFlow(send, address!, CodePurpose.SignIn, issued?.Challenge ?? Guid.NewGuid(), ReturnUrl, user.Id).Keep(HttpContext);
            return RedirectToPage("Code");
        }
        var outcome = guest is not null
            ? await accounts.PromoteAsync(HttpContext, guest, "pwd", "password:" + guest.Id, ct)
            : await accounts.SignInAsync(HttpContext, user, guest: null, "pwd", "password:" + user.Id, Addresses.Local(ReturnUrl), ct);
        if (guest is not null && outcome == SignedIn.Lost)
        {
            await accounts.UndoAsync(guest.Id, "password:" + guest.Id);
        }
        return Done(outcome);
    }

    public async Task<IActionResult> OnPostPasskeyOptionsAsync()
    {
        if (!methods.PasskeysDeclared || methods.Codes)
        {
            return NotFound();
        }
        var guest = await accounts.GuestAsync(HttpContext, HttpContext.RequestAborted);
        if (Name?.Trim() is not { Length: > 0 } name || await users.FindByNameAsync(name) is not null)
        {
            return BadRequest("That username is taken, or empty.");
        }
        // The passkey's user is the guest itself, where there's one, so the passkey made is the guest's.
        var id = guest?.Id ?? Guid.NewGuid().ToString();
        return Content(await signIn.MakePasskeyCreationOptionsAsync(new PasskeyUserEntity { Id = id, Name = name, DisplayName = name }), "application/json", Encoding.UTF8);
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
        var attested = Credential is { Length: > 0 } credential ? await signIn.PerformPasskeyAttestationAsync(credential) : null;
        if (attested is not { Succeeded: true, Passkey: { } passkey, UserEntity: { } entity } || Name?.Trim() is not { Length: > 0 } name)
        {
            Error = "The passkey wasn't made. Try again.";
            return Page();
        }
        var user = guest?.Id == entity.Id ? guest : new IdentityUser { Id = entity.Id };
        if (user is null)
        {
            Error = "The passkey wasn't made. Try again.";
            return Page();
        }
        user.UserName = name;
        var made = guest is null ? await users.CreateAsync(user) : await users.UpdateAsync(user);
        if (!made.Succeeded || !(await users.AddOrUpdatePasskeyAsync(user, passkey)).Succeeded)
        {
            Error = string.Join(" ", made.Errors.Select(e => e.Description));
            return Page();
        }
        var proof = "passkey:" + Convert.ToBase64String(passkey.CredentialId);
        var outcome = guest is not null
            ? await accounts.PromoteAsync(HttpContext, guest, "passkey", proof, ct)
            : await accounts.SignInAsync(HttpContext, user, guest: null, "passkey", proof, ReturnUrl, ct);
        if (guest is not null && outcome == SignedIn.Lost)
        {
            await accounts.UndoAsync(guest.Id, proof);
        }
        return Done(outcome);
    }

    private IActionResult Done(SignedIn outcome)
    {
        if (outcome == SignedIn.Yes)
        {
            return LocalRedirect(Addresses.Local(ReturnUrl));
        }
        Error = outcome is SignedIn.Unpromoted or SignedIn.Lost
            ? "What you made couldn't be kept just now, so you weren't signed in. Try again in a moment."
            : "This account can't sign in yet.";
        return Page();
    }
}
