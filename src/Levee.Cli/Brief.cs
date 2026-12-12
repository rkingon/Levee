using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Levee.Analyzers;
using Microsoft.CodeAnalysis;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee brief</c>: what an agent reads before it designs anything, read from the code it describes, never
/// written beside it. Each shape from the <c>[Brief]</c> on its type, in the package assemblies the tool ships, and each
/// rule from its descriptor, so the brief is the pinned version's own; in an app, beside them, each <c>[Brief]</c> in the
/// app's own assemblies (its projects, a module's), so an agent reads the app's shapes where it reads Levee's.
/// </summary>
internal static partial class Brief
{
    public const string Command = "brief";

    /// <summary>
    /// The site's tree for the tool's own version, as the build named it (<c>LeveeDocs</c> in Directory.Build.props), so a
    /// page a brief names is the page as the pinned version has it.
    /// </summary>
    public static string Site { get; } = typeof(Brief).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "LeveeDocs").Value!;

    /// <summary>
    /// What a need the brief doesn't list means, said alike wherever an agent starts: Levee has no shape for it, not that the
    /// app goes without it. An agent read "name it as a gap rather than build one" as leaving a feature out.
    /// </summary>
    public const string Unlisted = """
        The brief lists Levee's shapes, not the app's features: build everything the app needs. A feature the index doesn't
        name (an email, a text message, a payment) is most often a need it does (a vendor's API over HTTP, work after a
        commit); one with no shape is still built, from the shapes there are (an operation, a port and adapter, a job), its
        missing shape named as Levee's gap. Never leave a feature out because the brief doesn't name it, nor build a
        framework's kind of shape (a pipeline, a ledger, a dispatcher) around it.
        """;

    /// <summary>
    /// The brief's one ask beyond its shapes, said alike wherever an agent starts (the brief, its page, a scaffold's
    /// AGENTS.md): many ways compile, and only the conventional one is the same in every app.
    /// </summary>
    /// <remarks>Never Levee's repository: an app has its packages and its tool, not Levee's source.</remarks>
    /// <param name="api">Where every public signature is: the version's API page.</param>
    public static string Idiomatic(string api) => $"""
        Write each need in the shape it names, as Levee's own code does: its types, names, project and wiring, never an
        equivalent of your own. The build refuses many wrong shapes, not all: compiling doesn't make it the shape. Every
        public type and member, with its signature and summary, is on the API page, {api}. A page's C# is compiled as it's
        shown; where a page shows too little, read its section whole and the sections it links before inventing, and name
        what's still missing as Levee's gap.
        """;

    public static async Task RunAsync(Args args, string directory, TextWriter output, CancellationToken ct)
    {
        var (own, unread) = await AppAsync(args, directory, ct);
        await output.WriteAsync(Render([.. Shapes(Types()), .. own], Rules(), Model(), unread));
    }

    /// <summary>
    /// The app's own shapes: each <c>[Brief]</c> on a type, public or not, in the roled assemblies a Host builds with (the
    /// app's projects it references, a module's, a roled package), read as <c>catalog</c> reads the Host, from every Host the
    /// app's solution lists, or the one named. Outside an app, none. A Host that can't be read is said, not fatal: the brief
    /// is what an agent reads first, a broken build included.
    /// </summary>
    internal static async Task<(IReadOnlyList<Shape> Shapes, IReadOnlyList<string> Unread)> AppAsync(Args args, string directory, CancellationToken ct)
    {
        string root;
        IReadOnlyList<string> hosts;
        var unread = new List<string>();
        if (args.Count > 0)
        {
            var named = Path.GetFullPath(args.Positional(0, "the host"), directory);
            hosts = [named.EndsWith(".csproj", StringComparison.Ordinal) ? named
                : Directory.Exists(named) && Directory.GetFiles(named, "*.csproj") is [var only] ? only
                : throw new CliException($"{named} isn't a project. Fix: name the Host's .csproj: dotnet levee brief <YourHost>.csproj")];
            root = directory;
        }
        else
        {
            try
            {
                root = Files.AppRoot(directory);
            }
            catch (CliException)
            {
                return ([], []);
            }
            try
            {
                hosts = Files.ProjectsOf(root, "Host");
            }
            catch (CliException e)
            {
                hosts = [];
                unread.Add($"The app's own shapes aren't listed: {e.Message}");
            }
            catch (Exception e) when (e is System.Xml.XmlException or IOException)
            {
                hosts = [];
                unread.Add($"The app's own shapes aren't listed: {Path.GetRelativePath(directory, Files.Solution(root))} can't be read ({e.Message}). "
                    + "Fix: repair it (a merge's conflict markers, a truncated file), and read the brief again.");
            }
        }
        var shapes = new List<Shape>();
        foreach (var host in hosts)
        {
            // Said from where the command ran, so its fix runs as written there.
            var name = Path.GetRelativePath(directory, host);
            CatalogCommand.Build build;
            try
            {
                build = await CatalogCommand.BuildAsync(host, args.Flag("no-build"), ct);
            }
            catch (CliException)
            {
                unread.Add($"{name} didn't build, so the app's own shapes it builds with aren't listed. Fix: dotnet build \"{name}\", and read the brief again.");
                continue;
            }
            try
            {
                shapes.AddRange(Own(build));
            }
            catch (CliException e)
            {
                unread.Add($"The app's own shapes {name} builds with aren't listed: {e.Message}");
            }
            catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
            {
                unread.Add($"The app's own shapes {name} builds with aren't listed: its build is missing what it references ({e.Message}). Fix: dotnet build \"{name}\", and read the brief again.");
            }
        }
        // Two Hosts building with the same module read its shapes twice; each declaration is listed once.
        return ([.. shapes.Distinct()], unread);
    }

    private static IEnumerable<Shape> Own(CatalogCommand.Build build)
    {
        var graph = CatalogCommand.Graph(build.Target, build.Packages);
        using var context = new MetadataLoadContext(new PathAssemblyResolver([.. CatalogCommand.Frameworks(), .. graph]));
        return [.. graph.Where(CatalogCommand.Roled).Order(StringComparer.Ordinal).SelectMany(path =>
        {
            var assembly = context.LoadFromAssemblyPath(path);
            return CatalogCommand.Types(assembly).SelectMany(t => Briefs(t, assembly.GetName().Name));
        })];
    }

    /// <summary>
    /// What every need sits in, inlined from the docs rather than linked: an agent that reads only the brief still knows
    /// the roles, an operation's path, and what each failure does. Each need's own depth stays a <c>docs</c> section away.
    /// </summary>
    public static IReadOnlyList<string> Held { get; } =
        ["docs/shape.md", "docs/postgres.md#Per operation", "docs/failures.md#Every kind of failure", "docs/reference/errors.md"];

    /// <summary>Each of <see cref="Held"/> as the docs have it, its headings moved under the brief's.</summary>
    public static string Model() => string.Join("\n", Held.Select(doc =>
    {
        var (page, heading) = Page(doc);
        var found = Docs.Read(Docs.Slug(page) + (heading is null ? "" : "#" + Anchor(heading)));
        var title = Docs.Pages.Single(p => p.Slug == Docs.Slug(page)).Title;
        var text = heading is null ? found : found.Replace($"## {heading}", $"# {title}: {heading}", StringComparison.Ordinal);
        return Docs.Demote(text, 2);
    }));

    /// <summary>A public type of one of Levee's packages, named as its <c>PublicAPI.*.txt</c> names it.</summary>
    internal sealed record PublicType(string Name, string Display, bool IsInterface, bool IsAttribute, IReadOnlyList<Shape> Briefs);

    /// <param name="From">The app's assembly it's declared in; null for Levee's own.</param>
    internal sealed record Shape(string Need, string Type, string Text, string Doc, string Index, string? From = null);

    internal sealed record Rule(string Id, string Title);

    public static IReadOnlyList<PublicType> Types()
    {
        var packages = Path.Combine(AppContext.BaseDirectory, "brief");
        var assemblies = Directory.Exists(packages) ? Directory.GetFiles(packages, "*.dll") : [];
        if (assemblies.Length == 0)
        {
            throw new CliException($"The tool has no packages to read its brief from in {packages}: reinstall Levee.Cli.");
        }
        var shipped = assemblies.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // What the packages reference resolves from the tool's own dependencies and the shared frameworks; the packages
        // themselves only from the copies shipped for this, so a tool's own Levee.dll never stands in for them.
        var own = Directory.GetFiles(AppContext.BaseDirectory, "*.dll").Where(f => !shipped.Contains(Path.GetFileName(f)));
        using var context = new MetadataLoadContext(new PathAssemblyResolver([.. CatalogCommand.Frameworks(), .. own, .. assemblies]));
        return [.. assemblies.Order(StringComparer.Ordinal)
            .SelectMany(path => context.LoadFromAssemblyPath(path).GetTypes().Where(Public))
            .Select(t => new PublicType(Name(t), Display(t), t.IsInterface, IsAttribute(t), Briefs(t)))];
    }

    /// <summary>The packages' shapes, then the tool's own: a need whose shape is a workflow, briefed on its command.</summary>
    public static IReadOnlyList<Shape> Shapes(IEnumerable<PublicType> types) => [.. types.SelectMany(t => t.Briefs), .. Commands()];

    private static IEnumerable<Shape> Commands() =>
        typeof(Brief).Assembly.GetTypes().SelectMany(type => type.GetCustomAttributes<BriefAttribute>().Select(b =>
        {
            var command = $"dotnet levee {type.GetField("Command")?.GetRawConstantValue() ?? throw new InvalidOperationException($"{type.Name} is briefed but names no Command.")}";
            return new Shape(b.Need, command, b.Shape, b.Doc, b.Index ?? $"`{command}`");
        }));

    public static IReadOnlyList<Rule> Rules() =>
    [
        // By name: seeing the analyzers' internals would also see the sources they share with the tool, twice.
        .. typeof(OperationGenerator).Assembly.GetType("Levee.Analyzers.Descriptors", throwOnError: true)!.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(f => f.GetValue(null)).OfType<DiagnosticDescriptor>()
            .GroupBy(d => d.Id, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new Rule(g.Key, g.First().Title.ToString(CultureInfo.InvariantCulture))),
    ];

    /// <param name="unread">Each Host whose own shapes couldn't be read, and its fix.</param>
    public static string Render(IReadOnlyList<Shape> shapes, IReadOnlyList<Rule> rules, string model, IReadOnlyList<string>? unread = null)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"# Levee {Cli.Version}: an agent's brief\n\n");
        text.Append(OneLine($"""
            Read this before designing anything: every need with Levee's shape for it, and the app's own (each marked with the
            project it's in), how an app holds together, each need's entry and its section, then every rule the build holds, as
            of this version. Before writing a need, read what each of its shapes points to: Levee's section, `<page>#<heading>`,
            with `dotnet levee docs <page>#<heading>`, and a page's link (`jobs.md#steps`) the same way; the app's, a file in the
            app from its root, read there; a rule, `LEVEEnnn`, with `dotnet levee explain LEVEEnnn`. `dotnet levee docs` lists
            every page and section.

            {Unlisted} {Idiomatic("`dotnet levee docs api`")}
            """));
        if (unread is { Count: > 0 })
        {
            text.Append("\n\n").AppendJoin('\n', unread);
        }
        text.Append("\n\n## Index\n");
        var needs = shapes.GroupBy(s => s.Need, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        // One line each, so an agent reading only the brief's head (`head -100`) still sees every need.
        text.Append('\n');
        foreach (var need in needs)
        {
            text.Append(CultureInfo.InvariantCulture, $"- {need.Key} → {string.Join("; ", Index(need))}\n");
        }
        text.Append(CultureInfo.InvariantCulture, $"\n## How an app holds together\n\n{model}");
        text.Append("\n## Needs\n");
        foreach (var need in needs)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n### {need.Key}\n\n");
            foreach (var shape in need.OrderBy(s => s.Type, StringComparer.Ordinal))
            {
                var from = shape.From is null ? "" : $" ({shape.From})";
                text.Append(CultureInfo.InvariantCulture, $"- `{shape.Type}`{from}: {shape.Text} ({Pointer(shape)})\n");
            }
        }
        // One line a rule: its fix is read where the build refuses the code, in its message and `explain`.
        text.Append("""

            ## Rules

            Each fails the build saying what's wrong, then `Fix:` and the shape to write; `dotnet levee explain LEVEEnnn` has
            why, the shape it refuses and the one to write.


            """);
        foreach (var rule in rules)
        {
            text.Append(CultureInfo.InvariantCulture, $"- {rule.Id}: {rule.Title}\n");
        }
        return Files.Lf(text.ToString());
    }

    /// <summary>
    /// Each paragraph on one line: every line above the index is a line of it an agent reading <c>head -100</c> doesn't see.
    /// </summary>
    private static string OneLine(string paragraphs) =>
        string.Join("\n\n", paragraphs.ReplaceLineEndings("\n").Split("\n\n").Select(p => p.Replace('\n', ' ')));

    /// <summary>A need's index row's labels, in the order its entry lists its shapes.</summary>
    public static IEnumerable<string> Index(IEnumerable<Shape> need) => need.OrderBy(s => s.Type, StringComparer.Ordinal).Select(s => s.Index);

    /// <summary>
    /// A shape's <c>Doc</c> as its entry names it: the command to read it is said once, in the brief's opening, not on
    /// every entry.
    /// </summary>
    private static string Pointer(Shape shape) =>
        IsRule(shape.Doc) || shape.From is not null ? $"`{shape.Doc}`" : Where(shape.Doc).Replace("`dotnet levee docs ", "`", StringComparison.Ordinal);

    /// <summary>
    /// Where a brief's <c>Doc</c> is read: a rule by <c>explain</c>, which is the pinned version's; a page and heading on the
    /// site, at the anchor the site's own slugger gives it.
    /// </summary>
    public static string Where(string doc)
    {
        if (IsRule(doc))
        {
            return $"`dotnet levee explain {doc}`";
        }
        var (page, heading) = Page(doc);
        return heading is null ? $"`dotnet levee docs {Docs.Slug(page)}`" : $"`dotnet levee docs {Docs.Slug(page)}#{Anchor(heading)}`";
    }

    /// <summary>A doc's page, relative to the repository, and its heading, if it names one.</summary>
    private static (string Page, string? Heading) Page(string doc) =>
        doc.IndexOf('#', StringComparison.Ordinal) is var hash and >= 0 ? (doc[..hash], doc[(hash + 1)..]) : (doc, null);

    /// <summary>As github-slugger (the site's) makes it: lowercased, punctuation dropped, each space a hyphen.</summary>
    public static string Anchor(string heading) =>
        string.Concat(heading.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ')).Replace(' ', '-');

    public static bool IsRule(string doc) => RuleId().IsMatch(doc);

    private static bool Public(Type type) => type.IsPublic || (type.IsNestedPublic && Public(type.DeclaringType!));

    private static bool IsAttribute(Type type)
    {
        for (var t = type.BaseType; t is not null; t = t.BaseType)
        {
            if (t.FullName == "System.Attribute")
            {
                return true;
            }
        }
        return false;
    }

    private static List<Shape> Briefs(Type type, string? from = null) =>
    [
        .. type.GetCustomAttributesData()
            .Where(a => a.AttributeType.FullName == "Levee.BriefAttribute")
            .Select(a => new Shape(
                (string)a.ConstructorArguments[0].Value!,
                Display(type),
                Named(a, "Shape"),
                Named(a, "Doc"),
                Optional(a, "Index") ?? $"`{Display(type)}`",
                from)),
    ];

    private static string Named(CustomAttributeData attribute, string name) =>
        (string)attribute.NamedArguments.Single(n => n.MemberName == name).TypedValue.Value!;

    private static string? Optional(CustomAttributeData attribute, string name) =>
        attribute.NamedArguments.Where(n => n.MemberName == name).Select(n => (string?)n.TypedValue.Value).SingleOrDefault();

    /// <summary>As PublicAPI.*.txt writes it: <c>Levee.IOperationHandler&lt;TOperation, TResult&gt;</c>.</summary>
    private static string Name(Type type) =>
        (type.DeclaringType is { } outer ? Name(outer) : type.Namespace) + "." + Simple(type);

    /// <summary>As an app writes it: <c>IAdapters&lt;TPort&gt;</c>, <c>[Port]</c>.</summary>
    private static string Display(Type type) =>
        IsAttribute(type) && type.Name.EndsWith("Attribute", StringComparison.Ordinal) ? $"[{type.Name[..^"Attribute".Length]}]" : Simple(type);

    private static string Simple(Type type)
    {
        var tick = type.Name.IndexOf('`', StringComparison.Ordinal);
        if (tick < 0)
        {
            return type.Name;
        }
        // A nested type's arguments include its outer type's; only its own are written after its name.
        var own = type.GetGenericArguments().Skip(type.DeclaringType?.GetGenericArguments().Length ?? 0);
        return $"{type.Name[..tick]}<{string.Join(", ", own.Select(a => a.Name))}>";
    }

    [GeneratedRegex(@"^LEVEE\d{3}$")]
    private static partial Regex RuleId();
}
