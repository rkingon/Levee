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
    /// <param name="Shards">The job's <c>matrix.shard</c>, where its suite is split; see <see cref="Matrix"/>.</param>
    public sealed record Lane(string Name, string Job, string Step, IReadOnlyList<Shard>? Shards = null);

    /// <summary>
    /// A shard of a lane's suite: the classes (<c>InboundTests</c>) and the methods (<c>IdentityHostTests.A_l</c>, every one
    /// whose name starts so) it runs. A lane's last shard, <c>the rest</c>, is every test none of them names, so a new class or
    /// method is never left out. A test is matched as vstest's <c>~</c> does, ignoring case: two shards naming what one test
    /// matches would run it twice, which CI's shard check refuses.
    /// </summary>
    public sealed record Shard(string Name, string[] Tests);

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
                  - run: dotnet build {0} -c Release
                  - run: dotnet test {0} -c Release --no-build {1} --logger "trx;LogFileName=${{{{ matrix.shard.name }}}}.trx" --results-directory "$RUNNER_TEMP/shard" --filter "${{{{ matrix.shard.filter }}}}"
                  - if: matrix.shard.name == 'the rest'
                    run: dotnet test {0} -c Release --no-build --list-tests > "$RUNNER_TEMP/shard/listed.txt"

            """, CliShards),
        new("Integration", "integration", """
                  - run: dotnet build {0} -c Release
                  - run: dotnet test {0} -c Release --no-build {1} --logger "trx;LogFileName=${{{{ matrix.shard.name }}}}.trx" --results-directory "$RUNNER_TEMP/shard" --filter "${{{{ matrix.shard.filter }}}}"
                    env:
                      LEVEE_POSTGRES_IMAGE: ${{{{ matrix.postgres }}}}
                  - if: matrix.shard.name == 'the rest'
                    run: dotnet test {0} -c Release --no-build --list-tests > "$RUNNER_TEMP/shard/listed.txt"

            """, IntegrationShards),
        new("Web", "web", """
                  - run: dotnet test {0} -c Release --no-build {1}
                    env:
                      LEVEE_BROWSERS: required
                      # Firefox won't run as root under a HOME root doesn't own; the runner sets the container's to /github/home.
                      HOME: /root

            """),
    ];

    public const string NoLane = "None";

    /// <summary>
    /// The integration suite's shards, balanced by measured time. Its classes run in parallel but each one's tests in order,
    /// so IdentityHostTests, a quarter of the suite alone, is split by its methods.
    /// </summary>
    private static IReadOnlyList<Shard> IntegrationShards =>
    [
        new("one", ["IdentityHostTests.A_l", "IdentityHostTests.A_n", "IdentityHostTests.A_s", "IdentityHostTests.A_w", "ExactKeyTests", "InboundChildrenTests",
            "TableIsolationTests", "JobTimeoutTests", "OAuthGrantTests", "PipelineTests", "ProcessStepKeyTests", "RoleResetTests", "TestingTests"]),
        new("two", ["IdentityHostTests.A_c", "IdentityHostTests.A_d", "IdentityHostTests.A_g", "IdentityHostTests.A_r", "BilledSendUpgradeFromAlpha5Tests",
            "InboundConnectionTests", "InboundPlatformTests", "InboundPollTests", "JobEndTests", "JobEndUpgradeTests", "JoiningTests", "ReleaseUpgradeTests",
            "SealedCredentialTests"]),
        new("three", ["IdentityHostTests.A_f", "IdentityHostTests.A_h", "IdentityHostTests.A_m", "IdentityHostTests.A_p", "IdentityHostTests.A_t", "ChildRowTests",
            "CredentialHandoverTests", "HeldSocketTests", "HostHealthTests", "InboundSocketTests", "InboundTests", "LongStepTests", "OAuthExchangeTests",
            "SchemaAgainTests"]),
    ];

    /// <summary>
    /// The CLI suite's shards, balanced by measured time. Its scaffold tests each build an app from scratch, minutes of a
    /// runner's few cores, one after another within their class: each long one gets a runner of its own.
    /// </summary>
    private static IReadOnlyList<Shard> CliShards =>
    [
        new("one-line", ["ScaffoldOneLineTests"]),
        new("pipeline, tool", ["ScaffoldPipelineTests", "ScaffoldToolTests"]),
        new("adapter, symlink", ["ScaffoldAdapterTests.An_action_that_acts", "ScaffoldSymlinkTests"]),
        new("dev", ["ScaffoldDevTests"]),
        new("search migrations", ["ScaffoldSearchMigrationTests"]),
        new("web, check", ["ScaffoldWebTests", "ScaffoldAdapterTests.The_scaffold_builds", "DiagramDiffGitTests", "CliTests"]),
    ];

    /// <summary>A sharded job's <c>matrix.shard</c>: each shard's filter, then the rest's, the negation of them all.</summary>
    public static string Matrix(IReadOnlyList<Shard> shards)
    {
        // A class's dots keep InboundTests from matching InboundPollTests; a method's name is matched as it starts.
        static string Match(string test) => test.Contains('.', StringComparison.Ordinal) ? $".{test}" : $".{test}.";
        var text = new StringBuilder("        shard:\n");
        foreach (var (name, tests) in shards)
        {
            text.Append(CultureInfo.InvariantCulture, $"          - name: {name}\n            filter: {string.Join('|', tests.Select(t => $"FullyQualifiedName~{Match(t)}"))}\n");
        }
        var rest = shards.SelectMany(s => s.Tests).Select(t => $"FullyQualifiedName!~{Match(t)}");
        return text.Append(CultureInfo.InvariantCulture, $"          - name: the rest\n            filter: {string.Join('&', rest)}\n").ToString();
    }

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
