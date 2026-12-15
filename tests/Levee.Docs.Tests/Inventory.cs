using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Levee.EntityFrameworkCore;

namespace Levee.Docs.Tests;

/// <summary>
/// The repository's projects, as each one's own folder declares it. The solution, the package tables, the API page and
/// CI's test steps are rendered from this, so a project is added in its folder and the lists are regenerated, never edited.
/// </summary>
internal static class Inventory
{
    /// <summary>How a reader meets the packages: what everything is built on, the modules, their Host sides, the rest, the tool.</summary>
    public enum Group
    {
        Core,
        Module,
        HostSide,
        Companion,
        Tooling,
    }

    /// <param name="Project">The project's folder under src/, which is its assembly's name.</param>
    /// <param name="Tool">Packed as a dotnet tool: run, never referenced.</param>
    public sealed record Package(string Project, string Id, string Description, bool Tool, Group Group)
    {
        /// <summary>A library an app references: its public API tracked, its XML docs shipped.</summary>
        public bool Library => !Tool;
    }

    /// <summary>Every project, repo-relative with '/', tracked or not yet added, never one git ignores (a build's output).</summary>
    public static IReadOnlyList<string> Projects { get; } = Discover();

    /// <summary>Every package Levee ships, by group, then by id.</summary>
    public static IReadOnlyList<Package> Packages { get; } = [.. ReadPackages().OrderBy(p => p.Group).ThenBy(p => p.Id, StringComparer.Ordinal)];

    // --- The solution. ---

