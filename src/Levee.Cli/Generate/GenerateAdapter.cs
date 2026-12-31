using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee generate adapter</c>: a vendor's adapter of a port, from the port's own signatures read from its build,
/// over the provider client, wired where the app composes and selected by the port's setting, with a test over a fake of
/// the vendor's wire. What's left is what only the vendor's documentation or the product knows.
/// </summary>
[Brief("A vendor's API over HTTP",
    Shape = "`dotnet levee generate adapter Acme --port IPrices --transport http --acts reads` (or `idempotently`; `bykey` and `once` keyed on the port's `[SendId]`) writes the adapter over a typed provider client, its registration and a faked-wire test in the PipelineTest project; previewed until `--write`.",
    Doc = "docs/providers.md#Scaffolding an adapter")]
internal static partial class GenerateAdapter
{
    public const string Command = "generate adapter";

    public static async Task WriteAsync(Args args, string workingDirectory, TextWriter output, CancellationToken ct)
    {
        var name = args.Positional(1, "the vendor's name (AcmeRates)");
        if (!TypeName().IsMatch(name))
        {
            throw new CliException($"'{name}' isn't a vendor's name: PascalCase, like AcmeRates.");
        }
        var portName = args.Required("port", "the port it serves, as Application declares it (IShippingRates)");
        if (args.Required("transport", "how the vendor is reached: http, through Levee.Http's provider client") is not "http")
        {
            throw new CliException("--transport is http: a vendor's API over HTTP, through Levee.Http's provider client, is the one Levee scaffolds.");
        }
        var acts = args.Required("acts", "what each of the vendor's actions does there, the one thing the build can't tell: reads, idempotently, bykey or once") switch
        {
            "reads" => Acting.Reads,
            "idempotently" => Acting.Idempotently,
            "bykey" => Acting.ByKey,
            "once" => Acting.Once,
            var other => throw new CliException($"--acts is reads, idempotently, bykey or once, not {other}: what each of the vendor's actions does there, "
                + "as Acts names it (docs/providers.md#Every action is sent again)."),
        };

        var root = Files.AppRoot(workingDirectory);
        var port = await FindPortAsync(root, portName, args.Flag("no-build"), ct);
        if (acts is Acting.ByKey or Acting.Once)
        {
            Keyed(port, acts);
        }
        var adapters = Destination(root, workingDirectory, "Adapter", args.Option("project"), "--project", "the Adapter project it's written in");
        if (!References(File.ReadAllText(adapters), port.Project))
        {
            throw new CliException($"{Path.GetFileName(adapters)} doesn't reference {Path.GetFileName(port.Project)}, which declares {port.Name}. "
                + $"Fix: add <ProjectReference Include=\"{Relative(Path.GetDirectoryName(adapters)!, port.Project)}\" /> to it, or name the Adapter project that does (--project).");
        }
        var tests = Files.ProjectsOf(root, "PipelineTest") is { Count: 0 } && args.Option("tests") is null
            ? null
            : Destination(root, workingDirectory, "PipelineTest", args.Option("tests"), "--tests", "the PipelineTest project its test is written in");
        var xunit = tests is null ? false : await XunitAsync(tests, "PipelineTest", ct);
        var scaffold = new Scaffold(name, port, Files.RootNamespace(adapters), tests is null ? null : Files.RootNamespace(tests), acts, args.Flag("billed"), xunit);
        var adapterFile = Path.Combine(Path.GetDirectoryName(adapters)!, $"{name}.cs");
        var testFile = tests is null ? null : Path.Combine(Path.GetDirectoryName(tests)!, $"{name}Tests.cs");
        var serving = await ServingAsync(root, port, args.Flag("no-build"), ct);
        var own = serving.FirstOrDefault(s => s.Project == adapters && s.Type == $"{scaffold.Namespace}.{scaffold.AdapterClass}");
        Theirs(root, adapterFile, testFile, scaffold, port, own is not null);
        Competing(serving.Where(s => s != own).ToList(), scaffold, port);

        var plan = new Plan(root);
        plan.Create(adapterFile, scaffold.Adapter());
        if (!ReferencesHttp(File.ReadAllText(adapters)))
        {
            var packages = Central(adapters, root);
            plan.Edit(adapters, text => AddItem(text, "PackageReference", packages is null
                ? $"""<PackageReference Include="Levee.Http" Version="{LeveeVersion(text)}" />"""
                : """<PackageReference Include="Levee.Http" />"""));
            if (packages is not null)
            {
                plan.Edit(packages, text => AddPackageVersion(text, "Levee.Http"));
            }
        }
        if (tests is not null)
        {
            plan.Create(testFile!, scaffold.Test());
            plan.Edit(tests, text => References(text, adapters) ? text
                : AddItem(text, "ProjectReference", $"""<ProjectReference Include="{Relative(Path.GetDirectoryName(tests)!, adapters)}" />"""));
            // The test fakes the vendor's wire with Levee.Testing's, and a billed action's asserts what Levee.Testing recorded of its send.
            if (!ReferencesTesting(File.ReadAllText(tests)))
            {
                var packages = Central(tests, root);
                plan.Edit(tests, text => AddItem(text, "PackageReference", packages is null
                    ? $"""<PackageReference Include="Levee.Testing" Version="{LeveeVersion(text)}" />"""
                    : """<PackageReference Include="Levee.Testing" />"""));
                if (packages is not null)
                {
                    plan.Edit(packages, text => AddPackageVersion(text, "Levee.Testing"));
                }
            }
        }
        List<string> left = [];
        // The adapter's setup is registered by its project's own generated registration: a root need only reference the project.
        var roots = Files.ProjectsOf(root, "Composition") is { Count: > 0 } compositions ? compositions : Files.ProjectsOf(root, "Host");
        var unreferenced = roots.Where(r => !References(File.ReadAllText(r), adapters)).ToList();
        if (roots.Count == 1 && unreferenced.Count == 1)
        {
            plan.Edit(roots[0], text => AddItem(text, "ProjectReference", $"""<ProjectReference Include="{Relative(Path.GetDirectoryName(roots[0])!, adapters)}" />"""));
        }
        else if (unreferenced.Count > 0)
        {
            left.Add($"Reference {Path.GetFileName(adapters)} from each of {string.Join(", ", unreferenced.Select(Path.GetFileNameWithoutExtension))} that serves {port.Name}: it's composed wherever it's referenced.");
        }
        var hosts = Files.ProjectsOf(root, "Host");
        // A port no setting selects is served by this adapter wherever it's composed, so the Host needs its address to start.
        var placeholder = AddressPlaceholder.None;
        if (port.SelectedBy is null && hosts is [var only] && Path.Combine(Path.GetDirectoryName(only)!, "appsettings.json") is var hosted && File.Exists(hosted))
        {
            if (Address(hosted, name, ("Url", scaffold.Placeholder)) is { } address)
            {
                plan.Edit(hosted, address);
                placeholder = AddressPlaceholder.Planned;
            }
            else if (DevDatabase.HostSettings.File(hosted)[$"{name}:Url"] == scaffold.Placeholder)
            {
                placeholder = AddressPlaceholder.There;
            }
        }
        if (port.SelectedBy is { } setting)
        {
            var settings = hosts is [var host] ? Path.Combine(Path.GetDirectoryName(host)!, "appsettings.json") : null;
            var selection = settings is not null && File.Exists(settings)
                ? Select(settings, setting, scaffold.AdapterName, port.Default, plan.Display(settings))
                : new Selection(null, $"{setting} chooses {port.Name}'s adapter: set it to {scaffold.AdapterName} in each Host's configuration that uses {name}.");
            if (selection.Edit is not null)
            {
                plan.Edit(settings!, selection.Edit);
            }
            if (selection.Note is not null)
            {
                left.Add(selection.Note);
            }
        }

        var write = args.Flag("write");
        if (!write)
        {
            await output.WriteLineAsync($"{name}, {port.Name}'s adapter over HTTP. What it writes:");
            foreach (var change in plan.Changes)
            {
                await output.WriteLineAsync();
                foreach (var line in UnifiedDiff(plan.Display(change.Path), change.Before, change.After))
                {
                    await output.WriteLineAsync(line);
                }
            }
            await output.WriteLineAsync();
        }
        else
        {
            plan.Write();
            placeholder = placeholder == AddressPlaceholder.Planned ? AddressPlaceholder.Written : placeholder;
        }
        foreach (var change in plan.Changes)
        {
            await output.WriteLineAsync($"  {(change.Before is null ? "create" : "update")}  {plan.Display(change.Path)}");
        }
        foreach (var kept in plan.Kept)
        {
            await output.WriteLineAsync($"  keep    {plan.Display(kept)} (it isn't what this writes: an edit is never overwritten)");
        }
        if (!write)
        {
            await output.WriteLineAsync(plan.Changes.Count == 0 ? "\nNothing to write." : "\nNothing was written: run it again with --write to write it.");
        }
        await output.WriteLineAsync($"\nLeft for you, from {name}'s documentation and the product:");
        foreach (var line in left.Concat(scaffold.Left(plan.Display(adapterFile), tests is not null, placeholder)))
        {
            await output.WriteLineAsync($"  - {line}");
        }
    }

