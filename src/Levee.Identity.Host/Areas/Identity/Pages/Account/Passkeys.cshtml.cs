using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// The signed-in person's passkeys: added, listed, removed, never the last way they have to sign in. A guest manages none: a
/// passkey of a guest's is made by registering, which verifies it.
/// </summary>
internal sealed class PasskeysModel(SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users, Accounts accounts, GuestStore guests) : PageModel, IStatedPage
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
        if (await PersonAsync() is not { } user)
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
        if (await PersonAsync() is not { } user)
        {
            return Challenge();
        }
        var attested = Credential is { Length: > 0 } credential ? await signIn.PerformPasskeyAttestationAsync(credential) : null;
        if (attested is not { Succeeded: true, Passkey: { } passkey, UserEntity.Id: var id } || id != user.Id
            || !(await users.AddOrUpdatePasskeyAsync(user, passkey)).Succeeded)
        {
            return await ShowAsync("The passkey wasn't added. Try again.");
        }
        return Add && Addresses.Local(HttpContext, ReturnUrl) is var back && back != Addresses.Local(HttpContext, null) ? LocalRedirect(back) : RedirectToPage();
    }

    public async Task<IActionResult> OnPostRemoveAsync()
    {
        if (await PersonAsync() is not { } user)
        {
            return Challenge();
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
        if (!await accounts.RemoveAsync(user, new Accounts.Way.Passkey(credentialId), HttpContext.RequestAborted))
        {
            return await ShowAsync("This is the only way you have to sign in, so it stays.");
        }
        return RedirectToPage();
    }

    /// <summary>The person signed in, never a guest.</summary>
    private async Task<IdentityUser?> PersonAsync() =>
        await users.GetUserAsync(User) is { } user && await guests.FindAsync(user.Id, HttpContext.RequestAborted) is not { Live: true } ? user : null;

    private async Task<IActionResult> ShowAsync(string? error)
    {
        if (await PersonAsync() is not { } user)
        {
            return Challenge();
        }
        Error = error;
        ReturnUrl = Addresses.Local(HttpContext, ReturnUrl);
        Passkeys = [.. await users.GetPasskeysAsync(user)];
        return Page();
    }

    public object State() => new PasskeysState(Error, Add,
        AppPages.Passkey(HttpContext, Url.Page("Passkeys", "Add"), "create", Url.Page("Passkeys", "Options"), ("ReturnUrl", ReturnUrl)),
        [.. Passkeys.Select(p => new PasskeyForm(p.Name, p.CreatedAt, AppPages.Form(HttpContext, Url.Page("Passkeys", "Remove"), ("Id", Convert.ToBase64String(p.CredentialId)))))],
        Add && ReturnUrl != "/" ? ReturnUrl : null);
}
