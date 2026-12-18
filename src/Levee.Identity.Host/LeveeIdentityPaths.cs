namespace Levee.Identity;

/// <summary>
/// Where the provider's endpoints and pages are, each a path of the Host's own under its mount (its request's path base, a
/// proxy's <c>X-Forwarded-Prefix</c>). The defaults are OpenIddict's and ASP.NET Core Identity's. The discovery documents
/// (<c>/.well-known/openid-configuration</c>, <c>/.well-known/oauth-authorization-server</c>) and the protected resources'
/// metadata (<c>/.well-known/oauth-protected-resource</c>) are where their specifications put them, under the mount.
/// </summary>
public sealed class LeveeIdentityPaths
{
    internal LeveeIdentityPaths()
    {
    }

    /// <summary>The authorization endpoint, where a browser is sent to sign in.</summary>
    public string Authorize { get; set; } = "/connect/authorize";

    /// <summary>The token endpoint.</summary>
    public string Token { get; set; } = "/connect/token";

    /// <summary>The end-session endpoint, where a web sends a browser to sign out.</summary>
    public string EndSession { get; set; } = "/connect/endsession";

    /// <summary>The revocation endpoint.</summary>
    public string Revoke { get; set; } = "/connect/revoke";

    /// <summary>The introspection endpoint, where a resource server checks a token.</summary>
    public string Introspect { get; set; } = "/connect/introspect";

    /// <summary>The device authorization endpoint.</summary>
    public string Device { get; set; } = "/connect/device";

    /// <summary>Dynamic client registration (RFC 7591), mapped only where third-party clients may register.</summary>
    public string Register { get; set; } = "/connect/register";

    /// <summary>Where a web merges the guest it holds into whoever signed in on its session, server to server.</summary>
    public string GuestMerge { get; set; } = "/connect/guest/merge";

    /// <summary>Where a web ends a session it holds with no browser at the provider (its guest's, or its first-party sign-in's), server to server.</summary>
    public string GuestEnd { get; set; } = "/connect/guest/end";

    /// <summary>
    /// Where a first-party client's server sends a code to an address and checks it, for a verification of the address it
    /// redeems for a sign-in at the token endpoint: no browser at the provider.
    /// </summary>
    public string Challenge { get; set; } = "/connect/challenge";

    /// <summary>Where a web reads the session it keeps here.</summary>
    public string WebSession { get; set; } = "/connect/web/session";

    /// <summary>Where a web writes the session it keeps here.</summary>
    public string WebSessionWrite { get; set; } = "/connect/web/session/write";

    /// <summary>The signing keys a token is checked with, named in discovery as its <c>jwks_uri</c>.</summary>
    public string Keys { get; set; } = "/.well-known/jwks";

    /// <summary>
    /// Where the sign-in pages are (<c>{Account}/Login</c>, <c>{Account}/Code</c>, a device's approval at
    /// <c>{Account}/Device</c>): every page of the Identity area, an app's own restyled page among them.
    /// </summary>
    public string Account { get; set; } = "/Identity/Account";

    /// <summary>Where a tenant's own provider answers (<c>{External}/{scheme}</c>), each supplied scheme's callback.</summary>
    public string External { get; set; } = "/signin-external";

    /// <summary>
    /// Where Levee's dev provider asks who signs in (<c>{DevSignIn}/{handle}</c>), standing in for an external scheme's
    /// provider under <c>dotnet levee dev</c> in Development alone: a Host deployed as it always is maps nothing here.
    /// </summary>
    public string DevSignIn { get; set; } = "/dev/sign-in";

    /// <summary>A page moved out from under <see cref="Account"/>, each by its name: unset, it's <c>{Account}/{name}</c>.</summary>
    public LeveeIdentityPages Pages { get; } = new();
}

/// <summary>
/// Where a sign-in page is, when it isn't <c>{Account}/{name}</c>: <c>o.Paths.Pages.Login = "/sign-in"</c>. An app's own
/// restyled page (<c>Areas/Identity/Pages/Account/Login.cshtml</c>) is moved with it.
/// </summary>
public sealed class LeveeIdentityPages
{
    internal LeveeIdentityPages()
    {
    }

    public string? Login { get; set; }
    public string? Code { get; set; }
    public string? Register { get; set; }
    public string? Passkeys { get; set; }
    public string? Password { get; set; }
    public string? ExternalLogin { get; set; }
    public string? Logins { get; set; }
    public string? Logout { get; set; }
    public string? Lockout { get; set; }
    public string? AccessDenied { get; set; }
    public string? SignedOut { get; set; }
    public string? Consent { get; set; }
    public string? Consents { get; set; }

