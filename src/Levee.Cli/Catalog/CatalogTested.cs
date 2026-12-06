using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Levee.Cli;

internal static partial class CatalogCommand
{
    /// <summary>The project's build read as <see cref="Read(Build)"/> reads it, with what the app's tests assert of it (<see cref="TestedAsync"/>).</summary>
    /// <param name="properties">Arguments every build is made with that move what it reads (<see cref="Check.Apart"/>).</param>
    internal static async Task<CatalogView> ReadProjectAsync(string project, bool noBuild, CancellationToken ct, IReadOnlyList<string>? properties = null) =>
        await TestedAsync(project, await BuildAsync(project, noBuild, ct, properties), noBuild, ct, properties);

    /// <summary>
    /// A composition root's catalog (a Host's, a Tool's, a Composition's) with what the app's Test projects assert of it,
    /// every one's together, a secondary one's too: each built (or, with <paramref name="noBuild"/>, read where it was), and
    /// only its own assembly's published assertions read, by name and type, against what this build declares. Anything else's
    /// catalog is what it declares alone. A Test project whose build can't be read fails the read: coverage left out would
    /// read as coverage dropped.
    /// </summary>
    internal static async Task<CatalogView> TestedAsync(string project, Build build, bool noBuild, CancellationToken ct, IReadOnlyList<string>? properties = null)
    {
        var catalog = Read(build);
        if (build.Role is not ("Host" or "Tool" or "Composition"))
        {
            return catalog;
        }
        var assertions = new List<Assertion>();
        foreach (var test in await TestProjectsAsync(project, ct))
        {
            var built = await BuildAsync(test, noBuild, ct, properties);
            assertions.AddRange(Assertions(built));
        }
        return catalog with { Tested = Tested(catalog, assertions) };
    }

    /// <summary>One thing a test assembly publishes it asserts: a send, a code on a send, a status on a wire.</summary>
    internal sealed record Assertion(string Kind, string Name, string? Type = null, string? Code = null, int Status = 0);

    /// <summary>What <paramref name="assertions"/> assert of what <paramref name="catalog"/> declares: nothing it doesn't declare, and nothing twice.</summary>
    internal static TestedView Tested(CatalogView catalog, IEnumerable<Assertion> assertions)
    {
        var operations = new SortedDictionary<string, (bool Sent, SortedSet<string> Codes)>(StringComparer.Ordinal);
        var vendors = new SortedDictionary<string, SortedSet<int>>(StringComparer.Ordinal);
        var declared = catalog.Operations.ToDictionary(o => o.Name, StringComparer.Ordinal);
        var mapped = catalog.Maps.Select(m => (m.Provider, m.Status)).ToHashSet();
        foreach (var assertion in assertions)
        {
            if (assertion.Kind == "answered")
            {
                if (mapped.Contains((assertion.Name, assertion.Status)))
                {
                    (vendors.TryGetValue(assertion.Name, out var statuses) ? statuses : vendors[assertion.Name] = []).Add(assertion.Status);
                }
                continue;
            }
            // By name and type: another app's operation of the same name, a Test project's own, is none of this one's.
            if (!declared.TryGetValue(assertion.Name, out var op) || op.Type != assertion.Type
                || (assertion.Code is { } code && !op.Errors.Contains(code, StringComparer.Ordinal)))
            {
                continue;
            }
            var (sent, codes) = operations.TryGetValue(op.Name, out var held) ? held : (false, new SortedSet<string>(StringComparer.Ordinal));
            if (assertion.Code is { } asserted)
            {
                codes.Add(asserted);
            }
            operations[op.Name] = (sent || assertion.Kind == "sent", codes);
        }
        return new(operations.ToDictionary(o => o.Key, o => new OperationTested(o.Value.Sent, [.. o.Value.Codes]), StringComparer.Ordinal),
            vendors.ToDictionary(v => v.Key, v => (IReadOnlyList<int>)[.. v.Value], StringComparer.Ordinal));
    }

