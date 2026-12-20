using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Identity;

/// <summary>
/// The sign-in pages, each routed only when a declared method needs it: a method left out has no page and no handler to post
/// to. An app restyles a page with one of its own at the same path (<c>Areas/Identity/Pages/Account/Login.cshtml</c>), which
/// is held to the same: an undeclared page of the app's is unrouted too.
/// </summary>
internal sealed class SignInPages(LeveeIdentityPaths paths)
{
    public const string Area = "Identity";

    /// <summary>Where the area's pages are routed unless the Host moves them (<see cref="LeveeIdentityPaths.Account"/>).</summary>
    private const string Routed = "Identity/Account";

    public string Login => Page(nameof(LeveeIdentityPages.Login));
    public string Code => Page(nameof(LeveeIdentityPages.Code));
    public string External => Page(nameof(LeveeIdentityPages.ExternalLogin));
    public string Logout => Page(nameof(LeveeIdentityPages.Logout));
    public string AccessDenied => Page(nameof(LeveeIdentityPages.AccessDenied));
    public string SignedOut => Page(nameof(LeveeIdentityPages.SignedOut));
    public string Consent => Page(nameof(LeveeIdentityPages.Consent));
    public string Consents => Page(nameof(LeveeIdentityPages.Consents));

    public string Approvals => Page(nameof(LeveeIdentityPages.Approvals));

    public string Credentials => Page(nameof(LeveeIdentityPages.Credentials));

    /// <summary>A device's approval: OpenIddict's end-user verification endpoint.</summary>
    public string Device => Page(nameof(LeveeIdentityPages.Device));

    /// <summary>Where the page named <paramref name="name"/> (its file's, <c>Login</c>) is routed.</summary>
    public string Page(string name) => paths.Pages.All.FirstOrDefault(p => p.Name == name).Path ?? paths.Account + "/" + name;

    /// <summary>
    /// Whether <paramref name="path"/> is one of the pages: beneath <see cref="LeveeIdentityPaths.Account"/>, or a page moved out
    /// of it that's routed (<see cref="IsRouted"/>); a page's path the methods leave unrouted is whatever else the Host maps there.
    /// </summary>
    public bool Holds(PathString path, SignInMethods methods, bool thirdParty) =>
        path.StartsWithSegments(paths.Account, StringComparison.OrdinalIgnoreCase)
        || paths.Pages.All.Any(p => p.Path is not null && IsRouted(p.Name, methods, thirdParty) && Route(path).Equals(p.Path, StringComparison.OrdinalIgnoreCase));

    /// <summary><paramref name="path"/> as routing matches it: one trailing slash is the same page.</summary>
    public static PathString Route(PathString path) => path.HasValue ? new PathString(Route(path.Value!)) : path;

    /// <summary>As <see cref="Route(PathString)"/>, for a path written in an address.</summary>
    public static string Route(string path) => path.Length > 1 && path.EndsWith('/') ? path[..^1] : path;

