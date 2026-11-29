using Levee.Web.Vite;

namespace Levee.Web.Tests;

/// <summary>
/// Which manager installs a web's packages, and where: the host's and the CLI's <see cref="PackageManager"/>, and with
/// Node.js the publish target's <c>ui/packages.js</c>, held to the same answer for each layout.
/// </summary>
public sealed class PackageManagerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-packages-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>The script by a path through a link, as a package restored under macOS's /var (/private/var) is named to Node.</summary>
    private string Script()
    {
        var script = Repo.Path("src", "Levee.Web", "ui", "packages.js");
        if (OperatingSystem.IsWindows())
        {
            return script;
        }
        var linked = Path.Combine(_dir, "packages.js");
        if (!File.Exists(linked))
        {
            File.CreateSymbolicLink(linked, script);
        }
        return linked;
    }

    /// <summary>An app at app/ (its solution there), a web's ui at app/src/Acme.Site/ui, and above the app what isn't its.</summary>
    private string Layout(params string[] files)
    {
        var ui = Path.Combine(_dir, "app", "src", "Acme.Site", "ui");
        Directory.CreateDirectory(ui);
        File.WriteAllText(Path.Combine(_dir, "app", "Acme.slnx"), "<Solution />");
        File.WriteAllText(Path.Combine(ui, "package.json"), "{}");
        foreach (var file in files)
        {
            File.WriteAllText(Path.Combine(_dir, file), "");
        }
        return ui;
    }

    private string Full(string relative) => Path.GetFullPath(Path.Combine(_dir, relative));

    [Theory]
    [InlineData("app/src/Acme.Site/ui/pnpm-lock.yaml", "pnpm", "app/src/Acme.Site/ui")]
    [InlineData("app/src/Acme.Site/ui/package-lock.json", "npm", "app/src/Acme.Site/ui")]
    [InlineData("app/src/Acme.Site/ui/yarn.lock", "yarn", "app/src/Acme.Site/ui")]
    [InlineData("app/pnpm-lock.yaml", "pnpm", "app")]
    [InlineData("app/package-lock.json", "npm", "app")]
    [InlineData("app/yarn.lock", "yarn", "app")]
    public async Task The_nearest_lockfile_up_to_the_apps_root_names_the_manager_and_where_it_installs(string lockfile, string manager, string root)
    {
        var ui = Layout(lockfile);

        var found = PackageManager.Of(ui);

        Assert.Equal((manager, Full(root), Path.GetFileName(lockfile), true), (found.Name, found.Root, found.Lockfile, found.Locked));
        await AssertPackagesJsSays(ui, found);
    }

    [Fact]
    public async Task A_webs_own_lockfile_is_nearer_than_the_workspaces()
    {
        var ui = Layout("app/pnpm-lock.yaml", "app/src/Acme.Site/ui/package-lock.json");

        var found = PackageManager.Of(ui);

        Assert.Equal(("npm", Full("app/src/Acme.Site/ui")), (found.Name, found.Root));
        await AssertPackagesJsSays(ui, found);
    }

    [Fact]
    public async Task A_pnpm_workspace_with_no_lockfile_yet_is_pnpms_at_its_root()
    {
        var ui = Layout("app/pnpm-workspace.yaml");

        var found = PackageManager.Of(ui);

        Assert.Equal(("pnpm", Full("app"), "pnpm-lock.yaml", false), (found.Name, found.Root, found.Lockfile, found.Locked));
        await AssertPackagesJsSays(ui, found);
    }

    [Fact]
    public async Task No_lockfile_is_pnpms_in_ui_and_one_above_the_apps_root_isnt_the_apps()
    {
        var ui = Layout("package-lock.json");

        var found = PackageManager.Of(ui);

        Assert.Equal(("pnpm", Full("app/src/Acme.Site/ui"), "pnpm-lock.yaml", false), (found.Name, found.Root, found.Lockfile, found.Locked));
        await AssertPackagesJsSays(ui, found);
    }

    [Fact]
    public void Development_installs_up_to_what_is_declared_and_a_publish_exactly_the_lockfile()
    {
        var pnpm = PackageManager.Of(Layout("app/pnpm-lock.yaml"));

        Assert.Equal(["install"], PackageManager.Install);
        Assert.Equal(["install", "--frozen-lockfile"], pnpm.FrozenInstall);
        Assert.Equal(["ci"], (pnpm with { Name = "npm" }).FrozenInstall);
        Assert.Equal(["install", "--frozen-lockfile"], (pnpm with { Name = "yarn" }).FrozenInstall);
    }

    [Fact]
    public void Pnpm_runs_as_itself_or_through_corepack_and_neither_is_none()
    {
        var pnpm = PackageManager.Of(Layout("app/pnpm-lock.yaml"));

        Assert.Equal(["pnpm"], pnpm.Command(_ => true));
        Assert.Equal(["corepack", "pnpm"], pnpm.Command(file => file == "corepack"));
        Assert.Null(pnpm.Command(_ => false));
        Assert.Equal(["npm"], (pnpm with { Name = "npm" }).Command(_ => false));
    }

    [Fact]
    public async Task Vite_is_the_webs_own_then_one_hoisted_to_the_workspaces_root_and_none_above_it()
    {
        var ui = Layout("app/package-lock.json");
        var manager = PackageManager.Of(ui);
        Assert.Null(manager.Vite(ui));

        var above = Path.Combine(_dir, "node_modules", "vite", "bin");
        Directory.CreateDirectory(above);
        File.WriteAllText(Path.Combine(above, "vite.js"), "");
        Assert.Null(manager.Vite(ui));

        var hoisted = Path.Combine(_dir, "app", "node_modules", "vite", "bin");
        Directory.CreateDirectory(hoisted);
        File.WriteAllText(Path.Combine(hoisted, "vite.js"), "");
        Assert.Equal(Path.Combine(hoisted, "vite.js"), manager.Vite(ui));
        await AssertPackagesJsFindsVite(ui, Path.Combine(hoisted, "vite.js"));

        var own = Path.Combine(ui, "node_modules", "vite", "bin");
        Directory.CreateDirectory(own);
        File.WriteAllText(Path.Combine(own, "vite.js"), "");
        Assert.Equal(Path.Combine(own, "vite.js"), manager.Vite(ui));
        await AssertPackagesJsFindsVite(ui, Path.Combine(own, "vite.js"));
    }

    private async Task AssertPackagesJsSays(string ui, PackageManager expected)
    {
        if (NodeRun.Missing is not null)
        {
            return;
        }
        var (exit, output) = await NodeRun.RunAsync("node", [Script(), "manager", ui], Repo.Root, TestContext.Current.CancellationToken);
        Assert.True(exit == 0, output);
        Assert.Equal($"{expected.Name}|{expected.Root}|{expected.Lockfile}|{(expected.Locked ? "true" : "false")}", output.Trim());
    }

    private async Task AssertPackagesJsFindsVite(string ui, string vite)
    {
        if (NodeRun.Missing is not null)
        {
            return;
        }
        var (exit, output) = await NodeRun.RunAsync("node", [Script(), "vite", ui], Repo.Root, TestContext.Current.CancellationToken);
        Assert.True(exit == 0, output);
        Assert.Equal(vite, output.Trim());
    }
}
