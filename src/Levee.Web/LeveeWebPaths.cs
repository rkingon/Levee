using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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
    /// whose session ended, a live page's included, unless the app names its own page (<see cref="SignInAgain"/>): the
    /// provider's sign-in, or Development's form. <c>/sign-in</c> unless the app moves it. Null for a web that signs people in
    /// only on its own page (first-party sign-in): no provider sign-in is mapped, and everywhere Levee would send a browser
    /// here it sends it to <see cref="SignInAgain"/>, which <c>MapLeveeSignIn</c> then refuses to start without.
    /// </summary>
    public string? SignIn { get; set; } = "/sign-in";

    /// <summary>
    /// The app's own sign-in page, where Levee sends a browser whose session ended, or htmx refused as no one (<c>?returnUrl=</c>
    /// the page it was on, its path base and query with it), in place of the provider's sign-in at <see cref="SignIn"/>, which
    /// stays mapped for the page to link to unless the app sets it null. A browser whose session just ended is no one at the
    /// page and every path beneath it, any method, so its steps are laid out as the app's are; anywhere else it's answered as
    /// ended. Null, the default, sends the browser to the provider. Read only where the web signs in through a provider
    /// (<c>AddLeveeSignIn</c>).
    /// </summary>
    public string? SignInAgain { get; set; }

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

    /// <summary>
    /// Where the web's built scripts, styles and images are served outside Development, every path beneath it the build's
    /// (it's written to <c>wwwroot/dist</c> whatever this is). <c>/dist</c> unless the app moves it.
    /// </summary>
    public string Assets { get; set; } = "/dist";

    /// <summary>
    /// Where pages reach Vite's dev server in Development, its HMR websocket included, every path beneath it Vite's.
    /// <c>/_vite</c> unless the app moves it.
    /// </summary>
    public string DevelopmentAssets { get; set; } = "/_vite";

    internal static LeveeWebPaths Of(IServiceProvider services) => services.GetRequiredService<IOptions<LeveeWebOptions>>().Value.Paths;

    /// <summary>
    /// The paths <paramref name="mapping"/> maps, each refused as it starts unless it's a literal path of the web's own and no
    /// other the web serves answers it: another of the web's, or OpenID Connect's callbacks. A path is served by what's
    /// composed (the sign-in's where a sign-in is registered, the web's where it's mapped: whichever maps second meets the
    /// other), and the assets' prefix answers every path beneath it, only the one this environment serves at all.
    /// </summary>
    internal static void Require(IServiceProvider services, string mapping, params string[] names)
    {
        var paths = Of(services);
        var development = services.GetService<IHostEnvironment>()?.IsDevelopment() == true;
        var signIn = services.GetService<LeveeSignInOptions>() is not null;
        var web = services.GetService<Vite.ViteAssetsFirst>() is { Mapped: true };
        var all = All(paths);
        var served = all.Where(p => p.Name switch
        {
            nameof(SignIn) or nameof(SignOut) => signIn || LeveeDevelopmentSignIn.Registered(services),
            nameof(SignInAgain) => signIn && p.Path is not null,
            nameof(Continue) or nameof(Guest) => signIn,
            nameof(LiveRecheck) => web,
            nameof(Assets) => web && !development,
            _ => web && development,
        }).ToArray();
        foreach (var name in names)
        {
            var path = all.Single(p => p.Name == name).Path;
            if (Problem(path) is { } problem)
            {
                throw new InvalidOperationException(WebChecks.PathNotLocal.Format(name, path, problem));
            }
            if (!served.Any(p => p.Name == name))
            {
                continue;
            }
            var subtree = Subtree(name);
            if (served.FirstOrDefault(p => p.Name != name && Meet(path!, subtree, p.Path, Subtree(p.Name))) is { Path: not null } other)
            {
                throw new InvalidOperationException(WebChecks.PathTaken.Format(name, path, $"LeveeWebPaths.{other.Name}"));
            }
            if (Callbacks(services).FirstOrDefault(c => Meet(path!, subtree, c.Path, false)) is { Path: not null } callback)
            {
                throw new InvalidOperationException(WebChecks.PathTaken.Format(name, path, $"OpenID Connect's {callback.Path}"));
            }
        }
    }

    private static bool Subtree(string name) => name is nameof(Assets) or nameof(DevelopmentAssets);

    private static bool Meet(string path, bool subtree, string? other, bool otherSubtree) =>
        other is not null && (string.Equals(path, other, StringComparison.OrdinalIgnoreCase)
            || subtree && AppPaths.Within(other, path) || otherSubtree && AppPaths.Within(path, other));

    /// <summary>A path of the web's that an endpoint Levee maps answers, as that endpoint's metadata.</summary>
    internal static LeveeRoute Route(string name) => new((path, theirs) => WebChecks.PathTaken.Format(name, path, theirs));

    /// <summary>
    /// Refuses, once the Host has built its endpoints, one of the app's answering what <paramref name="mapping"/> maps, or a
    /// path it answers before any endpoint: OpenID Connect's callbacks, where it maps the sign-in; the assets' prefix this
    /// environment serves, where it maps the web.
    /// </summary>
    internal static void CheckedOnceStarted(IEndpointRouteBuilder endpoints, string mapping, bool registered, string registration,
        Func<IServiceProvider, IEnumerable<RouteClashes.Answered>> answered)
    {
        if (!registered || !RouteClashes.CheckOnceStarted(endpoints, mapping, answered))
        {
            throw new InvalidOperationException(WebChecks.Uncomposed.Format(mapping, registration));
        }
    }

    /// <summary>OpenID Connect's callbacks, which its handler answers before any endpoint.</summary>
    internal static IEnumerable<RouteClashes.Answered> CallbacksAnswered(IServiceProvider services) =>
        Callbacks(services).Select(c => new RouteClashes.Answered(new LeveeRoute((path, theirs) => WebChecks.CallbackTaken.Format(c.Name, path, theirs)), c.Path, Subtree: false));

    /// <summary>The assets' prefix this environment serves, every path beneath it: the build's, or Vite's in Development.</summary>
    internal static IEnumerable<RouteClashes.Answered> AssetsAnswered(IServiceProvider services)
    {
        var paths = Of(services);
        var name = services.GetService<IHostEnvironment>()?.IsDevelopment() == true ? nameof(DevelopmentAssets) : nameof(Assets);
        yield return new RouteClashes.Answered(Route(name), name == nameof(Assets) ? paths.Assets : paths.DevelopmentAssets, Subtree: true);
    }

    /// <summary>Why <paramref name="path"/> isn't a literal path of the web's own, null when it is: as every path Levee maps (<see cref="AppPaths"/>).</summary>
    internal static string? Problem(string? path) => AppPaths.Problem(path);

    private static (string Name, string? Path)[] All(LeveeWebPaths paths) =>
    [
        (nameof(SignIn), paths.SignIn), (nameof(SignInAgain), paths.SignInAgain), (nameof(SignOut), paths.SignOut), (nameof(Continue), paths.Continue),
        (nameof(Guest), paths.Guest), (nameof(LiveRecheck), paths.LiveRecheck), (nameof(Assets), paths.Assets),
        (nameof(DevelopmentAssets), paths.DevelopmentAssets),
    ];

    private static (string Name, string Path)[] Callbacks(IServiceProvider services)
    {
        if (services.GetService<LeveeSignInOptions>() is null)
        {
            return [];
        }
        try
        {
            var oidc = services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);
            return [.. new[] { (Name: nameof(oidc.CallbackPath), Path: oidc.CallbackPath), (Name: nameof(oidc.SignedOutCallbackPath), Path: oidc.SignedOutCallbackPath),
                (Name: nameof(oidc.RemoteSignOutPath), Path: oidc.RemoteSignOutPath) }.Where(p => p.Path.HasValue).Select(p => (p.Name, p.Path.Value!))];
        }
        catch (InvalidOperationException)
        {
            // Options the handler refuses (an http provider outside Development) refuse the first sign-in, as they always have.
            return [];
        }
    }
}