    /// <summary>
    /// The project of <paramref name="role"/> the scaffold goes in: the one at the path named, else the one of the name, else
    /// the app's one, and otherwise each named so the caller can say.
    /// </summary>
    internal static string Destination(string root, string workingDirectory, string role, string? named, string option, string what)
    {
        var projects = Files.ProjectsOf(root, role);
        if (named is not null)
        {
            var path = Path.GetFullPath(named, workingDirectory).TrimEnd(Path.DirectorySeparatorChar);
            if (projects.Where(p => p == path || Path.GetDirectoryName(p) == path).ToList() is [var exact])
            {
                return exact;
            }
            return projects.Where(p => Path.GetFileNameWithoutExtension(p) == named || Path.GetFileName(p) == named).ToList() switch
            {
                [var one] => one,
                [] => throw new CliException($"{named} isn't one of the app's {role} projects: {string.Join(", ", projects.Select(p => Path.GetRelativePath(root, p)))}."),
                var several => throw new CliException($"{several.Count} {role} projects are named {named}: {string.Join(", ", several.Select(p => Path.GetRelativePath(root, p)))}. "
                    + $"Fix: name one by its path ({option} {Path.GetRelativePath(workingDirectory, Path.GetDirectoryName(several[0])!)}); nothing was written."),
            };
        }
        return projects switch
        {
            [var only] => only,
            [] => throw new CliException($"The app has no {role} project (<LeveeRole>{role}</LeveeRole>) for {what}."),
            _ => throw new CliException($"Which is {what}? The app has {projects.Count} {role} projects: {string.Join(", ", projects.Select(p => Path.GetRelativePath(root, p)))}. "
                + $"Fix: name it ({option} {Path.GetFileNameWithoutExtension(projects[0])}); nothing was written."),
        };
    }

