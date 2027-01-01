using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Levee.Web.Vite;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee new</c>: an app with one project per role, every one referencing Levee (so its rules run everywhere),
/// one platform operation end to end, an access policy that refuses what it doesn't know, the tool pinned at the version
/// that ran, and its catalog written from the start as a placeholder, so its first contract change is already one
/// <c>check</c> asks it to publish. Then restored and built, as its first <c>cd</c> would.
/// </summary>
[Brief("A test, in the project for what it needs",
    Shape = "Three test projects, by what a test needs, which dotnet levee new scaffolds (the browser's with the first web). <App>.UnitTests (<LeveeRole>UnitTest</LeveeRole>): pure code (the domain's rules, a handler's logic, a contract's shape), run before every commit, so it references no Levee.Testing, Testcontainers, Npgsql, EF Core (in-memory and SQLite too), WebApplicationFactory or Playwright, nor a TestSupport carrying them (LEVEE193). <App>.PipelineTests (PipelineTest): operations sent through the Dispatcher on Postgres as the app's role, its PipelineFixture an assembly fixture, so classes run in parallel, each test on a tenant of its own; held to what the catalog declares (LEVEE127); no Playwright (LEVEE194). <App>.BrowserTests (BrowserTest): a web's pages, through WebApplicationFactory against the platform stubbed on the wire, and in Chromium with Playwright. A fake several share: a TestSupport project.",
    Index = "`<App>.UnitTests` (`UnitTest`), `<App>.PipelineTests` (`PipelineTest`), `<App>.BrowserTests` (`BrowserTest`)",
    Doc = "docs/testing.md#Three test projects")]
internal static partial class NewApp
{
    public const string Command = "new";

    public static async Task<int> RunAsync(Args args, string workingDirectory, TextWriter output, TextWriter error, TextReader? terminal, CancellationToken ct)
    {
        var given = NewAppChoices.From(args, workingDirectory);
        var choices = NewAppWizard.Wanted(args, given, terminal)
            ? NewAppWizard.Ask(given, terminal!, output, workingDirectory)
            : given.WithDefaults();
        var root = Root(choices, workingDirectory);
        var webs = choices.Webs ?? [];
        // Written whole somewhere empty first, by the same code that writes it anywhere: what it would write is then known
        // to the file, so a directory already in use (a repository's README, .gitignore, nuget.config) is checked against
        // all of it before anything there changes.
        var staged = Directory.CreateTempSubdirectory("levee-new-").FullName;
        try
        {
            var files = Templates(choices.Name!, Cli.Version, choices.PackageSource, choices.Shape)
                .ToDictionary(f => Path.Combine(staged, f.Key.Replace('/', Path.DirectorySeparatorChar)), f => f.Value);
            Files.WriteNew(files, TextWriter.Null);
            if (choices.Shape.Emails)
            {
                GenerateEmails.Write(staged, choices.Name!);
            }
            foreach (var web in webs)
            {
                // A Host that serves no HTTP makes no members from a request, so a web would sign in as no one it knows.
                GenerateWeb.Write(WebApp.Find(staged, web), web, isPublic: !choices.Shape.Http, TextWriter.Null);
            }
            Place(staged, root, output);
        }
        finally
        {
            Directory.Delete(staged, recursive: true);
        }

        var cd = Shell.Quote(Path.GetRelativePath(workingDirectory, root));
        if (choices.Build != false && await FinishAsync(root, cd, output, error, ct) is var code and not 0)
        {
            return code;
        }
        var name = choices.Name!;
        output.WriteLine($"""

            {name} is ready{(choices.Build == false ? ", not yet restored or built (--no-build)" : ", built, its tool pinned at " + Cli.Version)}. Next:
              cd {cd}{(choices.Build == false ? "\n  dotnet tool restore && dotnet build" : "")}
              dotnet levee brief                 # read before designing anything: every need by name, and what to write for it
              dotnet test                        # the pipeline test, on Postgres in Docker
              {(webs.Count > 0
                  ? $"dotnet levee dev                   # the Host and {string.Join(" and ", webs)} at once under dotnet watch, each web's Vite with it (Node.js, pnpm), on the app's Postgres in Docker"
                  : "dotnet levee dev                   # the Host under dotnet watch, on the app's Postgres in Docker\n  dotnet levee generate web Site     # a web: pages through the typed client, its Vite project, a test")}
              dotnet levee check                 # Levee's rules, and the build's catalog against the published src/{name}.Host/catalog.json
              {(choices.Shape.Tool ? Owner(name) : Database(choices.Shape))}
            """);
        return 0;
    }

    // A database the app deploys to, set up as its owner: by its Tool, which runs the definitions of the Levee it builds with.
    private static string Owner(string name) =>
        $"dotnet run --project src/{name}.Tool  # as the database's owner (Postgres:Host, Postgres:Logins:owner): its migrations, roles and grants";

    private static string Database(NewAppShape shape) =>
        $"dotnet levee db schema{(shape.Jobs ? " --jobs" : ""),-7}      # the owner's DDL; then each table's: dotnet levee db isolate <table> <column> (or share <table>)"
        + $"\n  dotnet levee db grants <app_role>{(shape.Jobs ? " --jobs-role <jobs_role>" : "")}";

    /// <summary>Where the app goes: a new directory, or one in use whose files the app's don't collide with (<see cref="Place"/>).</summary>
    private static string Root(NewAppChoices choices, string workingDirectory)
    {
        if (!AppName().IsMatch(choices.Name!))
        {
            throw new CliException($"'{choices.Name}' isn't an app name. Fix: PascalCase, dotted if you like (Acme.Billing).");
        }
        return Path.GetFullPath(choices.Output ?? choices.Name!, workingDirectory);
    }

    internal static bool IsAppName(string name) => AppName().IsMatch(name);

