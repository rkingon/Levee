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
        var fires = Header().Match(source) is { Success: true } header ? (Rule: header.Groups["rule"].Value, Role: header.Groups["role"].Value)
            : throw new InvalidOperationException($"{file} opens with neither // fires: LEVEEnnn nor // role: Role.");
        var lines = source.Split('\n');
        var start = Array.FindIndex(lines, l => l.TrimStart().StartsWith("// begin-snippet: ", StringComparison.Ordinal));
        var end = Array.FindIndex(lines, l => l.Trim() == "// end-snippet");
        Assert.True(start >= 0 && end > start, $"{file} has no snippet for a page to show.");

        // As the project's ImplicitUsings has them, on a line of their own before the file's.
        var output = await Probe.CompileAsync(new Probe.Settings(fires.Role, Path: file), ImplicitUsings + "\n" + source, "Wrong", References);

        Assert.All(output.Errors, e => Assert.Equal(fires.Rule, e.Id));
        Assert.Contains(output.Errors, e => e.Location.GetLineSpan().StartLinePosition.Line - 1 is var line && line > start && line < end);
    }

    private const string ImplicitUsings =
        "global using System; global using System.Collections.Generic; global using System.Linq; global using System.Threading; global using System.Threading.Tasks;";

    [GeneratedRegex(@"\A// fires: (?<rule>LEVEE\d{3})\r?\n// role: (?<role>\w+)\r?\n")]
    private static partial Regex Header();

    /// <summary>Levee and what an adapter compiles against: EF Core and the abstractions it brings.</summary>
    private static readonly MetadataReference[] References = [.. new[] { typeof(IOperation).Assembly.Location }
        .Concat(Directory.GetFiles(AppContext.BaseDirectory, "Microsoft.EntityFrameworkCore*.dll"))
        .Concat(Directory.GetFiles(AppContext.BaseDirectory, "Microsoft.Extensions.*.dll"))
        .Select(p => MetadataReference.CreateFromFile(p))];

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
