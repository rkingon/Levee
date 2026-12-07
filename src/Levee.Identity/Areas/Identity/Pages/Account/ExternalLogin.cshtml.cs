using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// An external login: off to the provider, and back to the account that login belongs to. One no account holds is the
/// person's to place: a new account of its own, or added to one they have once they sign into it and confirm it there. An
/// address the provider names is never matched to an account: only a code confirms one.
/// </summary>
internal sealed class ExternalLoginModel(SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users, Accounts accounts, LoginEvidence evidence) : PageModel
{
    public string? Error { get; private set; }

    /// <summary>The login no account holds, while the person chooses where it goes; or the one waiting on their confirmation.</summary>
    public PendingLogin? Pending { get; private set; }

    public bool Confirming { get; private set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    [BindProperty]
    public string? Provider { get; set; }

    [BindProperty]
    public Guid Nonce { get; set; }

    public IActionResult OnGet() => RedirectToPage("Login", new { returnUrl = Addresses.Local(ReturnUrl) });

    public async Task<IActionResult> OnPostAsync()
    {
        ReturnUrl = Addresses.Local(ReturnUrl);
        if (Provider is null || !(await signIn.GetExternalAuthenticationSchemesAsync()).Any(s => s.Name == Provider))
        {
            return RedirectToPage("Login", new { returnUrl = ReturnUrl });
        }
        var back = Url.Page("ExternalLogin", "Callback", new { returnUrl = ReturnUrl });
        return new ChallengeResult(Provider, signIn.ConfigureExternalAuthenticationProperties(Provider, back));
    }

    public async Task<IActionResult> OnGetCallbackAsync()
    {
        ReturnUrl = Addresses.Local(ReturnUrl);
        var ct = HttpContext.RequestAborted;
        var guest = await accounts.GuestAsync(HttpContext, ct);
        if (await signIn.GetExternalLoginInfoAsync() is not { } info)
        {
            Error = "The sign-in with that provider didn't finish. Try again.";
            return Page();
        }
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        if (await users.FindByLoginAsync(info.LoginProvider, info.ProviderKey) is { } user)
        {
            await evidence.AnsweredAsync(user.Id, info, ct);
            return Done(await accounts.SignInAsync(HttpContext, user, guest, "external", Accounts.Login(info.LoginProvider, info.ProviderKey), ct, existing: true));
        }
        // No account holds it: where it goes is the person's to say, so nothing is made yet.
        Pending = new PendingLogin(info.LoginProvider, info.ProviderKey, info.ProviderDisplayName ?? info.LoginProvider, info.Principal.FindFirstValue(ClaimTypes.Name),
            Guid.NewGuid(), ReturnUrl, Answer: evidence.Answer(info));
        Pending.Keep(HttpContext);
        return Page();
    }

    /// <summary>A new account of the login's own, or the guest on this browser becoming one with it.</summary>
    public async Task<IActionResult> OnPostNewAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (PendingLogin.Read(HttpContext) is not { Subject: null } pending || pending.Nonce != Nonce)
        {
            return RedirectToPage("Login", new { returnUrl = Addresses.Local(ReturnUrl) });
        }
        ReturnUrl = pending.ReturnUrl;
        PendingLogin.End(HttpContext);
        var login = new UserLoginInfo(pending.Provider, pending.Key, pending.Display);
        var proof = Accounts.Login(pending.Provider, pending.Key);
        if (await accounts.GuestAsync(HttpContext, ct) is { } guest)
        {
            if (!await accounts.AttachAsync(guest, login, pending.Answer, ct))
            {
                return Done(SignedIn.NotAllowed);
            }
            var promoted = await accounts.PromoteAsync(HttpContext, guest, "external", proof, ct);
            if (promoted == SignedIn.Lost)
            {
                await accounts.UndoAsync(guest.Id, proof);
            }
            return Done(promoted);
        }
        if (await accounts.CreateAsync(channel: null, address: null, ct) is not { } made)
        {
            return Done(SignedIn.NotAllowed);
        }
        if (!await accounts.AttachAsync(made, login, pending.Answer, ct))
        {
            // Another account took the login first: the account made for it would have no way in.
            await users.DeleteAsync(made);
            Error = "That login was just added to another account. Sign in with it.";
            return Page();
        }
        return Done(await accounts.SignInAsync(HttpContext, made, guest: null, "external", proof, ct));
    }

    /// <summary>Added to an account the person has: they sign into it first, and confirm it there.</summary>
    public IActionResult OnPostLink() =>
        PendingLogin.Read(HttpContext) is { Subject: null } pending && pending.Nonce == Nonce
            ? RedirectToPage("Login", new { returnUrl = pending.ReturnUrl })
            : RedirectToPage("Login", new { returnUrl = Addresses.Local(ReturnUrl) });

    public async Task<IActionResult> OnGetConfirmAsync()
    {
        ReturnUrl = Addresses.Local(ReturnUrl);
        if (await BoundAsync() is not ({ } pending, _))
        {
            PendingLogin.End(HttpContext);
            return LocalRedirect(ReturnUrl);
        }
        (Pending, Confirming) = (pending, true);
        return Page();
    }

    public async Task<IActionResult> OnPostConfirmAsync()
    {
        ReturnUrl = Addresses.Local(ReturnUrl);
        var bound = await BoundAsync();
        PendingLogin.End(HttpContext);
        if (bound is not ({ } pending, { } user) || pending.Nonce != Nonce)
        {
            return LocalRedirect(ReturnUrl);
        }
        ReturnUrl = pending.ReturnUrl;
        if (!await accounts.AttachAsync(user, new UserLoginInfo(pending.Provider, pending.Key, pending.Display), pending.Answer, HttpContext.RequestAborted))
        {
            Error = $"That {pending.Display} login was just added to another account, so it wasn't added to this one.";
            return Page();
        }
        return LocalRedirect(ReturnUrl);
    }

    public IActionResult OnPostDecline()
    {
        var back = PendingLogin.Read(HttpContext)?.ReturnUrl ?? Addresses.Local(ReturnUrl);
        PendingLogin.End(HttpContext);
        return LocalRedirect(back);
    }

    /// <summary>The login waiting on this browser's confirmation: bound to the account and the very sign-in that's still its cookie, proved just now.</summary>
    private async Task<(PendingLogin, IdentityUser)?> BoundAsync()
    {
        var cookie = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        return PendingLogin.Read(HttpContext) is { Subject: { } subject, SignIn: { } signedIn } pending
            && cookie.Principal is { } principal && await signIn.ValidateSecurityStampAsync(principal) is { } user && user.Id == subject
            && cookie.Properties?.Items.TryGetValue(Accounts.SignInId, out var id) == true && id == signedIn && accounts.Fresh(cookie)
            ? (pending, user)
            : null;
    }

    private IActionResult Done(SignedIn outcome)
    {
        ReturnUrl = Addresses.Local(ReturnUrl);
        switch (outcome)
        {
            case SignedIn.Yes:
                return LocalRedirect(Accounts.Next(HttpContext, ReturnUrl));
            case SignedIn.LockedOut:
                return RedirectToPage("Lockout");
            default:
                Error = outcome is SignedIn.Unpromoted or SignedIn.Lost
                    ? "What you made couldn't be kept just now, so you weren't signed in. Try again in a moment."
                    : "That account can't sign in yet.";
                return Page();
        }
    }
}