    /// <summary>The files a repository starts with that the app's own add to rather than replace.</summary>
    private static readonly string[] Merged = [".gitignore", ".gitattributes", "nuget.config"];

    /// <summary>Where the app writes its tool manifest, unless the repository has one, at either place .NET reads one from.</summary>
    private static readonly string ToolManifest = Path.Combine(".config", "dotnet-tools.json");

    /// <summary>
    /// The manifest the app's tools go in: the repository's own, where it has one (<c>dotnet new tool-manifest</c> writes it at
    /// the root), so there's never two; or why it can't take them (two already, one that isn't a manifest, the CLI pinned there
    /// at another version).
    /// </summary>
    internal static (string Path, string? Refused) Manifest(string root, string staged)
    {
        var there = new[] { Path.Combine(root, ToolManifest), Path.Combine(root, "dotnet-tools.json") }.Where(File.Exists).ToList();
        if (there.Count > 1)
        {
            return (there[0], $"{ToolManifest} and dotnet-tools.json (two tool manifests; keep one)");
        }
        if (there is not [var found])
        {
            return (Path.Combine(root, ToolManifest), null);
        }
        var relative = Path.GetRelativePath(root, found);
        if (Tools(File.ReadAllText(found)) is not { } theirs)
        {
            return (found, $"{relative} (it isn't a tool manifest)");
        }
        // The CLI moves with the packages and Mailboat's with its snapshots, so each is held to the version here; a dotnet ef the repository pins already is its own.
        var pinned = Tools(File.ReadAllText(staged))!.Where(t => t.Key is "levee.cli" or GenerateEmails.Tool)
            .Select(t => (t.Key, Version: (string?)t.Value?["version"]))
            .Where(t => theirs.FirstOrDefault(o => string.Equals(o.Key, t.Key, StringComparison.OrdinalIgnoreCase)).Value?["version"] is { } version && (string?)version != t.Version)
            .ToList();
        return (found, pinned.Count > 0 ? $"{relative} (it pins {string.Join(", ", pinned.Select(t => t.Key))} at another version than this one's)" : null);
    }

    // The manifest's tools, each an object pinning a version, as dotnet tool restore reads them; null for anything else.
    internal static JsonObject? Tools(string manifest)
    {
        try
        {
            return JsonNode.Parse(manifest)?["tools"] is JsonObject tools
                && tools.All(t => t.Value is JsonObject tool && tool["version"] is JsonValue version && version.TryGetValue<string>(out _))
                ? tools : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The repository's manifest with each of the app's tools it doesn't have, after its own.</summary>
    internal static string WithTools(string existing, string app)
    {
        var manifest = JsonNode.Parse(existing)!.AsObject();
        var tools = (JsonObject)manifest["tools"]!;
        var added = false;
        foreach (var (name, tool) in Tools(app)!)
        {
            if (!tools.Any(t => string.Equals(t.Key, name, StringComparison.OrdinalIgnoreCase)))
            {
                tools[name] = tool!.DeepClone();
                added = true;
            }
        }
        return added ? manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true, IndentSize = 2 }) + "\n" : existing;
    }

    /// <summary>
    /// What stops the app <paramref name="staged"/> being written into <paramref name="root"/>, by its path there: a file or
    /// directory where the app writes one, a file where it needs a directory, another solution beside its own (the app is
    /// the projects its solution lists, so two would leave which unclear), a nuget.config it can't add a source to.
    /// </summary>
    internal static IReadOnlyList<string> Collisions(string staged, string root)
    {
        if (File.Exists(root))
        {
            return [root];
        }
        var collisions = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(staged, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(staged, file);
            var there = Path.Combine(root, relative);
            if (relative == ToolManifest)
            {
                if (Manifest(root, file).Refused is { } refused)
                {
                    collisions.Add(refused);
                }
                continue;
            }
            for (var dir = Path.GetDirectoryName(there); dir is not null && dir.Length > root.Length; dir = Path.GetDirectoryName(dir))
            {
                if (File.Exists(dir))
                {
                    collisions.Add(Path.GetRelativePath(root, dir));
                }
            }
            if (Merged.Contains(relative, StringComparer.Ordinal) ? Directory.Exists(there) || (relative == "nuget.config" && File.Exists(there) && !NuGetConfig(there))
                : File.Exists(there) || Directory.Exists(there))
            {
                collisions.Add(relative);
            }
        }
        if (Directory.Exists(root))
        {
            foreach (var solution in Directory.EnumerateFiles(root, "*.sln*").Where(f => Path.GetExtension(f) is ".sln" or ".slnx"))
            {
                collisions.Add(Path.GetRelativePath(root, solution));
            }
        }
        return [.. collisions];
    }

    private static bool NuGetConfig(string path)
    {
        try
        {
            return XDocument.Load(path).Root?.Name.LocalName == "configuration";
        }
        catch (System.Xml.XmlException)
        {
            return false;
        }
    }

    /// <summary>
    /// The staged app written into <paramref name="root"/>, refused whole, before anything is written, on any of its
    /// <see cref="Collisions"/>: a .gitignore there gains the app's lines it lacks, a nuget.config the app's package source,
    /// beside its own.
    /// </summary>
    private static void Place(string staged, string root, TextWriter output)
    {
        if (Collisions(staged, root) is { Count: > 0 } collisions)
        {
            throw new CliException($"{root} already has {string.Join(", ", collisions)}, where the app writes its own; nothing was written. "
                + "Fix: move them aside, or pass --output with a new directory.");
        }
        foreach (var file in Directory.EnumerateFiles(staged, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(staged, file);
            var there = relative == ToolManifest ? Manifest(root, file).Path : Path.Combine(root, relative);
            relative = Path.GetRelativePath(root, there);
            Directory.CreateDirectory(Path.GetDirectoryName(there)!);
            if (!File.Exists(there))
            {
                File.Copy(file, there);
                output.WriteLine($"  create  {relative.Replace('\\', '/')}");
                continue;
            }
            var before = File.ReadAllText(there);
            var after = relative == "nuget.config" ? WithSources(before, File.ReadAllText(file))
                : Path.GetFileName(there) == "dotnet-tools.json" ? WithTools(before, File.ReadAllText(file))
                : WithLines(before, File.ReadAllText(file));
            if (after != before)
            {
                File.WriteAllText(there, after);
                output.WriteLine($"  update  {relative.Replace('\\', '/')}");
            }
        }
    }

    /// <summary>A .gitignore with each of the app's lines it doesn't have, after its own.</summary>
    internal static string WithLines(string existing, string app)
    {
        var have = existing.Split('\n').Select(l => l.Trim()).ToHashSet(StringComparer.Ordinal);
        var missing = app.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !have.Contains(l)).ToList();
        return missing.Count == 0 ? existing
            : existing + (existing.Length == 0 || existing.EndsWith('\n') ? "" : "\n") + string.Concat(missing.Select(l => l + "\n"));
    }

