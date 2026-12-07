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
/// rule's fix from its descriptor, so the brief is the pinned version's own.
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

    /// <summary>The source the tool's version was built from (<c>LeveeSource</c>): its tag, or main for a local build.</summary>
    public static string Source { get; } = typeof(Brief).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "LeveeSource").Value!;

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
    /// <param name="source">Where that code is: the tool's own <see cref="Source"/>, or for a page shared by every version, words for it.</param>
    /// <param name="api">Where every public signature is: the version's API page.</param>
    public static string Idiomatic(string source, string api) => $"""
        Write each need in the shape it names, as Levee's own code does: its types, names, project and wiring, never an
        equivalent of your own. The build refuses many wrong shapes, not all: compiling doesn't make it the shape. Every
        public type and member, with its signature and summary, is on the API page, {api}. Where a page shows too little, read the code it's compiled from before inventing:
        `docs/Examples` (an app, a project per role; `Wrong/` is what the build refuses), at {source}
        """;

    public static void Run(TextWriter output) => output.Write(Render(Shapes(Types()), Rules(), Model()));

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

    internal sealed record Shape(string Need, string Type, string Text, string Doc, string Index);

    internal sealed record Rule(string Id, string Title, IReadOnlyList<string> Fixes);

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
            .Select(g => new Rule(g.Key, g.First().Title.ToString(CultureInfo.InvariantCulture),
                [.. g.Select(d => Fix(d.MessageFormat.ToString(CultureInfo.InvariantCulture))).OfType<string>().Distinct(StringComparer.Ordinal)])),
    ];

    /// <summary>
    /// A message's fix, formatted as the build formats it, with "…" for what the build found, so a brace it escapes reads as
    /// the one brace the build prints. None when the finding supplies it.
    /// </summary>
    private static string? Fix(string format)
    {
        var message = string.Format(CultureInfo.InvariantCulture, format, [.. Enumerable.Repeat<object>("…", Arguments(format))]);
        var start = message.IndexOf("Fix: ", StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }
        var end = message.LastIndexOf(" (dotnet levee explain ", StringComparison.Ordinal);
        return message[start..(end > start ? end : message.Length)];
    }

    private static int Arguments(string format) =>
        Placeholder().Matches(format.Replace("{{", "", StringComparison.Ordinal)).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + 1).DefaultIfEmpty(0).Max();

    public static string Render(IReadOnlyList<Shape> shapes, IReadOnlyList<Rule> rules, string model)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"# Levee {Cli.Version}: an agent's brief\n\n");
        text.Append(OneLine($"""
            Read this before designing anything: every need with Levee's shape for it, how an app holds together, each need's
            entry and its section, then every rule the build holds and its fix, as of this version.

            Before writing a need, read what each of its shapes points to, as this version has it: a section, `<page>#<heading>`,
            with `dotnet levee docs <page>#<heading>`, and a page's link (`jobs.md#steps`) the same way; a rule, `LEVEEnnn`, with
            `dotnet levee explain LEVEEnnn`. `dotnet levee docs` lists every page and section.

            {Unlisted}

            {Idiomatic(Source, "`dotnet levee docs api`")}
            """));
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
                text.Append(CultureInfo.InvariantCulture, $"- `{shape.Type}`: {shape.Text} ({Pointer(shape.Doc)})\n");
            }
        }
        text.Append("""

            ## Rules

            Each fails the build saying what's wrong, then its fix; `dotnet levee explain LEVEEnnn` has why, the shape it
            refuses and the one to write. Where a fix says "…", the build names what it found.

            """);
        foreach (var rule in rules)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n### {rule.Id}: {rule.Title}\n\n");
            if (rule.Fixes.Count == 0)
            {
                text.Append(CultureInfo.InvariantCulture, $"- Its fix depends on what the build found, which names it: `dotnet levee explain {rule.Id}`.\n");
            }
            foreach (var fix in rule.Fixes)
            {
                text.Append(CultureInfo.InvariantCulture, $"- {fix}\n");
            }
        }
        return Files.Lf(text.ToString());
    }

    /// <summary>
    /// Each paragraph on one line: the lines above the index are lines of it an agent reading <c>head -100</c> never sees.
    /// </summary>
    private static string OneLine(string paragraphs) =>
        string.Join("\n\n", paragraphs.ReplaceLineEndings("\n").Split("\n\n").Select(p => p.Replace('\n', ' ')));

    /// <summary>A need's index row's labels, in the order its entry lists its shapes.</summary>
    public static IEnumerable<string> Index(IEnumerable<Shape> need) => need.OrderBy(s => s.Type, StringComparer.Ordinal).Select(s => s.Index);

    /// <summary>
    /// A shape's <c>Doc</c> as its entry names it, the command left to the brief's opening, which says it once: on each of
    /// a hundred entries it was the brief's largest repetition.
    /// </summary>
    public static string Pointer(string doc) =>
        IsRule(doc) ? $"`{doc}`" : Where(doc).Replace("`dotnet levee docs ", "`", StringComparison.Ordinal);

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

    private static List<Shape> Briefs(Type type) =>
    [
        .. type.GetCustomAttributesData()
            .Where(a => a.AttributeType.FullName == "Levee.BriefAttribute")
            .Select(a => new Shape(
                (string)a.ConstructorArguments[0].Value!,
                Display(type),
                Named(a, "Shape"),
                Named(a, "Doc"),
                Optional(a, "Index") ?? $"`{Display(type)}`")),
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

    [GeneratedRegex(@"\{(\d+)[,:}]")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"^LEVEE\d{3}$")]
    private static partial Regex RuleId();
}
