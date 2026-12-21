namespace Levee.Web;

/// <summary>
/// What a web refuses as it starts (Vite's build missing in production, or what running Vite needs in development), and as
/// it renders (an image the build doesn't have, a region given content it would never show).
/// </summary>
internal static class WebChecks
{
    private const string Area = "Webs";

    public static readonly StartupCheck RotationUndeclared = new(Area,
        "This web keeps its sessions in a store of its own ({0}), over a provider other than Levee.Identity, and hasn't said that the provider, "
        + "asked to revoke a refresh token, ends every refresh token rotated from it: a rotated token a replica received and lost before the "
        + "store kept it would live on, with nothing left to end it. Fix: once the provider's revocation endpoint is confirmed to end a token's "
        + "family (RFC 9700 §4.14.2), or the provider never rotates a refresh token, AddLeveeSignIn(builder.Configuration, o => "
        + "o.ProviderRevokesRotatedTokens = true); a provider that rotates and doesn't can't keep a web's sessions.");

    public static readonly StartupCheck PathNotLocal = new(Area,
        "LeveeWebPaths.{0} is '{1}', which isn't a literal path of the web's own: {2}. Routing, the browser and Levee each read the "
        + "address it names, so it's root-relative, not the root, with no query, fragment, escape, route template, dot segment or "
        + "trailing slash. Fix: name a path of the app's where the web composes, builder.Services.AddLeveeWeb(o => o.Paths.{0} = \"/<your-path>\").");

    public static readonly StartupCheck PathTaken = new(Area,
        "LeveeWebPaths.{0} answers {1}, which {2} answers too, so a request there reaches only one of them, or neither. Fix: move it to a path of its own "
        + "where the web composes, builder.Services.AddLeveeWeb(o => o.Paths.{0} = \"/<your-path>\").");

    public static readonly StartupCheck Uncomposed = new(Area,
        "{0} maps the web's paths in a host that registers none of what it maps, so nothing holds them apart from the app's own "
        + "endpoints as it starts (nor answers what they're for). Fix: register it before the app builds, {1}, and map after.");

    public static readonly StartupCheck CallbackTaken = new(Area,
        "OpenID Connect's {0} is {1}, which the sign-in's handler answers before any endpoint, so {2} never runs. Fix: map the app's at a "
        + "path of its own; the callback is where the provider sends the browser back, the address the web's client is registered with.");

    public static readonly StartupCheck SignInNowhere = new(Area,
        "This web maps no sign-in of its provider's (LeveeWebPaths.SignIn is null) and names no sign-in page of its own "
        + "(LeveeWebPaths.SignInAgain), so a browser whose session ended, or that must sign in to finish moving a guest's work, would have nowhere to go. "
        + "Fix: name the page the web signs people in on where it composes, builder.Services.AddLeveeWeb(o => {{ o.Paths.SignIn = null; "
        + "o.Paths.SignInAgain = \"/<your-sign-in-page>\"; }}); or leave o.Paths.SignIn as it was, the provider's sign-in.");

    public static readonly StartupCheck SignInUnmapped = new(Area,
        "This web registers its sign-in ({0}) and never maps it, so nothing answers the paths it sends a browser to (its sign-in, "
        + "its sign-out, a sign-in's same-site step). Fix: map it after UseAuthentication and UseAuthorization: app.{1}();");

    public static readonly StartupCheck PageMissing = new(Area,
        "{0} answers with the {1} page, which the web doesn't name: a page a person reads is the app's, rendered in its own layout. "
        + "Fix: write it as a component of the web's, @inherits LeveePage<{2}>, saying what its State holds in the app's layout, and "
        + "name it where the web composes, your page's type in place of Your{1}Page: builder.Services.AddLeveeWeb(o => o.Pages.{1}<Your{1}Page>()).");

    public static readonly StartupCheck ManifestMissing = new(Area,
        "This web has no Vite manifest at {0}, so <ViteAssets> has nothing to link and its pages would load without their scripts "
        + "and styles. Fix: publish it with dotnet publish, which runs the web's Vite build (ui/ to wwwroot/dist) through "
        + "Levee.Web's LeveeWebBuildUi target; a deploy that builds elsewhere copies wwwroot/dist, its .vite/manifest.json included.");