    /// <summary>What a Test project's assembly publishes it asserts, read in a context of its own, so nothing of it joins the target's catalog.</summary>
    internal static List<Assertion> Assertions(Build test)
    {
        using var context = new MetadataLoadContext(new PathAssemblyResolver([.. Frameworks(), .. Graph(test.Target, test.Packages)]));
        try
        {
            return [.. context.LoadFromAssemblyPath(test.Target).GetCustomAttributesData().Select(Of).OfType<Assertion>()];
        }
        catch (FileNotFoundException e)
        {
            throw new CliException($"Can't read what {Path.GetFileName(test.Target)} asserts: {e.Message} Fix: build it (dotnet build), so the catalog reads every Test project.");
        }

        static Assertion? Of(CustomAttributeData data) => (data.AttributeType.FullName, data.ConstructorArguments.Select(a => a.Value).ToArray()) switch
        {
            ("Levee.LeveeSentAttribute", [string name, string type]) => new("sent", name, type),
            ("Levee.LeveeAssertedAttribute", [string name, string type, string code]) => new("asserted", name, type, code),
            ("Levee.LeveeAnsweredAttribute", [string provider, int status]) => new("answered", provider, Status: status),
            _ => null,
        };
    }

    /// <summary>
    /// The app's Test projects that reach <paramref name="project"/>'s operations: among the solution's projects (the
    /// nearest solution's, else every project under the project's directory), each whose project references reach the
    /// project, or an Application or Composition project it reaches, and whose evaluated <c>LeveeRole</c> is Test.
    /// </summary>
    private static async Task<List<string>> TestProjectsAsync(string project, CancellationToken ct)
    {
        project = Path.GetFullPath(project);
        var reached = Closure(project).Where(p => p != project).ToList();
        var reachedRoles = await RolesAsync(reached, ct);
        // Roles as the projects evaluate them: one an import or a property sets is the same role.
        var composing = reached.Where((_, i) => reachedRoles[i] is "Application" or "Composition").Append(project).ToHashSet(StringComparer.Ordinal);
        var candidates = SolutionProjects(project).Where(p => p != project && Closure(p).Overlaps(composing)).ToList();
        var roles = await RolesAsync(candidates, ct);
        return [.. candidates.Where((_, i) => roles[i] == "Test").Order(StringComparer.Ordinal)];
    }

    /// <summary>Each project's evaluated <c>LeveeRole</c>, in order.</summary>
    private static Task<string[]> RolesAsync(IEnumerable<string> projects, CancellationToken ct) => Task.WhenAll(projects.Select(async p =>
    {
        var ran = await Child.RunAsync(Child.Dotnet(["msbuild", p, .. Child.NoNodeReuse, "-getProperty:LeveeRole", "-nologo"]), Child.Evaluate, ct);
        return ran.Code == 0 ? ran.Output.Trim() : throw new CliException($"Reading {Path.GetFileName(p)}'s role failed:{Environment.NewLine}{ran.Said}".TrimEnd());
    }));

    /// <summary>The projects of the nearest solution at or above <paramref name="project"/>; with none, every project under its directory.</summary>
    private static List<string> SolutionProjects(string project)
    {
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(project)!); dir is not null; dir = dir.Parent)
        {
            if (dir.EnumerateFiles("*.slnx").FirstOrDefault() is { } slnx)
            {
                return [.. XDocument.Load(slnx.FullName).Descendants("Project").Select(p => (string?)p.Attribute("Path")).OfType<string>()
                    .Select(p => Path.GetFullPath(Path.Combine(dir.FullName, p.Replace('\\', Path.DirectorySeparatorChar)))).Where(File.Exists)];
            }
            if (dir.EnumerateFiles("*.sln").FirstOrDefault() is { } sln)
            {
                return [.. SlnProject().Matches(File.ReadAllText(sln.FullName)).Select(m => m.Groups[1].Value)
                    .Select(p => Path.GetFullPath(Path.Combine(dir.FullName, p.Replace('\\', Path.DirectorySeparatorChar)))).Where(File.Exists)];
            }
        }
        return [.. Directory.EnumerateFiles(Path.GetDirectoryName(project)!, "*.csproj", SearchOption.AllDirectories)];
    }

    [GeneratedRegex("""
        ^Project\("[^"]*"\)\s*=\s*"[^"]*",\s*"([^"]+\.csproj)"
        """, RegexOptions.Multiline)]
    private static partial Regex SlnProject();

    /// <summary>The project and every project its <c>ProjectReference</c>s reach, transitively, by full path.</summary>
    private static HashSet<string> Closure(string project)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>([Path.GetFullPath(project)]);
        while (pending.TryDequeue(out var at))
        {
            if (!reached.Add(at) || !File.Exists(at))
            {
                continue;
            }
            foreach (var include in XDocument.Load(at).Descendants().Where(e => e.Name.LocalName == "ProjectReference")
                .SelectMany(e => ((string?)e.Attribute("Include") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
            {
                pending.Enqueue(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(at)!, include.Replace('\\', Path.DirectorySeparatorChar))));
            }
        }
        return reached;
    }
}
