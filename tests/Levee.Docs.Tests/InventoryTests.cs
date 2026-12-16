using System.Reflection;
using System.Text.RegularExpressions;

namespace Levee.Docs.Tests;

/// <summary>
/// The lists every new project used to be added to by hand, each rendered from <see cref="Inventory"/> and held to it, so a
/// merge that adds a project to two branches is resolved by regenerating.
/// </summary>
public sealed partial class InventoryTests
{
    private const string Workflow = ".github/workflows/test.yml";

    [Fact]
    public void The_solution_is_every_project_in_the_repository() => Repo.Holds("Levee.slnx", Inventory.Solution());

    [Fact]
    public void A_Host_side_is_named_for_its_module_and_names_its_modules_id()
    {
        var modules = Inventory.Packages.Where(p => p.Group == Inventory.Group.Module).ToDictionary(p => p.Project, Name, StringComparer.Ordinal);

        Assert.NotEmpty(modules);
        Assert.All(Inventory.Packages.Where(p => p.Library), p =>
        {
            var hosts = Inventory.Attributes(p.Project, typeof(LeveeModuleHostAttribute)).Select(a => (string)a[0].Value!).ToList();
            if (!p.Project.EndsWith(".Host", StringComparison.Ordinal))
            {
                Assert.True(hosts.Count == 0, $"{p.Project} declares [LeveeModuleHost] but isn't named <Module>.Host. Fix: name it for the module it's the Host side of.");
                return;
            }
            var module = p.Project[..^".Host".Length];
            Assert.True(modules.ContainsKey(module), $"{p.Project} is named as a Host side, but {module} isn't a module (it declares no [assembly: LeveeModule]).");
            Assert.True(hosts.Count == 1 && hosts[0] == modules[module],
                $"{p.Project} must declare [assembly: LeveeModuleHost(\"{modules[module]}\")], its module's id; it declares {(hosts.Count == 0 ? "none" : string.Join(", ", hosts))}.");
        });
    }