    public static readonly StartupCheck EntryMissing = new(Area,
        "The web's Vite manifest ({0}) has no {1}, an entry <ViteAssets> links on every page. Fix: keep the web's entries where "
        + "levee() builds them, ui/src/main.ts and ui/src/main.css, and publish again.");

    public static readonly StartupCheck AssetMissing = new(Area,
        "The web's Vite manifest ({0}) links {1}, which isn't in {2}: a page would ask for it and get a 404. Fix: deploy "
        + "wwwroot/dist whole, as the publish that wrote the manifest built it.");

    public static readonly StartupCheck ImageMissing = new(Area,
        "A component this web renders shows {0}, an image beside it, which isn't in the web's built images ({1}): a page "
        + "showing it would fail. Fix: publish the web again with dotnet publish, whose Vite build makes every component "
        + "image of the web and the Web projects it references; a deploy that builds elsewhere builds from the same commit and "
        + "copies wwwroot/dist whole, its .vite/images.json included.");

    public static readonly RunTimeCheck ImageNotBuilt = new(Area,
        "<Picture> is given {0}, which isn't in the web's built images ({1}), so it has no file to show. Fix: publish the web "
        + "again with dotnet publish, whose Vite build makes every component image of the web and the Web projects it "
        + "references, and deploy wwwroot/dist whole; an image is named only by its component's generated member "
        + "(<YourComponent>.Images.<YourImage>), never made by hand.");

    public static readonly RunTimeCheck RegionRenderedWithContent = new(Area,
        "<HxRegion> showing {0} is given Rendered and content: its first paint is its fragment, rendered with the page, so the "
        + "content would never show. Fix: give it no content, <HxRegion Get=\"@<YourFragment>.For(<YourRouteValues>)\" Rendered=\"true\" />; "
        + "or drop Rendered, and the content is its first paint; LEVEE179 refuses this in the build.");

    public static readonly StartupCheck UiMissing = new(Area,
        "This web runs in Development, where the host runs its Vite, but {0} has no package.json. Fix: the web's Vite project is "
        + "ui/ beside its project file (package.json, its lockfile, vite.config.ts with levee() from ./.levee/vite.js, src/main.ts "
        + "and src/main.css), or set LeveeWebOptions.Ui to where it is; LeveeWebOptions.RunVite = false runs it yourself.");

    public static readonly StartupCheck NodeMissing = new(Area,
        "This web runs its Vite with Node.js, which isn't on the PATH the host runs with ({0}). Fix: install Node.js 22 LTS "
        + "(https://nodejs.org) and start dotnet watch from a shell that finds node; Vite needs Node.js 20.19 or 22.12 and later.");

    public static readonly StartupCheck NodeTooOld = new(Area,
        "This web runs its Vite with Node.js {0}, older than Vite supports. Fix: install Node.js 22 LTS (https://nodejs.org); "
        + "Vite needs Node.js 20.19 or 22.12 and later.");

    public static readonly StartupCheck PnpmMissing = new(Area,
        "This web's packages are pnpm's ({0}), and neither pnpm nor corepack, which provides it, is on the PATH the host runs "
        + "with, so its Vite can't be installed. Fix: run corepack enable (corepack ships with Node.js 22 and 24; npm install -g "
        + "corepack adds it to a later one), or install pnpm 10 (npm install -g pnpm@10), then start dotnet watch again.");

    public static readonly StartupCheck InstallFailed = new(Area,
        "{0} in {1} exited with {2}, so the web's Vite has no packages to run (its output is in the host's log above). Fix: run it "
        + "yourself in {1} to see why; the lockfile ({3}) is what's installed, so commit the one it writes.");

    public static readonly StartupCheck ViteNotInstalled = new(Area,
        "{0} has no node_modules/vite after its install, so the web's Vite can't run. Fix: add vite to ui/package.json's "
        + "devDependencies ({1} add -D vite in ui/) and commit the lockfile.");

    public static readonly StartupCheck ViteExited = new(Area,
        "The web's Vite exited with {0} before it listened on {1} (its output is in the host's log above). Fix: run "
        + "node {3} in {2} to see why; a port in use is LeveeWebOptions.VitePort, 0 for a free one.");

