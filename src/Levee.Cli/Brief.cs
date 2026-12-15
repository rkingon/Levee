using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee brief</c>: what an agent reads before it designs anything, read from the code it describes, never
/// written beside it. Each shape from the <c>[Brief]</c> on its type, in the package assemblies the tool ships, so the
/// brief is the pinned version's own; in an app, beside them, each <c>[Brief]</c> in the app's own assemblies (its
/// projects, a module's), so an agent reads the app's shapes where it reads Levee's.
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
        IReadOnlyList<Shape> shapes = [.. Shapes(Types()), .. own];
        var asked = args.Options("need");
        var fetch = Fetch(args);
        await output.WriteAsync(asked.Count == 0 ? Render(shapes, unread, fetch) : Entries(shapes, asked, unread, fetch));
    }

    /// <summary>
    /// The command printing a need's entry, as this one was run (its Host, <c>--no-build</c>), so it runs as written where this
    /// did.
    /// </summary>
    internal static string Fetch(Args args) =>
        "dotnet levee brief" + (args.Count > 0 ? " " + Shell.Quote(args.Positional(0, "the host")) : "") + (args.Flag("no-build") ? " --no-build" : "");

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
    /// What every need sits in, which the brief points to once, above its index: the roles, an operation's path, what each
    /// failure does, and the error codes.
    /// </summary>
    public static IReadOnlyList<string> Held { get; } =
        ["docs/shape.md", "docs/postgres.md#Per operation", "docs/failures.md#Every kind of failure", "docs/reference/errors.md"];

    /// <summary>A public type of one of Levee's packages, named as its <c>PublicAPI.*.txt</c> names it.</summary>
    internal sealed record PublicType(string Name, string Display, bool IsInterface, bool IsAttribute, IReadOnlyList<Shape> Briefs);

    /// <param name="From">The app's assembly it's declared in; null for Levee's own.</param>
    internal sealed record Shape(string Need, string Type, string Text, string Doc, string Index, string? From = null);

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

    /// <summary>Every need, Levee's and the app's together, in the order the index lists them.</summary>
    public static IReadOnlyList<IGrouping<string, Shape>> Needs(IEnumerable<Shape> shapes) =>
        [.. shapes.GroupBy(s => s.Need, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)];

    /// <summary>
    /// Each need's name for <c>--need</c>: its anchor, as its heading has on the needs page, so an app's <c>[Brief]</c> naming
    /// a need as Levee's does shares its name. Levee's are named first, so one an app's need would take keeps it; a name
    /// taken is followed by <c>-1</c>, <c>-2</c>, as the site's slugger does.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Names(IReadOnlyList<IGrouping<string, Shape>> needs)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (var need in needs.OrderBy(n => n.All(s => s.From is not null)).ThenBy(n => n.Key, StringComparer.Ordinal))
        {
            var name = Anchor(need.Key) is { Length: > 0 } anchor ? anchor : "need";
            var unique = name;
            for (var n = 1; !taken.Add(unique); n++)
            {
                unique = $"{name}-{n}";
            }
            names[need.Key] = unique;
        }
        return names;
    }

    /// <summary>
    /// The brief's first read: where what every need sits in is read, the command printing a need's entry, then every need
    /// on a line, its name and what to write. An entry is fetched, never printed here, so a need added costs the first read
    /// one line.
    /// </summary>
    /// <param name="unread">Each Host whose own shapes couldn't be read, and its fix.</param>
    /// <param name="fetch">The command <c>--need</c> follows.</param>
    public static string Render(IReadOnlyList<Shape> shapes, IReadOnlyList<string>? unread = null, string fetch = "dotnet levee brief")
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"# Levee {Cli.Version}: an agent's brief\n\n");
        var held = string.Join(", ", Held.Select(doc =>
        {
            var (page, heading) = Page(doc);
            var title = Docs.Pages.Single(p => p.Slug == Docs.Slug(page)).Title;
            return $"{title}{(heading is null ? "" : ": " + heading)} ({Where(doc)})";
        }));
        text.Append(OneLine($"""
            Read this before designing anything, as of this version: its index names every need an app meets and what to write
            for it, and the command printing a need's entry, each shape for it, Levee's and the app's own (each marked with the
            project it's in). Before writing a need, print its entry and read what each of its shapes points to: Levee's section with the
            command it names (a page's link, `jobs.md#steps`, the same way: `dotnet levee docs jobs.md#steps`); the app's, a file
            in the app from its root, read there. `dotnet levee docs` lists every page and section.

            Before the first need, read once what every need sits in: {held}. Each rule fails the build saying what's wrong, then
            `Fix:` and the shape to write; `dotnet levee explain LEVEEnnn` has why, the shape it refuses and the one to write.

            {Unlisted} {Idiomatic("`dotnet levee docs api`")}
            """));
        if (unread is { Count: > 0 })
        {
            text.Append("\n\n").AppendJoin('\n', unread);
        }
        // Said once, above the rows, so a row is a name and what to write however long the Host's path.
        text.Append(CultureInfo.InvariantCulture, $"\n\n## Index\n\nA need's entry: `{fetch} --need <name>`, its name as its row begins.\n\n");
        var needs = Needs(shapes);
        var names = Names(needs);
        foreach (var need in needs.OrderBy(n => names[n.Key], StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $"- {names[need.Key]} → {Flat(string.Join("; ", Index(need)))}\n");
        }
        return Files.Lf(text.ToString());
    }

    /// <summary>
    /// What <c>--need</c> prints: each need asked for, by its name or its text, whole, every shape for it, Levee's and the
    /// app's, each with the command or file it points to.
    /// </summary>
    /// <param name="unread">Each Host whose own shapes couldn't be read: said beside a need not found, which may be why.</param>
    /// <param name="fetch">The command that lists every need, for a need not found.</param>
    public static string Entries(IReadOnlyList<Shape> shapes, IReadOnlyList<string> asked, IReadOnlyList<string>? unread = null,
        string fetch = "dotnet levee brief")
    {
        var needs = Needs(shapes);
        var names = Names(needs);
        var found = asked.Select(a => needs.FirstOrDefault(n => names[n.Key] == a) ?? needs.FirstOrDefault(n => n.Key == a) ?? throw new CliException(Unknown(a, names, unread, fetch)))
            .Distinct().ToList();
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"# Levee {Cli.Version}: {(found.Count == 1 ? "a need's entry" : "the needs' entries")}\n\n");
        text.Append(OneLine("""
            Each shape for the need, Levee's and the app's own (each marked with the project it's in). Before writing it, read
            what each points to: Levee's section with the command it names, the pinned version's; the app's, a file in the app
            from its root, read there.
            """));
        if (unread is { Count: > 0 })
        {
            text.Append("\n\n").AppendJoin('\n', unread);
        }
        text.Append('\n');
        foreach (var need in found)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n## {Flat(need.Key)}\n\n");
            foreach (var shape in need.OrderBy(s => s.Type, StringComparer.Ordinal))
            {
                var from = shape.From is null ? "" : $" ({shape.From})";
                text.Append(CultureInfo.InvariantCulture, $"- `{shape.Type}`{from}: {shape.Text} ({Pointer(shape)})\n");
            }
        }
        return Files.Lf(text.ToString());
    }

    /// <summary>An app's need or label written over lines, on one: a row split would part what to write from its need.</summary>
    private static string Flat(string text) => string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static string Unknown(string asked, IReadOnlyDictionary<string, string> names, IReadOnlyList<string>? unread, string fetch)
    {
        var anchor = Anchor(asked);
        var near = names.Values.Where(n => anchor.Length > 0 && n.Contains(anchor, StringComparison.Ordinal)).Order(StringComparer.Ordinal).Take(5).ToList();
        return $"No need is named {asked}."
            + (near.Count > 0 ? $" Those whose name holds it: {string.Join(", ", near)}." : "")
            + $" Fix: {fetch} lists every need by its name."
            + (unread is { Count: > 0 } ? "\n" + string.Join('\n', unread) : "");
    }

    /// <summary>
    /// Each paragraph on one line: every line above the index is a line of it an agent reading <c>head -100</c> doesn't see.
    /// </summary>
    private static string OneLine(string paragraphs) =>
        string.Join("\n\n", paragraphs.ReplaceLineEndings("\n").Split("\n\n").Select(p => p.Replace('\n', ' ')));

    /// <summary>A need's index row's labels, in the order its entry lists its shapes.</summary>
    public static IEnumerable<string> Index(IEnumerable<Shape> need) => need.OrderBy(s => s.Type, StringComparer.Ordinal).Select(s => s.Index);

    /// <summary>A shape's <c>Doc</c> as its entry names it: the app's file as written, else the command that prints it.</summary>
    private static string Pointer(Shape shape) => shape.From is not null && !IsRule(shape.Doc) ? $"`{shape.Doc}`" : Where(shape.Doc);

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
