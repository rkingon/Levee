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
/// a scheme the app provisions or names to skip the question makes the new account, as a person the Host declares for dev's
/// provider does. An address the provider names is never matched to an account: only a code confirms one.
/// </summary>
internal sealed partial class ExternalLoginModel(SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users, Accounts accounts, SignInDecisions decisions,
    LoginEvidence answers, ExternalSchemes schemes, Provisionings provisionings, SignInMethods methods, InviteOnlyAdmission invited, ILogger<ExternalLoginModel> log, DevSignIn? dev = null, DevAccounts? devAccounts = null) : PageModel, IStatedPage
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

    /// <summary>Asks the provider to offer every account it holds, for a person who came back as the wrong one.</summary>
    [BindProperty]
    public bool Another { get; set; }

    /// <summary>The scheme a sign-in no invitation admitted was made with, which <see cref="ExternalLoginState.Another"/> asks again.</summary>
    public string? Uninvited { get; private set; }

    public IActionResult OnGet() => RedirectToPage("Login", new { returnUrl = Addresses.Local(HttpContext, ReturnUrl) });

    public async Task<IActionResult> OnPostAsync()
    {
        ReturnUrl = Addresses.Local(HttpContext, ReturnUrl);
        if (await schemes.FindAsync(Provider, HttpContext.RequestAborted) is not { } scheme)
        {
            return RedirectToPage("Login", new { returnUrl = ReturnUrl });
        }
        return AddressRoutes.Challenge(signIn, Url, scheme, ReturnUrl, another: Another);
    }

    private const string Withdrawn = "That provider isn't offered here now, so you weren't signed in with it. Try another way in.";

    public async Task<IActionResult> OnGetCallbackAsync()
    {
        ReturnUrl = Addresses.Local(HttpContext, ReturnUrl);
        var ct = HttpContext.RequestAborted;
        if (await ExternalTickets.InfoAsync(HttpContext, signIn) is not { } info)
        {
            Error = "The sign-in with that provider didn't finish. Try again.";
            return Page();
        }
        // Another tab's external sign-in, its answer arrived since this one's: not this challenge's to sign in with.
        if (info.AuthenticationProperties?.Items.TryGetValue(AddressRoutes.ChallengeItem, out var challenge) != true || challenge is null
            || Request.Query["challenge"] != challenge)
        {
            Error = "The sign-in with that provider didn't finish. Try again.";
            return Page();
        }
        // Where the challenge itself said to go on to: a sign-in's proof is bound to that request, never to one the callback's address names.
        ReturnUrl = Addresses.Local(HttpContext, info.AuthenticationProperties.Items.TryGetValue(AddressRoutes.ReturnItem, out var challengedTo) ? challengedTo : null);
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        var authority = ExternalSchemes.SentTo(info);
        if (await schemes.ProvedAsync(info.LoginProvider, authority, ct) is not { } scheme)
        {
            Error = Withdrawn;
            return Page();
        }
        var holder = await schemes.HolderAsync(scheme, info.ProviderKey, ct) is { } held && await accounts.UnlessEndedAsync(held, ct) is { } standing
            ? await users.FindByIdAsync(standing)
            : null;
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
            return await HeldAsync(holder, scheme, login, evidence, address, ct, info);
        }
        var declared = dev?.Declares(scheme.Name, info.ProviderKey) == true;
        var answer = answers.Answer(info);
        // Judged by the answer the new account keeps, which the match of its invitation or staff grant reads next: one that
        // keeps no claims vouches for nothing.
        var vouched = invited.Holds && answer.Identities is { } identities ? invited.Vouched(scheme, LoginAnswer.Principal(identities)) : null;
        // Asked before the person is: under invite-only, no choice of theirs makes an account no invitation names, though one
        // with an account may still add the login to it.
        var admitted = declared || await AdmittedAsync(scheme, vouched, ct);
        if (admitted && (scheme.Supplied is { NewWithoutAsking: true } && provisionings.Provisioned(scheme)
            || scheme.Supplied is null && methods.NewWithoutAskingSchemes.Contains(scheme.Name)
            || declared))
        {
            return await NewAsync(scheme, login, evidence, address, answer, direct: true, ct);
        }
        // No account holds it: where it goes is the person's to say, so nothing is made yet.
        var pending = new PendingLogin(info.LoginProvider, info.ProviderKey, scheme.DisplayName, info.Principal.FindFirstValue(ClaimTypes.Name),
            Guid.NewGuid(), ReturnUrl, Evidence: evidence, Answer: answer, Authority: authority, Address: address);
        var kept = pending.Keep(HttpContext);
        if (!kept && answer.Identities is not null)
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
        if (!admitted)
        {
            Refused(scheme, vouched ?? info.Principal.FindFirstValue(ClaimTypes.Email));
        }
        Pending = pending;
        return Page();
    }

    /// <summary>
    /// Signs into the account that holds the login, provisioned first. A login a guest holds signs no one in.
    /// <paramref name="info"/> is the provider's answer, kept as the login's latest; none where the login was attached just now
    /// with it.
    /// </summary>
    private async Task<IActionResult> HeldAsync(IdentityUser holder, OfferedScheme scheme, UserLoginInfo login, string? evidence, string? address,
        CancellationToken ct, ExternalLoginInfo? info = null)
    {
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
        var signedIn = await accounts.SignInAsync(HttpContext, holder, "external", ct, existing: true, login: Decided(evidence), provisions: login);
        if (signedIn == SignedIn.Yes && devAccounts is not null)
        {
            // Who the dev provider answered as, kept again for a login attached before: its page offers them as they last signed in.
            await devAccounts.KeepAsync(holder.Id, scheme.Name, login.ProviderKey, ct);
        }
        return Done(signedIn);
    }

    /// <summary>The evidence a sign-in's cookie carries: only where the app decides.</summary>
    private string? Decided(string? evidence) => decisions.Declared ? evidence : null;

    [LoggerMessage(LogLevel.Warning, "{Provider}'s sign-in carried more claims than Levee keeps for the app's sign-in decision or its provisioning ({Bytes} bytes), so it was refused. "
        + "Fix: keep fewer of the provider's claims, on its options' ClaimActions (DeleteClaim, or MapJsonKey only those the decision and the provisioning read).")]
    private static partial void LogTooLarge(ILogger logger, string provider, int bytes);

    [LoggerMessage(LogLevel.Warning, "{Provider}'s login, waiting for the person to say where it goes, didn't fit one cookie with its return address, so it was refused. "
        + "Fix: keep fewer of the provider's claims, on its options' ClaimActions, or a shorter return address.")]
    private static partial void LogUnheld(ILogger logger, string provider);

    /// <summary>A new account of the login's own.</summary>
    public async Task<IActionResult> OnPostNewAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (PendingLogin.Read(HttpContext) is not { Subject: null } pending || pending.Nonce != Nonce)
        {
            return RedirectToPage("Login", new { returnUrl = Addresses.Local(HttpContext, ReturnUrl) });
        }
        ReturnUrl = Addresses.Local(HttpContext, pending.ReturnUrl);
        PendingLogin.End(HttpContext);
        if (await schemes.ProvedAsync(pending.Provider, pending.Authority, ct) is not { } scheme)
        {
            Error = Withdrawn;
            return Page();
        }
        // Asked again as it's made, of the provider's answer it kept, by the app's trust and the invitations as they are now.
        var vouched = invited.Holds && pending.Answer?.Identities is { } identities ? invited.Vouched(scheme, LoginAnswer.Principal(identities)) : null;
        if (!await AdmittedAsync(scheme, vouched, ct))
        {
            Refused(scheme, vouched);
            return Page();
        }
        return await NewAsync(scheme, new UserLoginInfo(pending.Provider, pending.Key, pending.Display), pending.Evidence, pending.Address, pending.Answer,
            direct: false, ct);
    }

    /// <summary>
    /// Whether a new account may be made with <paramref name="scheme"/>'s login: always, but under invite-only, where only the
    /// address its provider vouches for, a pending invitation naming it, admits one; or, for a scheme the app supplies, its
    /// provisioning in its tenant's partition, which is that tenant's admission.
    /// </summary>
    private async Task<bool> AdmittedAsync(OfferedScheme scheme, string? vouched, CancellationToken ct) =>
        !invited.Holds || (scheme.Supplied is not null ? provisionings.Provisioned(scheme) : await invited.AdmitsAsync(vouched, ct));

    private void Refused(OfferedScheme scheme, string? who) =>
        (Error, Uninvited) = (InviteOnlyAdmission.Refusal(who) + " With an account here, sign in to it to add this login.", scheme.Name);

    /// <summary>
    /// The login's own new account: what "new here" does, and a provisioned scheme that doesn't ask does straight from its
    /// callback (<paramref name="direct"/>), where a concurrent callback that attached the same login first signs this one in
    /// as that account, the login proved just now. Never a guest the browser holds becoming the account: nothing is attached to
    /// a guest, so the guest, its sessions and its work are its web's, and a sign-in refused (its provisioning, the app's
    /// decision) leaves the account the login made for its next sign-in.
    /// </summary>
    private async Task<IActionResult> NewAsync(OfferedScheme scheme, UserLoginInfo login, string? evidence, string? address, LoginAnswer? answer,
        bool direct, CancellationToken ct)
    {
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
            if (direct && await schemes.HolderAsync(scheme, login.ProviderKey, ct) is { } held && await accounts.UnlessEndedAsync(held, ct) is { } standing
                && await users.FindByIdAsync(standing) is { } holder)
            {
                return await HeldAsync(holder, scheme, login, evidence, address, ct);
            }
            Error = "That login was just added to another account. Sign in with it.";
            return Page();
        }
        return Done(await accounts.SignInAsync(HttpContext, made, "external", ct, login: Decided(evidence), provisions: login));
    }

    /// <summary>Added to an account the person has: they sign into it first, and confirm it there.</summary>
    public IActionResult OnPostLink() =>
        PendingLogin.Read(HttpContext) is { Subject: null } pending && pending.Nonce == Nonce
            ? RedirectToPage("Login", new { returnUrl = pending.ReturnUrl })
            : RedirectToPage("Login", new { returnUrl = Addresses.Local(HttpContext, ReturnUrl) });

    public async Task<IActionResult> OnGetConfirmAsync()
    {
        ReturnUrl = Addresses.Local(HttpContext, ReturnUrl);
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
        // The confirming request's own return, as its page posts it; a post that names none goes back where the login was started for.
        ReturnUrl = Addresses.Local(HttpContext, ReturnUrl ?? PendingLogin.Read(HttpContext)?.ReturnUrl);
        var bound = await BoundAsync();
        PendingLogin.End(HttpContext);
        if (bound is not ({ } pending, { } user) || pending.Nonce != Nonce)
        {
            return LocalRedirect(ReturnUrl);
        }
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
        var back = Addresses.Local(HttpContext, ReturnUrl ?? PendingLogin.Read(HttpContext)?.ReturnUrl);
        PendingLogin.End(HttpContext);
        return LocalRedirect(back);
    }

    /// <summary>The login waiting on this browser's confirmation: bound to the account and the very sign-in that's still its cookie, proved just now.</summary>
    private async Task<(PendingLogin, IdentityUser)?> BoundAsync()
    {
        var cookie = await PresentedCookie.ReadAsync(HttpContext);
        return PendingLogin.Read(HttpContext) is { Subject: { } subject, SignIn: { } signedIn } pending
            && cookie is not null && await signIn.ValidateSecurityStampAsync(cookie.Principal) is { } user && user.Id == subject
            && cookie.Properties.Items.TryGetValue(Accounts.SignInId, out var id) && id == signedIn && accounts.Fresh(cookie.Properties)
            ? (pending, user)
            : null;
    }

    private IActionResult Done(SignedIn outcome)
    {
        ReturnUrl = Addresses.Local(HttpContext, ReturnUrl);
        switch (outcome)
        {
            case SignedIn.Yes:
                return LocalRedirect(Accounts.Next(HttpContext, ReturnUrl));
            case SignedIn.LockedOut:
                return RedirectToPage("Lockout");
            default:
                Error = outcome switch
                {
                    SignedIn.Unprovisioned => "Your sign-in couldn't be finished just now, so you weren't signed in. Try again in a moment.",
                    SignedIn.Unadmitted => LoginModel.Unadmitted,
                    _ => "That account can't sign in yet.",
                };
                return Page();
        }
    }

    public object State() => new ExternalLoginState(Error, Pending?.Display, Pending?.Account,
        Pending is { } adding && Confirming ? AppPages.Form(HttpContext, Url.Page("ExternalLogin", "Confirm"), ("Nonce", adding.Nonce.ToString()), ("ReturnUrl", ReturnUrl)) : null,
        Pending is not null && Confirming ? AppPages.Form(HttpContext, Url.Page("ExternalLogin", "Decline"), ("ReturnUrl", ReturnUrl)) : null,
        Pending is { } placing && !Confirming && Uninvited is null ? AppPages.Form(HttpContext, Url.Page("ExternalLogin", "New"), ("Nonce", placing.Nonce.ToString())) : null,
        Pending is { } linking && !Confirming ? AppPages.Form(HttpContext, Url.Page("ExternalLogin", "Link"), ("Nonce", linking.Nonce.ToString())) : null,
        Continue, Url.Page("Login", new { returnUrl = ReturnUrl })!,
        Uninvited is { } again ? AppPages.Form(HttpContext, Url.Page("ExternalLogin")!, ("Provider", again), ("Another", "true"), ("ReturnUrl", ReturnUrl ?? "")) : null);
}
