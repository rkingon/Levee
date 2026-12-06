using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>The signed-in account's passkeys: added, listed, removed, never the last way it has to sign in.</summary>
internal sealed class PasskeysModel(SignInMethods methods, SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users) : PageModel
{
    public IReadOnlyList<UserPasskeyInfo> Passkeys { get; private set; } = [];

    public string? Error { get; private set; }

    [BindProperty(SupportsGet = true)]
    public bool Add { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    [BindProperty]
    public string? Credential { get; set; }

    [BindProperty]
    public string? Id { get; set; }

    public async Task<IActionResult> OnGetAsync() => await ShowAsync(null);

    public async Task<IActionResult> OnPostOptionsAsync()
    {
        if (await users.GetUserAsync(User) is not { } user)
        {
            return Challenge();
        }
        var name = await users.GetUserNameAsync(user) ?? user.Id;
        var shown = user.Email ?? user.PhoneNumber ?? name;
        return Content(await signIn.MakePasskeyCreationOptionsAsync(new PasskeyUserEntity { Id = user.Id, Name = shown, DisplayName = shown }),
            "application/json", Encoding.UTF8);
    }

    public async Task<IActionResult> OnPostAddAsync()
    {
        if (await users.GetUserAsync(User) is not { } user)
        {
            return Challenge();
        }
        var attested = Credential is { Length: > 0 } credential ? await signIn.PerformPasskeyAttestationAsync(credential) : null;
        if (attested is not { Succeeded: true, Passkey: { } passkey, UserEntity.Id: var id } || id != user.Id
            || !(await users.AddOrUpdatePasskeyAsync(user, passkey)).Succeeded)
        {
            return await ShowAsync("The passkey wasn't added. Try again.");
        }
        return Add && Addresses.Local(ReturnUrl) is var back and not "/" ? LocalRedirect(back) : RedirectToPage();
    }

    public async Task<IActionResult> OnPostRemoveAsync()
    {
        if (await users.GetUserAsync(User) is not { } user)
        {
            return Challenge();
        }
        var passkeys = await users.GetPasskeysAsync(user);
        var other = passkeys.Count > 1 || await users.HasPasswordAsync(user) && methods.PasswordsDeclared
            || methods.Email is not null && user.EmailConfirmed || methods.Sms is not null && user.PhoneNumberConfirmed
            || methods.ExternalDeclared && (await users.GetLoginsAsync(user)).Count > 0;
        if (!other)
        {
            return await ShowAsync("This is the only way you have to sign in, so it stays.");
        }
        byte[] credentialId;
        try
        {
            credentialId = Convert.FromBase64String(Id ?? "");
        }
        catch (FormatException)
        {
            return await ShowAsync(null);
        }
        await users.RemovePasskeyAsync(user, credentialId);
        return RedirectToPage();
    }

    private async Task<IActionResult> ShowAsync(string? error)
    {
        if (await users.GetUserAsync(User) is not { } user)
        {
            return Challenge();
        }
        Error = error;
        ReturnUrl = Addresses.Local(ReturnUrl);
        Passkeys = [.. await users.GetPasskeysAsync(user)];
        return Page();
    }
}
