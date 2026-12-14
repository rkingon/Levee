using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Identity;

/// <summary>
/// The sign-in pages, each routed only when a declared method needs it: a method left out has no page and no handler to post
/// to. An app restyles a page with one of its own at the same path (<c>Areas/Identity/Pages/Account/Login.cshtml</c>), which
/// is held to the same: an undeclared page of the app's is unrouted too.
/// </summary>
internal static class SignInPages
{
    public const string Area = "Identity";

    public const string Login = "/Identity/Account/Login";
    public const string Code = "/Identity/Account/Code";
    public const string Register = "/Identity/Account/Register";
    public const string Passkeys = "/Identity/Account/Passkeys";
    public const string Password = "/Identity/Account/Password";
    public const string External = "/Identity/Account/ExternalLogin";
    public const string Logins = "/Identity/Account/Logins";
    public const string Guest = "/Identity/Account/Guest";
    public const string GuestReturn = "/Identity/Account/GuestReturn";
    public const string GuestHandoff = "/Identity/Account/GuestHandoff";
    public const string Logout = "/Identity/Account/Logout";
    public const string Lockout = "/Identity/Account/Lockout";
    public const string AccessDenied = "/Identity/Account/AccessDenied";
    public const string SignedOut = "/Identity/Account/SignedOut";
    public const string Finish = "/Identity/Account/Finish";

    /// <summary>Each page, by its path in the area, and whether the declared methods route it.</summary>
    public static IReadOnlyList<(string Page, Func<SignInMethods, bool> Routed)> All { get; } =
    [
        ("/Account/Login", m => m.Any),
        ("/Account/Code", m => m.Codes),
        ("/Account/Register", m => m.PasswordsDeclared || m.PasskeysDeclared),
        ("/Account/Passkeys", m => m.PasskeysDeclared),
        ("/Account/Password", m => m.PasswordsDeclared),
        ("/Account/ExternalLogin", m => m.ExternalDeclared),
        ("/Account/Logins", m => m.ExternalDeclared),
        ("/Account/Guest", m => m.Guest is not null),
        ("/Account/GuestReturn", m => m.Guest is not null),
        ("/Account/GuestHandoff", m => m.Guest is not null),
        ("/Account/Finish", m => m.Guest is not null),
        ("/Account/Logout", m => m.Any),
        ("/Account/Lockout", m => m.Any),
        ("/Account/AccessDenied", m => m.Any),
        // Where ending the provider's session lands when its client named nowhere to return, whatever's declared.
        ("/Account/SignedOut", _ => true),
    ];

    /// <summary>A third-party client's pages: a member's consent to it, and their consents.</summary>
    public static IReadOnlyList<string> ThirdParty { get; } = ["/Account/Consent", "/Account/Consents"];

    public static void Compose(RazorPagesOptions options, SignInMethods methods, bool thirdParty)
    {
        foreach (var page in All.Where(p => !p.Routed(methods)).Select(p => p.Page).Concat(thirdParty ? [] : ThirdParty))
        {
            options.Conventions.AddAreaPageRouteModelConvention(Area, page, model => model.Selectors.Clear());
        }
        // Shown once the cookie's gone, whatever the Host's fallback policy asks of its other endpoints.
        options.Conventions.AllowAnonymousToAreaPage(Area, "/Account/SignedOut");
        options.Conventions.AuthorizeAreaPage(Area, "/Account/Passkeys");
        options.Conventions.AuthorizeAreaPage(Area, "/Account/Password");
        options.Conventions.AuthorizeAreaPage(Area, "/Account/Logins");
    }
}
