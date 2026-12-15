using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A page's wrong shape is code the build refuses, so it's held to that: each file in docs/Examples/Wrong compiles in the role
/// it names to exactly the rule it names, raised inside its snippet, the lines the page shows. Its right shape builds in the
/// examples' own projects, where the build refusing it would fail the solution.
/// </summary>
public sealed partial class SnippetTests
{
    private static readonly string Wrong = Path.Combine(Repo(), "docs", "Examples", "Wrong");

    public static TheoryData<string> Files() => [.. Directory.GetFiles(Wrong, "*.cs").Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Files))]
    public async Task A_wrong_shape_fails_the_build_with_its_rule_where_the_page_shows_it(string file)
    {
        var source = await File.ReadAllTextAsync(Path.Combine(Wrong, file), TestContext.Current.CancellationToken);
        var (rule, role) = Header().Match(source) is { Success: true } header ? (header.Groups["rule"].Value, header.Groups["role"].Value)
            : throw new InvalidOperationException($"{file} opens with neither // fires: LEVEEnnn (or nothing) nor // role: Role.");
        var (start, end) = Region(file, source);

        // As the project's ImplicitUsings has them, on a line of their own before the file's.
        // As the solution builds its projects: nullable on, every warning an error, but the SDK's own NoWarn (a reference built
        // on another version of a package the project resolves, which the runtime unifies).
        // A shape only wrong beside another project (a module's Contracts) gets one, as small as the shape needs.
        MetadataReference[] beside = Beside().Match(source) is { Success: true } other ? [await ContractsBeside(other.Groups["assembly"].Value)] : [];
        var output = await Probe.CompileAsync(new Probe.Settings(role, Path: file, WarningsAsErrors: true, NoWarn: ["CS1701", "CS1702"]), ImplicitUsings + "\n" + source,
            "Wrong", [.. ReferencesOf(role), .. beside]);

        // A shape no rule can judge (where an invariant lives) compiles clean, so the page shows code that runs, wrong for the reason it gives.
        if (rule == Nothing)
        {
            Assert.Empty(output.Errors);
            return;
        }
        Assert.All(output.Errors, e => Assert.Equal(rule, e.Id));
        Assert.Contains(output.Errors, e => e.Location.GetLineSpan().StartLinePosition.Line - 1 is var line && line > start && line < end);
    }

    [Fact]
    public void A_wrong_shape_shows_exactly_one_region()
    {
        const string Two = "// begin-snippet: a\nx\n// end-snippet\n// begin-snippet: b\ny\n// end-snippet\n";

        Assert.Equal((0, 2), Region("One.cs", "// begin-snippet: a\nx\n// end-snippet\n"));
        Assert.Contains("exactly one", Assert.Throws<InvalidOperationException>(() => Region("Two.cs", Two)).Message, StringComparison.Ordinal);
        Assert.Contains("exactly one", Assert.Throws<InvalidOperationException>(() => Region("None.cs", "x")).Message, StringComparison.Ordinal);
    }

    /// <summary>The lines of a wrong shape's one region: a second would be shown without being held to the rule.</summary>
    private static (int Start, int End) Region(string file, string source)
    {
        var lines = source.Split('\n').Select(l => l.Trim()).ToArray();
        var starts = lines.Select((l, i) => (l, i)).Where(x => x.l.StartsWith("// begin-snippet: ", StringComparison.Ordinal)).Select(x => x.i).ToList();
        var ends = lines.Select((l, i) => (l, i)).Where(x => x.l == "// end-snippet").Select(x => x.i).ToList();
        return starts.Count == 1 && ends.Count == 1 && ends[0] > starts[0]
            ? (starts[0], ends[0])
            : throw new InvalidOperationException($"{file} shows {starts.Count} regions: a wrong shape shows exactly one, the lines its rule is raised in.");
    }

    private const string ImplicitUsings =
        "global using System; global using System.Collections.Generic; global using System.Linq; global using System.Threading; global using System.Threading.Tasks;";

    private const string Nothing = "nothing";

    [GeneratedRegex(@"\A// fires: (?<rule>LEVEE\d{3}|nothing)\r?\n// role: (?<role>\w+)\r?\n")]
    private static partial Regex Header();

    [GeneratedRegex(@"\A// fires: [^\n]*\n// role: [^\n]*\n// beside: (?<assembly>[\w.]+)\r?\n")]
    private static partial Regex Beside();

    /// <summary>A Contracts project of one public operation, named <paramref name="assembly"/>.</summary>
    private static async Task<MetadataReference> ContractsBeside(string assembly)
    {
        var output = await Probe.CompileAsync("Contracts", $$"""
            namespace {{assembly}}
            {
                [Levee.Operation("beside.ping", "member", Platform = true)] public sealed record Ping : Levee.IOperation<int>;
            }
            """, assembly, GeneratorTests.Levee);
        Assert.Empty(output.Errors);
        return output.Reference();
    }

    /// <summary>
    /// What the example project of <paramref name="role"/> compiles against, as its build wrote it: a wrong shape sees what a
    /// right one in that role does, and nothing that would raise another rule.
    /// </summary>
    private static MetadataReference[] ReferencesOf(string role)
    {
        var examples = Path.Combine(Repo(), "docs", "Examples");
        // The app's own project of the role (Examples.Adapters), not a module's beside it (Examples.Onboarding.Adapters).
        var project = Directory.GetFiles(examples, "*.csproj", SearchOption.AllDirectories)
            .Where(p => Path.GetFileNameWithoutExtension(p).Count(c => c == '.') == 1)
            .SingleOrDefault(p => File.ReadAllText(p).Contains($"<LeveeRole>{role}</LeveeRole>", StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"No project in docs/Examples is a {role}: a wrong shape's role is one an example has.");
        // The configuration these tests were built in, never the newest file: a manifest is rewritten only when it differs, so a
        // Release one unchanged since is older than a Debug one written since, and would lose to it.
        var configuration = typeof(SnippetTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        var written = Path.Combine(Path.GetDirectoryName(project)!, "obj", $"references.{configuration}.txt");
        if (!File.Exists(written))
        {
            throw new InvalidOperationException($"{Path.GetFileName(project)} hasn't been built in {configuration}: build the solution in {configuration} first.");
        }
        // Less the Host parts a Host maps, and the Host sides of Levee's modules it activates or maps: a wrong shape shows one thing
        // wrong, and a part or a Host side it doesn't map or activate would be another (LEVEE196).
        var references = File.ReadAllLines(written).Where(l => l.Length > 0).ToList();
        var parts = Directory.GetFiles(examples, "*.csproj", SearchOption.AllDirectories)
            .Where(p => role == "Host" && File.ReadAllText(p).Contains("<LeveeRole>HostPart</LeveeRole>", StringComparison.Ordinal))
            .Select(p => Path.GetFileNameWithoutExtension(p) + ".dll")
            .ToHashSet(StringComparer.Ordinal);
        var hosts = role == "Host" ? ModuleHosts(references).ToHashSet(StringComparer.Ordinal) : [];
        return [.. references.Where(l => !parts.Contains(Path.GetFileName(l)) && !hosts.Contains(l)).Select(p => MetadataReference.CreateFromFile(p))];
    }

    /// <summary>The references that are a module's Host side: each declares <c>[assembly: LeveeModuleHost]</c>, read from its metadata.</summary>
    internal static IEnumerable<string> ModuleHosts(IEnumerable<string> references) => references.Where(path =>
    {
        using var pe = new PEReader(File.OpenRead(path));
        if (!pe.HasMetadata || pe.GetMetadataReader() is not { IsAssembly: true } metadata)
        {
            return false;
        }
        return metadata.GetAssemblyDefinition().GetCustomAttributes().Select(metadata.GetCustomAttribute).Any(a =>
            a.Constructor.Kind == HandleKind.MemberReference
            && metadata.GetMemberReference((MemberReferenceHandle)a.Constructor).Parent is { Kind: HandleKind.TypeReference } parent
            && metadata.GetTypeReference((TypeReferenceHandle)parent) is var type
            && metadata.GetString(type.Namespace) == "Levee" && metadata.GetString(type.Name) == nameof(LeveeModuleHostAttribute));
    });

    [Fact]
    public async Task A_Host_side_is_told_by_its_attribute_not_by_its_name()
    {
        var dir = Directory.CreateTempSubdirectory("levee-hosts-").FullName;
        try
        {
            async Task<string> Emit(string name, string source)
            {
                var path = Path.Combine(dir, name + ".dll");
                var emitted = (await Probe.CompileAsync("", source, name, GeneratorTests.Levee)).Compilation.Emit(path);
                Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
                return path;
            }
            var marked = await Emit("Acme.Fourth", """[assembly: Levee.LeveeModuleHost("fourth")]""");
            var named = await Emit("Acme.Unmarked.Host", "public sealed class Unmarked;");

            Assert.Equal([marked], ModuleHosts([marked, named, typeof(IOperation).Assembly.Location]));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Levee.slnx")))
        {
            dir = dir.Parent;
        }
        return dir.FullName;
    }
}