    /// <summary>Levee.slnx: every project, in the folder its path names, folders and projects in ordinal order.</summary>
    public static string Solution()
    {
        var text = new StringBuilder("<Solution>\n");
        foreach (var folder in Projects.GroupBy(p => "/" + string.Join('/', p.Split('/')[..^2]) + "/").OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $"  <Folder Name=\"{folder.Key}\">\n");
            foreach (var project in folder.OrderBy(p => Path.GetFileNameWithoutExtension(p), StringComparer.Ordinal))
            {
                text.Append(CultureInfo.InvariantCulture, $"    <Project Path=\"{project}\" />\n");
            }
            text.Append("  </Folder>\n");
        }
        return text.Append("</Solution>\n").ToString();
    }

    // --- CI's test steps. ---

    /// <summary>A CI job's test steps: each project's <c>dotnet test</c>, as the job's lane runs it.</summary>
    public sealed record Lane(string Name, string Job, string Step);

    /// <summary>
    /// What every step runs its suite with: each test named as it finishes, and a suite in which no test starts or finishes
    /// for ten minutes, far past the slowest test, stopped with the tests still running named, where a hang otherwise sat
    /// silent until the job timed out.
    /// </summary>
    public const string Watched = "--blame-hang-timeout 10m --blame-hang-dump-type none --logger \"console;verbosity=normal\"";

    /// <summary>The lanes a test project names in its <c>&lt;LeveeTestLane&gt;</c>; <c>None</c> runs under no job.</summary>
    public static IReadOnlyList<Lane> Lanes { get; } =
    [
        new("Build", "build", """
                  - run: dotnet test {0} -c Release --no-build {1}
                    env:
                      LEVEE_POSTGRES_IMAGE: ${{{{ matrix.postgres }}}}

            """),
        new("Cli", "cli", """
                  - run: dotnet test {0} -c Release --no-build {1} --filter "${{{{ matrix.shard.filter }}}}"

            """),
        new("Web", "web", """
                  - run: dotnet test {0} -c Release --no-build {1}
                    env:
                      LEVEE_BROWSERS: required
                      # Firefox won't run as root under a HOME root doesn't own; the runner sets the container's to /github/home.
                      HOME: /root

            """),
    ];

    public const string NoLane = "None";

    /// <param name="Adapter">References the test adapter, so <c>dotnet test</c> runs it: a suite, not a harness run as its own program.</param>
    public sealed record TestProject(string Project, string? Lane, bool Adapter);

    /// <summary>Each test project, as its build evaluates it (Release, as CI builds), with the lane it names.</summary>
    public static IReadOnlyList<TestProject> TestProjects() =>
        [.. Projects.AsParallel().AsOrdered().WithDegreeOfParallelism(Environment.ProcessorCount)
            .Select(p => (Project: p, Evaluated: Evaluate(p)))
            .Where(p => IsTrue(Property(p.Evaluated, "IsTestProject")))
            .Select(p => new TestProject(p.Project, Property(p.Evaluated, "LeveeTestLane") is { Length: > 0 } lane ? lane : null,
                p.Evaluated.GetProperty("Items").TryGetProperty("PackageReference", out var references)
                    && references.EnumerateArray().Any(r => r.GetProperty("Identity").GetString() == "xunit.runner.visualstudio")))];

    /// <summary>A lane's steps, one per project in it, by path.</summary>
    public static string Steps(Lane lane, IEnumerable<TestProject> tests) =>
        string.Concat(tests.Where(t => t.Lane == lane.Name).Select(t => t.Project).Order(StringComparer.Ordinal)
            .Select(p => string.Format(CultureInfo.InvariantCulture, lane.Step.ReplaceLineEndings("\n"), p[..p.LastIndexOf('/')], Watched)));

    // --- Reading. ---

    private static List<string> Discover()
    {
        var git = Run("git", ["ls-files", "--cached", "--others", "--exclude-standard", "--", "*.csproj"]);
        return [.. git.Split('\n', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    private static IEnumerable<Package> ReadPackages()
    {
        var contract = typeof(LeveeModule).Assembly.GetName().Name;
        var schemas = typeof(ModuleSchema).Assembly.GetName().Name;
        foreach (var path in Projects.Where(p => p.StartsWith("src/", StringComparison.Ordinal) && p.Count(c => c == '/') == 2))
        {
            var csproj = XDocument.Parse(Repo.Read(path));
            if (!IsTrue(Says(csproj, "IsPackable")))
            {
                continue;
            }
            var project = path.Split('/')[1];
            var tool = IsTrue(Says(csproj, "PackAsTool"));
            var group = tool ? Group.Tooling
                : project == contract || project == schemas ? Group.Core
                : Declares(project, typeof(LeveeModuleAttribute)) ? Group.Module
                : Declares(project, typeof(LeveeModuleHostAttribute)) ? Group.HostSide
                : Group.Companion;
            yield return new Package(project, Says(csproj, "PackageId") ?? project,
                Says(csproj, "Description")!.Replace("$(LeveeTagline) ", "", StringComparison.Ordinal), tool, group);
        }
    }

    /// <summary>As MSBuild reads a boolean: <c>True</c> is <c>true</c>.</summary>
    public static bool IsTrue(string? value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    private static string? Says(XDocument csproj, string property) => csproj.Descendants(property).FirstOrDefault()?.Value;

    public static bool Declares(string assembly, Type attribute) => Attributes(assembly, attribute).Any();

    /// <summary>An assembly-level attribute's constructor arguments, read as metadata so no internal member is reached.</summary>
    public static IEnumerable<IList<CustomAttributeTypedArgument>> Attributes(string assembly, Type attribute) =>
        Assembly.Load(assembly).GetCustomAttributesData().Where(a => a.AttributeType == attribute).Select(a => a.ConstructorArguments);

    private static JsonElement Evaluate(string project) =>
        JsonDocument.Parse(Run("dotnet", ["msbuild", project, "-nologo", "-p:Configuration=Release",
            "-getProperty:IsTestProject", "-getProperty:LeveeTestLane", "-getItem:PackageReference"])).RootElement;

    private static string? Property(JsonElement evaluated, string name) => evaluated.GetProperty("Properties").GetProperty(name).GetString();

    private static string Run(string file, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(file, arguments) { WorkingDirectory = Repo.Root, RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{file} {string.Join(' ', start.ArgumentList)} failed: {output}{error.Result}");
        }
        return output.ReplaceLineEndings("\n");
    }
}
