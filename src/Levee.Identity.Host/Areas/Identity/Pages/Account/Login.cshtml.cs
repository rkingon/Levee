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
    SignInCodeStore codes, CodeDeliveries deliveries, ExternalSchemes schemes, AddressRoutes routes) : PageModel, IStatedPage
{
    public SignInMethods Methods => methods;

    public IReadOnlyList<OfferedScheme> External { get; private set; } = [];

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

    public async Task<IActionResult> OnPostPasswordAsync()
    {
        if (!methods.PasswordsDeclared)
        {
            return NotFound();
        }
        var ct = HttpContext.RequestAborted;
        var user = Name is { Length: > 0 } name
            ? (Addresses.Normalize(CodeChannel.Email, name) is { } mailbox ? await accounts.HolderAsync(CodeChannel.Email, mailbox, ct) : null)
                ?? (methods.Sms is not null && Addresses.Normalize(CodeChannel.Sms, name) is { } number ? await accounts.HolderAsync(CodeChannel.Sms, number, ct) : null)
                ?? await users.FindByNameAsync(name.Trim())
            : null;
        // A guest is no one's account to sign into: its user name (its id) can name it, and a password is checked against nothing,
        // so no failure is counted on the guest.
        if (user is null || Password is not { Length: > 0 } password || await accounts.GuestAccountAsync(user.Id, ct))
        {
            await ShowAsync("That username or password isn't right.");
            return Page();
        }
        // Checked as Identity's sign-in checks a password, but a wrong one is counted in one statement whether or not the browser
        // waits (two at once both count), and a right one clears nothing: the count ends only with the sign-in it was tries at.
        if (!await signIn.CanSignInAsync(user))
        {
            await ShowAsync("That username or password isn't right.");
            return Page();
        }
        if (users.SupportsUserLockout && await users.IsLockedOutAsync(user))
        {
            return RedirectToPage("Lockout");
        }
        var checkedAs = user.SecurityStamp;
        if (!await users.CheckPasswordAsync(user, password))
        {
            if (await accounts.CountAsync(accounts.GuessAtProved(user, checkedAs)))
            {
                return RedirectToPage("Lockout");
            }
            await ShowAsync("That username or password isn't right.");
            return Page();
        }
        if (methods.SecondFactor && methods.SecondFactorProvider is { } provider)
        {
            // Once the account enrolled the provider, its code is the second factor, and only it: an address's code would be a
            // way round it.
            if (await accounts.EnrolledAsync(user))
            {
                var asked = await codes.ChallengeAsync(user.Id, ct);
                new CodeFlow(CodeChannel.Authenticator, user.Id, CodePurpose.SecondFactor, asked, Addresses.Local(HttpContext, ReturnUrl), user.Id,
                    await users.GetSecurityStampAsync(user)) { Provider = provider }.Keep(HttpContext);
                return RedirectToPage("Code", new { flow = asked });
            }
            if (!methods.Codes)
            {
                await ShowAsync(Unenrolled);
                return Page();
            }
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
                    : "This account has no confirmed address to send its second code to. Sign in with a code instead.");
                return Page();
            }
            var stamp = await users.GetSecurityStampAsync(user);
            var issue = await codes.IssueAsync(channel, address, CodePurpose.SecondFactor, IdentityEndpoints.Visitor(HttpContext),
                methods.CodesPerAddressPerHour, methods.CodesPerClientPerHour, ct);
            if (issue.VisitorRefused)
            {
                await ShowAsync(CodeModel.VisitorOut);
                return Page();
            }
            var issued = issue.Code;
            var challenge = issued?.Challenge ?? SignInCodeStore.Unissued();
            new CodeFlow(channel, address, CodePurpose.SecondFactor, challenge, Addresses.Local(HttpContext, ReturnUrl), user.Id, stamp).Keep(HttpContext);
            if (issued is not null)
            {
                await deliveries.SendAsync(channel, issued.Code, ct);
            }
            return RedirectToPage("Code", new { flow = challenge });
        }
        return await DoneAsync(await accounts.SignInAsync(HttpContext, user, "pwd", ct, existing: true, endsTries: true));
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
        var asserted = Credential is { Length: > 0 } credential ? await signIn.PerformPasskeyAssertionAsync(credential) : null;
        if (asserted is not { Succeeded: true, User: { } user, Passkey: { } passkey } || await accounts.GuestAccountAsync(user.Id, ct))
        {
            await ShowAsync("That passkey didn't sign you in. Try again, or another way.");
            return Page();
        }
        // Its signature count and state, kept as Identity's own sign-in keeps them.
        if (!(await users.AddOrUpdatePasskeyAsync(user, passkey)).Succeeded)
        {
            await ShowAsync("That passkey didn't sign you in. Try again, or another way.");
            return Page();
        }
        return await DoneAsync(await accounts.SignInAsync(HttpContext, user, "passkey", ct, existing: true));
    }

    /// <summary>A sign-in the app refused.</summary>
    public const string Unadmitted = "That sign-in isn't admitted here, so you weren't signed in.";

    /// <summary>A password whose second factor is an authenticator the account hasn't set up, and no code to send instead.</summary>
    public const string Unenrolled = "This account has no authenticator app set up, so its password can't sign it in yet. Sign in another way, then set one up.";

    private async Task<IActionResult> DoneAsync(SignedIn outcome)
    {
        switch (outcome)
        {
            case SignedIn.Yes:
                return LocalRedirect(Accounts.Next(HttpContext, Addresses.Local(HttpContext, ReturnUrl)));
            case SignedIn.LockedOut:
                return RedirectToPage("Lockout");
            case SignedIn.Unadmitted:
                await ShowAsync(Unadmitted);
                return Page();
            case SignedIn.Changed:
                await ShowAsync("That username or password isn't right.");
                return Page();
            default:
                await ShowAsync("This account can't sign in yet.");
                return Page();
        }
    }

    // The authorization request the person is on their way back to, as the provider's challenge carried it here, and one hint
    // in it: an address of neither form, a second hint or another return is no hint at all.
    private (CodeChannel, string)? Hinted(string returnUrl)
    {
        var query = returnUrl.IndexOf('?', StringComparison.Ordinal);
        if (query < 0 || !SignInPages.Is(returnUrl[..query], Request.PathBase.Add(IdentityEndpoints.Paths(HttpContext).Authorize)))
        {
            return null;
        }
        return QueryHelpers.ParseQuery(returnUrl[query..]).TryGetValue(OpenIddict.Abstractions.OpenIddictConstants.Parameters.LoginHint, out var hints)
            && hints.Count == 1 ? Addresses.Classify(hints[0]) : null;
    }

    private async Task ShowAsync(string? error)
    {
        Error = error;
        ReturnUrl = Addresses.Local(HttpContext, ReturnUrl);
        (EmailHint, PhoneHint) = Hinted(ReturnUrl) switch
        {
            (CodeChannel.Email, var email) when methods.Email is not null => (email, null),
            (CodeChannel.Sms, var phone) when methods.Sms is not null => ((string?)null, phone),
            _ => (null, null),
        };
        Linking = PendingLogin.Read(HttpContext) is { Subject: null } pending ? pending.Display : null;
        External = methods.ExternalDeclared ? await schemes.ListedAsync(HttpContext.RequestAborted) : [];
    }

    public object State() => new LoginState(Error, Linking,
        methods.PasskeysDeclared ? AppPages.Passkey(HttpContext, Url.Page("Login", "Passkey"), "get", Url.Page("Login", "PasskeyOptions"), ("ReturnUrl", ReturnUrl)) : null,
        methods.Email is not null ? AppPages.Form(HttpContext, Url.Page("Code", "Send"), ("Via", "email"), ("ReturnUrl", ReturnUrl)) : null, EmailHint,
        methods.Sms is not null ? AppPages.Form(HttpContext, Url.Page("Code", "Send"), ("Via", "sms"), ("ReturnUrl", ReturnUrl)) : null, PhoneHint,
        methods.PasswordsDeclared ? AppPages.Form(HttpContext, Url.Page("Login", "Password"), ("ReturnUrl", ReturnUrl)) : null,
        [.. External.Select(s => new ProviderForm(s.DisplayName, AppPages.Form(HttpContext, Url.Page("ExternalLogin"), ("Provider", s.Name), ("ReturnUrl", ReturnUrl))))],
        methods.PasswordsRegister || methods.PasskeysDeclared ? Url.Page("Register", new { returnUrl = ReturnUrl }) : null);
}
