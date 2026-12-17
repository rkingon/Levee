using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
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

    /// <summary>
    /// A registration's offer, for the sign-in its code proved, shown after another account signed in on this browser: it goes
    /// on to sign in again, never offering that account a passkey in its place.
    /// </summary>
    public bool Outdated { get; private set; }

    public const string OutdatedText = "This page was for an earlier sign-in on this browser. Sign in again to go on.";

    [BindProperty(SupportsGet = true)]
    public bool Add { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    /// <summary>A registration's offer: the proof that its code's sign-in is who it's for (<see cref="LoginProofs.Bind(HttpContext, string, string, string)"/>).</summary>
    [BindProperty(SupportsGet = true, Name = LoginProofs.Parameter)]
    public string? Proved { get; set; }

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
        if (Add && !await OfferedAsync(user))
        {
            return new ContentResult { StatusCode = StatusCodes.Status400BadRequest, ContentType = "text/plain; charset=utf-8", Content = OutdatedText };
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
        if (Add && !await OfferedAsync(user))
        {
            return await ShowAsync(null);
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
        return await accounts.RemoveAsync(HttpContext, user, new Accounts.Way.Passkey(credentialId), HttpContext.RequestAborted) switch
        {
            Removal.Kept => await ShowAsync(Accounts.LastWayIn),
            Removal.Outdated => ExpiredForms.Again(this),
            _ => RedirectToPage(),
        };
    }

    /// <summary>
    /// Whether a registration's offer of a passkey, going on to <see cref="ReturnUrl"/> after it, is the signed-in person's:
    /// only for the sign-in that registration's code proved, in time, never another account's signed in since in another tab.
    /// </summary>
    private async Task<bool> OfferedAsync(IdentityUser user)
    {
        string? session = null;
        (await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Properties?.Items.TryGetValue(Accounts.SignInId, out session);
        return session is not null && Proved is { } proof && LoginProofs.OfferHolds(HttpContext, user.Id, session, ReturnUrl ?? "", proof);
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
        // Asked without a proof (a link of its own), it's the person's passkeys page; with one that isn't theirs, it goes no further.
        var offered = Add && Proved is not null && await OfferedAsync(user);
        Outdated = Add && Proved is not null && !offered;
        Add = offered;
        ReturnUrl = Addresses.Local(HttpContext, ReturnUrl);
        Passkeys = [.. await users.GetPasskeysAsync(user)];
        return Page();
    }

    // An outdated offer is the sign-in again alone, as Levee's page is: nothing of the account signed in since is offered in its place.
    public object State() => Outdated
        ? new PasskeysState(OutdatedText, false, null, [], null, Url.Page("Login", new { returnUrl = ReturnUrl }))
        : new PasskeysState(Error, Add,
            AppPages.Passkey(HttpContext, Url.Page("Passkeys", "Add"), "create", Url.Page("Passkeys", "Options"),
                [("Add", Add ? "true" : "false"), .. Add ? [(LoginProofs.Parameter, Proved)] : Array.Empty<(string, string?)>(), ("ReturnUrl", ReturnUrl)]),
            [.. Passkeys.Select(p => new PasskeyForm(p.Name, p.CreatedAt, AppPages.Form(HttpContext, Url.Page("Passkeys", "Remove"), ("Id", Convert.ToBase64String(p.CredentialId)))))],
            Add && ReturnUrl != "/" ? ReturnUrl : null, null);
}