    /// <summary>
    /// What the build names where an app uses a module it doesn't compose (LEVEE235) is what each module's package declares: every
    /// port it provides, and every extension it adds to LeveeOptions, each with the package's id, and nothing else.
    /// </summary>
    [Fact]
    public void Each_port_and_options_core_names_a_module_for_is_that_modules()
    {
        var modules = Inventory.Packages.Where(p => p.Group == Inventory.Group.Module).Select(p => (p.Id, Assembly: Assembly.Load(p.Project))).ToList();
        var provided = modules.SelectMany(m => m.Assembly.GetCustomAttribute<LeveeModuleAttribute>()!.Provides.Select(port => $"{port.FullName} {m.Id}"));
        var named = typeof(LeveeModule).Assembly.GetTypes().Where(t => t.IsInterface)
            .Select(t => (Port: t, By: t.GetCustomAttribute<ProvidedByModuleAttribute>())).Where(p => p.By is not null).Select(p => $"{p.Port.FullName} {p.By!.Package}");
        var extended = modules.SelectMany(m => m.Assembly.GetExportedTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(e => e.IsDefined(typeof(System.Runtime.CompilerServices.ExtensionAttribute)) && e.GetParameters()[0].ParameterType == typeof(LeveeOptions))
            .Select(e => $"{e.Name} {m.Id}"));
        var declared = typeof(LeveeOptions).GetCustomAttributes<ModuleOptionsAttribute>().Select(a => $"{a.Method} {a.Package}");

        Assert.Equal(provided.Order(StringComparer.Ordinal), named.Order(StringComparer.Ordinal));
        Assert.Equal(extended.Distinct().Order(StringComparer.Ordinal), declared.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_api_page_is_every_library_with_its_tracked_api_and_its_docs()
    {
        var libraries = Inventory.Packages.Where(p => p.Library).ToList();
        var headings = Regex.Matches(ReferencePages.Api(), "^## (.+)$", RegexOptions.Multiline).Select(m => m.Groups[1].Value);
        var docs = Directory.GetFiles(AppContext.BaseDirectory, "*.xml").Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.Ordinal);

        Assert.All(libraries, p =>
        {
            Assert.True(File.Exists(Repo.Path("src", p.Project, "PublicAPI.Shipped.txt")) && File.Exists(Repo.Path("src", p.Project, "PublicAPI.Unshipped.txt")),
                $"{p.Project} ships a library with no PublicAPI.Shipped.txt and PublicAPI.Unshipped.txt. Fix: add both, with the PublicApiAnalyzers reference every package has.");
            Assert.True(docs.Contains(p.Project), $"{p.Project}.xml isn't beside the tests. Fix: <GenerateDocumentationFile>true</GenerateDocumentationFile> in its csproj.");
        });
        Assert.Equal(libraries.Select(p => p.Id), headings);
    }

    [Fact]
    public void Ci_runs_each_test_project_once_in_the_job_its_lane_names()
    {
        var tests = Inventory.TestProjects();

        Assert.Contains(tests, t => t.Project == "tests/Levee.Docs.Tests/Levee.Docs.Tests.csproj");
        Assert.All(tests, t => Assert.Null(Refusal(t)));
        var text = Repo.Read(Workflow);
        var expected = text;
        foreach (var lane in Inventory.Lanes)
        {
            var (open, close) = Block(text, $"tests {lane.Job}");
            var (start, end) = Job(text, lane.Job);
            Assert.True(start < open && close < end, $"{Workflow}'s tests {lane.Job} block isn't in its job, {lane.Job}.");
            expected = WithBlock(expected, $"tests {lane.Job}", Inventory.Steps(lane, tests));
            if (lane.Shards is { } shards)
            {
                var (matrix, _) = Block(text, $"shards {lane.Job}");
                Assert.True(start < matrix && matrix < end, $"{Workflow}'s shards {lane.Job} block isn't in its job, {lane.Job}.");
                expected = WithBlock(expected, $"shards {lane.Job}", Inventory.Matrix(shards));
            }
        }
        var outside = Inventory.Lanes.Aggregate(text, (t, l) => WithBlock(t, $"tests {l.Job}", "")).Split('\n').Where(l => !l.TrimStart().StartsWith('#'));
        Assert.DoesNotContain(outside, l => l.Contains("dotnet test ", StringComparison.Ordinal));
        Repo.Holds(Workflow, expected);
    }

    [Fact]
    public void No_shard_names_what_another_of_its_lane_does()
    {
        Assert.Contains(Inventory.Lanes, l => l.Shards is not null);
        Assert.All(Inventory.Lanes.Where(l => l.Shards is not null), lane =>
        {
            var named = lane.Shards!.SelectMany(s => s.Tests.Select(t => (Shard: s.Name, Test: t))).ToList();
            Assert.All(named, a => Assert.DoesNotContain(named, b => a != b && b.Test.StartsWith(a.Test.Contains('.', StringComparison.Ordinal) ? a.Test : $"{a.Test}.", StringComparison.OrdinalIgnoreCase)));
            Assert.DoesNotContain(lane.Shards!, s => s.Name == "the rest");
        });
    }

    [Fact]
    public void A_suite_cant_leave_ci_by_naming_no_lane()
    {
        Assert.Null(Refusal(new("benchmarks/Harness/Harness.csproj", Inventory.NoLane, Adapter: false)));
        Assert.Contains("runs under dotnet test", Refusal(new("tests/Levee.X.Tests/Levee.X.Tests.csproj", Inventory.NoLane, Adapter: true)), StringComparison.Ordinal);
        Assert.Contains("names no lane", Refusal(new("tests/Levee.X.Tests/Levee.X.Tests.csproj", null, Adapter: true)), StringComparison.Ordinal);
        Assert.Contains("names no lane", Refusal(new("tests/Levee.X.Tests/Levee.X.Tests.csproj", "Nightly", Adapter: true)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("True")]
    [InlineData("TRUE")]
    public void A_property_set_true_in_any_case_is_true(string value) => Assert.True(Inventory.IsTrue(value));

    private static string? Refusal(Inventory.TestProject test)
    {
        var lanes = string.Join(", ", Inventory.Lanes.Select(l => l.Name));
        if (test.Lane == Inventory.NoLane)
        {
            return test.Adapter
                ? $"{test.Project} runs under dotnet test but names lane {Inventory.NoLane}, so CI would never run it. Fix: <LeveeTestLane> one of {lanes}."
                : null;
        }
        return Inventory.Lanes.Any(l => l.Name == test.Lane)
            ? null
            : $"{test.Project} names no lane CI runs (<LeveeTestLane>{test.Lane}</LeveeTestLane>). Fix: <LeveeTestLane> in its csproj, one of {lanes} "
                + $"(the CI job it runs in), or {Inventory.NoLane} for a harness run as its own program; then {Repo.Rewrite}.";
    }

    private static string Name(Inventory.Package module) => (string)Inventory.Attributes(module.Project, typeof(LeveeModuleAttribute)).Single()[1].Value!;

    /// <summary>The lines of a YAML block, between <c># generated: name</c> and the <c># end-generated</c> after it.</summary>
    private static (int Open, int Close) Block(string text, string name)
    {
        var lines = text.Split('\n');
        var open = Array.FindIndex(lines, l => l.Trim() == $"# generated: {name}");
        var close = open < 0 ? -1 : Array.FindIndex(lines, open, l => l.Trim() == "# end-generated");
        Assert.True(open >= 0 && close > open, $"{Workflow} has no # generated: {name} … # end-generated.");
        return (open, close);
    }

    private static string WithBlock(string text, string name, string block)
    {
        var (open, close) = Block(text, name);
        var lines = text.Split('\n');
        return string.Join('\n', lines[..(open + 1)]) + "\n" + block + string.Join('\n', lines[close..]);
    }

    /// <summary>A job's lines: from its key under <c>jobs:</c> to the next job's.</summary>
    private static (int Start, int End) Job(string text, string job)
    {
        var lines = text.Split('\n');
        var start = Array.IndexOf(lines, $"  {job}:");
        Assert.True(start >= 0, $"{Workflow} has no job {job}.");
        var next = Array.FindIndex(lines, start + 1, l => JobKey().IsMatch(l));
        return (start, next < 0 ? lines.Length : next);
    }

    [GeneratedRegex(@"^  [a-z][a-z0-9_-]*:\s*$")]
    private static partial Regex JobKey();
}
