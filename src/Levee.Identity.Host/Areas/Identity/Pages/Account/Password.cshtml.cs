using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// The signed-in account's password: changed with the current one, or set new within ten minutes of a sign-in by a code
/// (a forgotten password's way back), through Identity's own validated reset, so a refused one leaves the old in place.
/// </summary>
internal sealed class PasswordModel(SignInMethods methods, SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users, GuestStore guests, TimeProvider time)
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
        IdentityResult result;
        if (!Has)
        {
            result = Fresh ? await users.AddPasswordAsync(user, password) : Refused("Sign in with a code first, then set a password within ten minutes.");
        }
        else if (Fresh)
        {
            result = await users.ResetPasswordAsync(user, await users.GeneratePasswordResetTokenAsync(user), password);
        }
        else
        {
            result = Current is { Length: > 0 } current ? await users.ChangePasswordAsync(user, current, password) : Refused("Enter your current password.");
        }
        if (!result.Succeeded)
        {
            Error = string.Join(" ", result.Errors.Select(e => e.Description));
            return Page();
        }
        // Its stamp moved: this browser's cookie is issued again, keeping when and how it signed in; every other session ends.
        await signIn.RefreshSignInAsync(user);
        Has = Done = true;
        Fresh = false;
        return Page();
    }

    private static IdentityResult Refused(string why) => IdentityResult.Failed(new IdentityError { Code = "levee.password", Description = why });

    private async Task<IdentityUser?> ReadAsync()
    {
        // A person's, never a guest's: a password set on a guest would move its stamp, ending the sessions that carry it.
        if (await users.GetUserAsync(User) is not { } user || await guests.FindAsync(user.Id, HttpContext.RequestAborted) is { Live: true })
        {
            return null;
        }
        Has = await users.HasPasswordAsync(user);
        var cookie = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        Fresh = methods.Codes && Accounts.Proved(cookie) is { Method: "otp", At: var at } && time.GetUtcNow() - at <= FreshFor;
        return user;
    }

    public object State() => new PasswordState(Error, Has, Has && !Fresh, Done, Codes, AppPages.Form(HttpContext, Url.Page("Password")));
}