    /// <summary>A nuget.config with each package source of the app's it doesn't have (by its URL or path), its own kept.</summary>
    internal static string WithSources(string existing, string app)
    {
        var config = XDocument.Parse(existing, LoadOptions.PreserveWhitespace);
        var sources = config.Root!.Element("packageSources");
        if (sources is null)
        {
            config.Root.Add(sources = new XElement("packageSources"));
        }
        var added = false;
        foreach (var source in XDocument.Parse(app).Root!.Element("packageSources")?.Elements("add") ?? [])
        {
            var value = (string?)source.Attribute("value");
            if (sources.Elements("add").Any(a => (string?)a.Attribute("value") == value))
            {
                continue;
            }
            var key = (string)source.Attribute("key")!;
            var unique = key;
            for (var n = 2; sources.Elements("add").Any(a => (string?)a.Attribute("key") == unique); n++)
            {
                unique = $"{key}-{n}";
            }
            var add = new XElement("add", new XAttribute("key", unique), new XAttribute("value", value!));
            if (sources.Elements().LastOrDefault() is { } last)
            {
                last.AddAfterSelf(new XText((last.PreviousNode as XText)?.Value ?? "\n    "), add);
            }
            else
            {
                sources.Add(add);
            }
            added = true;
        }
        if (!added)
        {
            return existing;
        }
        // Written back as UTF-8, whatever it was read as, so its declaration says so.
        if (config.Declaration is { } declaration)
        {
            declaration.Encoding = "utf-8";
        }
        var declared = existing.TrimStart().StartsWith("<?xml", StringComparison.Ordinal) ? config.Declaration?.ToString() + "\n" : "";
        return declared + config.Root + "\n";
    }

    /// <summary>The pinned tool restored and the app built, as its first <c>cd</c> would; a failure leaves the scaffold for its rerun.</summary>
    private static async Task<int> FinishAsync(string root, string cd, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var steps = Steps(root, PackageManager.Runs, Dev.NodeVersion);
        for (var i = 0; i < steps.Count; i++)
        {
            output.WriteLine($"\n  {steps[i].Step}");
            var code = (await Child.RunAsync(steps[i].Start, Child.Build, ct, line => Said(output, line), line => Said(error, line))).Code;
            if (code != 0)
            {
                error.WriteLine($"""

                    {steps[i].Step} failed (exit {code}): what it said is above. The app is written and left in place.
                    Fix: correct what it names (a package source it couldn't reach, a version it couldn't find), then rerun: cd {cd} && {string.Join(" && ", steps.Skip(i).Select(s => s.Step))}
                    """);
                return code;
            }
        }
        return 0;

        static void Said(TextWriter writer, string line)
        {
            lock (writer)
            {
                writer.WriteLine($"    {line}");
            }
        }
    }

    /// <summary>
    /// What finishes the app: the tool restored, then the webs' packages installed as dev installs them where Node.js runs
    /// Vite and pnpm (or corepack's) is there, so the first build holds their scripts to the rules; then the build. Only the
    /// scaffold's own workspace, pnpm's at the app's root: a lockfile the directory already had names another manager, which
    /// the package.json's pnpm pin refuses, and another directory than the rerun line's. Otherwise the build's own warning
    /// says what to install.
    /// </summary>
    internal static IReadOnlyList<(string Step, ProcessStartInfo Start)> Steps(string root, Func<string, bool> runs, Func<string?> node)
    {
        var webs = Dev.Find(root).Where(r => r.Web).ToList();
        var installs = webs.Count > 0 && Dev.NodeProblem(node()) is null
            && webs.All(w => PackageManager.Of(Path.Combine(Path.GetDirectoryName(w.Project)!, "ui")) is { Name: PackageManager.Pnpm } manager
                && Path.GetFullPath(manager.Root) == Path.GetFullPath(root) && manager.Command(runs) is not null)
            ? Dev.Installs(webs, runs) : [];
        return
        [
            ("dotnet tool restore", Child.Dotnet(["tool", "restore"], root)),
            .. installs.Select(i => (string.Join(' ', i.Command), Dev.Start(i.Command, i.Directory))),
            ("dotnet build", Child.Dotnet(["build", "-nologo", .. Child.NoBuildServers], root)),
        ];
    }

    private static string EmailsAgents(string name) => $$"""
        - **Emails** are Mailboat's Razor components in `src/{{name}}.Emails`, each held to its accepted snapshot by
          `tests/{{name}}.UnitTests/Emails` (`MAILBOAT_ACCEPT=1 dotnet test` accepts a change; look at it first, `dotnet mailboat dev`). A
          mail vendor's adapter renders one through `IEmailRenderer`; Application says what an email tells, never its markup.
        """;

    /// <summary>dotnet ef and its design package, at the EF Core Levee is built on.</summary>
    internal const string EfVersion = "10.0.15";