    /// <summary>Whether <paramref name="written"/>, a path as an address writes it (escaped), is <paramref name="route"/> as routing matches it.</summary>
    public static bool Is(string written, PathString route) =>
        written.StartsWith('/') && Route(PathString.FromUriComponent(written)).Equals(route, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Where a cookie of the pages' own is sent, under the provider's mount: the segments every page shares, as a browser
    /// compares them (by case), so a page moved out from under the others still gets it.
    /// </summary>
    public string Scope
    {
        get
        {
            var shared = paths.Account.Split('/');
            foreach (var moved in paths.Pages.All.Select(p => p.Path).OfType<string>())
            {
                var segments = moved.Split('/');
                var same = 0;
                while (same < shared.Length && same < segments.Length - 1 && string.Equals(shared[same], segments[same], StringComparison.Ordinal))
                {
                    same++;
                }
                shared = shared[..same];
            }
            return shared.Length <= 1 ? "" : string.Join('/', shared);
        }
    }

    public static SignInPages Of(HttpContext http) => new(IdentityEndpoints.Paths(http));

    /// <summary>The cookie's path as the browser compares it, escaped as the request's own path is sent.</summary>
    public static string CookiePath(HttpContext http) => http.Request.PathBase.Add(Of(http).Scope) is { HasValue: true } scoped ? scoped.ToUriComponent() : "/";

    /// <summary>Each page, by its path in the area, and whether the declared methods route it.</summary>
    public static IReadOnlyList<(string Page, Func<SignInMethods, bool> Routed)> All { get; } =
    [
        ("/Account/Login", m => m.Any),
        ("/Account/Code", m => m.Codes || m.SecondFactorProvider is not null),
        ("/Account/Register", m => m.PasswordsRegister || m.PasskeysDeclared),
        ("/Account/Passkeys", m => m.PasskeysDeclared),
        ("/Account/Password", m => m.PasswordsDeclared),
        ("/Account/ExternalLogin", m => m.ExternalDeclared),
        ("/Account/Logins", m => m.ExternalDeclared),
        ("/Account/Logout", m => m.Any),
        ("/Account/Lockout", m => m.Any),
        ("/Account/AccessDenied", m => m.Any),
        // Where staff, signed in as the app signs them in, approve what their callers asked for.
        ("/Account/Approvals", m => m.Any),
        ("/Account/Credentials", m => m.Any),
        // Where ending the provider's session lands when its client named nowhere to return, whatever's declared.
        ("/Account/SignedOut", _ => true),
    ];

    /// <summary>Whether the page named <paramref name="name"/> is routed, as <see cref="Compose"/> routes it.</summary>
    public static bool IsRouted(string name, SignInMethods methods, bool thirdParty) =>
        All.FirstOrDefault(p => p.Page == "/Account/" + name) is { Page: not null } page ? page.Routed(methods)
        : !ThirdParty.Contains("/Account/" + name) || thirdParty;

    /// <summary>A third-party client's pages: a member's consent to it, and their consents.</summary>
    public static IReadOnlyList<string> ThirdParty { get; } = ["/Account/Consent", "/Account/Consents"];

    public static void Compose(RazorPagesOptions options, SignInMethods methods, bool thirdParty, LeveeIdentityPaths paths, LeveeIdentityPageComponents components)
    {
        var own = typeof(SignInPages).Assembly;
        options.Conventions.AddAreaFolderApplicationModelConvention(Area, "/Account", model =>
        {
            // Levee's own page alone: one of the app's at the same path is its own, rendered as it renders it.
            if (model.PageType.Assembly == own && model.ViewEnginePath.StartsWith("/Account/", StringComparison.Ordinal)
                && model.ViewEnginePath["/Account/".Length..] is var name && !name.Contains('/', StringComparison.Ordinal))
            {
                model.Filters.Add(new AppPages(name, components.Of(name)));
            }
        });
        var account = paths.Account.TrimStart('/');
        if (!string.Equals(account, Routed, StringComparison.Ordinal) || paths.Pages.All.Any(p => p.Path is not null))
        {
            // An app's own page at the same path in the area (a restyled Login) is moved with Levee's.
            options.Conventions.AddAreaFolderRouteModelConvention(Area, "/Account", model =>
            {
                // A page of the folder's own (Account/Login), not one of the same name beneath it (Account/Admin/Login).
                var page = paths.Pages.All.FirstOrDefault(p => model.ViewEnginePath == "/Account/" + p.Name).Path;
                foreach (var route in model.Selectors.Select(s => s.AttributeRouteModel).OfType<Microsoft.AspNetCore.Mvc.ApplicationModels.AttributeRouteModel>())
                {
                    if (route.Template is { } template && template.StartsWith(Routed, StringComparison.OrdinalIgnoreCase)
                        && (template.Length == Routed.Length || template[Routed.Length] == '/'))
                    {
                        route.Template = page is not null ? page.TrimStart('/') : account + template[Routed.Length..];
                    }
                }
            });
        }
        foreach (var page in All.Where(p => !p.Routed(methods)).Select(p => p.Page).Concat(thirdParty ? [] : ThirdParty))
        {
            options.Conventions.AddAreaPageRouteModelConvention(Area, page, model => model.Selectors.Clear());
        }
        // Levee's pages, and an app's own in their place, are the provider's routes: any other endpoint at one is the app's own.
        foreach (var (name, _) in paths.Pages.All)
        {
            options.Conventions.AddAreaPageApplicationModelConvention(Area, "/Account/" + name, model =>
            {
                model.EndpointMetadata.Add(IdentityPathChecks.Endpoint("Pages." + name));
                model.Filters.Add(ExpiredForms.Instance);
            });
        }
        // Shown once the cookie's gone, whatever the Host's fallback policy asks of its other endpoints.
        options.Conventions.AllowAnonymousToAreaPage(Area, "/Account/SignedOut");
        options.Conventions.AuthorizeAreaPage(Area, "/Account/Passkeys");
        options.Conventions.AuthorizeAreaPage(Area, "/Account/Password");
        options.Conventions.AuthorizeAreaPage(Area, "/Account/Logins");
    }
}
