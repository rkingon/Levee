using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OpenIddict.Abstractions;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// A guest's link to come back to itself, from another browser or after its cookie is cleared, made on request: a new one
/// ends the last. The link carries its key after a <c>#</c>, which no server, proxy, log or referrer sees.
/// </summary>
internal sealed class GuestModel(Accounts accounts, GuestReturns returns, IOpenIddictApplicationManager applications) : PageModel
{
    /// <summary>The link just made, shown once.</summary>
    public string? Link { get; private set; }

    public bool IsGuest { get; private set; }

    [BindProperty(SupportsGet = true, Name = "client_id")]
    public string? Client { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        Private();
        ReturnUrl = Addresses.Local(ReturnUrl);
        IsGuest = await accounts.GuestAsync(HttpContext, HttpContext.RequestAborted) is BrowserGuest.Live;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Private();
        var ct = HttpContext.RequestAborted;
        ReturnUrl = Addresses.Local(ReturnUrl);
        if (await accounts.GuestAsync(HttpContext, ct) is not BrowserGuest.Live(var guest, _, _))
        {
            return Page();
        }
        IsGuest = true;
        // Only a web registered with the provider is one the link goes back to.
        if (Client is null || await GuestWeb.Async(applications, Client, ReturnUrl, ct) is null
            || await returns.MakeAsync(guest.Id, Client, ReturnUrl, ct) is not { } key)
        {
            return Page();
        }
        Link = $"{Request.Scheme}://{Request.Host}{Request.PathBase}{SignInPages.GuestReturn}#{key}";
        return Page();
    }

    private void Private()
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
    }
}

/// <summary>Where a guest goes back to on its web: the registered client's own sign-in address, its <c>/_levee/guest</c> beside it.</summary>
internal static class GuestWeb
{
    public static async Task<string?> Async(IOpenIddictApplicationManager applications, string client, string returnUrl, CancellationToken ct)
    {
        if (await applications.FindByClientIdAsync(client, ct) is not { } application)
        {
            return null;
        }
        foreach (var redirect in await applications.GetRedirectUrisAsync(application, ct))
        {
            if (Uri.TryCreate(redirect, UriKind.Absolute, out var uri) && uri.AbsolutePath.EndsWith("/signin-oidc", StringComparison.Ordinal))
            {
                var root = uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath[..^"/signin-oidc".Length];
                return $"{root}/_levee/guest?returnUrl={Uri.EscapeDataString(Addresses.Local(returnUrl))}&resume=1";
            }
        }
        return null;
    }
}