    [GeneratedRegex("^[A-Z][A-Za-z0-9]*(\\.[A-Z][A-Za-z0-9]*)*$")]
    private static partial Regex AppName();

    /// <summary>
    /// The credential leads an app is scaffolded with, as C# declares them, from its name (<c>Acme.Billing</c>: <c>acmebilling_</c> its clients',
    /// <c>acmebillingc_</c> its third parties' clients', <c>acmebillingk_</c> its keys'): its letters and digits lowercased, as
    /// many as leave each lead 16 characters or fewer, and at least two.
    /// </summary>
    internal static string Leads(string name)
    {
        var letters = new string([.. name.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit)]);
        var stem = letters.Length switch { > 14 => letters[..14], 1 => letters + letters, _ => letters };
        return $"new CredentialLeads {{ RegisteredClients = new(\"{stem}_\"), ThirdPartyClients = new(\"{stem}c_\"), ApiKeys = new(\"{stem}k_\") }}";
    }

    /// <summary>
    /// The Contracts class whose <c>Leads</c> declares the app's credential leads once, for the Host, the Tool and the tests: Contracts,
    /// since a Host composing itself may read nothing of an Adapter's (LEVEE013).
    /// </summary>
    internal static string Credentials(string name) => $"{name.Replace(".", "", StringComparison.Ordinal)}Credentials";

    internal static Dictionary<string, string> Templates(string name, string version, string? packageSource, NewAppShape? shape = null)
    {
        shape ??= new NewAppShape();
        var policy = $"src/{name}.{(shape.Composition ? "Composition" : "Host")}/AccessPolicy.cs";
        var files = new Dictionary<string, string>
        {
            [$"{name}.slnx"] = $$"""
                <Solution>
                  <Folder Name="/src/">
                    <Project Path="src/{{name}}.Contracts/{{name}}.Contracts.csproj" />
                    <Project Path="src/{{name}}.Domain/{{name}}.Domain.csproj" />
                    <Project Path="src/{{name}}.Application/{{name}}.Application.csproj" />
                    <Project Path="src/{{name}}.Adapters/{{name}}.Adapters.csproj" />
                {{(shape.Composition ? $"    <Project Path=\"src/{name}.Composition/{name}.Composition.csproj\" />\n" : "")}}    <Project Path="src/{{name}}.Host/{{name}}.Host.csproj" />
                {{(shape.Tool ? $"    <Project Path=\"src/{name}.Tool/{name}.Tool.csproj\" />\n" : "")}}  </Folder>
                  <Folder Name="/tests/">
                    <Project Path="tests/{{name}}.UnitTests/{{name}}.UnitTests.csproj" />
                    <Project Path="tests/{{name}}.PipelineTests/{{name}}.PipelineTests.csproj" />
                  </Folder>
                </Solution>

                """,
            ["Directory.Build.props"] = """
                <Project>
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <LangVersion>latest</LangVersion>
                    <Nullable>enable</Nullable>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                    <AnalysisLevel>latest-recommended</AnalysisLevel>
                    <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                  </PropertyGroup>
                  <ItemGroup>
                    <!-- In every project, directly: Levee's analyzers don't flow through project references. -->
                    <PackageReference Include="Levee" />
                  </ItemGroup>
                </Project>

                """,
            ["Directory.Packages.props"] = $$"""
                <Project>
                  <ItemGroup>
                    <!-- Levee's packages and tool move together. -->
                    <PackageVersion Include="Levee" Version="{{version}}" />
                    <PackageVersion Include="Levee.EntityFrameworkCore" Version="{{version}}" />
                    <PackageVersion Include="Levee.ApiAccess" Version="{{version}}" />{{(shape.SignIn ? $"\n    <PackageVersion Include=\"Levee.Identity\" Version=\"{version}\" />\n    <PackageVersion Include=\"Levee.Identity.Host\" Version=\"{version}\" />" : "")}}
                    <PackageVersion Include="Levee.Oxbow" Version="{{version}}" />
                    <PackageVersion Include="Levee.AspNetCore" Version="{{version}}" />
                    <PackageVersion Include="Levee.Mcp" Version="{{version}}" />
                    <PackageVersion Include="Levee.Testing" Version="{{version}}" />
                    <PackageVersion Include="Npgsql.EntityFrameworkCore.PostgreSQL" Version="10.0.4" />
                    <!-- dotnet ef's, at the EF Core Levee is built on: unpinned, it resolves a release net10.0 can't run. -->
                    <PackageVersion Include="Microsoft.EntityFrameworkCore.Design" Version="{{EfVersion}}" />
                    <PackageVersion Include="OpenTelemetry.Extensions.Hosting" Version="1.21.0" />
                    <PackageVersion Include="OpenTelemetry.Instrumentation.AspNetCore" Version="1.21.0" />
                    <PackageVersion Include="OpenTelemetry.Exporter.OpenTelemetryProtocol" Version="1.21.0" />
                    <PackageVersion Include="ModelContextProtocol.AspNetCore" Version="2.4.0" />
                    <PackageVersion Include="Microsoft.Extensions.Hosting" Version="10.0.0" />

                {{string.Join("\n", TestPackages.Select(p => $"    <PackageVersion Include=\"{p.Package}\" Version=\"{p.Version}\" />"))}}
                  </ItemGroup>
                </Project>

                """,
            [".config/dotnet-tools.json"] = $$"""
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
                      "version": "{{EfVersion}}",
                      "commands": ["dotnet-ef"],
                      "rollForward": false
                    }
                  }
                }

                """,
            [".editorconfig"] = """
                root = true

                [*]
                charset = utf-8
                end_of_line = lf
                insert_final_newline = true
                indent_style = space
                indent_size = 4
                trim_trailing_whitespace = true

                [*.{json,props,targets,csproj,slnx}]
                indent_size = 2

                [*.cs]
                csharp_style_namespace_declarations = file_scoped:warning

                [src/**/Migrations/**.cs]
                # dotnet ef's style, not the app's, so its output builds as written. Levee's rules still hold here.
                generated_code = true

                [tests/**.cs]
                # Test names read as sentences, and xunit needs public classes.
                dotnet_diagnostic.CA1707.severity = none
                dotnet_diagnostic.CA1515.severity = none

                """,
            [".gitattributes"] = $"""
                src/{name}.Host/catalog.json merge={CatalogMerge.Driver}

                """,
            [".gitignore"] = """
                bin/
                obj/
                TestResults/
                *.user
                .vs/
                .idea/
                .DS_Store

                """,
            ["AGENTS.md"] = $$"""
                # {{name}}

                A Levee app: the platform is a catalog of operations, and every call goes through one pipeline. Wrong code
                fails the build (LEVEE rules) or fails at the database; fix the code, never the rule.

                **Before designing anything, run `dotnet levee brief`.** It's the pinned tool's, so it's the Levee this app
                builds with, and it moves with every upgrade. It prints an index of every need an app meets (an edit two people
                make, work after a commit, a nightly run, a live screen, ...), a line each: its name and what to write for it;
                `dotnet levee brief --need <name>` prints its entry. Read what it says above its index first, and do as it says:
                what every need sits in, a need it doesn't list, the shape each is written in. Before writing a need, print its
                entry: each shape for it, Levee's and this app's own (a `[Brief]` in its code, each marked with its project), and
                read the section each names: Levee's with `dotnet levee docs <page>#<heading>`, read from the pinned tool; the
                app's, the file it names, from the app's root. Each rule the build holds says its fix in its message.

                - **This app's own:** the access policy is `{{policy}}`; the published catalog is
                  `src/{{name}}.Host/catalog.json`, which `dotnet levee diff` (and `check`) holds the build to, merged entry by
                  entry once a clone runs `{{CatalogMerge.Setup}}` (from the app's directory where it's below the repository's root:
                  `dotnet levee docs clients.md#changes-made-in-parallel`).
                - **Tests, a project for each thing they need** (`dotnet levee brief --need a-test-in-the-project-for-what-it-needs`):
                  `tests/{{name}}.UnitTests`, pure code, run before every commit, no container, database, Host or browser
                  (`dotnet test tests/{{name}}.UnitTests`); `tests/{{name}}.PipelineTests`, operations through the `Dispatcher`
                  on Postgres as the app's role, sharing `PipelineFixture.cs` (the Host on Postgres migrated as its owner
                  migrates it, one for the run, each test on a tenant of its own); and, with a web, `tests/{{name}}.BrowserTests`,
                  its pages. The build refuses a test in the wrong one, and says where it goes.
                - **Webs** (`dotnet levee generate web <Name>`, `src/{{name}}.<Name>`) serve pages and reach the platform only
                  through its typed client; what they share (the theme, the page-wide elements, elements more than one web
                  shows) is `src/{{name}}.Web`. `dotnet levee dev` runs every Host and web at once under `dotnet watch`.{{(shape.SignIn ? "\n" + SignInAgents(name) : "")}}{{(shape.Emails ? "\n" + EmailsAgents(name) : "")}}
                - **Levee is pinned**, the tool (the tool manifest, `dotnet-tools.json`) and the packages
                  (`Directory.Packages.props`) alike: move them together, to a version named exactly
                  (`dotnet tool update Levee.Cli --version <version>`), and the brief moves with them. Just after a
                  release, `--prerelease` can still resolve the version before it, from NuGet's local cache:
                  `dotnet nuget locals http-cache --clear`.

                """,

            [$"src/{name}.Contracts/{name}.Contracts.csproj"] = Project("Contracts"),
            [$"src/{name}.Contracts/Health/Ping.cs"] = $$"""
                using Levee;

                namespace {{name}}.Contracts.Health;

                public sealed record Pong(DateTimeOffset At);

                [Operation("health.ping", "anyone", Summary = "Answers with the platform's time.", Unscoped = true)]
                public sealed record Ping : IOperation<Pong>;

                """,

            [$"src/{name}.Domain/{name}.Domain.csproj"] = Project("Domain"),

            [$"src/{name}.Application/{name}.Application.csproj"] = Project("Application", references: [$"../{name}.Contracts/{name}.Contracts.csproj", $"../{name}.Domain/{name}.Domain.csproj"],
                visibleTo: [$"{name}.UnitTests"]),
            [$"src/{name}.Application/Health/PingHandler.cs"] = $$"""
                using Levee;
                using {{name}}.Contracts.Health;

                namespace {{name}}.Application.Health;

                internal sealed class PingHandler : IOperationHandler<Ping, Pong>
                {
                    public Task<Result<Pong>> HandleAsync(Ping operation, OperationContext context, CancellationToken ct) =>
                        Task.FromResult<Result<Pong>>(new Pong(context.Now));
                }

                """,

            [$"src/{name}.Adapters/{name}.Adapters.csproj"] = Project("Adapter", references: [$"../{name}.Application/{name}.Application.csproj"],
                packages: ["Levee.EntityFrameworkCore", .. shape.ApiAccess ? ["Levee.ApiAccess"] : Array.Empty<string>(), .. shape.SignIn ? ["Levee.Identity"] : Array.Empty<string>()],
                tools: ["Microsoft.EntityFrameworkCore.Design"]),
            [$"src/{name}.Adapters/AppDbContext.cs"] = $$"""
                using Levee.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore;

                namespace {{name}}.Adapters;

                /// <summary>Each operation's unit of work: one instance per operation, one transaction, committed by the pipeline.</summary>
                public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
                {
                    /// <summary>Every aggregate root's version is Postgres's xmin, so overlapping edits of one aggregate can't both commit.</summary>
                    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

                    protected override void OnModelCreating(ModelBuilder modelBuilder)
                    {
                        modelBuilder.AddLeveeAudit();
                        modelBuilder.MapModules(); // so a module this project comes to reference is mapped with no edit here
                    }
                }

                """,

            [$"src/{name}.Host/Entry.cs"] = $$"""
                namespace {{name}}.Host;

                /// <summary>The Host, for a test's <c>WebApplicationFactory&lt;Entry&gt;</c>: every web app's top-level <c>Program</c> is public and unnamespaced, so a second Host's would be ambiguous.</summary>
                public sealed class Entry;

                """,
            [$"src/{name}.Host/{CatalogFile.Name}"] = shape.SignIn ? SignInCatalog(name) : Placeholders[^1](name),
            [$"src/{name}.Host/appsettings.json"] = $$"""
                {
                  "Postgres": {
                    "Host": "",
                    "Database": "",
                    "RootCertificate": ""
                  },
                  "Logging": {
                    "LogLevel": {
                      "Default": "Information",
                      "Microsoft.AspNetCore": "Warning",
                      "Microsoft.EntityFrameworkCore.Database.Command": "Warning"
                    }
                  }
                }

                """,

            // Run before every commit, so it reaches no container, database, Host or browser (LEVEE193): the domain's rules, a
            // handler's logic, a contract's shape.
            [$"tests/{name}.UnitTests/{name}.UnitTests.csproj"] = Project("UnitTest", references: [$"../../src/{name}.Application/{name}.Application.csproj"],
                packages: ["Microsoft.NET.Test.Sdk", "xunit.v3", "xunit.runner.visualstudio"], test: true),
            [$"tests/{name}.UnitTests/Health/PongTests.cs"] = $$""""
                using System.Text.Json;
                using Levee;
                using {{name}}.Contracts.Health;

                namespace {{name}}.UnitTests.Health;

                public sealed class PongTests
                {
                    [Fact]
                    public void A_pong_is_written_as_a_client_reads_it() =>
                        Assert.Equal("""{"at":"2026-11-29T09:00:00+00:00"}""",
                            JsonSerializer.Serialize(new Pong(new DateTimeOffset(2026, 11, 29, 9, 0, 0, TimeSpan.Zero)), LeveeJson.Options));
                }

                """",
            [$"tests/{name}.PipelineTests/{name}.PipelineTests.csproj"] = Project("PipelineTest", references: [$"../../src/{name}.Host/{name}.Host.csproj"],
                packages: ["Levee.Testing", "Microsoft.AspNetCore.Mvc.Testing", "Microsoft.NET.Test.Sdk", "xunit.v3", "xunit.runner.visualstudio"], test: true),
            [$"tests/{name}.PipelineTests/PipelineFixture.cs"] = $$"""
                using Levee;
                using Levee.EntityFrameworkCore;
                using Levee.Generated;{{(shape.SignIn ? "\nusing Levee.Identity;" : "")}}
                using Levee.Testing;
                using Microsoft.AspNetCore.Hosting;
                using Microsoft.AspNetCore.Mvc.Testing;
                using Microsoft.AspNetCore.TestHost;
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Microsoft.Extensions.Logging;
                using Npgsql;
                using {{name}}.Adapters;{{(shape.Composition ? $"\nusing {name}.Composition;" : "")}}
                using {{name}}.Contracts;
                using {{name}}.Host;
                using {{name}}.PipelineTests;

                [assembly: AssemblyFixture(typeof(PipelineFixture))]

                namespace {{name}}.PipelineTests;

                /// <summary>
                /// The Host as production composes it, on Postgres as production has it: migrated by the owner, the way the app's
                /// Tool migrates it, and connected as the app's own role, held to row-level security. One for the whole run (an
                /// assembly fixture, taken by a test class's constructor), so a run starts one container and one Host, and the
                /// classes run in parallel: each test keeps to a tenant of its own instead of a database of its own.
                /// </summary>
                public sealed class PipelineFixture : IAsyncLifetime
                {
                    private readonly WebApplicationFactory<Entry> _app = new();
                    private LeveePostgres? _postgres;

                    public WebApplicationFactory<Entry> Host { get; private set; } = null!;

                    /// <summary>The database's owner, as the app's Tool connects: what a test reads past row-level security with.</summary>
                    public string Owner => _postgres!.Owner;

                    /// <summary>The billed vendor sends recorded in <paramref name="scope"/>, read as the app's role, held to that scope.</summary>
                    public Task<IReadOnlyList<BilledSend>> BilledSendsAsync(string scope) => _postgres!.BilledSendsAsync(scope, TestContext.Current.CancellationToken);

                    /// <summary>The grant store failing on demand for a test's own tenant: GrantStore.FailNext(tenant), or using var _ = GrantStore.Fail(tenant).</summary>
                    public GrantStoreFaults GrantStore { get; private set; } = null!;

                    /// <summary>Every observed product event, as Levee built it: await Observed.WaitForAsync("usage", e => e.Scope == tenant, ct).</summary>
                    public ObservedEventCapture Observed { get; private set; } = null!;{{(shape.Jobs ? "\n\n    /// <summary>A job's run held before it runs, for one operation in a test's own tenant: using var hold = Jobs.Hold<YourOperation>(tenant).</summary>\n    public JobBarrier Jobs { get; private set; } = null!;" : "")}}

                    /// <summary>The billed vendor sends recorded in <paramref name="scope"/> as a call holding <paramref name="holder"/> reads them.</summary>
                    public Task<IReadOnlyList<BilledSend>> BilledSendsHoldingAsync(string scope, string holder) =>
                        _postgres!.BilledSendsHoldingAsync(scope, holder, TestContext.Current.CancellationToken);

                    /// <summary>
                    /// Makes <paramref name="subject"/> a member of <paramref name="tenant"/> as <paramref name="role"/>, as the database's
                    /// owner: a test's first member, before anyone is there to grant one through an operation (the Tool's
                    /// LeveeOwner.GrantMembershipAsync, or a person founding their own tenant).
                    /// </summary>
                    public async Task MemberAsync(string tenant, string subject, string role = "owner")
                    {
                        var ct = TestContext.Current.CancellationToken;
                        await using var owner = new NpgsqlConnection(Owner);
                        await owner.OpenAsync(ct);
                        await using var transaction = await owner.BeginTransactionAsync(ct);
                        await LeveeOwner.GrantMembershipAsync(transaction, tenant, subject, [role], ct);
                        await transaction.CommitAsync(ct);
                    }

                    public async ValueTask InitializeAsync()
                    {
                        _postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
                        {
                            // The app's first migration makes Levee's schema (AddLeveeSchema), as it does for production's owner.
                            LeveeSchema = false,
                            Migrate = async (owner, ct) =>
                            {
                                await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(owner).Options);
                                await db.Database.MigrateAsync(ct);
                            },
                            // The modules of Levee's own the app composes, as the owner's deploy step installs them.
                            Modules = LeveeComposition.Modules,{{(shape.Composition ? $"\n            // The drains the app declares, read from its registration over the settings the test's Host reads (its\n            // appsettings, user secrets and environment, in Development): each made a role and granted, its login in the settings\n            // the Host is given. None until the app declares one.\n            Plan = LeveeHostPlan.Of<Entry>((services, configuration, environment) => services.{Register(name)}(configuration, environment))," : "")}}{{(shape.ApiAccess ? $"\n            // The app's credential leads, as its Tool writes them after the modules: the declaration the Host composes with.\n            CredentialLeads = {Credentials(name)}.Leads," : "")}}{{(shape.Jobs ? "\n            // The Host works Oxbow's queue, so it doesn't start without Oxbow's tables.\n            Jobs = true," : "")}}
                        }, TestContext.Current.CancellationToken);{{(shape.SignIn ? FixtureSignInStore : "")}}
                        // The database's settings, as a deployment's environment sets them: verified TLS, against the container's own CA.
                        Host = _app.WithWebHostBuilder(host =>
                        {
                            foreach (var (key, value) in _postgres.Settings)
                            {
                                host.UseSetting(key, value);
                            }{{(shape.SignIn ? "\n            host.UseSetting(\"Postgres:Logins:identity:Username\", \"identity\").UseSetting(\"Postgres:Logins:identity:Password\", \"identity\");" : "")}}
                            // A test sees a failure as a client does, internal and a trace to quote: what threw is in the Host's
                            // logs, written here to the output of the test whose call logged it.
                            host.ConfigureLogging(logs => logs.AddProvider(new TestOutputLogs(line => TestContext.Current.TestOutputHelper?.WriteLine(line))));
                            host.ConfigureTestServices(services =>
                            {
                                GrantStore = services.AddLeveeGrantStoreFaults();
                                Observed = services.AddLeveeObservedEvents();{{(shape.Jobs ? "\n                Jobs = services.AddLeveeJobBarrier();" : "")}}
                            });
                        });
                        // A handler failing with a code its operation doesn't declare fails its test, where production only logs it.
                        // Set on the options the Host registered, since its AddLeveeOperations takes none a test can reach.
                        Host.Services.GetRequiredService<LeveeOptions>().RefuseUndeclaredErrors = true;
                    }

                    public async ValueTask DisposeAsync()
                    {
                        // Host with it: a factory disposes the ones it made.
                        await _app.DisposeAsync();
                        if (_postgres is not null)
                        {
                            await _postgres.DisposeAsync();
                        }
                    }
                }

                """,
            [$"tests/{name}.PipelineTests/Health/PingTests.cs"] = $$"""
                using Levee;
                using Microsoft.Extensions.DependencyInjection;
                using {{name}}.Contracts.Health;

                namespace {{name}}.PipelineTests.Health;

                public sealed class PingTests(PipelineFixture pipeline)
                {
                    [Fact]
                    public async Task Ping_answers_with_the_platforms_time_through_the_pipeline_as_the_apps_role()
                    {
                        var dispatcher = pipeline.Host.Services.GetRequiredService<Dispatcher>();
                        var before = DateTimeOffset.UtcNow;

                        var pong = await dispatcher.SendAsync(new Ping(), new AnonymousPrincipal(), TestContext.Current.CancellationToken);

                        Assert.True(pong.IsSuccess, pong.Error?.Message);
                        // The operation's time is kept to Postgres's microseconds.
                        Assert.InRange(pong.Value.At, before.AddMicroseconds(-1), DateTimeOffset.UtcNow);
                    }
                }

                """,
            [$"tests/{name}.PipelineTests/CatalogTests.cs"] = $$"""
                using Levee.Generated;

                namespace {{name}}.PipelineTests;

                public sealed class CatalogTests
                {
                    [Fact]
                    public void Every_operation_says_what_it_does() =>
                        Assert.All(LeveeComposition.Catalog.All, o => Assert.False(string.IsNullOrWhiteSpace(o.Summary), $"{o.Name} has no summary."));
                }

                """,
        };
        if (shape.ApiAccess)
        {
                files[$"src/{name}.Contracts/{Credentials(name)}.cs"] = $$"""
                    using Levee;

                    namespace {{name}}.Contracts;

                    /// <summary>
                    /// The prefixes of the credentials the app hands out (API keys, clients), what a client sees on each, declared once: the
                    /// Host composes with them, and the owner writes the same into the database, so they never differ. A lead the app moves
                    /// off stays retired behind the new one, new("next_", "prior_"), so what it issued keeps working.
                    /// </summary>
                    public static class {{Credentials(name)}}
                    {
                        public static CredentialLeads Leads { get; } = {{Leads(name)}};
                    }

                    """;
        }
        Migrations(files, name);
        Processes(files, name, shape);
        if (shape.SignIn)
        {
            SignIn(files, name, shape);
        }
        if (packageSource is not null)
        {
            // Written as XML, so a path's & or < is the path's.
            files["nuget.config"] = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + new XElement("configuration",
                new XElement("packageSources", new XElement("add", new XAttribute("key", "levee"), new XAttribute("value", packageSource))))
                + "\n";
        }
        return files;
    }

    /// <summary>
    /// The catalog each release's scaffold wrote for its app, oldest first save one a later release wrote again, which moves
    /// last; the last is the one <c>new</c> writes, and
    /// ScaffoldCatalogTests proves it's what the scaffold's build serves. An app scaffolded by any release may still hold its
    /// own, so one is added here when the scaffold's catalog changes, never replaced.
    /// </summary>
    internal static readonly IReadOnlyList<Func<string, string>> Placeholders =
    [
        // 0.0.1-alpha.4
        name => $$"""
            [
              {
                "name": "health.ping",
                "access": "anyone",
                "effects": "read",
                "idempotency": "safe",
                "platform": false,
                "scope": "unscoped",
                "internal": false,
                "streams": false,
                "handled": true,
                "summary": "Answers with the platform's time.",
                "type": "{{name}}.Contracts.Health.Ping",
                "result": "{{name}}.Contracts.Health.Pong",
                "replayable": true,
                "errors": [],
                "refusals": [
                  "access.unconfigured"
                ],
                "types": {
                  "{{name}}.Contracts.Health.Ping": {
                    "kind": "record",
                    "members": []
                  },
                  "{{name}}.Contracts.Health.Pong": {
                    "kind": "record",
                    "members": [
                      {
                        "name": "at",
                        "type": "DateTimeOffset"
                      }
                    ]
                  }
                }
              }
            ]

            """,
        // 0.11.0: the policy refuses a member elsewhere access.denied.
        name => Catalog080(name).Replace("""
                  "refusals": [
                    "access.unconfigured"
            """, """
                  "refusals": [
                    "access.denied",
                    "access.unconfigured"
            """, StringComparison.Ordinal),
        // 0.8.0, and 0.12.0's again: the database holds a member to their tenants, so the policy refuses no member elsewhere.
        Catalog080,
    ];

    private static string Catalog080(string name) => $$"""
        {
          "operations": [
            {
              "name": "health.ping",
              "access": "anyone",
              "effects": "read",
              "idempotency": "safe",
              "platform": false,
              "scope": "unscoped",
              "internal": false,
              "streams": false,
              "handled": true,
              "summary": "Answers with the platform's time.",
              "type": "{{name}}.Contracts.Health.Ping",
              "result": "{{name}}.Contracts.Health.Pong",
              "replayable": true,
              "errors": [],
              "refusals": [
                "access.unconfigured"
              ],
              "types": {
                "{{name}}.Contracts.Health.Ping": {
                  "kind": "record",
                  "members": []
                },
                "{{name}}.Contracts.Health.Pong": {
                  "kind": "record",
                  "members": [
                    {
                      "name": "at",
                      "type": "DateTimeOffset"
                    }
                  ]
                }
              }
            }
          ],
          "events": [],
          "tested": {
            "operations": {
              "health.ping": {
                "sent": true,
                "codes": []
              }
            },
            "vendors": {}
          }
        }

        """;

    /// <summary>
    /// Whether the catalog is exactly one a release's scaffold wrote: a placeholder no client or job was built on, so the
    /// app's first catalog replaces it rather than changing a published one. Read from its text, so one written in a
    /// catalog format since changed is still known.
    /// </summary>
    internal static bool Scaffolded(string text) =>
        PingType().Match(text) is { Success: true } ping
        && Placeholders.Append(SignInCatalog0200).Append(SignInCatalog).Any(p => Files.Lf(p(ping.Groups[1].Value)) == Files.Lf(text));

    [GeneratedRegex("""
        "type": "([^"]+)\.Contracts\.Health\.Ping"
        """)]
    private static partial Regex PingType();

    /// <param name="tools">Packages a tool builds with (dotnet ef's design package), which flow to no project referencing this one.</param>
    /// <summary>The test projects' packages, at the versions a new app pins: a web's BrowserTest project, made later, adds any its app lacks.</summary>
    internal static readonly (string Package, string Version)[] TestPackages =
    [
        ("Microsoft.AspNetCore.Mvc.Testing", "10.0.15"),
        ("Microsoft.NET.Test.Sdk", "18.0.1"),
        ("xunit.v3", "3.2.2"),
        ("xunit.runner.visualstudio", "3.1.5"),
        ("Microsoft.Playwright", "1.65.1"),
    ];

    internal static string Project(string role, string sdk = "Microsoft.NET.Sdk", string[]? references = null, string[]? packages = null, bool test = false, bool exe = false,
        string[]? visibleTo = null, string[]? tools = null)
    {
        var items = (references ?? []).Select(r => $"""    <ProjectReference Include="{r}" />""")
            .Concat((packages ?? []).Select(p => $"""    <PackageReference Include="{p}" />"""))
            .Concat((tools ?? []).Select(p => $"""    <PackageReference Include="{p}" PrivateAssets="all" />"""))
            .Concat((visibleTo ?? []).Select(v => $"""    <InternalsVisibleTo Include="{v}" />"""))
            .ToList();
        var properties = test || exe ? $"""
                <LeveeRole>{role}</LeveeRole>
                <OutputType>Exe</OutputType>
            """ : $"""
                <LeveeRole>{role}</LeveeRole>
            """;
        var itemGroup = items.Count == 0 ? "" : $"""
              <ItemGroup>
            {string.Join("\n", items)}
              </ItemGroup>

            """;
        var usings = test ? """
              <ItemGroup>
                <Using Include="Xunit" />
              </ItemGroup>

            """ : "";
        return $"""
            <Project Sdk="{sdk}">
              <PropertyGroup>
            {properties}
              </PropertyGroup>
            {itemGroup}{usings}</Project>

            """;
    }
}