    /// <summary>Where staff approve a destructive call their caller asked for.</summary>
    public string? Approvals { get; set; }

    /// <summary>Where staff take a credential a client of theirs asked for.</summary>
    public string? Credentials { get; set; }

    /// <summary>A device's approval, OpenIddict's end-user verification endpoint.</summary>
    public string? Device { get; set; }

    /// <summary>Each page the area has, by its name, where the Host moved it (null where it didn't).</summary>
    internal IReadOnlyList<(string Name, string? Path)> All =>
    [
        (nameof(Login), Login), (nameof(Code), Code), (nameof(Register), Register), (nameof(Passkeys), Passkeys), (nameof(Password), Password),
        (nameof(ExternalLogin), ExternalLogin), (nameof(Logins), Logins), (nameof(Logout), Logout), (nameof(Lockout), Lockout),
        (nameof(AccessDenied), AccessDenied), (nameof(SignedOut), SignedOut), (nameof(Consent), Consent), (nameof(Consents), Consents),
        (nameof(Approvals), Approvals), (nameof(Credentials), Credentials), (nameof(Device), Device),
    ];
}

internal static class IdentityPathChecks
{
    /// <summary>Where the specifications put the documents a client finds the provider by, under its mount: one route each.</summary>
    private static readonly string[] Discovery = ["/.well-known/openid-configuration", "/.well-known/oauth-authorization-server"];

    public static readonly StartupCheck NotAPath = new("Sign-in",
        "Sign-in's o.Paths.{0} is {1}, and {2}: each of the provider's paths is its own route, written from the root of wherever the Host is "
        + "mounted (a proxy's X-Forwarded-Prefix, UsePathBase), so it's under that mount however it's reached. "
        + "Fix: " + HostComposition.SignInWith("o.Paths.{0} = \"/<your-path>\"") + ", or leave it as it was, {3}.");

    public static readonly StartupCheck Overlapping = new("Sign-in",
        "Sign-in's {0} ({1}) meets {2} ({3}): the same route, or one beneath the other, which answers every path beneath it, so one "
        + "would answer the other's requests. Fix: give the one the app set a path of its own, " + HostComposition.SignInWith("{0} = \"/<your-path>\"") + ".");

    public static readonly StartupCheck Shared = new("Sign-in",
        "AddLeveeOperations' o.Paths.{0} ({1}) meets sign-in's {2} ({3}): the same route, or one beneath the other, which answers every path "
        + "beneath it, so one would answer the other's requests. "
        + "Fix: give the one the app set a path of its own, builder.Services.AddLeveeOperations(builder.Configuration, o => o.Paths.{0} = \"/<your-path>\").");

    public static readonly StartupCheck SharedMoved = new("Sign-in",
        "Sign-in's {0} ({1}) meets AddLeveeOperations' o.Paths.{2} ({3}): the same route, or one beneath the other, which answers every path "
        + "beneath it, so one would answer the other's requests. "
        + "Fix: give the one the app set a path of its own, " + HostComposition.SignInWith("{0} = \"/<your-path>\"") + ".");

    public static readonly StartupCheck Taken = new("Sign-in",
        "Sign-in's o.{0} answers {1}, and {2} is mapped there too, on a method both take, so a request there reaches only one of them, or neither (an ambiguous match). "
        + "Fix: give it a path of its own, " + HostComposition.SignInWith("o.{0} = \"/<your-path>\"") + ", or move the app's.");

    public static readonly StartupCheck DocumentTaken = new("Sign-in",
        "{1} is where {0} puts the provider's document, and {2} is mapped there too, so a request there reaches only one of them, or neither (an ambiguous match). Fix: map the app's at a path "
        + "of its own; a client finds the provider by this one.");

    /// <summary>An endpoint the provider maps at <c>o.Paths.</c><paramref name="name"/>, as its metadata.</summary>
    public static LeveeRoute Endpoint(string name) => new((path, theirs) => IdentityPathChecks.Taken.Format("Paths." + name, path, theirs));

    /// <summary>A document at the path <paramref name="specification"/> puts it, as its metadata, asked with <paramref name="values"/> where its route has parameters.</summary>
    public static LeveeRoute Document(string specification, Func<IServiceProvider, IEnumerable<IReadOnlyDictionary<string, string>>>? values = null) =>
        new((path, theirs) => IdentityPathChecks.DocumentTaken.Format(specification, path, theirs), values);