    public static readonly StartupCheck ViteSlow = new(Area,
        "The web's Vite didn't listen on {0} within {1}. Fix: see its output in the host's log above; a first install or a cold "
        + "dependency optimization can take longer, which LeveeWebOptions.ViteStartTimeout allows.");

    public static readonly StartupCheck FragmentUnbound = new(Area,
        "{0} is a fragment ([Fragment(\"{1}\")]) whose route names {{{2}}}, but the component {3}, so MapLeveeWeb can't render it. "
        + "Fix: declare it on the component, by that name, as a type a route carries (text, a number, a Guid, a date, a value object "
        + "that parses, IParsable<T>): [Parameter] public string Team {{ get; set; }} = \"\"; LEVEE035 refuses this in the build.");

    public static readonly StartupCheck FragmentRouteRefused = new(Area,
        "{0} is a fragment ([Fragment(\"{1}\")]) whose route ASP.NET's routing refuses, so MapLeveeWeb can't map it: {2} Fix: write "
        + "it as routing reads it, literal segments and {{name}} or {{name:constraint}} ones, each constraint one routing knows (int, guid, "
        + "alpha, min(1), length(1,64), regex(...) of a pattern .NET's Regex parses) given the arguments it takes, or your own registered before builder.Build(), "
        + "its type in place of YourConstraint: builder.Services.Configure<RouteOptions>(o => o.SetParameterPolicy<YourConstraint>(\"<your-name>\")).");

    public static readonly StartupCheck FragmentFieldUnbound = new(Area,
        "{0} is a post fragment ([Fragment(\"{1}\", Method = FragmentMethod.Post)]) whose [Parameter] {2} is a {3}, which no field of a form "
        + "binds, so it's never set, whatever the form posts. Fix: declare it as a type a field carries (text, a type that parses, IParsable<T>, "
        + "a Nullable<T> of one, or a T[], IReadOnlyList<T>, IReadOnlyCollection<T> or IEnumerable<T> of one): [Parameter] public string? {2} {{ get; set; }}; "
        + "what isn't the form's (child content, a setting of the page) goes on the component that renders the form. LEVEE158 refuses this in the build.");

    public static readonly StartupCheck ConsentBeginNotAConsent = new(Area,
        "The consent's begin at {0} returns {1}, and a begin answers the operation that begins the consent, which the web sends as the signed-in caller. "
        + "Fix: return the connect operation from what the route binds, your page's type in place of YourFormPage: app.MapLeveeConsent<YourFormPage>(\"{0}\", (string <yourKey>) => new <YourConnect>(<yourKey>), "
        + "\"<your-callback>\", callback => new <YourFinish>(callback)), its operation answering OAuthConsentRequest.");

    public static readonly StartupCheck ConsentNoAntiforgery = new(Area,
        "A consent's callback is mapped at {0}, and its begin is a form's POST checked by antiforgery, which isn't registered here. "
        + "Fix: compose the web before it maps, your page's type in place of YourConsentRefusedPage: builder.Services.AddLeveeWeb(o => o.Pages.ConsentRefused<YourConsentRefusedPage>()), which registers it.");

    public static readonly StartupCheck ConsentCallbackNotLiteral = new(Area,
        "A consent's callback is mapped at {0}, which isn't a literal path, and the begin holds the vendor's redirect URI to the very path its callback answers. "
        + "Fix: one literal path for each provider's callback, under a literal prefix, the path its redirect URI names, your page's type in place of YourFormPage: app.MapLeveeConsent<YourFormPage>(\"<your-form-path>\", "
        + "(string <yourKey>) => new <YourConnect>(<yourKey>), \"/<your-provider>/callback\", callback => new <YourFinish>(callback)).");

    public static readonly StartupCheck ConsentCallbackTwice = new(Area,
        "Two consents map their callback at {0}, so the vendor's return would reach one of them, or neither. "
        + "Fix: one MapLeveeConsent for each callback, every other form that begins it added to it, your page's type in place of YourFormPage and the other's in place of YourOtherFormPage: app.MapLeveeConsent<YourFormPage>(\"<your-form-path>\", (string <yourKey>) => new <YourConnect>(<yourKey>), \"{0}\", callback => new <YourFinish>(callback))"
        + ".Form<YourOtherFormPage>(\"<your-other-form-path>\", (string <yourKey>) => new <YourConnect>(<yourKey>)).");
}
