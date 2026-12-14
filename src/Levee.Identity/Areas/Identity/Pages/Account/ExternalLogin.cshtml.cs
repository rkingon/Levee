using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// An external login: off to the provider, and back to the account that login belongs to. One no account holds is the
/// person's to place: a new account of its own, or added to one they have once they sign into it and confirm it there;
/// a scheme the app provisions may skip the question, making the new account. An address the provider names is never
/// matched to an account: only a code confirms one.
/// </summary>
internal sealed partial class ExternalLoginModel(SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users, Accounts accounts, SignInDecisions decisions,
    LoginEvidence answers, ExternalSchemes schemes, Provisionings provisionings, ILogger<ExternalLoginModel> log) : PageModel
{
    public string? Error { get; private set; }

    /// <summary>The login no account holds, while the person chooses where it goes; or the one waiting on their confirmation.</summary>
    public PendingLogin? Pending { get; private set; }

    public bool Confirming { get; private set; }

    /// <summary>Where a person signed in goes on to, once a login added to their account is shown not to sign them in yet.</summary>
    public string? Continue { get; private set; }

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
        if (await schemes.FindAsync(Provider, HttpContext.RequestAborted) is not { } scheme)
        {
            return RedirectToPage("Login", new { returnUrl = ReturnUrl });
        }
        var back = Url.Page("ExternalLogin", "Callback", new { returnUrl = ReturnUrl });
        return new ChallengeResult(scheme.Name, await ExternalSchemes.CarryingAsync(signIn, scheme.Name, back));
    }

    private const string GuestChanged = "This browser holds another guest since you started signing in, so you weren't signed in. Sign in again.";

    private const string Withdrawn = "That provider isn't offered here now, so you weren't signed in with it. Try another way in.";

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
        // Answered with no one at hand to say so, the callback carries only the guest its challenge began on: another put on this
        // browser since (another tab's link) is that tab's to sign in with, and one signed out or moved since leaves nothing to carry.
        if (info.AuthenticationProperties?.Items.TryGetValue(ExternalSchemes.GuestItem, out var began) == true
            && (guest is BrowserGuest.Live { Session: var carried } ? began != carried : began is { Length: > 0 }))
        {
            await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            Error = GuestChanged;
            return Page();
        }
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        var authority = ExternalSchemes.SentTo(info);
        if (await schemes.ProvedAsync(info.LoginProvider, authority, ct) is not { } scheme)
        {
            Error = Withdrawn;
            return Page();
        }
        var holder = await schemes.HolderAsync(scheme, info.ProviderKey, ct) is { } held ? await users.FindByIdAsync(held) : null;
        // What the provider said: kept with the sign-in it proves for the app's decision at every issuance, and with a login
        // the app provisions until its provisioning is recorded. Taken only where one of them needs it.
        var provisioning = provisionings.Provisioned(scheme) && (holder is null || !await provisionings.RecordedAsync(holder.Id, scheme.Name, info.ProviderKey, ct));
        var evidence = decisions.Declared || provisioning ? SignInEvidence.Of(info.LoginProvider, info.Principal.Claims) : null;
        // Read from the provider's own answer, as it came: what the tenant's trust is asked about before it's provisioned,
        // taken with the evidence so a scheme provisioned before the person's choice still has it.
        var address = evidence is not null && scheme.Supplied is not null ? answers.Said(scheme.Name, info.Principal) : null;
        if (evidence is not null && SignInEvidence.TooLarge(evidence))
        {
            LogTooLarge(log, info.LoginProvider, SignInEvidence.MostBytes);
            Error = "That sign-in couldn't be held here. Start again from the app.";
            return Page();
        }
        var login = new UserLoginInfo(info.LoginProvider, info.ProviderKey, scheme.DisplayName);
        if (holder is not null)
        {
            return await HeldAsync(holder, scheme, login, evidence, address, guest, ct, info);
        }
        if (scheme.Supplied is { NewWithoutAsking: true } && provisionings.Provisioned(scheme))
        {
            return await NewAsync(scheme, login, evidence, address, answers.Answer(info), guest, direct: true, ct);
        }
        // No account holds it: where it goes is the person's to say, so nothing is made yet.
        var pending = new PendingLogin(info.LoginProvider, info.ProviderKey, scheme.DisplayName, info.Principal.FindFirstValue(ClaimTypes.Name),
            Guid.NewGuid(), ReturnUrl, Evidence: evidence, Answer: answers.Answer(info), Authority: authority, Address: address);
        var kept = pending.Keep(HttpContext);
        if (!kept && pending.Answer is { Identities: not null } answer)
        {
            // An answer too large to carry here vouches for nothing, rather than refusing the login.
            pending = pending with { Answer = answer with { Identities = null } };
            kept = pending.Keep(HttpContext);
        }
        if (!kept)
        {
            LogUnheld(log, info.LoginProvider);
            Error = "That sign-in couldn't be held here. Start again from the app.";
            return Page();
        }
        Pending = pending;
        return Page();
    }

    /// <summary>
    /// Signs into the account that holds the login, provisioned first; the guest on this browser merged into it last. A login
    /// a guest holds signs no one in. <paramref name="info"/> is the provider's answer, kept as the login's latest; none where
    /// the login was attached just now with it.
    /// </summary>
    private async Task<IActionResult> HeldAsync(IdentityUser holder, OfferedScheme scheme, UserLoginInfo login, string? evidence, string? address, BrowserGuest guest,
        CancellationToken ct, ExternalLoginInfo? info = null)
    {
        // Before the login is provisioned: a proof the browser can't carry to its last step changes nothing.
        if (guest is BrowserGuest.Live && GuestMoveFlow.Full(HttpContext))
        {
            return Done(SignedIn.Unpromoted);
        }
        if (await accounts.GuestAccountAsync(holder.Id, ct))
        {
            return Done(SignedIn.NotAllowed);
        }
        if (info is not null)
        {
            await answers.AnsweredAsync(holder.Id, info, ct);
        }
        if (evidence is not null && provisionings.Provisioned(scheme))
        {
            // Attached before its scheme was provisioned, or by an attachment that saw it unprovisioned: provisioned from this sign-in.
            await provisionings.HoldAsync(holder.Id, scheme, login.ProviderKey, evidence, address, ct);
        }
        return Done(await accounts.SignInAsync(HttpContext, holder, guest, "external", Accounts.Login(login.LoginProvider, login.ProviderKey), ReturnUrl!, ct,
            existing: true, login: Decided(evidence), provisions: login));
    }

    /// <summary>The evidence a sign-in's cookie carries: only where the app decides.</summary>
    private string? Decided(string? evidence) => decisions.Declared ? evidence : null;

    [LoggerMessage(LogLevel.Warning, "{Provider}'s sign-in carried more claims than Levee keeps for the app's sign-in decision or its provisioning ({Bytes} bytes), so it was refused. "
        + "Fix: keep fewer of the provider's claims, on its options' ClaimActions (DeleteClaim, or MapJsonKey only those the decision and the provisioning read).")]
    private static partial void LogTooLarge(ILogger logger, string provider, int bytes);

    [LoggerMessage(LogLevel.Warning, "{Provider}'s login, waiting for the person to say where it goes, didn't fit one cookie with its return address, so it was refused. "
        + "Fix: keep fewer of the provider's claims, on its options' ClaimActions, or a shorter return address.")]
    private static partial void LogUnheld(ILogger logger, string provider);

    /// <summary>A new account of the login's own, the guest on this browser merged into it.</summary>
    public async Task<IActionResult> OnPostNewAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (PendingLogin.Read(HttpContext) is not { Subject: null } pending || pending.Nonce != Nonce)
        {
            return RedirectToPage("Login", new { returnUrl = Addresses.Local(ReturnUrl) });
        }
        ReturnUrl = Addresses.Local(pending.ReturnUrl);
        // The login still waits on this browser, to be asked again once a sign-in it has open is finished or closed.
        var guest = await accounts.GuestAsync(HttpContext, ct);
        if (guest is BrowserGuest.Live && GuestMoveFlow.Full(HttpContext))
        {
            (Pending, Error) = (pending, LoginModel.Crowded);
            return Page();
        }
        PendingLogin.End(HttpContext);
        if (await schemes.ProvedAsync(pending.Provider, pending.Authority, ct) is not { } scheme)
        {
            Error = Withdrawn;
            return Page();
        }
        return await NewAsync(scheme, new UserLoginInfo(pending.Provider, pending.Key, pending.Display), pending.Evidence, pending.Address, pending.Answer,
            guest, direct: false, ct);
    }

    /// <summary>
    /// The login's own new account, the guest on this browser merged into it: what "new here" does, and a provisioned scheme
    /// that doesn't ask does straight from its callback (<paramref name="direct"/>), where a concurrent callback that attached
    /// the same login first signs this one in as that account, the login proved just now. Never the guest itself becoming the
    /// account: nothing is attached to a guest, so a sign-in refused (its provisioning, the app's decision) leaves the guest,
    /// its sessions and its work as they were, and the account the login made waits for its next sign-in.
    /// </summary>
    private async Task<IActionResult> NewAsync(OfferedScheme scheme, UserLoginInfo login, string? evidence, string? address, LoginAnswer? answer, BrowserGuest guest,
        bool direct, CancellationToken ct)
    {
        if (guest is BrowserGuest.Live && GuestMoveFlow.Full(HttpContext))
        {
            return Done(SignedIn.Unpromoted);
        }
        var provisioned = provisionings.Provisioned(scheme);
        if (provisioned && evidence is null)
        {
            // Held from before its scheme was provisioned: nothing the provider said to provision it with.
            Error = "That sign-in couldn't be held here. Start again from the app.";
            return Page();
        }
        var (said, vouched) = provisioned ? (evidence, address) : (null, null);
        if (await accounts.CreateAsync() is not { } made)
        {
            return Done(SignedIn.NotAllowed);
        }
        if (!await accounts.AttachAsync(made, scheme, login, answer, ct, said, vouched))
        {
            // Another account took the login first: the account made for it would have no way in.
            await users.DeleteAsync(made);
            if (direct && await schemes.HolderAsync(scheme, login.ProviderKey, ct) is { } held && await users.FindByIdAsync(held) is { } holder)
            {
                return await HeldAsync(holder, scheme, login, evidence, address, guest, ct);
            }
            Error = "That login was just added to another account. Sign in with it.";
            return Page();
        }
        return Done(await accounts.SignInAsync(HttpContext, made, guest, "external", Accounts.Login(login.LoginProvider, login.ProviderKey), ReturnUrl!, ct,
            login: Decided(evidence), provisions: login));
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
        ReturnUrl = Addresses.Local(pending.ReturnUrl);
        if (await schemes.ProvedAsync(pending.Provider, pending.Authority, HttpContext.RequestAborted) is not { } scheme)
        {
            Error = $"{pending.Display} isn't offered here now, so it wasn't added to this account.";
            return Page();
        }
        var provisioned = provisionings.Provisioned(scheme);
        if (provisioned && pending.Evidence is null)
        {
            Error = $"That {pending.Display} login couldn't be added from here. Start again from the app.";
            return Page();
        }
        if (!await accounts.AttachAsync(user, scheme, new UserLoginInfo(pending.Provider, pending.Key, pending.Display), pending.Answer, HttpContext.RequestAborted,
            provisioned ? pending.Evidence : null, provisioned ? pending.Address : null))
        {
            Error = $"That {pending.Display} login was just added to another account, so it wasn't added to this one.";
            return Page();
        }
        // Already signed in: a provisioning that fails here is sent again at the login's next sign-in, or by the sweep.
        Error = await provisionings.SendAsync(user.Id, pending.Provider, pending.Key, HttpContext.RequestAborted) switch
        {
            ProvisionSent.Refused => AddedLogin.Unadmitted(pending.Display),
            ProvisionSent.Waiting => AddedLogin.Unprovisioned(pending.Display),
            _ => null,
        };
        if (Error is null)
        {
            return LocalRedirect(ReturnUrl);
        }
        Continue = ReturnUrl;
        return Page();
    }

    public IActionResult OnPostDecline()
    {
        // A pending login's cookie may have been written by a version whose check admitted more.
        var back = Addresses.Local(PendingLogin.Read(HttpContext)?.ReturnUrl ?? ReturnUrl);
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
                Error = outcome switch
                {
                    SignedIn.Unpromoted => LoginModel.Crowded,
                    SignedIn.Unprovisioned => "Your sign-in couldn't be finished just now, so you weren't signed in. Try again in a moment.",
                    SignedIn.Unadmitted => LoginModel.Unadmitted,
                    _ => "That account can't sign in yet.",
                };
                return Page();
        }
    }
}
