using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// The signed-in account's password: changed with the current one, or set new within ten minutes of a sign-in by a code
/// (a forgotten password's way back), through Identity's own validated reset, so a refused one leaves the old in place.
/// </summary>
internal sealed class PasswordModel(SignInMethods methods, Accounts accounts, UserManager<IdentityUser> users, GuestStore guests, TimeProvider time)
    : PageModel, IStatedPage
{
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(10);

    public bool Has { get; private set; }

    public bool Fresh { get; private set; }

    public bool Codes => methods.Codes;

    public bool Done { get; private set; }

    public string? Error { get; private set; }

    [BindProperty]
    public string? Current { get; set; }

    [BindProperty]
    public string? Password { get; set; }

    public async Task<IActionResult> OnGetAsync() => await ReadAsync() is null ? Challenge() : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        if (await ReadAsync() is not { } user)
        {
            return Challenge();
        }
        if (Password is not { Length: > 0 } password)
        {
            Error = "Enter a new password.";
            return Page();
        }
        if (!Has && !Fresh)
        {
            Error = "Sign in with a code first, then set a password within ten minutes.";
            return Page();
        }
        if (Has && !Fresh && Current is not { Length: > 0 })
        {
            Error = "Enter your current password.";
            return Page();
        }
        // Its stamp moves: every other sign-in of the account ends, and this browser's is written again.
        var result = await accounts.ChangeAsync(HttpContext, user, async held => !Has ? await users.AddPasswordAsync(held, password)
            : Fresh ? await users.ResetPasswordAsync(held, await users.GeneratePasswordResetTokenAsync(held), password)
            : await users.ChangePasswordAsync(held, Current!, password), HttpContext.RequestAborted);
        if (result is null)
        {
            return ExpiredForms.Again(this);
        }
        if (!result.Succeeded)
        {
            Error = string.Join(" ", result.Errors.Select(e => e.Description));
            return Page();
        }
        Has = Done = true;
        Fresh = false;
        return Page();
    }

    private async Task<IdentityUser?> ReadAsync()
    {
        // A person's, never a guest's: a password set on a guest would move its stamp, ending the sessions that carry it.
        if (await PresentedCookie.AccountAsync(HttpContext, users) is not { } user || await guests.FindAsync(user.Id, HttpContext.RequestAborted) is { Live: true })
        {
            return null;
        }
        Has = await users.HasPasswordAsync(user);
        // Proved as the same cookie that named the account presented it.
        var cookie = await PresentedCookie.ReadAsync(HttpContext);
        Fresh = methods.Codes && Accounts.Proved(cookie?.Properties) is { Method: "otp", At: var at } && time.GetUtcNow() - at <= FreshFor;
        return user;
    }

    public object State() => new PasswordState(Error, Has, Has && !Fresh, Done, Codes, AppPages.Form(HttpContext, Url.Page("Password")));
}
