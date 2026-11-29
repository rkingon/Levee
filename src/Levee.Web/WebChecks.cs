namespace Levee.Web;

/// <summary>What a web refuses as it starts: Vite's build missing in production, or what running Vite needs in development.</summary>
internal static class WebChecks
{
    private const string Area = "Webs";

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

    public static readonly StartupCheck InstallFailed = new(Area,
        "{0} in {1} exited with {2}, so the web's Vite has no packages to run (its output is in the host's log above). Fix: run it "
        + "yourself in {1} to see why; the lockfile ({3}) is what's installed, so commit the one your package manager wrote.");

    public static readonly StartupCheck ViteNotInstalled = new(Area,
        "{0} has no node_modules/vite after its install, so the web's Vite can't run. Fix: add vite to ui/package.json's "
        + "devDependencies (npm install -D vite) and commit the lockfile.");

    public static readonly StartupCheck ViteExited = new(Area,
        "The web's Vite exited with {0} before it listened on {1} (its output is in the host's log above). Fix: run "
        + "node node_modules/vite/bin/vite.js in {2} to see why; a port in use is LeveeWebOptions.VitePort, 0 for a free one.");

    public static readonly StartupCheck ViteSlow = new(Area,
        "The web's Vite didn't listen on {0} within {1}. Fix: see its output in the host's log above; a first install or a cold "
        + "dependency optimization can take longer, which LeveeWebOptions.ViteStartTimeout allows.");
}