    /// <summary>
    /// The vendor's address placeholder in the one Host's appsettings.json, as this run leaves it: a preview says what
    /// <c>--write</c> would write, never that it's written.
    /// </summary>
    private enum AddressPlaceholder
    {
        None,
        Planned,
        Written,
        There,
    }

    /// <summary>What each of the vendor's actions does there, as <c>Acts</c> names it.</summary>
    private enum Acting
    {
        Reads,
        Idempotently,
        ByKey,
        Once,
    }

    /// <summary>
    /// Each port method hands its action the send id it keys on, marked <c>[SendId]</c>: a key made in the adapter would be
    /// another each run (LEVEE130).
    /// </summary>
    private static void Keyed(Port port, Acting acts)
    {
        foreach (var method in port.Methods)
        {
            if (method.SendId is not { } id)
            {
                var cancellation = method.Parameters.FirstOrDefault(p => p.Cancellation);
                var marked = method.Parameters.Where(p => p != cancellation).Select(p => $"{p.Type} {p.Name}")
                    .Append("[SendId] string sendId").Concat(cancellation is null ? [] : [$"{cancellation.Type} {cancellation.Name}"]);
                throw new CliException($"{port.Name}.{method.Name} marks no parameter [SendId], and an Acts.{acts} action's key is the send id its port's method "
                    + $"is handed, made by the operation that decides to send (LEVEE130). Fix: mark it on the port, {method.Returns} {method.Name}({string.Join(", ", marked)}), "
                    + "its handler passing operation.SendId; nothing was written.");
            }
            if (id.Clr is not ("System.String" or "System.Guid"))
            {
                throw new CliException($"{port.Name}.{method.Name} carries its send id as {id.Type}, and a key is text: a string or a Guid. "
                    + $"Fix: carry it as one ([SendId] string {id.Name}), or write this adapter by hand; nothing was written.");
            }
        }
    }