    /// <summary>
    /// What the provider answers before any endpoint, on every method: OpenIddict's endpoints and its discovery documents, and
    /// a tenant's schemes' callbacks, every path beneath theirs.
    /// </summary>
    public static IEnumerable<RouteClashes.Answered> Answered(LeveeIdentityOptions options)
    {
        var paths = options.Paths;
        foreach (var (name, path) in Named(paths).Where(n => n.Name is nameof(paths.Authorize) or nameof(paths.Token) or nameof(paths.EndSession)
            or nameof(paths.Revoke) or nameof(paths.Introspect) or nameof(paths.Device) or nameof(paths.Keys)))
        {
            yield return new(Endpoint(name), path!, Subtree: false);
        }
        yield return new(Document("OpenID Connect Discovery"), Discovery[0], Subtree: false);
        yield return new(Document("RFC 8414"), Discovery[1], Subtree: false);
        if (options.Issuer?.AbsolutePath.TrimEnd('/') is { Length: > 0 } mount)
        {
            yield return new(Document("RFC 8414"), Discovery[1] + mount, Subtree: false);
        }
        if (options.SignIn.Source is not null)
        {
            yield return new(Endpoint(nameof(paths.External)), paths.External, Subtree: true);
        }
    }

    /// <summary>A route the provider answers: one path, or every path beneath it (<see cref="Subtree"/>); a page is one beneath the pages' own.</summary>
    private sealed record Route(string Name, string Path, bool Subtree, bool Page = false);

    public static void Check(LeveeIdentityOptions options)
    {
        var paths = options.Paths;
        var defaults = new LeveeIdentityPaths();
        foreach (var (name, path) in Named(paths))
        {
            if (AppPaths.Problem(path) is { } problem)
            {
                throw new InvalidOperationException(IdentityPathChecks.NotAPath.Format(name, path is null ? "unset" : $"\"{path}\"", problem, Named(defaults).First(d => d.Name == name).Path));
            }
        }
        // The pages' cookies, and the dev provider's, are scoped to the path, which a ; would end.
        foreach (var (name, path, original) in new[] { (nameof(paths.Account), paths.Account, defaults.Account), (nameof(paths.DevSignIn), paths.DevSignIn, defaults.DevSignIn) })
        {
            if (path.Contains(';', StringComparison.Ordinal))
            {
                throw new InvalidOperationException(IdentityPathChecks.NotAPath.Format(name, $"\"{path}\"", "a ; ends it in a cookie's path", original));
            }
        }
        foreach (var (page, path) in paths.Pages.All.Where(p => p.Path is not null))
        {
            if ((AppPaths.Problem(path) ?? (path!.Contains(';', StringComparison.Ordinal) ? "a ; ends it in a cookie's path" : null)) is { } problem)
            {
                throw new InvalidOperationException(IdentityPathChecks.NotAPath.Format("Pages." + page, $"\"{path}\"", problem, $"unset, {paths.Account}/{page}"));
            }
        }
        var routes = Routes(options);
        foreach (var route in routes)
        {
            if (routes.FirstOrDefault(other => !ReferenceEquals(other, route) && Meet(route, other)) is { } other)
            {
                // The Fix names the one the app moved from Levee's default, never the one it left alone.
                var (moved, met) = !Moved(route, paths) && Moved(other, paths) ? (other, route) : (route, other);
                throw new InvalidOperationException(IdentityPathChecks.Overlapping.Format(Label(moved), moved.Path, Label(met), met.Path));
            }
        }
    }

    /// <summary>The Host's own paths (its operations, its probes) against the provider's on the same Host.</summary>
    public static void Beside(LeveeIdentityOptions options, LeveePaths host)
    {
        var provider = Routes(options);
        foreach (var own in new Route[] { new(nameof(host.Operations), host.Operations, Subtree: true), new(nameof(host.Live), host.Live, false), new(nameof(host.Ready), host.Ready, false) })
        {
            if (provider.FirstOrDefault(route => Meet(own, route)) is { } met)
            {
                var hostMoved = own.Path != Default(own.Name);
                throw new InvalidOperationException(!hostMoved && Moved(met, options.Paths)
                    ? IdentityPathChecks.SharedMoved.Format(Label(met), met.Path, own.Name, own.Path)
                    : IdentityPathChecks.Shared.Format(own.Name, own.Path, Label(met), met.Path));
            }
        }
    }

