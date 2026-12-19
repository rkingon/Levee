using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Levee.Cli.Tests;

public sealed partial class CliTests
{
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
            ("tests/Acme.Billing.UnitTests/Acme.Billing.UnitTests.csproj", "UnitTest"),
            ("tests/Acme.Billing.PipelineTests/Acme.Billing.PipelineTests.csproj", "PipelineTest"),
        })
        {
            Assert.Contains($"<LeveeRole>{role}</LeveeRole>", Read("Acme.Billing", project), StringComparison.Ordinal);
        }
        Assert.Contains($"""<PackageVersion Include="Levee" Version="{Levee.Cli.Cli.Version}" />""", Read("Acme.Billing", "Directory.Packages.props"), StringComparison.Ordinal);
        Assert.Contains($"\"version\": \"{Levee.Cli.Cli.Version}\"", Read("Acme.Billing", ".config", "dotnet-tools.json"), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_dir, "Acme.Billing", "nuget.config")));
        Assert.Equal("src/Acme.Billing.Host/catalog.json merge=levee-catalog\n", Read("Acme.Billing", ".gitattributes"));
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
        foreach (var said in new[] { "run `dotnet levee brief`", "`dotnet levee brief --need <name>`", "`dotnet levee docs <page>#<heading>`", "src/Acme.Billing.Host/AccessPolicy.cs", "src/Acme.Billing.Host/catalog.json",
            "tests/Acme.Billing.PipelineTests", "tests/Acme.Billing.UnitTests", "`dotnet levee brief --need a-test-in-the-project-for-what-it-needs`", "`git config merge.levee-catalog.driver \"dotnet levee catalog merge %O %A %B %P %L\"`" })
        {
            Assert.Contains(said, agents, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("IJobs.EnqueueAsync", agents, StringComparison.Ordinal);
        Assert.DoesNotContain("llms-full.txt", agents, StringComparison.Ordinal);
        // Nothing that goes stale on an upgrade: no version, and none of the brief's own text, which the pinned tool prints.
        Assert.DoesNotContain(Levee.Cli.Cli.Version, agents, StringComparison.Ordinal);
        Assert.DoesNotContain(Brief.Unlisted.Split(':')[0], agents, StringComparison.Ordinal);
        Assert.DoesNotContain(Brief.Idiomatic("").Split(':')[0], agents, StringComparison.Ordinal);
        // The pipeline's tests are on Levee.Testing: with nothing scaffolded on it, alpha.5's trials built a container fixture of their own.
        Assert.Contains("""<PackageReference Include="Levee.Testing" />""", Read("Acme.Billing", "tests", "Acme.Billing.PipelineTests", "Acme.Billing.PipelineTests.csproj"), StringComparison.Ordinal);
        var fixture = Read("Acme.Billing", "tests", "Acme.Billing.PipelineTests", "PipelineFixture.cs");
        Assert.Contains("await LeveePostgres.StartAsync(", fixture, StringComparison.Ordinal);
        Assert.DoesNotContain("PostgreSqlBuilder", fixture, StringComparison.Ordinal);
        Assert.Contains("foreach (var (key, value) in _postgres.Settings)", fixture, StringComparison.Ordinal);
        // Published from the start (ScaffoldCatalogTests proves it's what the build serves).
        Assert.Equal("health.ping", Assert.Single(CatalogFile.Parse(Read("Acme.Billing", "src", "Acme.Billing.Host", "catalog.json"), "catalog.json").Operations).Name);
    }

    [Theory]
    [InlineData()]
    [InlineData("--web", "Portal")]
    public async Task New_names_dev_as_the_way_to_run_the_app_with_a_web_or_without(params string[] webs)
    {
        var (code, output, error) = await Run(_dir, ["new", "Acme.Billing", "--no-build", .. webs]);

        Assert.Equal((0, ""), (code, error));
        Assert.Contains("  dotnet levee dev  ", output, StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet run", output, StringComparison.Ordinal);
        Assert.Equal(webs.Length == 0, output.Contains("dotnet levee generate web Site", StringComparison.Ordinal));
    }

    [Fact]
    public async Task New_installs_the_webs_packages_before_its_build_where_node_and_pnpm_are_there()
    {
        await Run(_dir, "new", "Acme.Billing", "--no-build", "--web", "Portal");
        await Run(_dir, "new", "Acme.Plain", "--no-build");
        var app = Path.Combine(_dir, "Acme.Billing");
        static string? Node() => "v22.17.0";
        static string[] Said(IReadOnlyList<(string Step, System.Diagnostics.ProcessStartInfo Start)> steps) => [.. steps.Select(s => s.Step)];

        var steps = NewApp.Steps(app, file => file == "pnpm", Node);

        Assert.Equal(["dotnet tool restore", "pnpm install", "dotnet build"], Said(steps));
        Assert.Equal(app, steps[1].Start.WorkingDirectory);
        Assert.Equal(["dotnet tool restore", "corepack pnpm install", "dotnet build"], Said(NewApp.Steps(app, file => file == "corepack", Node)));
        // Without pnpm or corepack, or a Node.js Vite runs on, the build's own warning says what to install.
        Assert.Equal(["dotnet tool restore", "dotnet build"], Said(NewApp.Steps(app, _ => false, Node)));
        Assert.Equal(["dotnet tool restore", "dotnet build"], Said(NewApp.Steps(app, _ => true, () => null)));
        Assert.Equal(["dotnet tool restore", "dotnet build"], Said(NewApp.Steps(Path.Combine(_dir, "Acme.Plain"), _ => true, Node)));
        // A lockfile the directory already had names another manager, which the scaffold's pnpm pin refuses: left to the build's warning.
        await File.WriteAllTextAsync(Path.Combine(app, "yarn.lock"), "", TestContext.Current.CancellationToken);
        Assert.Equal(["dotnet tool restore", "dotnet build"], Said(NewApp.Steps(app, _ => true, Node)));
        File.Delete(Path.Combine(app, "yarn.lock"));
        // And one nearer a web than the app's root installs where the rerun line wouldn't.
        await File.WriteAllTextAsync(Path.Combine(app, "src", "Acme.Billing.Portal", "ui", "pnpm-lock.yaml"), "", TestContext.Current.CancellationToken);
        Assert.Equal(["dotnet tool restore", "dotnet build"], Said(NewApp.Steps(app, _ => true, Node)));
    }

    [Fact]
    public async Task New_refuses_a_bad_name_and_a_directory_whose_files_collide_naming_each()
    {
        var taken = Directory.CreateDirectory(Path.Combine(_dir, "Taken")).FullName;
        await File.WriteAllTextAsync(Path.Combine(taken, "AGENTS.md"), "mine", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(taken, "Other.slnx"), "<Solution />", TestContext.Current.CancellationToken);
        // A file where the app needs a directory.
        await File.WriteAllTextAsync(Path.Combine(taken, "src"), "mine", TestContext.Current.CancellationToken);

        var badName = await Run(_dir, "new", "acme");
        var inUse = await Run(_dir, "new", "Taken", "--no-build");

        Assert.Equal((1, 1), (badName.Code, inUse.Code));
        Assert.Contains("Fix: PascalCase", badName.Error, StringComparison.Ordinal);
        Assert.Contains($"{taken} already has AGENTS.md, Other.slnx, src, where the app writes its own; nothing was written. Fix: move them aside, or pass --output", inUse.Error, StringComparison.Ordinal);
        Assert.Equal(3, Directory.GetFileSystemEntries(taken).Length);
        Assert.Equal([taken], Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public async Task New_writes_into_a_repository_just_made_adding_to_its_gitignore_and_nuget_config()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "repo")).FullName;
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        await File.WriteAllTextAsync(Path.Combine(repo, "README.md"), "# Ledger\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(repo, ".gitignore"), "bin/\n*.log\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(repo, ".gitattributes"), "* text=auto\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(repo, "nuget.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
            </configuration>

            """, TestContext.Current.CancellationToken);

        var (code, output, error) = await Run(repo, "new", "Ledger", "--output", ".", "--web", "Site", "--package-source", "/feeds/levee", "--no-build");

        Assert.Equal((0, ""), (code, error));
        Assert.Equal("# Ledger\n", Read("repo", "README.md"));
        Assert.True(Directory.Exists(Path.Combine(repo, ".git")));
        Assert.True(File.Exists(Path.Combine(repo, "Ledger.slnx")));
        Assert.True(File.Exists(Path.Combine(repo, "src", "Ledger.Site", "Ledger.Site.csproj")));
        // Its own lines kept, first, and the app's it lacked after them, once.
        var ignored = Read("repo", ".gitignore");
        Assert.StartsWith("bin/\n*.log\nobj/\n", ignored, StringComparison.Ordinal);
        Assert.Single(ignored.Split('\n'), l => l == "bin/");
        Assert.Contains("node_modules/", ignored, StringComparison.Ordinal);
        // Its sources kept, the app's added beside them.
        var sources = XDocument.Parse(Read("repo", "nuget.config")).Descendants("add").Select(a => ((string?)a.Attribute("key"), (string?)a.Attribute("value")));
        Assert.Equal([("nuget.org", "https://api.nuget.org/v3/index.json"), ("levee", "/feeds/levee")], sources);
        Assert.Equal("* text=auto\nsrc/Ledger.Host/catalog.json merge=levee-catalog\n", Read("repo", ".gitattributes"));
        Assert.Contains("  update  .gitignore", output, StringComparison.Ordinal);
        Assert.Contains("  update  .gitattributes", output, StringComparison.Ordinal);
        Assert.Contains("  update  nuget.config", output, StringComparison.Ordinal);
        Assert.Contains("  create  Ledger.slnx", output, StringComparison.Ordinal);
    }

    /// <summary>
    /// A repository whose tool manifest is at its root (`dotnet new tool-manifest` on .NET 10): the app's tools go in it, never a
    /// second at .config, a dotnet ef it pins already kept; one pinning the CLI at another version, or two manifests, are
    /// refused before anything is written.
    /// </summary>
    [Fact]
    public async Task New_adds_its_tools_to_the_repositorys_own_manifest_and_refuses_one_it_cant_share()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "tooled")).FullName;
        var version = Levee.Cli.Cli.Version;
        await File.WriteAllTextAsync(Path.Combine(repo, "dotnet-tools.json"), $$"""
            {
              "version": 1,
              "isRoot": true,
              "tools": {
                "levee.cli": {
                  "version": "{{version}}",
                  "commands": ["dotnet-levee"],
                  "rollForward": false
                },
                "dotnet-ef": {
                  "version": "10.0.12",
                  "commands": ["dotnet-ef"],
                  "rollForward": false
                }
              }
            }

            """, TestContext.Current.CancellationToken);

        var (code, output, error) = await Run(repo, "new", "Ledger", "--output", ".", "--no-build");

        Assert.Equal((0, ""), (code, error));
        Assert.False(File.Exists(Path.Combine(repo, ".config", "dotnet-tools.json")));
        // Its own dotnet ef kept at the version it pins: only the CLI moves with the app's packages.
        Assert.Contains("\"version\": \"10.0.12\"", Read("tooled", "dotnet-tools.json"), StringComparison.Ordinal);
        Assert.DoesNotContain(NewApp.EfVersion, Read("tooled", "dotnet-tools.json"), StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet-tools.json", output, StringComparison.Ordinal);
        Assert.Contains("the tool manifest, `dotnet-tools.json`", Read("tooled", "AGENTS.md"), StringComparison.Ordinal);

        var pinned = Directory.CreateDirectory(Path.Combine(_dir, "pinned")).FullName;
        await File.WriteAllTextAsync(Path.Combine(pinned, "dotnet-tools.json"), """{ "version": 1, "isRoot": true, "tools": { "levee.cli": { "version": "0.0.1", "commands": ["dotnet-levee"] } } }""",
            TestContext.Current.CancellationToken);
        var two = Directory.CreateDirectory(Path.Combine(_dir, "two", ".config")).Parent!.FullName;
        await File.WriteAllTextAsync(Path.Combine(two, "dotnet-tools.json"), """{ "version": 1, "tools": {} }""", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(two, ".config", "dotnet-tools.json"), """{ "version": 1, "tools": {} }""", TestContext.Current.CancellationToken);

        var broken = Directory.CreateDirectory(Path.Combine(_dir, "broken")).FullName;
        await File.WriteAllTextAsync(Path.Combine(broken, "dotnet-tools.json"), """{ "version": 1, "tools": { "levee.cli": null } }""", TestContext.Current.CancellationToken);

        var (_, _, refusedPin) = await Run(pinned, "new", "Ledger", "--output", ".", "--no-build");
        var (_, _, refusedBroken) = await Run(broken, "new", "Ledger", "--output", ".", "--no-build");
        var (_, _, refusedTwo) = await Run(two, "new", "Ledger", "--output", ".", "--no-build");

        Assert.Contains("dotnet-tools.json (it pins levee.cli at another version than this one's)", refusedPin, StringComparison.Ordinal);
        Assert.Contains("(two tool manifests; keep one)", refusedTwo, StringComparison.Ordinal);
        Assert.Contains("dotnet-tools.json (it isn't a tool manifest)", refusedBroken, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(pinned, "Ledger.slnx")));
        Assert.Equal(["dotnet-tools.json"], Directory.GetFiles(broken).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_web_named_for_a_project_the_app_has_is_refused_before_anything_is_written()
    {
        var (code, _, error) = await Run(_dir, "new", "Ledger", "--web", "PipelineTests", "--no-build");

        Assert.Equal(1, code);
        Assert.Contains("Ledger.PipelineTests is already a project of the app (tests/Ledger.PipelineTests/Ledger.PipelineTests.csproj); nothing was written.", error, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public void The_scaffolds_EF_design_package_is_the_EF_Core_Levee_is_built_on()
    {
        var levee = Regex.Match(File.ReadAllText(Path.Combine(RepoRoot(), "Directory.Packages.props")),
            """<PackageVersion Include="Microsoft.EntityFrameworkCore.Relational" Version="([^"]+)" />""").Groups[1].Value;
        var scaffold = NewApp.Templates("Acme.Billing", Levee.Cli.Cli.Version, packageSource: null)["Directory.Packages.props"];

        Assert.Contains($"""<PackageVersion Include="Microsoft.EntityFrameworkCore.Design" Version="{levee}" />""", scaffold, StringComparison.Ordinal);
    }

    [Fact]
    public void A_nuget_config_read_as_UTF_16_is_written_back_as_the_UTF_8_it_says_it_is()
    {
        var existing = """
            <?xml version="1.0" encoding="utf-16"?>
            <configuration>
              <packageSources>
                <add key="levee" value="https://feeds.example/levee" />
              </packageSources>
            </configuration>
            """;
        var app = """<configuration><packageSources><add key="levee" value="/feeds/local" /></packageSources></configuration>""";

        var merged = NewApp.WithSources(existing, app);

        Assert.StartsWith("""<?xml version="1.0" encoding="utf-8"?>""", merged, StringComparison.Ordinal);
        var sources = XDocument.Parse(merged).Descendants("add").Select(a => ((string?)a.Attribute("key"), (string?)a.Attribute("value")));
        Assert.Equal([("levee", "https://feeds.example/levee"), ("levee-2", "/feeds/local")], sources);
        Assert.Equal(existing, NewApp.WithSources(existing, """<configuration><packageSources><add key="x" value="https://feeds.example/levee" /></packageSources></configuration>"""));
    }

    [Fact]
    public void The_apps_solution_is_its_slnx_before_its_sln_and_two_of_a_kind_are_refused()
    {
        File.WriteAllText(Path.Combine(_dir, "App.sln"), "");
        Assert.Equal(Path.Combine(_dir, "App.sln"), Files.Solution(_dir));
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), "<Solution />");
        Assert.Equal(Path.Combine(_dir, "App.slnx"), Files.Solution(_dir));
        File.WriteAllText(Path.Combine(_dir, "Other.slnx"), "<Solution />");

        var refused = Assert.Throws<CliException>(() => Files.Solution(_dir));

        Assert.StartsWith($"{_dir} has 2 .slnx files (App.slnx, Other.slnx)", refused.Message, StringComparison.Ordinal);
        Assert.Contains(" Fix: ", refused.Message, StringComparison.Ordinal);
    }
}
