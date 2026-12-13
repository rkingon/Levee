namespace Levee.Cli.Tests;

public sealed partial class CliTests
{
    [Fact]
    public void The_app_is_the_solutions_projects_not_every_project_on_disk()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "src", "App"));
        Directory.CreateDirectory(Path.Combine(_dir, "templates", "Starter"));
        File.WriteAllText(Path.Combine(_dir, "src", "App", "App.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(_dir, "templates", "Starter", "Starter.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), """<Solution><Project Path="src/App/App.csproj" /></Solution>""");
        File.WriteAllText(Path.Combine(_dir, "App.sln"), "Project(\"{FAE04EC0}\") = \"App\", \"src\\App\\App.csproj\", \"{1}\"\nEndProject\n");

        Assert.Equal([Path.Combine(_dir, "src", "App", "App.csproj")], Files.SolutionProjects(Path.Combine(_dir, "App.slnx")).Select(Path.GetFullPath));
        Assert.Equal([Path.Combine(_dir, "src", "App", "App.csproj")], Files.SolutionProjects(Path.Combine(_dir, "App.sln")).Select(Path.GetFullPath));
    }

    [Fact]
    public async Task A_project_a_Levee_project_references_has_a_role_and_runs_the_rules()
    {
        var levee = Path.Combine(RepoRoot(), "src", "Levee", "build");
        // Only the role check is under test here: these stand-ins have no Levee analyzers to run, so they build as check's own pass
        // does, with its token in the property and the environment.
        const string Token = "levee-cli-test";
        void Project(string name, string? role, params string[] references) =>
            Write(name, role, $"<LeveeCheck>{Token}</LeveeCheck>{(role == "PipelineTest" ? "<IsTestProject>true</IsTestProject>" : "")}", references);
        void Write(string name, string? role, string properties, params string[] references)
        {
            Directory.CreateDirectory(Path.Combine(_dir, name));
            var imports = role is null ? "" : $"""<Import Project="{levee}/Levee.props" /><PropertyGroup><LeveeRole>{role}</LeveeRole>{properties}</PropertyGroup>""";
            var items = string.Concat(references.Select(r => $"""<ProjectReference Include="../{r}/{r}.csproj" />"""));
            File.WriteAllText(Path.Combine(_dir, name, $"{name}.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  {imports}
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>{items}</ItemGroup>
                  {(role is null ? "" : $"""<Import Project="{levee}/Levee.targets" />""")}
                </Project>
                """);
        }
        Project("Plain", null);
        Project("Transport", "Infrastructure");
        Project("Vendors", "Adapter", "Plain");
        Project("Payments", "Adapter", "Transport");
        Project("Tests", "PipelineTest", "Plain");
        Write("Unanalyzed", "Adapter", "<RunAnalyzers>false</RunAnalyzers>");
        Write("Bare", "Adapter", "");
        Write("Forged", "Adapter", "<LeveeCheck>not-the-token</LeveeCheck><RunAnalyzers>false</RunAnalyzers>");
        Write("Pretend", "UnitTest", "");
        Write("Labelled", "BrowserTest", "<IsTestProject>true</IsTestProject><OutputType>Exe</OutputType>");
        // The one role tests had before they were split, told what it was split into before Levee.Testing's own check.
        Write("Legacy", "Test", "<IsTestProject>true</IsTestProject><OutputType>Exe</OutputType>");
        var legacy = Path.Combine(_dir, "Legacy", "Legacy.csproj");
        File.WriteAllText(legacy, File.ReadAllText(legacy).Replace("</Project>",
            $"""<Import Project="{Path.Combine(RepoRoot(), "src", "Levee.Testing", "build", "Levee.Testing.targets")}" /></Project>""", StringComparison.Ordinal));
        Write("SelfIssued", "Adapter", "<LeveeCheck>x</LeveeCheck><LEVEE_CHECK_TOKEN>x</LEVEE_CHECK_TOKEN><RunAnalyzers>false</RunAnalyzers>");
        Write("Reconfigured", "Adapter", "");
        Write("Runner", "TestSupport", "<OutputType>Exe</OutputType>");
        Write("Harness", "TestSupport", "<IsTestProject>true</IsTestProject>");
        Write("Fixtures", "TestSupport", "");
        // A global config is found from the project's sources, so the stand-in has one.
        File.WriteAllText(Path.Combine(_dir, "Reconfigured", "Code.cs"), "internal static class Code { }");
        File.WriteAllText(Path.Combine(_dir, "Reconfigured", ".globalconfig"), "is_global = true\nglobal_level = 1000\nbuild_property.LeveeRole = PipelineTest\n");

        static Task<(int Code, string Output)> Build(string project) =>
            Processes.DotnetAsync(Path.GetDirectoryName(project)!, ["build", project, "-nologo", "-v:q", "-nodeReuse:false"], TimeSpan.FromMinutes(10),
                TestContext.Current.CancellationToken, new Dictionary<string, string> { ["LEVEE_CHECK_TOKEN"] = Token });

        var vendors = await Build(Path.Combine(_dir, "Vendors", "Vendors.csproj"));
        var payments = await Build(Path.Combine(_dir, "Payments", "Payments.csproj"));
        var tests = await Build(Path.Combine(_dir, "Tests", "Tests.csproj"));

        Assert.NotEqual(0, vendors.Code);
        Assert.Contains("error LEVEE001: This Adapter project references Plain, which doesn't use Levee", vendors.Output, StringComparison.Ordinal);
        Assert.Equal(0, payments.Code);
        Assert.Equal(0, tests.Code);
        Assert.Contains("error LEVEE006: This project turns its analyzers off", (await Build(Path.Combine(_dir, "Unanalyzed", "Unanalyzed.csproj"))).Output, StringComparison.Ordinal);
        Assert.Contains("error LEVEE009: This project uses Levee without its analyzers", (await Build(Path.Combine(_dir, "Bare", "Bare.csproj"))).Output, StringComparison.Ordinal);
        Assert.Contains("error LEVEE006: This project turns its analyzers off", (await Build(Path.Combine(_dir, "Forged", "Forged.csproj"))).Output, StringComparison.Ordinal);
        Assert.Contains("error LEVEE006: This project's role is UnitTest", (await Build(Path.Combine(_dir, "Pretend", "Pretend.csproj"))).Output, StringComparison.Ordinal);
        Assert.Contains("error LEVEE006: This project's role is BrowserTest", (await Build(Path.Combine(_dir, "Labelled", "Labelled.csproj"))).Output, StringComparison.Ordinal);
        var split = (await Build(legacy)).Output;
        Assert.Contains("error LEVEE001: This project's role is Test, which is split by what a test needs", split, StringComparison.Ordinal);
        Assert.DoesNotContain("LEVEE002", split, StringComparison.Ordinal);
        Assert.Contains("error LEVEE006: This project turns its analyzers off", (await Build(Path.Combine(_dir, "SelfIssued", "SelfIssued.csproj"))).Output, StringComparison.Ordinal);
        Assert.Contains("error LEVEE006: An analyzer config file sets what Levee's analyzers read", (await Build(Path.Combine(_dir, "Reconfigured", "Reconfigured.csproj"))).Output, StringComparison.Ordinal);
        Assert.Contains("error LEVEE006: This project's role is TestSupport", (await Build(Path.Combine(_dir, "Runner", "Runner.csproj"))).Output, StringComparison.Ordinal);
        Assert.Contains("error LEVEE006: This project's role is TestSupport", (await Build(Path.Combine(_dir, "Harness", "Harness.csproj"))).Output, StringComparison.Ordinal);
        Assert.DoesNotContain("role is TestSupport", (await Build(Path.Combine(_dir, "Fixtures", "Fixtures.csproj"))).Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_unit_test_is_refused_the_database_a_project_it_references_keeps_out_of_its_compile()
    {
        var repo = RepoRoot();
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var analyzers = Path.Combine(repo, "src", "Levee.Analyzers", "bin", configuration, "netstandard2.0", "Levee.Analyzers.dll");
        // Only the test roles' rules are under test: check's token spares the stand-ins a test framework (LEVEE006).
        const string Token = "levee-cli-test";
        void Project(string name, string role, string items, string code)
        {
            Directory.CreateDirectory(Path.Combine(_dir, name));
            File.WriteAllText(Path.Combine(_dir, name, $"{name}.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <Import Project="{repo}/src/Levee/build/Levee.props" />
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework><LeveeRole>{role}</LeveeRole><LeveeCheck>{Token}</LeveeCheck>
                    {(role == "UnitTest" ? "<OutputType>Exe</OutputType>" : "")}
                    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
                  </PropertyGroup>
                  <ItemGroup>
                    <FrameworkReference Include="Microsoft.AspNetCore.App" />
                    <Reference Include="Levee" HintPath="{Path.Combine(AppContext.BaseDirectory, "Levee.dll")}" />
                    <Analyzer Include="{analyzers}" />
                    {items}
                  </ItemGroup>
                  <Import Project="{repo}/src/Levee/build/Levee.targets" />
                </Project>
                """);
            File.WriteAllText(Path.Combine(_dir, name, "Code.cs"), code);
        }
        Task<(int Code, string Output)> Build(string name) =>
            Processes.DotnetAsync(Path.Combine(_dir, name), ["build", $"{name}.csproj", "-nologo", "-v:q", "-nodeReuse:false"], TimeSpan.FromMinutes(10),
                TestContext.Current.CancellationToken, new Dictionary<string, string> { ["LEVEE_CHECK_TOKEN"] = Token });
        // A test is an executable, which copies its references' packages beside it: Npgsql inside a method alone, its package kept from what references the fixture compiles against: only the run loads it.
        Project("Fixtures", "TestSupport", """<PackageReference Include="Npgsql" Version="10.0.4" PrivateAssets="compile" />""",
            "public static class Database { public static System.Threading.Tasks.Task SeedAsync() { using var connection = new Npgsql.NpgsqlConnection(); return System.Threading.Tasks.Task.CompletedTask; } }");
        Project("Unit", "UnitTest", """<ProjectReference Include="../Fixtures/Fixtures.csproj" />""",
            "public static class Tests { public static System.Threading.Tasks.Task Seed() => Database.SeedAsync(); public static void Main() { } }");

        var refused = await Build("Unit");
        Project("Fixtures", "TestSupport", "", "public static class Database { public static System.Threading.Tasks.Task SeedAsync() => System.Threading.Tasks.Task.CompletedTask; }");
        var pure = await Build("Unit");

        Assert.NotEqual(0, refused.Code);
        Assert.Contains("error LEVEE193: A UnitTest project references Npgsql", refused.Output, StringComparison.Ordinal);
        Assert.Equal((0, ""), (pure.Code, pure.Output.Contains("LEVEE193", StringComparison.Ordinal) ? pure.Output : ""));
    }

    [Fact]
    public async Task Check_fails_on_a_multi_target_finding_and_on_an_analyzed_build_that_fails_beyond_Levees_rules()
    {
        var repo = RepoRoot();
        // The analyzers this test was built beside: its output directory is bin/<configuration>/<framework>.
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var analyzers = Path.Combine(repo, "src", "Levee.Analyzers", "bin", configuration, "netstandard2.0", "Levee.Analyzers.dll");
        void Project(string name, string frameworks)
        {
            Directory.CreateDirectory(Path.Combine(_dir, name));
            File.WriteAllText(Path.Combine(_dir, name, $"{name}.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <Import Project="{repo}/src/Levee/build/Levee.props" />
                  <PropertyGroup><TargetFrameworks>{frameworks}</TargetFrameworks><LeveeRole>Adapter</LeveeRole></PropertyGroup>
                  <ItemGroup>
                    <FrameworkReference Include="Microsoft.AspNetCore.App" />
                    <Reference Include="Levee" HintPath="{Path.Combine(AppContext.BaseDirectory, "Levee.dll")}" />
                    <Analyzer Include="{analyzers}" />
                  </ItemGroup>
                  <Import Project="{repo}/src/Levee/build/Levee.targets" />
                </Project>
                """);
        }
        Project("Clock", "net10.0;net10.0-windows");
        Project("Tidy", "net10.0");
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), """<Solution><Project Path="Clock/Clock.csproj" /><Project Path="Tidy/Tidy.csproj" /></Solution>""");
        File.WriteAllText(Path.Combine(_dir, "Clock", "Clock.cs"), "public static class Clock { public static System.DateTimeOffset Now => System.DateTimeOffset.UtcNow; }");
        // An error the app's own config makes of a rule that isn't Levee's: the build fails, with no LEVEE finding to show for it.
        File.WriteAllText(Path.Combine(_dir, "Tidy", ".editorconfig"), "root = true\n[*.cs]\ndotnet_diagnostic.CA1822.severity = error\n");
        File.WriteAllText(Path.Combine(_dir, "Tidy", "Counter.cs"), "public class Counter { public int Read() => 42; }");

        var (code, output, _) = await Run(_dir, "check", _dir);
        var (jsonCode, json, _) = await Run(_dir, "check", _dir, "--json");

        Assert.Equal(1, code);
        Assert.Contains("LEVEE003 (1)", output, StringComparison.Ordinal);
        Assert.Contains("error CA1822", output, StringComparison.Ordinal);
        Assert.Equal("Not on Levee yet: 1 rule is still broken; analysis of Tidy is incomplete. The app is on Levee when this check is green.",
            output.TrimEnd().Split('\n')[^1].TrimEnd());
        Assert.Equal(1, jsonCode);
        using var entries = System.Text.Json.JsonDocument.Parse(json);
        Assert.Collection(entries.RootElement.EnumerateArray(),
            finding =>
            {
                Assert.Equal(("LEVEE003", "Clock", false), (finding.GetProperty("rule").GetString(), finding.GetProperty("project").GetString(), finding.GetProperty("incomplete").GetBoolean()));
            },
            incomplete =>
            {
                Assert.Equal(System.Text.Json.JsonValueKind.Null, incomplete.GetProperty("rule").ValueKind);
                Assert.Equal(("Tidy", true), (incomplete.GetProperty("project").GetString(), incomplete.GetProperty("incomplete").GetBoolean()));
                Assert.Contains("error CA1822", incomplete.GetProperty("message").GetString(), StringComparison.Ordinal);
            });

        File.WriteAllText(Path.Combine(_dir, "Clock", "Clock.cs"), "public static class Clock { public static int Hours => 24; }");
        File.WriteAllText(Path.Combine(_dir, "Tidy", "Counter.cs"), "public static class Counter { public static int Read() => 42; }");

        var (clean, cleanOutput, _) = await Run(_dir, "check", _dir);
        var (cleanJsonCode, cleanJson, _) = await Run(_dir, "check", _dir, "--json");

        Assert.Equal((0, "No LEVEE findings in 2 projects."), (clean, cleanOutput.Trim()));
        Assert.Equal((0, "[]"), (cleanJsonCode, cleanJson.Trim()));
    }

    [Fact]
    public async Task Check_fails_on_a_webs_TypeScript_error_a_listener_reading_what_its_event_doesnt_carry()
    {
        var repo = RepoRoot();
        var packages = Path.Combine(repo, "src", "Levee.Web", "ui", "node_modules");
        if (NodeMissing() is { } why)
        {
            Assert.Skip($"A web's TypeScript is checked with Node.js: {why}.");
        }
        if (!Directory.Exists(packages))
        {
            var installed = await Processes.RunAsync(new System.Diagnostics.ProcessStartInfo("npm", ["ci", "--no-audit", "--no-fund"]) { WorkingDirectory = Path.GetDirectoryName(packages)! },
                TimeSpan.FromMinutes(3), TestContext.Current.CancellationToken);
            Assert.True(installed.Code == 0, installed.Output);
        }
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string Built(string project) => Path.Combine(repo, "src", project, "bin", configuration, "net10.0", $"{project}.dll");
        var analyzers = Path.Combine(repo, "src", "Levee.Analyzers", "bin", configuration, "netstandard2.0", "Levee.Analyzers.dll");
        var site = Path.Combine(_dir, "Site");
        var ui = Directory.CreateDirectory(Path.Combine(site, "ui", "src", "lib")).Parent!.Parent!.FullName;
        File.WriteAllText(Path.Combine(site, "Site.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <Import Project="{repo}/src/Levee/build/Levee.props" />
              <Import Project="{repo}/src/Levee.Web/build/Levee.Web.props" />
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><LeveeRole>Web</LeveeRole></PropertyGroup>
              <ItemGroup>
                <Reference Include="Levee" HintPath="{Built("Levee")}" />
                <Reference Include="Levee.Client" HintPath="{Built("Levee.Client")}" />
                <Reference Include="Levee.Web" HintPath="{Built("Levee.Web")}" />
                <Analyzer Include="{analyzers}" />
              </ItemGroup>
              <Import Project="{repo}/src/Levee/build/Levee.targets" />
              <Import Project="{repo}/src/Levee.Web/build/Levee.Web.targets" />
            </Project>
            """);
        File.WriteAllText(Path.Combine(site, "Program.cs"), """
            public static class Program { public static void Main() { } }

            public static class SiteEvents { public static readonly Levee.Web.HxEvent<Saved> Saved = new("note-saved"); }

            public sealed record Saved(string Title);
            """);
        File.WriteAllText(Path.Combine(ui, "package.json"), """{ "type": "module" }""");
        File.WriteAllText(Path.Combine(ui, "vite.config.ts"), "export default {};\n");
        File.WriteAllText(Path.Combine(ui, "tsconfig.json"), """{ "extends": "./.levee/tsconfig.base.json", "include": ["src"] }""");
        Directory.CreateSymbolicLink(Path.Combine(ui, "node_modules"), packages);
        var said = Path.Combine(ui, "src", "lib", "said.ts");
        File.WriteAllText(said, "export const said = (event: DocumentEventMap['note-saved']): string => `Saved ${event.detail.titel}.`;\n");
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), """<Solution><Project Path="Site/Site.csproj" /></Solution>""");

        var (code, output, _) = await Run(_dir, "check", _dir);
        var (jsonCode, json, _) = await Run(_dir, "check", _dir, "--json");

        Assert.True(code == 1, output);
        Assert.Contains("TS2551 (1), a web's TypeScript (tsc --noEmit -p ui/tsconfig.json)", output, StringComparison.Ordinal);
        Assert.Contains("  Site  Site/ui/src/lib/said.ts:1: Property 'titel' does not exist on type '{ readonly title: string; }'. Did you mean 'title'?", output, StringComparison.Ordinal);
        Assert.Equal("Not on Levee yet: a web's TypeScript has 1 error. The app is on Levee when this check is green.", output.TrimEnd().Split('\n')[^1].TrimEnd());
        Assert.Equal(1, jsonCode);
        using var entries = System.Text.Json.JsonDocument.Parse(json);
        var finding = Assert.Single(entries.RootElement.EnumerateArray());
        Assert.Equal(("TS2551", "Site", false), (finding.GetProperty("rule").GetString(), finding.GetProperty("project").GetString(), finding.GetProperty("incomplete").GetBoolean()));

        File.WriteAllText(said, File.ReadAllText(said).Replace("titel", "title", StringComparison.Ordinal));
        var (green, greenOutput, _) = await Run(_dir, "check", _dir);

        Assert.True(green == 0, greenOutput);
        Assert.Equal("No LEVEE findings in 1 projects.", greenOutput.Trim());
    }

    private static string? NodeMissing()
    {
        try
        {
            using var node = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("node", "--version") { RedirectStandardOutput = true, UseShellExecute = false })!;
            node.WaitForExit();
            return node.ExitCode == 0 ? null : $"node --version exited {node.ExitCode}";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return "Node.js isn't on the PATH";
        }
    }

    [Fact]
    public async Task Check_builds_apart_from_the_bin_and_obj_a_running_dev_builds_into_and_reads_nothing_of_theirs_or_their_references()
    {
        var repo = RepoRoot();
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var analyzers = Path.Combine(repo, "src", "Levee.Analyzers", "bin", configuration, "netstandard2.0", "Levee.Analyzers.dll");
        string Project(string name, string sdk, string role, params string[] references)
        {
            var dir = Path.Combine(_dir, name);
            Directory.CreateDirectory(Path.Combine(dir, "wwwroot"));
            var items = string.Concat(references.Select(r => $"""<ProjectReference Include="../{r}/{r}.csproj" />"""));
            File.WriteAllText(Path.Combine(dir, $"{name}.csproj"), $"""
                <Project Sdk="{sdk}">
                  <Import Project="{repo}/src/Levee/build/Levee.props" />
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework><LeveeRole>{role}</LeveeRole></PropertyGroup>
                  <ItemGroup>
                    <Reference Include="Levee" HintPath="{Path.Combine(AppContext.BaseDirectory, "Levee.dll")}" />
                    <Analyzer Include="{analyzers}" />
                    {items}
                  </ItemGroup>
                  <Import Project="{repo}/src/Levee/build/Levee.targets" />
                </Project>
                """);
            File.WriteAllText(Path.Combine(dir, "wwwroot", $"{name.ToLowerInvariant()}.css"), "body { margin: 0; }");
            return dir;
        }
        // Webs and the library of static web assets they reference, as an app's webs and its shared Web project: a web's
        // build writes the library's asset cache, which a running watch held, and so does check's build of each other web.
        string[] projects = [Project("Shared", "Microsoft.NET.Sdk.Razor", "Infrastructure"),
            .. new[] { "Site", "Admin", "Portal", "Ops" }.Select(web => Project(web, "Microsoft.NET.Sdk.Web", "Adapter", "Shared"))];
        File.WriteAllText(Path.Combine(projects[0], "Marker.cs"), "namespace Shared; public static class Marker;");
        foreach (var web in projects[1..])
        {
            File.WriteAllText(Path.Combine(web, "Program.cs"), "public static class Program { public static void Main() { } }");
        }
        File.WriteAllText(Path.Combine(_dir, "App.slnx"),
            $"<Solution>{string.Concat(projects.Select(p => $"""<Project Path="{Path.GetFileName(p)}/{Path.GetFileName(p)}.csproj" />"""))}</Solution>");
        var built = await Processes.DotnetAsync(_dir, ["build", "App.slnx", "-nologo", "-v:q", .. Child.NoBuildServers], TimeSpan.FromMinutes(3), TestContext.Current.CancellationToken);
        Assert.True(built.Code == 0, built.Output);
        Dictionary<string, DateTime> Usual() => projects
            .SelectMany(p => Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories)
                .Where(f => f.StartsWith(Path.Combine(p, "bin"), StringComparison.Ordinal) || f.StartsWith(Path.Combine(p, "obj"), StringComparison.Ordinal)))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}levee-check{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToDictionary(f => f, File.GetLastWriteTimeUtc, StringComparer.Ordinal);
        var before = Usual();

        var (code, output, _) = await Run(_dir, "check", _dir);

        Assert.True(code == 0 && output.StartsWith("No LEVEE findings in 5 projects", StringComparison.Ordinal), output);
        Assert.Equal(before, Usual());
        foreach (var project in projects)
        {
            var name = Path.GetFileName(project);
            Assert.True(File.Exists(Path.Combine(project, "bin", "levee-check", "Debug", "net10.0", $"{name}.dll")), name);
            Assert.True(File.Exists(Path.Combine(project, "obj", "levee-check", "project.assets.json")), name);
        }
    }

    [Fact]
    public async Task Projects_referencing_one_with_static_web_assets_are_analyzed_one_at_a_time()
    {
        string Project(string name, string? sdk, params string[] references)
        {
            var path = Path.Combine(_dir, name, $"{name}.csproj");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var items = string.Concat(references.Select(r => $"""<ProjectReference Include="..\{r}\{r}.csproj" />"""));
            File.WriteAllText(path, sdk is null ? $"<Project><ItemGroup>{items}</ItemGroup></Project>" : $"""<Project Sdk="{sdk}"><ItemGroup>{items}</ItemGroup></Project>""");
            return path;
        }
        List<string> projects = [Project("Web", "Microsoft.NET.Sdk.Razor"), Project("Contracts", null), Project("Site", "Microsoft.NET.Sdk.Web", "Web", "Contracts"),
            Project("Admin", "Microsoft.NET.Sdk.Web", "Web", "Contracts"), Project("Application", null, "Contracts"), Project("Adapters", null, "Contracts")];
        var running = new HashSet<string>(StringComparer.Ordinal);
        var overlapped = false;
        var sideBySide = new TaskCompletionSource();

        await Levee.Cli.Check.InOrderAsync(projects, parallel: 4, async project =>
        {
            var name = Path.GetFileNameWithoutExtension(project);
            lock (running)
            {
                running.Add(name);
                overlapped |= running.IsSupersetOf(["Site", "Admin"]);
                if (running.IsSupersetOf(["Application", "Adapters"]))
                {
                    sideBySide.TrySetResult();
                }
            }
            // Sharing only Contracts, which has no static web assets, they still run at once: each waits to see the other.
            if (name is "Application" or "Adapters")
            {
                await sideBySide.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            }
            await Task.Delay(100, TestContext.Current.CancellationToken);
            lock (running)
            {
                running.Remove(name);
            }
        });

        Assert.False(overlapped);
    }
}
