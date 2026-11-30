namespace Levee.Web.Tests;

/// <summary>
/// Levee's Vite plugin and its rules, tested by Node's own runner (src/Levee.Web/ui/test), run here so CI runs them; and the
/// same rules held by a web's dotnet build. One class, so the plugin's packages are installed once, before either runs.
/// </summary>
public sealed class PluginTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string Ui = Repo.Path("src", "Levee.Web", "ui");

    private static async Task InstalledAsync()
    {
        if (NodeRun.Missing is { } why)
        {
            Assert.Skip($"Levee's Vite plugin is tested with Node.js: {why}.");
        }
        if (!Directory.Exists(Path.Combine(Ui, "node_modules")))
        {
            var (installed, log) = await NodeRun.RunAsync("npm", ["ci", "--no-audit", "--no-fund"], Ui, Ct);
            Assert.True(installed == 0, log);
        }
    }

    [Fact]
    public async Task The_plugins_own_tests_pass()
    {
        await InstalledAsync();

        // Named, so a Node whose default pattern takes every file under test/ doesn't run the fixtures' scripts as tests.
        var (exit, output) = await NodeRun.RunAsync("node", ["--test", "test/*.test.js"], Ui, Ct);

        Assert.True(exit == 0, output);
    }

    [Fact]
    public async Task A_webs_build_holds_its_scripts_to_the_rules_says_when_they_didnt_run_and_runs_them_again_only_for_a_change()
    {
        await InstalledAsync();
        var web = Directory.CreateTempSubdirectory("levee-web-checks-");
        try
        {
            File.WriteAllText(Path.Combine(web.FullName, "Web.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <Import Project="{Repo.Path("src", "Levee.Web", "build", "Levee.Web.props")}" />
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <Import Project="{Repo.Path("src", "Levee.Web", "build", "Levee.Web.targets")}" />
                </Project>
                """);
            var ui = Directory.CreateDirectory(Path.Combine(web.FullName, "ui", "src", "elements")).Parent!.Parent!.FullName;
            File.WriteAllText(Path.Combine(ui, "package.json"), """{ "type": "module" }""");
            File.WriteAllText(Path.Combine(ui, "vite.config.ts"), "export default {};\n");
            File.WriteAllText(Path.Combine(ui, "tsconfig.json"), """{ "extends": "./.levee/tsconfig.base.json", "include": ["src"] }""");
            var element = Path.Combine(ui, "src", "elements", "x-load.ts");
            File.WriteAllText(element, """
                import { LeveeElement } from 'levee';

                export default class XLoad extends LeveeElement {
                  protected connected(): void {
                    const get = globalThis.fetch;
                    void get('/a');
                  }
                }

                """);
            // The compiler's own errors are reported beside the scripts': a script's rule doesn't stop the build short.
            File.WriteAllText(Path.Combine(web.FullName, "Wrong.cs"), "internal static class Wrong { internal static int A() => \"a\"; }\n");
            var stamp = Path.Combine(web.FullName, "obj", "Debug", "net10.0", "levee-web-scripts.checked");

            var (_, uninstalled) = await BuildAsync(web.FullName);
            Assert.Contains("warning LeveeWebScripts: This web's script rules (LEVEE026, LEVEE028 to LEVEE033) didn't run: its packages aren't installed", uninstalled, StringComparison.Ordinal);

            Directory.CreateSymbolicLink(Path.Combine(ui, "node_modules"), Path.Combine(Ui, "node_modules"));
            var (failed, refused) = await BuildAsync(web.FullName);
            Assert.NotEqual(0, failed);
            Assert.Matches(@"x-load\.ts\(6,10\): error LEVEE032: ui/src/elements/x-load\.ts calls fetch", refused);
            Assert.Contains("error CS0029", refused, StringComparison.Ordinal);
            Assert.False(File.Exists(stamp));

            File.Delete(Path.Combine(web.FullName, "Wrong.cs"));
            File.WriteAllText(element, File.ReadAllText(element).Replace("const get = globalThis.fetch;\n    void get('/a');", "this.textContent = 'a';", StringComparison.Ordinal));
            var (passed, built) = await BuildAsync(web.FullName);
            Assert.True(passed == 0, built);
            Assert.True(File.Exists(stamp), built);

            var (_, again) = await BuildAsync(web.FullName, "-v:d");
            Assert.Contains("Skipping target \"LeveeWebCheckScripts\" because all output files are up-to-date", again, StringComparison.Ordinal);

            // No Node.js where the build runs: said, never silent.
            if (OperatingSystem.IsWindows())
            {
                return;
            }
            var dotnet = Path.GetDirectoryName(new FileInfo(Dotnet()).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? Dotnet())!;
            string[] path = [dotnet, "/usr/bin", "/bin"];
            if (path.Any(dir => File.Exists(Path.Combine(dir, "node"))))
            {
                Assert.Skip($"node is beside dotnet ({dotnet}), so a build without it can't be made here.");
            }
            File.SetLastWriteTimeUtc(element, DateTime.UtcNow);
            var (_, nodeless) = await NodeRun.RunAsync(Dotnet(), ["build", web.FullName, "-nologo", "-v:m", "--disable-build-servers"], web.FullName, Ct,
                new Dictionary<string, string> { ["PATH"] = string.Join(Path.PathSeparator, path) });
            Assert.Contains("warning LeveeWebScripts: This web's script rules (LEVEE026, LEVEE028 to LEVEE033) didn't run: they run on Node.js, which isn't on the PATH", nodeless, StringComparison.Ordinal);
        }
        finally
        {
            web.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_webs_build_typechecks_its_scripts_says_when_it_didnt_and_checks_again_only_for_a_change()
    {
        await InstalledAsync();
        var web = Directory.CreateTempSubdirectory("levee-web-types-");
        try
        {
            File.WriteAllText(Path.Combine(web.FullName, "Web.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <Import Project="{Repo.Path("src", "Levee.Web", "build", "Levee.Web.props")}" />
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <Import Project="{Repo.Path("src", "Levee.Web", "build", "Levee.Web.targets")}" />
                </Project>
                """);
            var ui = Directory.CreateDirectory(Path.Combine(web.FullName, "ui", "src", "elements")).Parent!.Parent!.FullName;
            File.WriteAllText(Path.Combine(ui, "package.json"), """{ "type": "module" }""");
            File.WriteAllText(Path.Combine(ui, "vite.config.ts"), "export default {};\n");
            Directory.CreateSymbolicLink(Path.Combine(ui, "node_modules"), Path.Combine(Ui, "node_modules"));
            var element = Path.Combine(ui, "src", "elements", "x-toast.ts");
            File.WriteAllText(element, """
                import { LeveeElement } from 'levee';

                export default class XToast extends LeveeElement {
                  protected connected(): void {
                    this.on(document, 'levee:toast', (event) => {
                      this.textContent = event.detail.mesage;
                    });
                  }
                }

                """);
            var stamp = Path.Combine(web.FullName, "obj", "Debug", "net10.0", "levee-web-types.checked");

            var (_, untyped) = await BuildAsync(web.FullName);
            Assert.Contains("warning LeveeWebScripts: This web's TypeScript check (tsc --noEmit) didn't run: it has no ui/tsconfig.json. Fix: ", untyped, StringComparison.Ordinal);

            File.WriteAllText(Path.Combine(ui, "tsconfig.json"), """{ "extends": "./.levee/tsconfig.base.json", "include": ["src"] }""");
            var (failed, refused) = await BuildAsync(web.FullName);
            Assert.NotEqual(0, failed);
            // TypeScript's own error, at the file and line, with no LEVEE id: the message is tsc's.
            Assert.Contains($"{element}(6,39): error TS2551: Property 'mesage' does not exist on type 'ToastDetail'. Did you mean 'message'?", refused, StringComparison.Ordinal);
            Assert.False(File.Exists(stamp));

            File.WriteAllText(element, File.ReadAllText(element).Replace("mesage", "message", StringComparison.Ordinal));
            var (passed, built) = await BuildAsync(web.FullName);
            Assert.True(passed == 0, built);
            Assert.DoesNotContain("LeveeWebScripts", built, StringComparison.Ordinal);
            Assert.True(File.Exists(stamp), built);

            var (_, again) = await BuildAsync(web.FullName, "-v:d");
            Assert.Contains("Skipping target \"LeveeWebCheckTypes\" because all output files are up-to-date", again, StringComparison.Ordinal);
        }
        finally
        {
            web.Delete(recursive: true);
        }
    }

    private static Task<(int Exit, string Output)> BuildAsync(string project, string verbosity = "-v:m") =>
        NodeRun.RunAsync("dotnet", ["build", project, "-nologo", verbosity, "--disable-build-servers"], project, Ct);

    private static string Dotnet() =>
        Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host
            : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(dir => Path.Combine(dir, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet")).First(File.Exists);
}