    /// <summary>
    /// The dev provider's page, where it's mapped: it answers <c>{DevSignIn}/{handle}</c> alone, so it meets a route one segment
    /// beneath it, or one whose subtree holds such a route; the path itself, or one deeper, is another's to answer.
    /// </summary>
    public static void Picker(LeveeIdentityOptions options)
    {
        var picker = options.Paths.DevSignIn;
        static bool Beneath(string path, string under) => AppPaths.Within(path, under) && path.Length > under.Length && path.IndexOf('/', under.Length + 1) < 0;
        if (Routes(options).FirstOrDefault(r => Beneath(r.Path, picker) || r.Subtree && AppPaths.Within(picker, r.Path)) is { } met)
        {
            throw new InvalidOperationException(IdentityPathChecks.Overlapping.Format("o.Paths." + nameof(options.Paths.DevSignIn), picker, Label(met), met.Path));
        }
    }

    // Every path the provider answers, as it's composed: its endpoints (registration only where clients register), the pages'
    // own and each page where it is, the callbacks', and the documents', RFC 8414's for an issuer with a path and the protected
    // resources' (every resource's beneath them) only where third parties are taken.
    private static List<Route> Routes(LeveeIdentityOptions options)
    {
        var paths = options.Paths;
        var pages = new SignInPages(paths);
        var unmapped = options.ThirdParty is { Registers: true } ? null : nameof(paths.Register);
        return
        [
            .. Named(paths).Where(n => n.Name is not (nameof(paths.Account) or nameof(paths.External) or nameof(paths.DevSignIn)) && n.Name != unmapped)
                .Select(n => new Route("Paths." + n.Name, n.Path!, false)),
            new("Paths." + nameof(paths.Account), paths.Account, Subtree: true),
            .. options.SignIn.Source is not null ? [new Route("Paths." + nameof(paths.External), paths.External, Subtree: true)] : Array.Empty<Route>(),
            .. paths.Pages.All.Where(p => SignInPages.IsRouted(p.Name, options.SignIn, options.ThirdParty is not null))
                .Select(p => new Route("Paths.Pages." + p.Name, pages.Page(p.Name), false, Page: true)),
            .. Discovery.Select(d => new Route("", d, false)),
            .. options.Issuer?.AbsolutePath.TrimEnd('/') is { Length: > 0 } mount ? [new Route("", Discovery[1] + mount, false)] : Array.Empty<Route>(),
            .. options.ThirdParty is not null ? [new Route("", ThirdParty.ProtectedResource, Subtree: true)] : Array.Empty<Route>(),
        ];
    }

    private static string Default(string name) => name switch
    {
        nameof(LeveePaths.Operations) => new LeveePaths().Operations,
        nameof(LeveePaths.Live) => new LeveePaths().Live,
        _ => new LeveePaths().Ready,
    };

    /// <summary>Whether the Host moved <paramref name="route"/> from Levee's default: a document, where its specification puts it, never is.</summary>
    private static bool Moved(Route route, LeveeIdentityPaths paths)
    {
        var defaults = new LeveeIdentityPaths();
        return route.Name switch
        {
            "" => false,
            _ when route.Name.StartsWith("Paths.Pages.", StringComparison.Ordinal) => paths.Pages.All.Any(p => "Paths.Pages." + p.Name == route.Name && p.Path is not null),
            _ => Named(defaults).FirstOrDefault(d => "Paths." + d.Name == route.Name).Path is { } original && original != route.Path,
        };
    }

    // A page may sit beneath the pages' own path: it's one of them.
    private static bool Meet(Route a, Route b) =>
        string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase)
        || a.Subtree && AppPaths.Within(b.Path, a.Path) && !(b.Page && a.Name == "Paths.Account")
        || b.Subtree && AppPaths.Within(a.Path, b.Path) && !(a.Page && b.Name == "Paths.Account");

    private static string Label(Route route) => route.Name.Length > 0 ? "o." + route.Name : "the specification's document";

    private static List<(string Name, string? Path)> Named(LeveeIdentityPaths paths) =>
    [
        (nameof(paths.Authorize), paths.Authorize), (nameof(paths.Token), paths.Token), (nameof(paths.EndSession), paths.EndSession),
        (nameof(paths.Revoke), paths.Revoke), (nameof(paths.Introspect), paths.Introspect), (nameof(paths.Device), paths.Device),
        (nameof(paths.Register), paths.Register), (nameof(paths.GuestMerge), paths.GuestMerge), (nameof(paths.GuestEnd), paths.GuestEnd),
        (nameof(paths.Challenge), paths.Challenge),
        (nameof(paths.WebSession), paths.WebSession), (nameof(paths.WebSessionWrite), paths.WebSessionWrite), (nameof(paths.Keys), paths.Keys),
        (nameof(paths.Account), paths.Account), (nameof(paths.External), paths.External), (nameof(paths.DevSignIn), paths.DevSignIn),
    ];
}
