using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// The signed-in person's passkeys: added, listed, removed, never the last way they have to sign in. A guest manages none: a
/// passkey of a guest's is made by registering, which verifies it. A sign-in carrying a guest that goes on through here (a
/// passkey registered by its code) adds the passkey to the person it proved, and only that, its guest's move still ahead.
/// </summary>
internal sealed class PasskeysModel(SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users, Accounts accounts, GuestStore guests,
    GuestMoveFlow flow) : PageModel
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

    /// <summary>The guest's move the sign-in going on through here carries, if it does.</summary>
    [BindProperty(SupportsGet = true, Name = GuestMoveFlow.Parameter)]
    public string? Move { get; set; }

    public async Task<IActionResult> OnGetAsync() => await ShowAsync(null);

    public async Task<IActionResult> OnPostOptionsAsync()
    {
        if (await EnrollingAsync() is not { } user)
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
        if (await EnrollingAsync() is not { } user)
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

    /// <summary>
    /// Who a passkey is added to: the person a sign-in carrying a guest proved, for adding alone, where it names its move;
    /// otherwise the person signed in.
    /// </summary>
    private async Task<IdentityUser?> EnrollingAsync() =>
        Add && Move is not null
            ? await flow.CallerAsync(HttpContext, GuestMoveFlow.DestinationOf(Request.PathBase, Addresses.Local(ReturnUrl)) ?? "", HttpContext.RequestAborted, Move)
                is var (_, person) ? person : null
            : await PersonAsync();

    /// <summary>The person signed in, never a guest.</summary>
    private async Task<IdentityUser?> PersonAsync() =>
        await users.GetUserAsync(User) is { } user && await guests.FindAsync(user.Id, HttpContext.RequestAborted) is not { Live: true } ? user : null;

    private async Task<IActionResult> ShowAsync(string? error)
    {
        if (Add && Move is not null)
        {
            // Adding alone: what the person holds is theirs to see once they're signed in.
            if (await EnrollingAsync() is null)
            {
                return Challenge();
            }
            (Error, ReturnUrl) = (error, Addresses.Local(ReturnUrl));
            return Page();
        }
        if (await PersonAsync() is not { } user)
        {
            return Challenge();
        }
        Error = error;
        ReturnUrl = Addresses.Local(ReturnUrl);
        Passkeys = [.. await users.GetPasskeysAsync(user)];
        return Page();
    }
}
