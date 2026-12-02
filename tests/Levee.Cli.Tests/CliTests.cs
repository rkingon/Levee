using Levee.Cli;
using Microsoft.CodeAnalysis;

namespace Levee.Cli.Tests;

public sealed class CliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-cli-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static async Task<(int Code, string Output, string Error)> Run(string workingDirectory, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await Levee.Cli.Cli.RunAsync(args, output, error, workingDirectory);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task Token_prints_a_Development_token_carrying_each_claim_in_order()
    {
        var (code, output, _) = await Run(_dir, "token", "sub=ada", "tenant=acme:live");

        Assert.Equal(0, code);
        Assert.Equal([new("sub", "ada"), new("tenant", "acme:live")], DevelopmentToken.Read(output.Trim()));
    }

    [Theory]
    [InlineData(new string[0], "takes the claims")]
    [InlineData(new[] { "ada" }, "'ada' isn't a claim")]
    [InlineData(new[] { "sub=ada", "sub=bob" }, "named twice")]
    public async Task Token_refuses_what_isnt_claims_each_named_once(string[] given, string said)
    {
        var (code, _, error) = await Run(_dir, ["token", .. given]);

        Assert.Equal(1, code);
        Assert.Contains(said, error, StringComparison.Ordinal);
    }

    private string Read(params string[] path) => File.ReadAllText(Path.Combine([_dir, .. path]));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Levee.slnx")))
        {
            dir = dir.Parent;
        }
        return dir.FullName;
    }

    [Fact]
    public void Check_takes_the_solutions_projects_not_every_project_on_disk()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "src", "App"));
        Directory.CreateDirectory(Path.Combine(_dir, "templates", "Starter"));
        File.WriteAllText(Path.Combine(_dir, "src", "App", "App.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(_dir, "templates", "Starter", "Starter.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), """<Solution><Project Path="src/App/App.csproj" /></Solution>""");
        File.WriteAllText(Path.Combine(_dir, "App.sln"), "Project(\"{FAE04EC0}\") = \"App\", \"src\\App\\App.csproj\", \"{1}\"\nEndProject\n");

        Assert.Equal([Path.Combine(_dir, "src", "App", "App.csproj")], Check.ProjectsOf(Path.Combine(_dir, "App.slnx")).Select(Path.GetFullPath));
        Assert.Equal([Path.Combine(_dir, "src", "App", "App.csproj")], Check.ProjectsOf(Path.Combine(_dir, "App.sln")).Select(Path.GetFullPath));
    }

    [Fact]
    public async Task A_project_a_Levee_project_references_has_a_role_and_runs_the_rules()
    {
        var levee = Path.Combine(RepoRoot(), "src", "Levee", "build");
        // Only the role check is under test here: these stand-ins have no Levee analyzers to run, so they build as check's own pass
        // does, with its token in the property and the environment.
        const string Token = "levee-cli-test";
        void Project(string name, string? role, params string[] references) =>
            Write(name, role, $"<LeveeCheck>{Token}</LeveeCheck>{(role == "Test" ? "<IsTestProject>true</IsTestProject>" : "")}", references);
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
        Project("Tests", "Test", "Plain");
        Write("Unanalyzed", "Adapter", "<RunAnalyzers>false</RunAnalyzers>");
        Write("Bare", "Adapter", "");
        Write("Forged", "Adapter", "<LeveeCheck>not-the-token</LeveeCheck><RunAnalyzers>false</RunAnalyzers>");
        Write("Pretend", "Test", "");
        Write("Labelled", "Test", "<IsTestProject>true</IsTestProject><OutputType>Exe</OutputType>");
        Write("SelfIssued", "Adapter", "<LeveeCheck>x</LeveeCheck><LEVEE_CHECK_TOKEN>x</LEVEE_CHECK_TOKEN><RunAnalyzers>false</RunAnalyzers>");
        Write("Reconfigured", "Adapter", "");
        Write("Runner", "TestSupport", "<OutputType>Exe</OutputType>");
        Write("Harness", "TestSupport", "<IsTestProject>true</IsTestProject>");
        Write("Fixtures", "TestSupport", "");
        // A global config is found from the project's sources, so the stand-in has one.
        File.WriteAllText(Path.Combine(_dir, "Reconfigured", "Code.cs"), "internal static class Code { }");
        File.WriteAllText(Path.Combine(_dir, "Reconfigured", ".globalconfig"), "is_global = true\nglobal_level = 1000\nbuild_property.LeveeRole = Test\n");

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
        Assert.Contains("error LEVEE006: This project's role is Test", (await Build(Path.Combine(_dir, "Pretend", "Pretend.csproj"))).Output, StringComparison.Ordinal);
        Assert.Contains("error LEVEE006: This project's role is Test", (await Build(Path.Combine(_dir, "Labelled", "Labelled.csproj"))).Output, StringComparison.Ordinal);
        Assert.Contains("error LEVEE006: This project turns its analyzers off", (await Build(Path.Combine(_dir, "SelfIssued", "SelfIssued.csproj"))).Output, StringComparison.Ordinal);
        Assert.Contains("error LEVEE006: An analyzer config file sets what Levee's analyzers read", (await Build(Path.Combine(_dir, "Reconfigured", "Reconfigured.csproj"))).Output, StringComparison.Ordinal);
        Assert.Contains("error LEVEE006: This project's role is TestSupport", (await Build(Path.Combine(_dir, "Runner", "Runner.csproj"))).Output, StringComparison.Ordinal);
        Assert.Contains("error LEVEE006: This project's role is TestSupport", (await Build(Path.Combine(_dir, "Harness", "Harness.csproj"))).Output, StringComparison.Ordinal);
        Assert.DoesNotContain("role is TestSupport", (await Build(Path.Combine(_dir, "Fixtures", "Fixtures.csproj"))).Output, StringComparison.Ordinal);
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

    [Fact]
    public async Task Explain_prints_a_rule_and_lists_them_all()
    {
        var (code, output, _) = await Run(_dir, "explain", "levee004");
        var (_, all, _) = await Run(_dir, "explain");
        var (unknown, _, error) = await Run(_dir, "explain", "LEVEE999");

        Assert.Equal(0, code);
        Assert.StartsWith("## LEVEE004: Only the dispatcher saves and commits", output, StringComparison.Ordinal);
        Assert.Contains("IFlush", output, StringComparison.Ordinal);
        Assert.DoesNotContain("## LEVEE005", output, StringComparison.Ordinal);
        Assert.Equal(Levee.Cli.Explain.Rules().Count, all.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("LEVEE017: A Tool is a process", all, StringComparison.Ordinal);
        Assert.Equal(1, unknown);
        Assert.Contains("There's no rule LEVEE999", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task New_writes_a_project_per_role_on_this_version_of_Levee()
    {
        var (code, _, error) = await Run(_dir, "new", "Acme.Billing", "--no-build");

        Assert.Equal((0, ""), (code, error));
        foreach (var (project, role) in new[]
        {
            ("src/Acme.Billing.Contracts/Acme.Billing.Contracts.csproj", "Contracts"),
            ("src/Acme.Billing.Domain/Acme.Billing.Domain.csproj", "Domain"),
            ("src/Acme.Billing.Application/Acme.Billing.Application.csproj", "Application"),
            ("src/Acme.Billing.Adapters/Acme.Billing.Adapters.csproj", "Adapter"),
            ("src/Acme.Billing.Host/Acme.Billing.Host.csproj", "Host"),
            ("tests/Acme.Billing.Tests/Acme.Billing.Tests.csproj", "Test"),
        })
        {
            Assert.Contains($"<LeveeRole>{role}</LeveeRole>", Read("Acme.Billing", project), StringComparison.Ordinal);
        }
        Assert.Contains($"""<PackageVersion Include="Levee" Version="{Levee.Cli.Cli.Version}" />""", Read("Acme.Billing", "Directory.Packages.props"), StringComparison.Ordinal);
        Assert.Contains($"\"version\": \"{Levee.Cli.Cli.Version}\"", Read("Acme.Billing", ".config", "dotnet-tools.json"), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_dir, "Acme.Billing", "nuget.config")));
        // LEVEE113: the policy decides by scope from the start.
        Assert.Contains("request.Scope.Key", Read("Acme.Billing", "src", "Acme.Billing.Host", "AccessPolicy.cs"), StringComparison.Ordinal);
        // A process that works no queue only enqueues: the scaffold's own Host runs the jobs it inserts.
        var program = Read("Acme.Billing", "src", "Acme.Billing.Host", "Program.cs");
        Assert.Contains("""AddLeveeOxbow(_ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "jobs"), o => o.Queues["default"] = new QueueOptions""", program, StringComparison.Ordinal);
        // Every data source from the settings, over verified TLS outside Development (LEVEE040): none from a connection string.
        Assert.Contains("""builder.Services.AddSingleton(_ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "app"));""", program, StringComparison.Ordinal);
        Assert.DoesNotContain("NpgsqlDataSource.Create", program, StringComparison.Ordinal);
        Assert.Contains("\"Postgres\": {", Read("Acme.Billing", "src", "Acme.Billing.Host", "appsettings.json"), StringComparison.Ordinal);
        // Telemetry with nothing to write: Levee's, Oxbow's and the request's, exported once an endpoint is named.
        foreach (var wired in new[] { "AddSource(LeveeTelemetry.ActivitySourceName, \"Oxbow\").AddAspNetCoreInstrumentation()",
            "AddMeter(LeveeTelemetry.MeterName, \"Oxbow\").AddAspNetCoreInstrumentation()", "builder.Configuration[\"OTEL_EXPORTER_OTLP_ENDPOINT\"]", "telemetry.UseOtlpExporter();" })
        {
            Assert.Contains(wired, program, StringComparison.Ordinal);
        }
        Assert.Contains("""<PackageReference Include="OpenTelemetry.Exporter.OpenTelemetryProtocol" />""", Read("Acme.Billing", "src", "Acme.Billing.Host", "Acme.Billing.Host.csproj"), StringComparison.Ordinal);
        // A pointer to the brief, which the pinned tool prints, so the app's guidance moves with the tool and not apart from it.
        var agents = Read("Acme.Billing", "AGENTS.md");
        foreach (var said in new[] { "run `dotnet levee brief`", "`dotnet levee docs <page>#<heading>`", "src/Acme.Billing.Host/AccessPolicy.cs", "src/Acme.Billing.Host/catalog.json",
            "tests/Acme.Billing.Tests/PipelineFixture.cs" })
        {
            Assert.Contains(said, agents, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("IJobs.EnqueueAsync", agents, StringComparison.Ordinal);
        Assert.DoesNotContain("llms-full.txt", agents, StringComparison.Ordinal);
        // The pipeline's tests are on Levee.Testing: with nothing scaffolded on it, alpha.5's trials built a container fixture of their own.
        Assert.Contains("""<PackageReference Include="Levee.Testing" />""", Read("Acme.Billing", "tests", "Acme.Billing.Tests", "Acme.Billing.Tests.csproj"), StringComparison.Ordinal);
        var fixture = Read("Acme.Billing", "tests", "Acme.Billing.Tests", "PipelineFixture.cs");
        Assert.Contains("await LeveePostgres.StartAsync(", fixture, StringComparison.Ordinal);
        Assert.DoesNotContain("PostgreSqlBuilder", fixture, StringComparison.Ordinal);
        Assert.Contains("foreach (var (key, value) in _postgres.Settings)", fixture, StringComparison.Ordinal);
        // Published from the start (ScaffoldCatalogTests proves it's what the build serves).
        Assert.Equal("health.ping", Assert.Single(CatalogFile.Parse(Read("Acme.Billing", "src", "Acme.Billing.Host", "catalog.json"), "catalog.json").Operations).Name);
    }

    [Fact]
    public async Task New_refuses_a_bad_name_and_a_directory_in_use()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "Taken"));
        await File.WriteAllTextAsync(Path.Combine(_dir, "Taken", "keep.txt"), "mine", TestContext.Current.CancellationToken);

        var badName = await Run(_dir, "new", "acme");
        var inUse = await Run(_dir, "new", "Taken");

        Assert.Equal((1, 1), (badName.Code, inUse.Code));
        Assert.Contains("Fix: PascalCase", badName.Error, StringComparison.Ordinal);
        Assert.Contains("isn't empty; nothing was written. Fix: name another app, or pass --output", inUse.Error, StringComparison.Ordinal);
        Assert.Single(Directory.GetFileSystemEntries(Path.Combine(_dir, "Taken")));
        Assert.Equal([Path.Combine(_dir, "Taken")], Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public async Task Generate_writes_the_contract_handler_and_test_as_declared()
    {
        await Run(_dir, "new", "Acme", "--no-build");
        var app = Path.Combine(_dir, "Acme", "src");

        var (code, _, error) = await Run(app, "generate", "operation", "order_lines.add", "AddOrderLine", "--access", "member", "--summary", "Adds a \"line\".",
            "--scoped-by", "Tenant", "--writes", "--idempotency", "conflicts", "--result", "OrderLineView", "--errors", "order_lines.closed, order_lines.too_many");

        Assert.Equal((0, ""), (code, error));
        var contract = Read("Acme", "src", "Acme.Contracts", "OrderLines", "AddOrderLine.cs");
        Assert.Contains("namespace Acme.Contracts.OrderLines;", contract, StringComparison.Ordinal);
        Assert.Contains("public sealed record OrderLineView();", contract, StringComparison.Ordinal);
        Assert.Contains("""[Operation("order_lines.add", "member", Summary = "Adds a \"line\".", Effects = Effects.Write, Idempotency = Idempotency.Conflicts, Errors = ["order_lines.closed", "order_lines.too_many"])]""", contract, StringComparison.Ordinal);
        Assert.Contains("public sealed record AddOrderLine(string Tenant) : IOperation<OrderLineView>, IScopedOperation", contract, StringComparison.Ordinal);
        Assert.Contains("string IScopedOperation.ScopeKey => Tenant;", contract, StringComparison.Ordinal);
        Assert.Contains("internal sealed class AddOrderLineHandler : IOperationHandler<AddOrderLine, OrderLineView>", Read("Acme", "src", "Acme.Application", "OrderLines", "AddOrderLineHandler.cs"), StringComparison.Ordinal);
        Assert.Contains("""Assert.Equal(("member", Effects.Write, false, false, false), (operation.Access, operation.Effects, operation.Platform, operation.Unscoped, operation.CallerScoped))""", Read("Acme", "tests", "Acme.Tests", "OrderLines", "AddOrderLineTests.cs"), StringComparison.Ordinal);

        // A second operation answering with the same view reuses it.
        var (again, _, _) = await Run(app, "generate", "operation", "order_lines.get", "GetOrderLine", "--access", "member", "--summary", "One line.",
            "--scoped-by", "Tenant", "--result", "OrderLineView");
        Assert.Equal(0, again);
        Assert.DoesNotContain("record OrderLineView", Read("Acme", "src", "Acme.Contracts", "OrderLines", "GetOrderLine.cs"), StringComparison.Ordinal);
        // From another area, it's named by its own.
        await Run(app, "generate", "operation", "orders.last_line", "LastLine", "--access", "member", "--summary", "The last line.",
            "--scoped-by", "Tenant", "--result", "OrderLineView");
        Assert.Contains("using Acme.Contracts.OrderLines;", Read("Acme", "src", "Acme.Contracts", "Orders", "LastLine.cs"), StringComparison.Ordinal);
        Assert.Contains("using Acme.Contracts.OrderLines;", Read("Acme", "src", "Acme.Application", "Orders", "LastLineHandler.cs"), StringComparison.Ordinal);
        await Run(app, "generate", "operation", "orders.notes", "OrderNotes", "--access", "member", "--summary", "Two\nlines.", "--scoped-by", "Tenant");
        Assert.Contains("Summary = \"Two\\nlines.\"", Read("Acme", "src", "Acme.Contracts", "Orders", "OrderNotes.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_answers_with_a_generic_of_the_apps_types_declaring_only_what_isnt_there()
    {
        await Run(_dir, "new", "Acme", "--no-build");
        var app = Path.Combine(_dir, "Acme");

        var (code, _, error) = await Run(app, "generate", "operation", "notes.list", "ListNotes", "--access", "member", "--summary", "A tenant's notes.",
            "--scoped-by", "Tenant", "--result", "IReadOnlyList<NoteView>");
        var (again, _, _) = await Run(app, "generate", "operation", "authors.notes", "AuthorNotes", "--access", "member", "--summary", "Each author's notes.",
            "--scoped-by", "Tenant", "--result", "IReadOnlyDictionary<Guid, IReadOnlyList<NoteView>>");

        Assert.True((code, again) == (0, 0), error);
        var contract = Read("Acme", "src", "Acme.Contracts", "Notes", "ListNotes.cs");
        Assert.Contains("public sealed record NoteView();", contract, StringComparison.Ordinal);
        Assert.Contains("public sealed record ListNotes(string Tenant) : IOperation<IReadOnlyList<NoteView>>, IScopedOperation", contract, StringComparison.Ordinal);
        Assert.DoesNotContain("record IReadOnlyList", contract, StringComparison.Ordinal);
        Assert.Contains("IOperationHandler<ListNotes, IReadOnlyList<NoteView>>", Read("Acme", "src", "Acme.Application", "Notes", "ListNotesHandler.cs"), StringComparison.Ordinal);
        var other = Read("Acme", "src", "Acme.Contracts", "Authors", "AuthorNotes.cs");
        Assert.DoesNotContain("record ", other.Replace("public sealed record AuthorNotes", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("using Acme.Contracts.Notes;", other, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("IReadOnlyList<")]
    [InlineData("List<NoteView>>")]
    [InlineData("IReadOnlyList<NoteView,>")]
    [InlineData("noteView")]
    [InlineData("Product View")]
    public void A_result_that_isnt_a_type_is_refused(string result) => Assert.Null(Levee.Cli.GenerateOperation.TypeNames(result));

    [Fact]
    public async Task Generate_a_subscription_its_handler_watching_reading_then_following()
    {
        await Run(_dir, "new", "Acme", "--no-build");
        var app = Path.Combine(_dir, "Acme");

        var (code, _, error) = await Run(app, "generate", "operation", "notes.watch", "WatchNotes", "--access", "member", "--summary", "A tenant's notes, then each as it changes.",
            "--scoped-by", "Tenant", "--subscription", "--result", "NoteView");

        Assert.True(code == 0, error);
        var contract = Read("Acme", "src", "Acme.Contracts", "Notes", "WatchNotes.cs");
        Assert.Contains("""[Operation("notes.watch", "member", Summary = "A tenant's notes, then each as it changes.")]""", contract, StringComparison.Ordinal);
        Assert.Contains("public sealed record WatchNotes(string Tenant) : ISubscription<NoteView>, IScopedOperation", contract, StringComparison.Ordinal);
        var handler = Read("Acme", "src", "Acme.Application", "Notes", "WatchNotesHandler.cs");
        Assert.Contains("internal sealed class WatchNotesHandler(IChangeSignals signals) : ISubscriptionHandler<WatchNotes, NoteView>", handler, StringComparison.Ordinal);
        Assert.Contains("public async IAsyncEnumerable<NoteView> SubscribeAsync(WatchNotes subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)", handler, StringComparison.Ordinal);
        Assert.True(handler.IndexOf("signals.WatchAsync(\"notes.changed\", ct)", StringComparison.Ordinal) < handler.IndexOf("ReadAsync(subscription, null", StringComparison.Ordinal), handler);
        Assert.Contains("await foreach (var change in changes.WithCancellation(ct))", handler, StringComparison.Ordinal);
        Assert.Contains("ReadAsync(subscription, change.Key, context, ct)", handler, StringComparison.Ordinal);
        Assert.Contains("Effects.Read", Read("Acme", "tests", "Acme.Tests", "Notes", "WatchNotesTests.cs"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--writes", "--idempotency", "none", "--result", "NoteView")]
    [InlineData("--result", "IReadOnlyList<NoteView>")]
    [InlineData]
    public async Task Generate_refuses_a_subscription_that_writes_streams_a_list_or_names_no_item(params string[] options)
    {
        await Run(_dir, "new", "Acme", "--no-build");

        var (code, _, error) = await Run(Path.Combine(_dir, "Acme"), ["generate", "operation", "notes.watch", "WatchNotes", "--access", "member", "--summary", "s",
            "--scoped-by", "Tenant", "--subscription", .. options]);

        Assert.Equal(1, code);
        Assert.NotEmpty(error);
        Assert.False(Directory.Exists(Path.Combine(_dir, "Acme", "src", "Acme.Contracts", "Notes")));
    }

    public static TheoryData<string[]> EveryCommand() => [.. Levee.Cli.Cli.Commands.Select(c => c.Name.ToArray())];

    [Theory]
    [MemberData(nameof(EveryCommand))]
    public async Task Every_commands_help_prints_its_usage_and_runs_nothing(string[] command)
    {
        foreach (var asked in new[] { "--help", "-h" })
        {
            var (code, output, error) = await Run(_dir, [.. command, asked]);

            Assert.Equal((0, ""), (code, error));
            Assert.StartsWith($"Usage:\n  dotnet levee {string.Join(' ', command)}", output.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        }
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public async Task A_commands_first_word_alone_with_help_prints_each_it_names_and_an_options_value_is_never_help()
    {
        var (code, output, _) = await Run(_dir, "generate", "--help");
        var (asValue, _, error) = await Run(_dir, "generate", "operation", "notes.add", "AddNote", "--summary", "--help");

        Assert.Equal(0, code);
        Assert.Contains("dotnet levee generate web", output, StringComparison.Ordinal);
        Assert.Contains("dotnet levee generate operation", output, StringComparison.Ordinal);
        Assert.Contains("dotnet levee generate adapter", output, StringComparison.Ordinal);
        Assert.Contains("dotnet levee generate live", output, StringComparison.Ordinal);
        Assert.Equal(1, asValue);
        Assert.Contains("--access is required", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_a_platform_read()
    {
        await Run(_dir, "new", "Acme", "--no-build");

        var (code, _, _) = await Run(Path.Combine(_dir, "Acme"), "generate", "operation", "tenants.list", "ListTenants", "--access", "admin", "--summary", "Every tenant.", "--platform");

        Assert.Equal(0, code);
        var contract = Read("Acme", "src", "Acme.Contracts", "Tenants", "ListTenants.cs");
        Assert.Contains("""[Operation("tenants.list", "admin", Summary = "Every tenant.", Platform = true)]""", contract, StringComparison.Ordinal);
        Assert.Contains("public sealed record ListTenants() : IOperation<Unit>;", contract, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--unscoped", "Unscoped = true")]
    [InlineData("--caller-scoped", "CallerScoped = true")]
    public async Task Generate_in_no_scope_or_the_callers(string flag, string declared)
    {
        await Run(_dir, "new", "Acme", "--no-build");

        var (code, _, error) = await Run(Path.Combine(_dir, "Acme"), "generate", "operation", "status.read", "ReadStatus", "--access", "anyone", "--summary", "The status.", flag);

        Assert.True(code == 0, error);
        Assert.Contains($"Summary = \"The status.\", {declared})]", Read("Acme", "src", "Acme.Contracts", "Status", "ReadStatus.cs"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--summary", "s", "--unscoped", "--platform")]
    [InlineData("--summary", "s", "--writes", "--idempotency", "none")]
    [InlineData("--summary", "s", "--platform", "--scoped-by", "Tenant")]
    [InlineData("--summary", "s", "--platform", "--writes")]
    [InlineData("--summary", "s", "--platform", "--idempotency", "none")]
    [InlineData("--summary", "s", "--platform", "--writes", "--idempotency", "maybe")]
    [InlineData("--platform")]
    [InlineData("--summary", "s", "--platform", "--errors", "Notes Closed")]
    public async Task Generate_asks_for_what_the_build_would_refuse(params string[] options)
    {
        await Run(_dir, "new", "Acme", "--no-build");

        var (code, _, error) = await Run(Path.Combine(_dir, "Acme"), ["generate", "operation", "notes.create", "CreateNote", "--access", "member", .. options]);

        Assert.Equal(1, code);
        Assert.NotEmpty(error);
        Assert.False(Directory.Exists(Path.Combine(_dir, "Acme", "src", "Acme.Contracts", "Notes")));
    }

    [Fact]
    public async Task Generate_never_overwrites()
    {
        await Run(_dir, "new", "Acme", "--no-build");
        string[] generate = ["generate", "operation", "notes.list", "ListNotes", "--access", "member", "--summary", "s", "--platform"];
        await Run(Path.Combine(_dir, "Acme"), generate);
        var handler = Path.Combine(_dir, "Acme", "src", "Acme.Application", "Notes", "ListNotesHandler.cs");
        await File.WriteAllTextAsync(handler, "// written", TestContext.Current.CancellationToken);

        var (code, _, error) = await Run(Path.Combine(_dir, "Acme"), generate);

        Assert.Equal(1, code);
        Assert.Contains("already exists", error, StringComparison.Ordinal);
        Assert.Equal("// written", await File.ReadAllTextAsync(handler, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Generate_needs_an_app()
    {
        Assert.Equal(1, (await Run(_dir, "generate", "operation", "notes.list", "ListNotes", "--access", "a", "--summary", "s", "--platform")).Code);
    }

    [Fact]
    public async Task Catalog_reads_every_operation_a_build_can_see()
    {
        var (code, output, _) = await Run(_dir, "catalog", AppContext.BaseDirectory);

        Assert.Equal(0, code);
        var create = output.Split('\n').Single(l => l.StartsWith("notes.create ", StringComparison.Ordinal));
        Assert.Matches(@"^notes\.create\s+member\s+write\s+conflicts\s+input\s+yes\s+Writes a note\.$", create.TrimEnd());
    }

    [Fact]
    public async Task Catalog_as_json()
    {
        var (_, output, _) = await Run(_dir, "catalog", AppContext.BaseDirectory, "--json");

        // Under "operations": the Sample declares product events, so its catalog is the operations and the events.
        Assert.Contains("""
                {
                  "name": "notes.list",
                  "access": "member",
                  "effects": "read",
                  "idempotency": "safe",
                  "platform": false,
                  "scope": "input",
                  "internal": false,
                  "streams": false,
                  "handled": true,
                  "summary": "The tenant's notes, oldest first.",
                  "type": "Sample.Contracts.ListNotes",
                  "result": "list<Sample.Contracts.NoteView?>",
                  "replayable": true,
                  "errors": [],
                  "refusals": [],
            """.ReplaceLineEndings("\n"), output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Catalog_carries_each_operations_errors_and_its_contract_as_the_wire_holds_it()
    {
        var (_, output, _) = await Run(_dir, "catalog", AppContext.BaseDirectory, "--json");

        var create = CatalogFile.Parse(output, "the catalog").Operations.Single(o => o.Name == "notes.create");
        Assert.Equal(["note.banned", "note.empty"], create.Errors);
        Assert.Equal("Sample.Contracts.NoteView", create.Result.ToString());
        Assert.Equal([new("id", TypeRef.Parse("Guid")), new("tenant", TypeRef.Parse("string")), new MemberShape("text", TypeRef.Parse("string"))],
            ((RecordShape)create.Types["Sample.Contracts.CreateNote"]).Members);
        Assert.Equal(["title"], ((RecordShape)create.Types["Sample.Contracts.NoteView"]).Retired);
    }

    /// <summary>A project whose build is the Sample beside these tests, for what reads a project's build with --no-build.</summary>
    private string StandIn(string name = "Host", string? build = null, string? assets = null)
    {
        Directory.CreateDirectory(Path.Combine(_dir, name));
        var project = Path.Combine(_dir, name, $"{name}.csproj");
        File.WriteAllText(project, $"""
            <Project>
              <PropertyGroup><TargetPath>{build ?? Path.Combine(AppContext.BaseDirectory, "Sample.Application.dll")}</TargetPath><ProjectAssetsFile>{assets}</ProjectAssetsFile></PropertyGroup>
              <Target Name="Restore" />
              <Target Name="Build" />
            </Project>
            """);
        return project;
    }

    /// <summary>The published catalog as it was before the build moved on: notes.edit not yet served, notes.create taking a priority since dropped.</summary>
    private static void Behind(string published)
    {
        var catalog = CatalogFile.Parse(File.ReadAllText(published), published);
        var views = catalog.Operations;
        var create = views.Single(o => o.Name == "notes.create");
        var input = (RecordShape)create.Types[create.Type];
        var dropped = create with
        {
            Types = new Dictionary<string, TypeShape>(create.Types) { [create.Type] = new RecordShape([.. input.Members, new("priority", TypeRef.Parse("int"), new WireValue("0"))]) },
        };
        File.WriteAllText(published, CatalogFile.Serialize(new([.. views.Where(o => o.Name != "notes.edit").Select(o => o.Name == "notes.create" ? dropped : o)],
            catalog.Events)));
    }

    [Fact]
    public async Task Catalog_publishes_beside_its_project_and_diff_holds_the_build_to_it()
    {
        var project = StandIn();
        var published = Path.Combine(_dir, "Host", "catalog.json");

        var (written, _, writeError) = await Run(_dir, "catalog", project, "--no-build", "--write");
        Assert.Equal((0, ""), (written, writeError));
        Assert.Equal((await Run(_dir, "catalog", project, "--no-build", "--json")).Output, await File.ReadAllTextAsync(published, TestContext.Current.CancellationToken));
        var (same, sameOutput, _) = await Run(_dir, "diff", project, "--no-build");
        Assert.Equal((0, "Host/catalog.json records the catalog the build serves."), (same, sameOutput.Trim()));

        Behind(published);
        var (code, output, _) = await Run(_dir, "diff", project, "--no-build");
        var (jsonCode, json, _) = await Run(_dir, "diff", project, "--no-build", "--json");

        Assert.Equal(1, code);
        Assert.Equal([
            "Host/catalog.json doesn't record 2 changes the build makes, 1 of them breaking.",
            "Breaking: each strands a client built on Host/catalog.json, a job queued before this deploys, or an answer the platform kept.",
            "  notes.create: input.priority is gone: a caller built on catalog.json carries it, and a member the platform doesn't know is refused; a job queued under catalog.json carries it, and a member the platform doesn't know is refused. Fix: keep it, unused if need be, until nothing written or read with it is left; then remove it with its name retired, [Retired(\"priority\")] on Sample.Contracts.CreateNote.",
            "Not breaking:",
            "  notes.edit: added.",
            "Fix: keep what each breaking change strands, as its Fix says. To strand it on purpose, and for the rest, dotnet levee catalog Host/Host.csproj --write records the build's catalog, committed with the change, where its diff is reviewed.",
        ], output.TrimEnd().Split('\n').Select(l => l.TrimEnd()));
        Assert.Equal(1, jsonCode);
        using var changes = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal([("notes.create", true), ("notes.edit", false)],
            changes.RootElement.EnumerateArray().Select(c => (c.GetProperty("operation").GetString()!, c.GetProperty("breaking").GetBoolean())));

        // Written over it, without a diff first: what it records as breaking is said as it's written.
        var (rewritten, rewrittenOutput, _) = await Run(_dir, "catalog", project, "--no-build", "--write");
        Assert.Equal(0, rewritten);
        Assert.Contains("It records a breaking change: each strands a client built on the catalog it replaced", rewrittenOutput, StringComparison.Ordinal);
        Assert.Contains("  notes.create: input.priority is gone", rewrittenOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("notes.edit", rewrittenOutput, StringComparison.Ordinal);
        var (again, againOutput, _) = await Run(_dir, "catalog", project, "--no-build", "--write");
        Assert.Equal((0, false), (again, againOutput.Contains("breaking", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Diff_needs_a_published_catalog_and_write_needs_a_project()
    {
        var project = StandIn();

        var (code, _, error) = await Run(_dir, "diff", project, "--no-build");
        var (written, _, writeError) = await Run(_dir, "catalog", AppContext.BaseDirectory, "--write");

        Assert.Equal(1, code);
        Assert.Contains("so nothing is published to compare with. Fix: dotnet levee catalog Host/Host.csproj --write, and commit it.", error, StringComparison.Ordinal);
        Assert.Equal(1, written);
        Assert.StartsWith("--write puts catalog.json beside the project it's the catalog of.", writeError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_holds_a_project_that_publishes_its_catalog_to_it()
    {
        var project = StandIn();
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), """<Solution><Project Path="Host/Host.csproj" /></Solution>""");
        await Run(_dir, "catalog", project, "--no-build", "--write");

        var (green, greenOutput, _) = await Run(_dir, "check", _dir);
        Assert.Equal((0, "No LEVEE findings in 1 projects. The catalog the build serves is the one published (Host/catalog.json)."), (green, greenOutput.Trim()));

        Behind(Path.Combine(_dir, "Host", "catalog.json"));
        var (code, output, _) = await Run(_dir, "check", _dir);
        var (jsonCode, json, _) = await Run(_dir, "check", _dir, "--json");

        Assert.Equal(1, code);
        Assert.Contains("  notes.create: input.priority is gone", output, StringComparison.Ordinal);
        Assert.Equal("Not green: Host/catalog.json doesn't record 2 changes the build makes (1 breaking).", output.TrimEnd().Split('\n')[^1].TrimEnd());
        Assert.Equal(1, jsonCode);
        using var entries = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal([("catalog", "Host", true), ("catalog", "Host", false)], entries.RootElement.EnumerateArray()
            .Select(e => (e.GetProperty("rule").GetString()!, e.GetProperty("project").GetString()!, e.GetProperty("breaking").GetBoolean())));
        Assert.All(entries.RootElement.EnumerateArray(), e => Assert.EndsWith("catalog.json", e.GetProperty("file").GetString(), StringComparison.Ordinal));

        // One that can't be read is named, and isn't green, without ending the check: another project's changes are still reported.
        var second = StandIn("Worker");
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), """<Solution><Project Path="Host/Host.csproj" /><Project Path="Worker/Worker.csproj" /></Solution>""");
        await Run(_dir, "catalog", second, "--no-build", "--write");
        Behind(Path.Combine(_dir, "Worker", "catalog.json"));
        foreach (var unreadable in new[] { "[{\"name\": \"notes.create\"}]", "[null]" })
        {
            File.WriteAllText(Path.Combine(_dir, "Host", "catalog.json"), unreadable);
            var (unread, unreadOutput, _) = await Run(_dir, "check", _dir);
            Assert.Equal(1, unread);
            Assert.Contains("Host/catalog.json: not compared. ", unreadOutput, StringComparison.Ordinal);
            Assert.Contains("isn't a catalog dotnet levee catalog writes", unreadOutput, StringComparison.Ordinal);
            Assert.Contains("  notes.create: input.priority is gone", unreadOutput, StringComparison.Ordinal);
            Assert.Equal("Not green: Worker/catalog.json doesn't record 2 changes the build makes (1 breaking); Host/catalog.json wasn't compared with the build.",
                unreadOutput.TrimEnd().Split('\n')[^1].TrimEnd());
        }
    }

    [Fact]
    public async Task Check_holds_the_first_catalog_written_over_the_scaffolds_as_stranding_no_one_and_every_one_after_it()
    {
        var project = StandIn();
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), """<Solution><Project Path="Host/Host.csproj" /></Solution>""");
        var published = Path.Combine(_dir, "Host", "catalog.json");
        File.WriteAllText(published, NewApp.Templates("Acme.Billing", global::Levee.Cli.Cli.Version, packageSource: null)["src/Acme.Billing.Host/catalog.json"]);

        var (code, json, _) = await Run(_dir, "check", _dir, "--json");
        using (var entries = System.Text.Json.JsonDocument.Parse(json))
        {
            Assert.Equal(1, code);
            var entry = Assert.Single(entries.RootElement.EnumerateArray());
            Assert.Equal(("catalog", false), (entry.GetProperty("rule").GetString(), entry.GetProperty("breaking").GetBoolean()));
        }
        var (_, output, _) = await Run(_dir, "check", _dir);
        Assert.Equal("Not green: Host/catalog.json doesn't record 1 change the build makes.", output.TrimEnd().Split('\n')[^1].TrimEnd());

        await Run(_dir, "catalog", project, "--no-build", "--write");
        Assert.Equal(0, (await Run(_dir, "check", _dir)).Code);

        Behind(published);
        var (later, laterOutput, _) = await Run(_dir, "check", _dir);
        Assert.Equal(1, later);
        Assert.Equal("Not green: Host/catalog.json doesn't record 2 changes the build makes (1 breaking).", laterOutput.TrimEnd().Split('\n')[^1].TrimEnd());
    }

    [Fact]
    public async Task Catalog_of_a_directory_holding_a_project_reads_that_projects_build()
    {
        var project = Directory.CreateDirectory(Path.Combine(_dir, "App.Composition")).FullName;
        await File.WriteAllTextAsync(Path.Combine(project, "App.Composition.csproj"),
            $"<Project><PropertyGroup><TargetPath>{Path.Combine(AppContext.BaseDirectory, "Sample.Application.dll")}</TargetPath></PropertyGroup></Project>",
            TestContext.Current.CancellationToken);

        var (code, output, _) = await Run(_dir, "catalog", project, "--no-build");

        Assert.Equal(0, code);
        Assert.Contains("notes.create ", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Catalog_of_a_project_reads_what_its_build_references_not_every_roled_assembly_beside_it()
    {
        using var stray = new Generated();
        var strayed = stray.Compile("Contracts", "Stray.Contracts", [.. Generated.Framework(Generated.Runtime), .. stray.Levee()], Generated.Usings,
            """using Levee; namespace Stray; [Operation("stray.ping", "member", Platform = true)] public sealed record Ping() : IOperation<int>;""");
        // The Sample's build, and beside it a roled assembly nothing in that build references.
        var output = Directory.CreateDirectory(Path.Combine(_dir, "bin")).FullName;
        foreach (var dll in Directory.GetFiles(AppContext.BaseDirectory, "*.dll"))
        {
            File.Copy(dll, Path.Combine(output, Path.GetFileName(dll)));
        }
        File.Copy(strayed, Path.Combine(output, "Stray.Contracts.dll"));
        var project = StandIn(build: Path.Combine(output, "Sample.Application.dll"));

        var (code, served, _) = await Run(_dir, "catalog", project, "--no-build", "--json");
        var (_, beside, _) = await Run(_dir, "catalog", output, "--json");
        var (_, alone, _) = await Run(_dir, "catalog", stray.Directory, "--json");

        Assert.Equal(0, code);
        Assert.Contains(CatalogFile.Parse(served, "the build").Operations, o => o.Name == "notes.create");
        Assert.DoesNotContain(CatalogFile.Parse(served, "the build").Operations, o => o.Name == "stray.ping");
        // A directory is every assembly in it: what its composition serves, when one is there, else what they declare.
        Assert.Contains(CatalogFile.Parse(beside, "the directory").Operations, o => o.Name == "notes.create");
        Assert.DoesNotContain(CatalogFile.Parse(beside, "the directory").Operations, o => o.Name == "stray.ping");
        Assert.Contains(CatalogFile.Parse(alone, "the directory").Operations, o => o.Name == "stray.ping");
    }

    [Fact]
    public void Catalog_of_a_host_is_what_its_composition_serves_not_a_contracts_project_it_only_calls()
    {
        using var build = new Generated();
        List<MetadataReference> framework = [.. Generated.Framework(Generated.Runtime), .. build.Levee()];
        var contracts = build.Compile("Contracts", "App.Contracts", framework, Generated.Usings,
            """using Levee; namespace App; [Operation("notes.ping", "member", Platform = true)] public sealed record Ping() : IOperation<int>;""");
        var remote = build.Compile("Contracts", "Remote.Contracts", framework, Generated.Usings,
            """using Levee; namespace Remote; [Operation("remote.ping", "member", Platform = true)] public sealed record Ping() : IOperation<int>;""");
        var application = build.Compile("Application", "App.Application", [.. framework, MetadataReference.CreateFromFile(contracts)], Generated.Usings, """
            using Levee;
            namespace App;
            public sealed class PingHandler : IOperationHandler<Ping, int>
            {
                public Task<Result<int>> HandleAsync(Ping operation, OperationContext context, CancellationToken ct) => Task.FromResult(Result<int>.Success(1));
            }
            """);
        var composition = build.Compile("Composition", "App.Composition", [.. framework, MetadataReference.CreateFromFile(contracts), MetadataReference.CreateFromFile(application)],
            Generated.Usings, "namespace App; internal static class Wiring;");
        var host = build.Compile("Host", "App.Host", [.. framework, MetadataReference.CreateFromFile(composition), MetadataReference.CreateFromFile(remote)],
            Generated.Usings, "namespace App; public static class Calls { public static System.Type Served => typeof(Levee.Generated.LeveeComposition); public static System.Type Remote => typeof(Remote.Ping); }");

        Assert.Equal(["notes.ping"], CatalogCommand.Read(host).Operations.Select(o => o.Name));
        Assert.Equal(["notes.ping"], CatalogCommand.Read(build.Directory).Operations.Select(o => o.Name));
    }

    [Fact]
    public void Catalog_of_a_host_that_only_calls_serves_nothing()
    {
        using var build = new Generated();
        List<MetadataReference> framework = [.. Generated.Framework(Generated.Runtime), .. build.Levee()];
        var remote = build.Compile("Contracts", "Remote.Contracts", framework, Generated.Usings,
            """using Levee; namespace Remote; [Operation("remote.ping", "member", Platform = true)] public sealed record Ping() : IOperation<int>;""");
        var host = build.Compile("Host", "App.Host", [.. framework, MetadataReference.CreateFromFile(remote)], Generated.Usings,
            "namespace App; public static class Calls { public static System.Type Remote => typeof(Remote.Ping); }");

        Assert.Empty(CatalogCommand.Read(host).Operations);
    }

    [Fact]
    public async Task Catalog_of_a_directory_holding_several_projects_asks_which()
    {
        await File.WriteAllTextAsync(Path.Combine(_dir, "A.csproj"), "<Project />", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(_dir, "B.csproj"), "<Project />", TestContext.Current.CancellationToken);

        var (code, _, error) = await Run(_dir, "catalog", _dir);

        Assert.Equal(1, code);
        Assert.Contains("holds several projects. Fix: name the one to read", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Catalog_of_a_librarys_output_finds_its_packages_where_its_deps_json_says_restore_put_them()
    {
        // A library's build copies its project references, not its packages: Levee here is only in the packages folder.
        var output = Directory.CreateDirectory(Path.Combine(_dir, "bin")).FullName;
        foreach (var sample in Directory.GetFiles(AppContext.BaseDirectory, "Sample.*.dll"))
        {
            File.Copy(sample, Path.Combine(output, Path.GetFileName(sample)));
        }
        var packages = Path.Combine(_dir, "packages");
        Directory.CreateDirectory(Path.Combine(packages, "levee", "9.9.9", "lib", "net10.0"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Levee.dll"), Path.Combine(packages, "levee", "9.9.9", "lib", "net10.0", "Levee.dll"));
        File.WriteAllText(Path.Combine(output, "Sample.Application.deps.json"), """
            {
              "targets": { ".NETCoreApp,Version=v10.0": {
                "Sample.Application/1.0.0": { "dependencies": { "Levee": "9.9.9" }, "runtime": { "Sample.Application.dll": {} } },
                "Levee/9.9.9": { "runtime": { "lib/net10.0/Levee.dll": {} } } } },
              "libraries": {
                "Sample.Application/1.0.0": { "type": "project" },
                "Levee/9.9.9": { "type": "package", "path": "levee/9.9.9" } }
            }
            """);

        Assert.Contains(CatalogCommand.Read(output, [packages]).Operations, o => o.Name == "notes.create");
    }

    [Fact]
    public void Catalog_reads_the_operations_of_a_roled_assembly_restore_put_in_the_packages_folder()
    {
        // The app's Contracts shipped as a package: its operations are only where the deps.json says restore put it.
        var packages = Path.Combine(_dir, "packages");
        var output = ContractsRestoredTo(packages);

        Assert.Contains(CatalogCommand.Read(output, [packages]).Operations, o => o.Name == "notes.create");
    }

    /// <summary>The Sample's Application built alone, its Contracts restored as a package to <paramref name="packages"/>: the deps.json naming it there.</summary>
    private string ContractsRestoredTo(string packages)
    {
        var output = Directory.CreateDirectory(Path.Combine(_dir, "bin")).FullName;
        foreach (var sample in Directory.GetFiles(AppContext.BaseDirectory, "Sample.*.dll").Where(f => !f.EndsWith("Sample.Contracts.dll", StringComparison.Ordinal)))
        {
            File.Copy(sample, Path.Combine(output, Path.GetFileName(sample)));
        }
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Levee.dll"), Path.Combine(output, "Levee.dll"));
        Directory.CreateDirectory(Path.Combine(packages, "sample.contracts", "1.0.0", "lib", "net10.0"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Sample.Contracts.dll"), Path.Combine(packages, "sample.contracts", "1.0.0", "lib", "net10.0", "Sample.Contracts.dll"));
        File.WriteAllText(Path.Combine(output, "Sample.Application.deps.json"), """
            {
              "targets": { ".NETCoreApp,Version=v10.0": {
                "Sample.Application/1.0.0": { "dependencies": { "Sample.Contracts": "1.0.0" }, "runtime": { "Sample.Application.dll": {} } },
                "Sample.Contracts/1.0.0": { "runtime": { "lib/net10.0/Sample.Contracts.dll": {} } } } },
              "libraries": {
                "Sample.Application/1.0.0": { "type": "project" },
                "Sample.Contracts/1.0.0": { "type": "package", "path": "sample.contracts/1.0.0" } }
            }
            """);
        return output;
    }

    [Fact]
    public async Task Catalog_of_a_project_reads_its_packages_from_the_folders_its_restore_resolved()
    {
        // A NuGet.Config of the app's put its packages somewhere of its own; restore's assets file says where.
        var packages = Path.Combine(_dir, "own-packages");
        var output = ContractsRestoredTo(packages);
        var assets = Path.Combine(_dir, "project.assets.json");
        File.WriteAllText(assets, $$"""{ "version": 3, "packageFolders": { {{System.Text.Json.JsonSerializer.Serialize(packages + Path.DirectorySeparatorChar)}}: {} } }""");
        var project = StandIn(build: Path.Combine(output, "Sample.Application.dll"), assets: assets);

        var (code, json, error) = await Run(_dir, "catalog", project, "--no-build", "--json");

        Assert.True(code == 0, error);
        Assert.Contains(CatalogFile.Parse(json, "the build").Operations, o => o.Name == "notes.create");
    }

    [Fact]
    public async Task Catalog_names_a_package_its_deps_json_says_restore_put_somewhere_it_isnt()
    {
        var output = ContractsRestoredTo(Path.Combine(_dir, "elsewhere"));
        var assets = Path.Combine(_dir, "project.assets.json");
        File.WriteAllText(assets, $$"""{ "version": 3, "packageFolders": { {{System.Text.Json.JsonSerializer.Serialize(Path.Combine(_dir, "empty") + Path.DirectorySeparatorChar)}}: {} } }""");
        var project = StandIn(build: Path.Combine(output, "Sample.Application.dll"), assets: assets);

        var (code, _, error) = await Run(_dir, "catalog", project, "--no-build", "--json");

        Assert.Equal(1, code);
        Assert.Contains("references Sample.Contracts, which its deps.json says restore put at sample.contracts/1.0.0/lib/net10.0/Sample.Contracts.dll", error, StringComparison.Ordinal);
        Assert.Contains("Fix: restore the project", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Catalog_of_an_assembly_whose_references_cant_be_found_says_so()
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Sample.Contracts.dll"), Path.Combine(_dir, "Sample.Contracts.dll"));

        var (code, _, error) = await Run(_dir, "catalog", Path.Combine(_dir, "Sample.Contracts.dll"));

        Assert.Equal(1, code);
        Assert.Contains("they reference Levee, which isn't beside them", error, StringComparison.Ordinal);
        Assert.Contains("Fix: point at the project or its directory", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_compares_a_published_catalog_only_with_a_build_that_compiled()
    {
        var project = StandIn();
        await Run(_dir, "catalog", project, "--no-build", "--write");
        Directory.CreateDirectory(Path.Combine(_dir, "Broken"));
        File.WriteAllText(Path.Combine(_dir, "Broken", "Broken.csproj"), """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        File.WriteAllText(Path.Combine(_dir, "Broken", "Broken.cs"), "public static class Broken { public static int Read() => }");
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), """<Solution><Project Path="Host/Host.csproj" /><Project Path="Broken/Broken.csproj" /></Solution>""");

        var (code, output, _) = await Run(_dir, "check", _dir);
        var (_, json, _) = await Run(_dir, "check", _dir, "--json");

        Assert.Equal(1, code);
        Assert.Contains("Host/catalog.json: not compared. The build didn't compile", output, StringComparison.Ordinal);
        using var entries = System.Text.Json.JsonDocument.Parse(json);
        var uncompared = Assert.Single(entries.RootElement.EnumerateArray(), e => e.GetProperty("file").GetString()?.EndsWith("catalog.json", StringComparison.Ordinal) == true);
        Assert.Equal((System.Text.Json.JsonValueKind.Null, true), (uncompared.GetProperty("rule").ValueKind, uncompared.GetProperty("incomplete").GetBoolean()));
    }

    [Theory]
    [InlineData("public")]
    [InlineData("current_user")]
    public async Task Db_grants_refuses_a_jobs_role_postgres_reads_as_someone_else(string jobs)
    {
        var refused = await Run(_dir, "db", "grants", "app", "--jobs-role", jobs);

        Assert.NotEqual(0, refused.Code);
        Assert.Contains($"\"{jobs}\" isn't a role a grant can name", refused.Error, StringComparison.Ordinal);
        Assert.Empty(refused.Output);
    }

    [Fact]
    public async Task Db_prints_what_the_owner_runs()
    {
        var schema = (await Run(_dir, "db", "schema")).Output;
        var withJobs = (await Run(_dir, "db", "schema", "--jobs")).Output;
        var isolate = (await Run(_dir, "db", "isolate", "notes", "tenant_id", "--type", "uuid")).Output;
        var grants = (await Run(_dir, "db", "grants", "app", "--jobs-role", "jobs")).Output;

        Assert.Contains("create table if not exists public.levee_audit", schema, StringComparison.Ordinal);
        // Oxbow's tables only with --jobs (the schema names Oxbow's job table for processes' keys only where it's there).
        Assert.DoesNotMatch(@"(?i)create\s+table\s+(if\s+not\s+exists\s+)?(public\.)?oxbow_", schema);
        Assert.Matches(@"(?i)create\s+table\s+(if\s+not\s+exists\s+)?(public\.)?oxbow_job\b", withJobs);
        Assert.Contains("insert into public.levee_process_job_table (job_table) values ('\"public\".\"oxbow_job\"'::regclass)", withJobs, StringComparison.Ordinal);
        Assert.Contains("create trigger levee_oxbow_enqueue before insert on public.oxbow_job", withJobs, StringComparison.Ordinal);
        Assert.Contains("create trigger levee_oxbow_enqueue", (await Run(_dir, "db", "jobs-guard")).Output, StringComparison.Ordinal);
        Assert.Contains("\"tenant_id\" = nullif(public.levee_scope(), '')::uuid", isolate, StringComparison.Ordinal);
        Assert.Contains("create table if not exists elsewhere.levee_audit", (await Run(_dir, "db", "schema", "--schema", "elsewhere")).Output, StringComparison.Ordinal);
        Assert.Contains("grant usage on schema elsewhere to app", (await Run(_dir, "db", "grants", "app", "--schema", "elsewhere")).Output, StringComparison.Ordinal);
        Assert.Contains("then 'grant select on %s to app'", grants, StringComparison.Ordinal);
        Assert.DoesNotContain("commit;", grants, StringComparison.Ordinal);
        Assert.Contains("grant execute on function public.levee_audit_write", grants, StringComparison.Ordinal);
        // The app's role enqueues; the jobs role works the queue.
        Assert.Contains("create policy levee_oxbow_enqueue on public.oxbow_job for insert to app", grants, StringComparison.Ordinal);
        Assert.Contains("revoke insert, update, delete on public.oxbow_migration from jobs;", grants, StringComparison.Ordinal);
        Assert.Contains("create policy levee_oxbow_worker on public.oxbow_job to jobs using (true)", grants, StringComparison.Ordinal);
        Assert.DoesNotContain("on public.oxbow_job_step to app", grants, StringComparison.Ordinal);
        Assert.Contains("grant insert (args, kind, max_attempts, metadata, priority, queue, scheduled_at, state, tags, unique_key, unique_states, batch_id, sequence_key, sequence_continue_on, partition_key) on public.oxbow_job to app;", grants, StringComparison.Ordinal);
        Assert.DoesNotContain("levee_oxbow_live_job(bytea, bytea) to", grants, StringComparison.Ordinal);
        // Oxbow's tables stay in public whatever the app's schema is; the policy reads Levee's functions where they are.
        var elsewhere = (await Run(_dir, "db", "grants", "app", "--jobs-role", "jobs", "--schema", "elsewhere")).Output;
        Assert.Contains("on public.oxbow_migration from jobs;", elsewhere, StringComparison.Ordinal);
        Assert.Contains("elsewhere.levee_platform()", elsewhere, StringComparison.Ordinal);
        Assert.Contains("create policy levee_shared_read on \"public\".\"plans\" for select using (true);", (await Run(_dir, "db", "share", "plans")).Output, StringComparison.Ordinal);
        // The drains' own role: the audit, every scope's, through a policy of its own, and nothing of the app's.
        var drain = (await Run(_dir, "db", "drain", "levee_drain")).Output;
        Assert.Contains("create policy levee_drain_levee_drain on public.levee_audit for select to levee_drain using (true)", drain, StringComparison.Ordinal);
        Assert.Contains("grant select, insert, update on public.levee_event_cursor to levee_drain", drain, StringComparison.Ordinal);
        // Reset to exactly that, as the runtime role's grants are.
        Assert.Contains("revoke all on %s from levee_drain", drain, StringComparison.Ordinal);
        // EF's names, case kept.
        var pascal = (await Run(_dir, "db", "isolate", "Tickets", "TeamId", "--type", "uuid")).Output;
        Assert.Contains("create policy levee_scope on \"public\".\"Tickets\"", pascal, StringComparison.Ordinal);
        Assert.Contains("\"TeamId\" = nullif(public.levee_scope(), '')::uuid", pascal, StringComparison.Ordinal);
        // A table in a schema of its own, its policy calling Levee's functions where they are.
        var billing = (await Run(_dir, "db", "isolate", "billing.invoices", "tenant_id", "--schema", "levee")).Output;
        Assert.Contains("on \"billing\".\"invoices\"", billing, StringComparison.Ordinal);
        Assert.Contains("levee.levee_scope()", billing, StringComparison.Ordinal);
        Assert.Contains("on \"billing\".\"plans\" for select", (await Run(_dir, "db", "share", "billing.plans")).Output, StringComparison.Ordinal);
        // Every subscope of the key's partition, the part before its first ':'.
        var partition = (await Run(_dir, "db", "isolate", "tenant_connections", "tenant_id", "--partition")).Output;
        Assert.Contains("\"tenant_id\" = nullif(split_part(public.levee_scope(), ':', 1), '')::text", partition, StringComparison.Ordinal);
        Assert.DoesNotContain("split_part", isolate, StringComparison.Ordinal);
        // The app's roles, made or held to what the grants accept, never with a password of Levee's.
        var roles = (await Run(_dir, "db", "roles", "app", "--jobs-role", "jobs")).Output;
        Assert.Contains("create role app login;", roles, StringComparison.Ordinal);
        Assert.Contains("if r.rolbypassrls then alter role jobs nobypassrls; end if;", roles, StringComparison.Ordinal);
        Assert.Contains("revoke create, usage on schema public from public;", roles, StringComparison.Ordinal);
        // As each grantor of what PUBLIC holds, which the role running it may not be (a managed database's master).
        Assert.Contains("perform pg_catalog.set_config('role', granted_by, true);", roles, StringComparison.Ordinal);
        Assert.DoesNotContain("password", roles, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--jobs", "Jobs are worked by a role of their own: --jobs-role <jobs_role>")]
    [InlineData("--jobs-role=app", "app can't be both")]
    public async Task Db_grants_refuse_jobs_without_a_role_of_their_own(string jobs, string refusal)
    {
        var (code, _, error) = await Run(_dir, ["db", "grants", "app", .. jobs.Split('=')]);

        Assert.NotEqual(0, code);
        Assert.Contains(refusal, error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("db", "isolate", "notes; drop table x", "tenant")]
    [InlineData("db", "isolate", "a.b.c", "tenant")]
    [InlineData("db", "share", "billing.\"plans\"")]
    [InlineData("db", "isolate", "Tickets", "Team Id")]
    [InlineData("db", "isolate", "Tickets\n", "TeamId")]
    [InlineData("db", "isolate", "Tickets", "TeamId", "--schema", "Levee")]
    [InlineData("db", "grants", "App")]
    [InlineData("db", "roles", "app; drop role x")]
    [InlineData("db", "nope")]
    [InlineData("nope")]
    public async Task Bad_input_is_refused(params string[] args)
    {
        Assert.Equal(1, (await Run(_dir, args)).Code);
    }
}

public sealed class CheckTests
{
    [Fact]
    public void Findings_are_read_from_build_output_once_each()
    {
        const string Output = """
            /app/src/App.Domain/Note.cs(12,19): error LEVEE007: Text can be changed from outside aggregate root Note [/app/src/App.Domain/App.Domain.csproj]
            /app/src/App.Domain/Note.cs(12,19): error LEVEE007: Text can be changed from outside aggregate root Note (https://rkingon.github.io/Levee/rules/levee007/) [/app/src/App.Domain/App.Domain.csproj]
            CSC : error LEVEE002: A Domain project may not reference App.Adapters (Adapter) [/app/src/App.Domain/App.Domain.csproj]
            /app/src/App.Domain/Note.cs(3,1): error CS0246: The type or namespace name 'X' could not be found [/app/src/App.Domain/App.Domain.csproj]
            """;

        var findings = Levee.Cli.Check.Parse(Output).ToList();

        Assert.Equal(2, findings.Count);
        Assert.Equal(new Levee.Cli.Check.Finding("LEVEE007", "App.Domain", "/app/src/App.Domain/Note.cs", 12, "Text can be changed from outside aggregate root Note"), findings[0]);
        Assert.Equal(new Levee.Cli.Check.Finding("LEVEE002", "App.Domain", null, null, "A Domain project may not reference App.Adapters (Adapter)"), findings[1]);
    }

    [Fact]
    public void A_multi_target_projects_findings_are_read_once_each_whichever_target_reported_them()
    {
        const string Output = """
            /app/src/App.Adapters/Clock.cs(1,72): error LEVEE003: DateTimeOffset.UtcNow reads the wall clock (https://rkingon.github.io/Levee/rules/levee003/) [/app/src/App.Adapters/App.Adapters.csproj::TargetFramework=net10.0]
            /app/src/App.Adapters/Clock.cs(1,72): error LEVEE003: DateTimeOffset.UtcNow reads the wall clock (https://rkingon.github.io/Levee/rules/levee003/) [/app/src/App.Adapters/App.Adapters.csproj::TargetFramework=net10.0-windows]
            /app/src/App.Adapters/Only.cs(2,1): error LEVEE003: DateTime.Now reads the wall clock [/app/src/App.Adapters/App.Adapters.csproj::TargetFramework=net10.0-windows;Configuration=Release]
            """;

        Assert.Equal([
            new Levee.Cli.Check.Finding("LEVEE003", "App.Adapters", "/app/src/App.Adapters/Clock.cs", 1, "DateTimeOffset.UtcNow reads the wall clock"),
            new Levee.Cli.Check.Finding("LEVEE003", "App.Adapters", "/app/src/App.Adapters/Only.cs", 2, "DateTime.Now reads the wall clock"),
        ], Levee.Cli.Check.Parse(Output));
        Assert.Equal(["App.Host"], Levee.Cli.Check.Broken(
            "/app/src/App.Host/Program.cs(3,1): error CS0246: The type or namespace name 'X' could not be found [/app/src/App.Host/App.Host.csproj::TargetFramework=net10.0]"));
    }

    [Fact]
    public void An_analyzed_build_is_complete_when_it_succeeds_or_fails_on_Levees_rules_alone()
    {
        const string Finding = "/app/Clock.cs(1,72): error LEVEE003: DateTimeOffset.UtcNow reads the wall clock [/app/App.csproj::TargetFramework=net10.0]";

        Assert.Null(Levee.Cli.Check.Unfinished(succeeded: true, ""));
        Assert.Null(Levee.Cli.Check.Unfinished(succeeded: false, $"{Finding}\n\nBuild FAILED.\n\n{Finding}\n    0 Warning(s)\n    1 Error(s)"));
    }

    [Fact]
    public void A_webs_script_rules_found_are_findings_and_rules_that_didnt_run_say_why()
    {
        const string Output = """
            /app/src/App.Site/ui/src/elements/x-load.ts(6,10): error LEVEE032: ui/src/elements/x-load.ts calls fetch: an element that fetches decides what the page shows from data the server didn't render. Fix: let htmx fetch (dotnet levee explain LEVEE032) [/app/src/App.Site/App.Site.csproj]
            /levee/build/Levee.Web.targets(70,5): warning LeveeWebScripts: This web's script rules (LEVEE026, LEVEE028 to LEVEE033) didn't run: they run on Node.js, which isn't on the PATH the build runs with. Fix: install Node.js [/app/src/App.Admin/App.Admin.csproj]
            """;

        Assert.Equal(new Levee.Cli.Check.Finding("LEVEE032", "App.Site", "/app/src/App.Site/ui/src/elements/x-load.ts", 6,
            "ui/src/elements/x-load.ts calls fetch: an element that fetches decides what the page shows from data the server didn't render. Fix: let htmx fetch (dotnet levee explain LEVEE032)"),
            Assert.Single(Levee.Cli.Check.Parse(Output)));
        Assert.StartsWith("This web's script rules (LEVEE026, LEVEE028 to LEVEE033) didn't run: they run on Node.js", Levee.Cli.Check.ScriptsUnchecked(Output), StringComparison.Ordinal);
        Assert.Null(Levee.Cli.Check.ScriptsUnchecked(Output.Split('\n')[0]));
    }

    [Fact]
    public void A_webs_TypeScript_errors_are_findings_of_a_complete_analysis_not_a_broken_build()
    {
        const string Output = """
            /app/src/App.Site/ui/src/elements/x-saved.ts(6,39): error TS2551: Property 'titel' does not exist on type '{ readonly title: string; }'. Did you mean 'title'? [/app/src/App.Site/App.Site.csproj]
            /app/src/App.Site/ui/tsconfig.json: error TS18003: No inputs were found in config file. [/app/src/App.Site/App.Site.csproj]
            """;

        Assert.Equal([
            new Levee.Cli.Check.Finding("TS2551", "App.Site", "/app/src/App.Site/ui/src/elements/x-saved.ts", 6,
                "Property 'titel' does not exist on type '{ readonly title: string; }'. Did you mean 'title'?"),
            new Levee.Cli.Check.Finding("TS18003", "App.Site", "/app/src/App.Site/ui/tsconfig.json", null, "No inputs were found in config file."),
        ], Levee.Cli.Check.Parse(Output));
        Assert.Null(Levee.Cli.Check.Unfinished(succeeded: false, Output));
        Assert.Empty(Levee.Cli.Check.Broken(Output));
    }

    [Fact]
    public void An_analyzed_build_that_fails_beyond_Levees_rules_is_incomplete_with_its_errors_once_each()
    {
        const string Output = """
            /app/Counter.cs(1,33): error CA1822: Member 'Read' can be marked as static [/app/App.csproj::TargetFramework=net10.0]
            /app/Clock.cs(1,72): error LEVEE003: DateTimeOffset.UtcNow reads the wall clock [/app/App.csproj::TargetFramework=net10.0]
            /app/Counter.cs(1,33): error CA1822: Member 'Read' can be marked as static [/app/App.csproj::TargetFramework=net10.0-windows]
            /app/Counter.cs(2,1): warning CA1050: Declare types in namespaces; an error: in prose isn't one [/app/App.csproj]
            CSC : error CS0006: Metadata file '/app/Domain/obj/Domain.dll' could not be found [/app/App.csproj]

            Build FAILED.
            """;

        Assert.Equal([
            "/app/Counter.cs(1,33): error CA1822: Member 'Read' can be marked as static",
            "CSC : error CS0006: Metadata file '/app/Domain/obj/Domain.dll' could not be found",
        ], Levee.Cli.Check.Unfinished(succeeded: false, Output)!);
        // A build that fails with no error to show for it is no analysis either.
        Assert.Empty(Levee.Cli.Check.Unfinished(succeeded: false, "Build FAILED.")!);
    }

    [Fact]
    public void The_app_is_checked_at_its_real_path_so_its_editorconfig_applies()
    {
        var dir = Directory.CreateTempSubdirectory("levee-real-").FullName;
        try
        {
            var app = Directory.CreateDirectory(Path.Combine(dir, "app", "src")).FullName;
            var link = Path.Combine(dir, "link");
            Directory.CreateSymbolicLink(link, Path.Combine(dir, "app"));

            Assert.Equal(Levee.Cli.Check.RealPath(app), Levee.Cli.Check.RealPath(Path.Combine(link, "src")));
            Assert.DoesNotContain("link", Levee.Cli.Check.RealPath(Path.Combine(link, "src")), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task A_project_is_analyzed_only_once_the_projects_it_references_are()
    {
        var dir = Directory.CreateTempSubdirectory("levee-order-").FullName;
        try
        {
            string Project(string name, params string[] references)
            {
                var path = Path.Combine(dir, name, $"{name}.csproj");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, $"""<Project><ItemGroup>{string.Concat(references.Select(r => $"""<ProjectReference Include="..\{r}\{r}.csproj" />"""))}</ItemGroup></Project>""");
                return path;
            }
            // The Host and the tests that reference it are the race seen: the tests copying the apphost the Host's build remade.
            List<string> projects = [Project("Tests", "Host", "Outside"), Project("Host", "Composition"), Project("Composition"), Project("Alone")];
            var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var alone = new TaskCompletionSource();

            await Levee.Cli.Check.InOrderAsync(projects, parallel: 4, async project =>
            {
                var name = Path.GetFileNameWithoutExtension(project);
                log.Enqueue($"start {name}");
                if (name == "Alone")
                {
                    alone.SetResult();
                }
                // A project nothing orders runs beside the rest: Composition finishes only once it has started.
                if (name == "Composition")
                {
                    await alone.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
                }
                await Task.Delay(50, TestContext.Current.CancellationToken);
                log.Enqueue($"end {name}");
            });

            var order = log.ToList();
            Assert.Equal(8, order.Count);
            Assert.True(order.IndexOf("end Composition") < order.IndexOf("start Host"));
            Assert.True(order.IndexOf("end Host") < order.IndexOf("start Tests"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Projects_that_dont_compile_are_named_once_each_beside_Levees_findings()
    {
        const string Output = """
            /app/src/App.Host/Program.cs(3,1): error CS0246: The type or namespace name 'X' could not be found [/app/src/App.Host/App.Host.csproj]
            /app/src/App.Host/Program.cs(4,1): error CS0103: The name 'y' does not exist in the current context [/app/src/App.Host/App.Host.csproj]
            /app/src/App.Domain/Note.cs(12,19): error LEVEE007: Text can be changed from outside aggregate root Note [/app/src/App.Domain/App.Domain.csproj]
            """;

        Assert.Equal(["App.Host"], Levee.Cli.Check.Broken(Output));
    }

    [Fact]
    public void What_the_code_suppressed_is_read_from_the_error_log_with_its_reason()
    {
        var dir = Directory.CreateTempSubdirectory("levee-sarif-").FullName;
        try
        {
            var source = Path.Combine(dir, "Clock.cs");
            File.WriteAllLines(source, [
                "internal static class Clock",
                "{",
                "#pragma warning disable LEVEE003 // the vendor's SDK reads the wall clock",
                "    public static System.DateTimeOffset A() => System.DateTimeOffset.UtcNow;",
                "}",
            ]);
            var uri = new Uri(source).AbsoluteUri;
            var log = Path.Combine(dir, "App.Application~net10.0.sarif");
            File.WriteAllText(log, """
                {"version":"2.1.0","runs":[{"results":[
                  {"ruleId":"LEVEE003","message":{"text":"DateTimeOffset.UtcNow reads the wall clock"},"suppressions":[{"kind":"inSource"}],
                   "locations":[{"physicalLocation":{"artifactLocation":{"uri":"URI"},"region":{"startLine":4}}}]},
                  {"ruleId":"LEVEE018","message":{"text":"Opens its own connection"},"suppressions":[{"kind":"inSource","justification":"LISTEN outlives a transaction"}],
                   "locations":[{"physicalLocation":{"artifactLocation":{"uri":"URI"},"region":{"startLine":2}}}]},
                  {"ruleId":"LEVEE005","message":{"text":"Locates services"},
                   "locations":[{"physicalLocation":{"artifactLocation":{"uri":"URI"},"region":{"startLine":2}}}]},
                  {"ruleId":"CA1822","message":{"text":"Mark as static"},"suppressions":[{"kind":"inSource"}]}
                ]}]}
                """.Replace("URI", uri, StringComparison.Ordinal));

            var suppressed = Levee.Cli.Check.Suppressed(log, "App.Application").ToList();

            Assert.Equal([
                new Levee.Cli.Check.Finding("LEVEE003", "App.Application", source, 4, "DateTimeOffset.UtcNow reads the wall clock", "the vendor's SDK reads the wall clock"),
                new Levee.Cli.Check.Finding("LEVEE018", "App.Application", source, 2, "Opens its own connection", "LISTEN outlives a transaction"),
            ], suppressed);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
