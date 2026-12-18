using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// The signed-in person's external logins: one added only by a sign-in proved in the last ten minutes, its provider's answer
/// bound to this account; one removed only while another way in still works. A guest manages none: its credentials are made
/// by verifying.
/// </summary>
internal sealed class LoginsModel(SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users, Accounts accounts, GuestStore guests, LoginEvidence evidence,
    ExternalSchemes schemes, Provisionings provisionings)
    : PageModel, IStatedPage
{
    public IReadOnlyList<(UserLoginInfo Login, LoginStanding Standing)> Logins { get; private set; } = [];

    public IReadOnlyList<OfferedScheme> Providers { get; private set; } = [];

    public string? Error { get; private set; }

    [BindProperty]
    public string? Provider { get; set; }

    [BindProperty]
    public string? Key { get; set; }

    public Task<IActionResult> OnGetAsync() => ShowAsync(null);

    public async Task<IActionResult> OnPostAddAsync()
    {
        if (await PersonAsync() is not { } user)
        {
            return Challenge();
        }
        if (await PresentedCookie.ReadAsync(HttpContext) is not { } cookie || !accounts.Fresh(cookie.Properties))
        {
            return await ShowAsync("Sign in again first: a login is added only just after you've proved it's you.");
        }
        if (await schemes.FindAsync(Provider, HttpContext.RequestAborted) is not { } scheme)
        {
            return await ShowAsync(null);
        }
        // Bound to this account: the provider's answer adds a login to it alone.
        var back = Url.Page("Logins", "Callback");
        return new ChallengeResult(scheme.Name, signIn.ConfigureExternalAuthenticationProperties(scheme.Name, back, user.Id));
    }

    public async Task<IActionResult> OnGetCallbackAsync()
    {
        if (await PersonAsync() is not { } user)
        {
            return Challenge();
        }
        var info = await ExternalTickets.InfoAsync(HttpContext, signIn, user.Id);
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        if (info is null || await PresentedCookie.ReadAsync(HttpContext) is not { } cookie || !accounts.Fresh(cookie.Properties))
        {
            return await ShowAsync("That login wasn't added. Sign in again, then add it.");
        }
        if (await schemes.ProvedAsync(info.LoginProvider, ExternalSchemes.SentTo(info), HttpContext.RequestAborted) is not { } scheme)
        {
            return await ShowAsync("That provider isn't offered here now, so the login wasn't added.");
        }
        // Taken only where it's kept: the same login attached to this account before keeps what it first said.
        var provisioning = provisionings.Provisioned(scheme) && !await provisionings.RecordedAsync(user.Id, scheme.Name, info.ProviderKey, HttpContext.RequestAborted);
        var said = provisioning ? SignInEvidence.Of(info.LoginProvider, info.Principal.Claims) : null;
        if (said is not null && SignInEvidence.TooLarge(said))
        {
            return await ShowAsync($"That {scheme.DisplayName} login said more than can be kept here, so it wasn't added.");
        }
        var login = new UserLoginInfo(info.LoginProvider, info.ProviderKey, scheme.DisplayName);
        if (!await accounts.AttachAsync(user, scheme, login, evidence.Answer(info), HttpContext.RequestAborted, said,
            provisioning ? evidence.Said(scheme.Name, info.Principal) : null))
        {
            return await ShowAsync($"That {scheme.DisplayName} login is another account's, so it wasn't added.");
        }
        // Already signed in: a provisioning that fails here is sent again at the login's next sign-in, or by the sweep.
        return await provisionings.SendAsync(user.Id, login.LoginProvider, login.ProviderKey, HttpContext.RequestAborted) switch
        {
            ProvisionSent.Refused => await ShowAsync(AddedLogin.Unadmitted(scheme.DisplayName)),
            ProvisionSent.Waiting => await ShowAsync(AddedLogin.Unprovisioned(scheme.DisplayName)),
            _ => RedirectToPage(),
        };
    }

    public async Task<IActionResult> OnPostRemoveAsync()
    {
        if (await PersonAsync() is not { } user)
        {
            return Challenge();
        }
        if (Provider is null || Key is null)
        {
            return await ShowAsync(null);
        }
        return await accounts.RemoveAsync(HttpContext, user, new Accounts.Way.External(Provider, Key), HttpContext.RequestAborted) switch
        {
            Removal.Kept => await ShowAsync(Accounts.LastWayIn),
            Removal.Outdated => ExpiredForms.Again(this),
            _ => RedirectToPage(),
        };
    }

    /// <summary>The person signed in, never a guest.</summary>
    private async Task<IdentityUser?> PersonAsync() =>
        await PresentedCookie.AccountAsync(HttpContext, users) is { } user && await guests.FindAsync(user.Id, HttpContext.RequestAborted) is not { Live: true } ? user : null;

    private async Task<IActionResult> ShowAsync(string? error)
    {
        if (await PersonAsync() is not { } user)
        {
            return Challenge();
        }
        Error = error;
        List<(UserLoginInfo Login, LoginStanding Standing)> logins = [];
        foreach (var login in await users.GetLoginsAsync(user))
        {
            logins.Add((login, await accounts.StandingAsync(user.Id, login, HttpContext.RequestAborted)));
        }
        Logins = logins;
        Providers = [.. (await schemes.ListedAsync(HttpContext.RequestAborted)).Where(s => !logins.Any(l => l.Login.LoginProvider == s.Name))];
        return Page();
    }

    public object State() => new LoginsState(Error,
        [.. Logins.Select(l => new LoginForm(l.Login.ProviderDisplayName ?? l.Login.LoginProvider, l.Standing != LoginStanding.Unadmitted, l.Standing != LoginStanding.Unoffered,
            AppPages.Form(HttpContext, Url.Page("Logins", "Remove"), ("Provider", l.Login.LoginProvider), ("Key", l.Login.ProviderKey))))],
        [.. Providers.Select(p => new ProviderForm(p.DisplayName, AppPages.Form(HttpContext, Url.Page("Logins", "Add"), ("Provider", p.Name))))]);
}

/// <summary>What a person adding a login is told when its provisioning didn't commit, so it isn't a way in yet.</summary>
internal static class AddedLogin
{
    public static string Unadmitted(string display) => $"Your {display} login was added, and it isn't admitted here, so it doesn't sign you in.";

    public static string Unprovisioned(string display) =>
        $"Your {display} login was added, and couldn't be finished just now, so it doesn't sign you in yet: signing in with it tries again.";
}