    /// <summary>A type of an Adapter project's build that implements the port, by the interfaces it implements, and the name it's given.</summary>
    private sealed record Serving(string Project, string Type, string? Name);

    /// <summary>What serves the port in every Adapter project, read from their builds: the port's own full name, whatever a source spells.</summary>
    private static async Task<List<Serving>> ServingAsync(string root, Port port, bool noBuild, CancellationToken ct)
    {
        List<Serving> found = [];
        foreach (var project in Files.ProjectsOf(root, "Adapter"))
        {
            var build = await CatalogCommand.BuildAsync(project, noBuild, ct);
            var graph = CatalogCommand.Graph(build.Target, build.Packages);
            using var context = new MetadataLoadContext(new PathAssemblyResolver([.. CatalogCommand.Frameworks(), .. graph]));
            try
            {
                found.AddRange(Types(context.LoadFromAssemblyPath(Path.GetFullPath(build.Target)))
                    .Where(t => t is { IsClass: true, IsAbstract: false } && t.GetInterfaces().Any(i => i.FullName == port.FullName))
                    .Select(t => new Serving(project, t.FullName!, t.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.FullName == "Levee.AdapterAttribute")
                        ?.ConstructorArguments.FirstOrDefault().Value as string)));
            }
            catch (FileNotFoundException e)
            {
                throw new CliException($"Can't read {Path.GetFileName(project)}'s build: it names {e.FileName ?? "an assembly"}, which isn't where its build or restore put it. Fix: build it (dotnet build {Path.GetFileName(project)}).");
            }
        }
        return found;
    }

    /// <summary>
    /// A file a run of this would write, already there, is this vendor's adapter of this port, as its build says (a rerun
    /// keeps it); anything else of the name is refused, never taken for the scaffold's own.
    /// </summary>
    private static void Theirs(string root, string adapterFile, string? testFile, Scaffold scaffold, Port port, bool built)
    {
        if (File.Exists(adapterFile) && !built)
        {
            throw new CliException($"{Relative(root, adapterFile)} is there, and its project's build has no {scaffold.AdapterClass} serving {port.FullName}: it's another port's, "
                + $"or isn't built. Fix: build it, add {port.Name}'s adapter to it by hand, or scaffold the vendor under another name; nothing was written.");
        }
        if (testFile is not null && File.Exists(testFile) && !File.Exists(adapterFile))
        {
            throw new CliException($"{Relative(root, testFile)} is there, and the adapter it would test isn't. Fix: move it aside, or scaffold the vendor under another name; nothing was written.");
        }
    }

    /// <summary>The port's other adapters, as their builds have them: what the new one must sit beside.</summary>
    private static void Competing(List<Serving> others, Scaffold scaffold, Port port)
    {
        if (!port.Selected && !port.Many && others is [var existing, ..])
        {
            // Defaulting the setting to the adapter there keeps it serving every Host that sets nothing, as it does now.
            var (kept, bare) = (Simple(existing.Type), Bare(port.Name));
            var name = new[] { kept.Length > bare.Length && kept.EndsWith(bare, StringComparison.Ordinal) ? Snake(kept[..^bare.Length]) : null, Snake(kept), $"{Snake(kept)}_kept" }
                .First(n => n is not null && n != scaffold.AdapterName)!;
            var setting = $"Providers:{bare}";
            throw new CliException($"{port.Name} has exactly one adapter, {kept}, since it names no setting to choose among them; nothing was written. "
                + $"Fix: to replace {kept}, remove it, then run this again. To keep it serving beside {scaffold.AdapterClass}, choose between them by a setting "
                + $"that defaults to it: declare [Port(SelectedBy = \"{setting}\", Default = \"{name}\")] and name it [Adapter(\"{name}\")], then run this again; "
                + $"{scaffold.AdapterClass} serves wherever {setting} is {scaffold.AdapterName}.");
        }
        if (port.Many && others.FirstOrDefault(o => o.Name is null) is { } unnamed)
        {
            throw new CliException($"{port.Name}'s set has an unnamed adapter, {Simple(unnamed.Type)}, and a set names every adapter or none (LEVEE108). "
                + $"Fix: name each of its adapters [Adapter(\"name\")], then run this again.");
        }
        if (others.FirstOrDefault(o => o.Name == scaffold.AdapterName) is { } same)
        {
            throw new CliException($"{Simple(same.Type)} is {port.Name}'s adapter named {scaffold.AdapterName} already. Fix: scaffold the vendor under another name.");
        }

        static string Simple(string full) => full[(full.LastIndexOfAny(['.', '+']) + 1)..];
    }

    /// <summary>
    /// Whether the test project imports Xunit for every file; it must reference xunit.v3 itself, whose TestContext and
    /// runner the test is written for, or it's named before anything is written.
    /// </summary>
    internal static async Task<bool> XunitAsync(string tests, string role, CancellationToken ct)
    {
        var stdout = (await Child.RunAsync(Child.Dotnet(["msbuild", tests, "-getItem:PackageReference", "-getItem:Using", "-nologo", .. Child.NoNodeReuse]),
            Child.Evaluate, ct)).Output;
        List<string> Items(JsonElement items, string kind) => items.TryGetProperty(kind, out var list)
            ? [.. list.EnumerateArray().Select(r => r.GetProperty("Identity").GetString() ?? "")]
            : [];
        var (packages, usings) = (new List<string>(), new List<string>());
        try
        {
            using var json = JsonDocument.Parse(stdout[Math.Max(0, stdout.IndexOf('{', StringComparison.Ordinal))..]);
            if (json.RootElement.TryGetProperty("Items", out var items))
            {
                (packages, usings) = (Items(items, "PackageReference"), Items(items, "Using"));
            }
        }
        catch (JsonException)
        {
            // Not what MSBuild reports for an evaluated project: what it references isn't known, and is named below.
        }
        if (!packages.Any(p => p.Equals("xunit.v3", StringComparison.OrdinalIgnoreCase)))
        {
            throw new CliException($"{Path.GetFileName(tests)} isn't on xUnit v3 (it references no xunit.v3), which its test is written for. "
                + $"Fix: name a {role} project that is (--tests), or reference xunit.v3 in it; nothing was written.");
        }
        return usings.Contains("Xunit", StringComparer.Ordinal);
    }

    private static bool Source(string path) =>
        !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    /// <summary>Whether the project's text references <paramref name="referenced"/>, by its file's name however the path's written.</summary>
    internal static bool References(string text, string referenced) =>
        ProjectReference().Matches(text).Any(m => Path.GetFileName(m.Groups[1].Value.Replace('\\', '/')) == Path.GetFileName(referenced));

    internal static bool ReferencesHttp(string text) => HttpReference().IsMatch(text);

    private static bool ReferencesTesting(string text) => TestingReference().IsMatch(text);

    private static string Relative(string from, string to) => Path.GetRelativePath(from, to).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>The Directory.Packages.props the project's versions come from, if they're central.</summary>
    internal static string? Central(string project, string root)
    {
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(project)!); dir is not null; dir = dir.Parent)
        {
            if (Path.Combine(dir.FullName, "Directory.Packages.props") is var props && File.Exists(props))
            {
                return props;
            }
            if (dir.FullName == root)
            {
                break;
            }
        }
        return null;
    }

    /// <summary>One of Levee's packages at Levee's own version: the packages move together.</summary>
    internal static string AddPackageVersion(string text, string package)
    {
        if (text.Contains($"""<PackageVersion Include="{package}" """, StringComparison.Ordinal))
        {
            return text;
        }
        if (LeveePackageVersion().Match(text) is not { Success: true } levee)
        {
            return AddItem(text, "PackageVersion", $"""<PackageVersion Include="{package}" Version="{Cli.Version}" />""");
        }
        // Among the Levee packages listed right after Levee's own, in order, so two a run adds read as one list.
        var at = levee.Index + levee.Length;
        while (LeveePackageVersionAt().Match(text, at) is { Success: true } next && next.Index == at && string.CompareOrdinal(next.Groups["package"].Value, package) < 0)
        {
            at += next.Length;
        }
        return text.Insert(at, $"{levee.Groups["indent"].Value}<PackageVersion Include=\"{package}\" Version=\"{levee.Groups["version"].Value}\" />\n");
    }

    internal static string LeveeVersion(string csproj) => LeveePackageReference().Match(csproj) is { Success: true } m ? m.Groups[1].Value : Cli.Version;

    /// <summary>The item added after the last of its kind, or in an item group of its own.</summary>
    internal static string AddItem(string text, string kind, string item)
    {
        var existing = ItemLine(kind).Matches(text);
        if (existing.Count > 0)
        {
            var last = existing[^1];
            return text.Insert(last.Index + last.Length, $"{last.Groups["indent"].Value}{item}\n");
        }
        var end = text.LastIndexOf("</Project>", StringComparison.Ordinal);
        return end < 0 ? text : text.Insert(end, $"  <ItemGroup>\n    {item}\n  </ItemGroup>\n");
    }

    private static IEnumerable<Type> Types(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.OfType<Type>();
        }
    }

    /// <summary>A method's name as its action's: FindAsync is Find.</summary>
    private static string Verb(string method) => method.EndsWith("Async", StringComparison.Ordinal) && method.Length > "Async".Length ? method[..^"Async".Length] : method;

    private static string Unticked(string name) => name.IndexOf('`', StringComparison.Ordinal) is var tick and >= 0 ? name[..tick] : name;

    /// <summary>A type as a message names it, as C# writes it: <c>Task&lt;Result&lt;int?&gt;&gt;</c>.</summary>
    private static string Shown(Type type) =>
        type.IsArray ? $"{Shown(type.GetElementType()!)}[{new string(',', type.GetArrayRank() - 1)}]"
        : Keyword(type) is { } keyword ? keyword
        : type.IsGenericType && type.GetGenericTypeDefinition().FullName == "System.Nullable`1" ? Shown(type.GetGenericArguments()[0]) + "?"
        : type.IsGenericType ? $"{Unticked(type.Name)}<{string.Join(", ", type.GetGenericArguments().Select(Shown))}>"
        : type.Name;

    /// <summary>A port's name without its interface's I: IShippingRates is ShippingRates.</summary>
    private static string Bare(string port) => port.Length > 1 && port[0] == 'I' && char.IsUpper(port[1]) ? port[1..] : port;

    /// <summary>AcmeRates is acme_rates: a provider's and an adapter's name, as operations are named.</summary>
    private static string Snake(string pascal) =>
        string.Concat(pascal.Select((c, i) => char.IsUpper(c) ? (i > 0 && !char.IsUpper(pascal[i - 1]) ? "_" : "") + char.ToLowerInvariant(c) : c.ToString()));

    private static string Identifier(string name) => Reserved.Contains(name) ? "@" + name : name;

    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal", "default",
        "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if",
        "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override",
        "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string",
        "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void",
        "volatile", "while",
    };

    private static string Literal(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    [GeneratedRegex("^[A-Z][A-Za-z0-9]*$")]
    internal static partial Regex TypeName();

    [GeneratedRegex("""<ProjectReference\s+Include="([^"]+)"[^>]*>""")]
    private static partial Regex ProjectReference();

    [GeneratedRegex("""<(?:PackageReference|ProjectReference)\b[^>]*?\sInclude="(?:[^"]*[/\\])?Levee\.Http(?:\.csproj)?"[^>]*>""")]
    private static partial Regex HttpReference();

    [GeneratedRegex("""<(?:PackageReference|ProjectReference)\b[^>]*?\sInclude="(?:[^"]*[/\\])?Levee\.Testing(?:\.csproj)?"[^>]*>""")]
    private static partial Regex TestingReference();

    [GeneratedRegex("""^(?<indent>[ \t]*)<PackageVersion\s+Include="Levee"\s+Version="(?<version>[^"]+)"\s*/>[ \t]*\n""", RegexOptions.Multiline)]
    private static partial Regex LeveePackageVersion();

    [GeneratedRegex("""\G[ \t]*<PackageVersion\s+Include="(?<package>Levee\.[^"]+)"[^>]*/>[ \t]*\r?\n""")]
    private static partial Regex LeveePackageVersionAt();

    [GeneratedRegex("""<PackageReference\s+Include="Levee"\s+Version="([^"]+)"[^>]*>""")]
    private static partial Regex LeveePackageReference();

    private static Regex ItemLine(string kind) => new($"""^(?<indent>[ \t]*)<{kind}\s[^\n]*/>[ \t]*\n""", RegexOptions.Multiline, TimeSpan.FromSeconds(1));

}
