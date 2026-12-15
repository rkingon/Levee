using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Levee.Web;

/// <summary>
/// Where the web answers what Levee.Web maps for it, under the web's path base: each a plain path of the web's, never one
/// branded Levee's, and each the app's to move where the web composes (<c>AddLeveeWeb(o => o.Paths.SignIn = "/login")</c>).
/// The call that maps one refuses to start with it where it isn't a literal path of the web's own, or another answers it.
/// </summary>
public sealed class LeveeWebPaths
{
    internal LeveeWebPaths()
    {
    }

    /// <summary>
    /// Where a browser signs in (<c>?returnUrl=</c> a path of the web's, back to it once signed in), and where Levee sends one
    /// whose session ended, a live page's included: the provider's sign-in, or Development's form. <c>/sign-in</c> unless the app moves it.
    /// </summary>
    public string SignIn { get; set; } = "/sign-in";

    /// <summary>
    /// Where a web's sign-out posts (the session ended, its tokens revoked, the provider's session ended), and the page whose
    /// form posts it, the app's <see cref="LeveeWebPages.SignOut{TPage}"/>, for a link to reach. <c>/sign-out</c> unless the app moves it.
    /// </summary>
    public string SignOut { get; set; } = "/sign-out";

    /// <summary>
    /// Where a sign-in begun from another site takes its one same-site step on, its challenge protected in the address.
    /// <c>/sign-in/continue</c> unless the app moves it.
    /// </summary>
    public string Continue { get; set; } = "/sign-in/continue";

    /// <summary>
    /// Where a page links to start a guest (<c>?returnUrl=</c> a path of the web's): the provider makes one, with no page.
    /// <c>/guest</c> unless the app moves it.
    /// </summary>
    public string Guest { get; set; } = "/guest";

    /// <summary>Where a live page's browser answers who it's signed in as now. <c>/live/recheck</c> unless the app moves it.</summary>
    public string LiveRecheck { get; set; } = "/live/recheck";

    internal static LeveeWebPaths Of(IServiceProvider services) => services.GetRequiredService<IOptions<LeveeWebOptions>>().Value.Paths;

    /// <summary>The paths <paramref name="mapping"/> maps, each refused as it starts unless it's a literal path of the web's own, no two alike.</summary>
    internal static void Require(IServiceProvider services, string mapping, params string[] names)
    {
        var paths = Of(services);
        var all = All(paths);
        foreach (var name in names)
        {
            var path = all.Single(p => p.Name == name).Path;
            if (Problem(path) is { } problem)
            {
                throw new InvalidOperationException(WebChecks.PathNotLocal.Format(name, path, problem));
            }
            if (all.FirstOrDefault(p => p.Name != name && string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase)) is { Path: not null } other)
            {
                throw new InvalidOperationException(WebChecks.PathTaken.Format(name, path, $"LeveeWebPaths.{other.Name}"));
            }
            if (Callbacks(services).FirstOrDefault(c => string.Equals(c, path, StringComparison.OrdinalIgnoreCase)) is { } callback)
            {
                throw new InvalidOperationException(WebChecks.PathTaken.Format(name, path, $"OpenID Connect's {callback}"));
            }
        }
    }

    /// <summary>
    /// Why <paramref name="path"/> isn't a literal path of the web's own, null when it is: root-relative, not the root, no
    /// query, fragment, trailing slash, escape, backslash, route template or dot segment, so routing, the browser and Levee's
    /// own comparisons all read it as the same address.
    /// </summary>
    internal static string? Problem(string? path) =>
        path is null ? "it's unset"
        : path.Length < 2 || !LeveeSignIn.IsLocal(path) ? "it isn't root-relative, or it's the root"
        : path.IndexOfAny(['?', '#', '%', '\\', '{', '}', '*']) >= 0 ? "it has a query, fragment, escape, backslash or route template"
        : path.EndsWith('/') ? "it ends in a slash"
        : path.Split('/').Skip(1).Any(s => s is "" or "." or "..") ? "it has an empty or dot segment"
        : null;

    private static (string Name, string? Path)[] All(LeveeWebPaths paths) =>
    [
        (nameof(SignIn), paths.SignIn), (nameof(SignOut), paths.SignOut), (nameof(Continue), paths.Continue),
        (nameof(Guest), paths.Guest), (nameof(LiveRecheck), paths.LiveRecheck),
    ];

    private static string[] Callbacks(IServiceProvider services)
    {
        if (services.GetService<LeveeSignInOptions>() is null)
        {
            return [];
        }
        try
        {
            var oidc = services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);
            return [.. new[] { oidc.CallbackPath, oidc.SignedOutCallbackPath, oidc.RemoteSignOutPath }.Where(p => p.HasValue).Select(p => p.Value!)];
        }
        catch (InvalidOperationException)
        {
            // Options the handler refuses (an http provider outside Development) refuse the first sign-in, as they always have.
            return [];
        }
    }
}
