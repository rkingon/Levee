using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Levee.Cli;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Levee.Docs.Tests;

/// <summary>Each reference page, rendered from the code it describes.</summary>
internal static partial class ReferencePages
{
    private static string Marker(string from) => $"<!-- generated from {from} by tests/Levee.Docs.Tests: {Repo.Rewrite}. -->";

    // --- What the build says, for each rule's page. ---

    public static IReadOnlyList<DiagnosticDescriptor> Descriptors { get; } = [.. typeof(Levee.Analyzers.OperationGenerator).Assembly
        .GetType("Levee.Analyzers.Descriptors", throwOnError: true)!.GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => f.GetValue(null)).OfType<DiagnosticDescriptor>()];

    public static string RuleMessages()
    {
        var text = new StringBuilder($"""
            # What the build says

            {Marker("src/Levee.Analyzers/Descriptors.cs")}

            Each rule's messages, as the build prints them; "…" is what the build names from the code it found. Each rule's page
            opens with its own.

            """);
        foreach (var rule in Descriptors.GroupBy(d => d.Id, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $"\n## {rule.Key}: {rule.First().Title}\n");
            foreach (var message in rule.Select(d => Says(d.MessageFormat.ToString(CultureInfo.InvariantCulture), rule.Key)).Distinct(StringComparer.Ordinal))
            {
                text.Append(CultureInfo.InvariantCulture, $"\n```text wrap\n{message}\n```\n");
            }
        }
        return text.ToString();
    }

    /// <summary>
    /// The rules Levee.Web's Vite plugin raises, by their descriptor's name: what it reads to say each one, so its messages are
    /// the descriptors' and explain's.
    /// </summary>
    public static string ViteRules()
    {
        var rules = new System.Text.Json.Nodes.JsonObject();
        foreach (var field in typeof(Levee.Analyzers.OperationGenerator).Assembly.GetType("Levee.Analyzers.Descriptors", throwOnError: true)!
            .GetFields(BindingFlags.Public | BindingFlags.Static).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            if (field.GetValue(null) is DiagnosticDescriptor d && d.CustomTags.Contains("LeveeVite"))
            {
                rules[field.Name] = new System.Text.Json.Nodes.JsonObject
                {
                    ["id"] = d.Id,
                    ["title"] = d.Title.ToString(CultureInfo.InvariantCulture),
                    ["message"] = d.MessageFormat.ToString(CultureInfo.InvariantCulture),
                };
            }
        }
        return rules.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
    }

    private static string Says(string format, string id)
    {
        var message = Holes(format);
        var suffix = $" (dotnet levee explain {id})";
        return message.EndsWith(suffix, StringComparison.Ordinal) ? message[..^suffix.Length] : message;
    }

    /// <summary>A composite format as the build prints it, each hole "…", each doubled brace one.</summary>
    public static string Holes(string format) =>
        string.Format(CultureInfo.InvariantCulture, format, [.. Enumerable.Repeat<object>("…", Placeholder().Matches(format.Replace("{{", "", StringComparison.Ordinal))
            .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + 1).DefaultIfEmpty(0).Max())]);

    [GeneratedRegex(@"\{(\d+)[,:}]")]
    private static partial Regex Placeholder();

    // --- Needs: the brief as a page. ---

    public static string Needs()
    {
        var needs = Brief.Needs(Brief.Shapes(Brief.Types()));
        var names = Brief.Names(needs);
        var text = new StringBuilder($"""
            # Needs

            {Marker("each [Brief] in Levee's packages and the tool")}

            Levee's needs as `dotnet levee brief` indexes them, and each entry as `dotnet levee brief --need <name>` prints it, the
            name being its heading's anchor here: each need an app meets, what to write for it, and where it's documented. Inside
            an app, the pinned tool's `dotnet levee brief` is the version the app is on, and lists the app's own shapes beside
            these.

            {Brief.Unlisted}

            {Brief.Idiomatic("[API](api.md)")}

            ## Index


            """);
        foreach (var need in needs)
        {
            text.Append(CultureInfo.InvariantCulture, $"- [{Prose(need.Key)}](#{names[need.Key]}) → {string.Join("; ", Brief.Index(need))}\n");
        }
        text.Append("\n## Every need\n");
        foreach (var need in needs)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n### {Prose(need.Key)}\n\n");
            foreach (var shape in need.OrderBy(s => s.Type, StringComparer.Ordinal))
            {
                text.Append(CultureInfo.InvariantCulture, $"- `{shape.Type}`: {Prose(shape.Text)} ({Link(shape.Doc)})\n");
            }
        }
        return text.ToString();
    }

    /// <summary>A brief's doc as a link from docs/reference/: a rule to its section of docs/rules.md, a page to its heading.</summary>
    private static string Link(string doc)
    {
        if (Brief.IsRule(doc))
        {
            var heading = Explain.Rules()[doc].Split('\n')[0][3..];
            return $"[{doc}](../rules.md#{Brief.Anchor(heading)})";
        }
        var hash = doc.IndexOf('#', StringComparison.Ordinal);
        var (page, section) = hash < 0 ? (doc, null) : (doc[..hash], doc[(hash + 1)..]);
        var title = Title(page);
        var target = $"../{page["docs/".Length..]}";
        return section is null ? $"[{title}]({target})" : $"[{title}: {section}]({target}#{Brief.Anchor(section)})";
    }

    private static string Title(string page) =>
        File.Exists(Repo.Path(page)) && Repo.Read(page).Split('\n')[0] is var h1 && h1.StartsWith("# ", StringComparison.Ordinal) ? h1[2..] : page;

    // --- CLI. ---

    public static string CliPage()
    {
        var text = new StringBuilder($"""
            # CLI

            {Marker("the tool's command table, src/Levee.Cli/Cli.cs")}

            `dotnet levee`, installed into the app's tool manifest and pinned, so every agent in the repo runs the same rules
            ([Quickstart](../quickstart.md)). `dotnet levee help` prints the same.

            The app is its solution: the nearest directory at or above where a command runs that holds one, its `.slnx` (else its
            `.sln`; two of a kind are refused), and the app's projects are the ones it lists, read for their `LeveeRole`. A project
            it doesn't list (a vendored sample, a copy of the docs' examples, a submodule, a `tools/` Host) is no part of the app,
            wherever it sits: no command runs it or reads its sources.

            Every process the tool starts runs within a time: {Minutes(Levee.Cli.Child.Build)} for each restore or build, {Minutes(Levee.Cli.Child.Evaluate)} for
            each evaluation. One that doesn't finish is killed with everything it started, and the command fails naming it and
            everything it said. The limits are each process's, not the command's: `new`, `catalog`, `diff` and `generate adapter`
            build, `check` builds the app once, then each project, and `dev` builds it once. `dev`'s watches are the exception:
            they run until it's stopped; so is the Tool `dev tool` runs, until it exits.

            """);
        foreach (var command in Levee.Cli.Cli.Commands)
        {
            var name = string.Join(' ', command.Name);
            text.Append(CultureInfo.InvariantCulture, $"\n## {name}\n\n```sh\n{string.Join('\n', command.Synopsis)}\n```\n\n{Prose(command.Summary)}\n");
        }
        return text.ToString();
    }

    private static string Minutes(TimeSpan limit) => $"{limit.TotalMinutes.ToString(CultureInfo.InvariantCulture)} minutes";

    // --- Roles. ---

    public static string Roles()
    {
        var roles = typeof(Levee.Analyzers.OperationGenerator).Assembly.GetType("Levee.Analyzers.Roles", throwOnError: true)!;
        var holds = (System.Collections.IDictionary)roles.GetField("Holds")!.GetValue(null)!;
        var graph = (System.Collections.IEnumerable)roles.GetProperty("Graph")!.GetValue(null)!;
        var text = new StringBuilder($"""
            # Roles

            {Marker("the analyzer's role graph, src/Levee.Analyzers/Roles.cs")}

            Every project that references Levee declares one role in its project file (`<LeveeRole>Application</LeveeRole>`), or
            the build fails (LEVEE001); a project may reference only the roles its own may (LEVEE002).
            [The shape of an app](../shape.md#roles) has why.

            | Role | May reference | Holds |
            |---|---|---|

            """);
        foreach (ITuple entry in graph)
        {
            var role = entry[0]!;
            var may = ((System.Collections.IEnumerable)entry[1]!).Cast<object>().Select(r => r.ToString()).ToList();
            text.Append(CultureInfo.InvariantCulture, $"| `{role}` | {(may.Count == 0 ? "nothing" : string.Join(", ", may))} | {Cell((string)holds[role]!)} |\n");
        }
        return text.ToString();
    }

    // --- Error codes. ---

    public sealed record Code(string Name, string Value, ErrorKind? Kind, string? Means, bool Web, bool Client = false);

    public static IReadOnlyList<Code> Codes()
    {
        var docs = XDocument.Load(Path.ChangeExtension(typeof(LeveeErrors).Assembly.Location, ".xml"));
        var summaries = docs.Descendants("member").ToDictionary(m => (string)m.Attribute("name")!, m => m.Element("summary"), StringComparer.Ordinal);
        return [.. typeof(LeveeErrors).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral)
            .Select(f => new Code(f.Name, (string)f.GetRawConstantValue()!, f.GetCustomAttribute<LeveeCodeAttribute>()?.Kind,
                summaries.GetValueOrDefault($"F:Levee.LeveeErrors.{f.Name}") is { } summary ? Xml(summary) : null,
                f.GetCustomAttribute<LeveeCodeAttribute>()?.Web == true, f.GetCustomAttribute<LeveeCodeAttribute>()?.Client == true))];
    }

    public static string Errors()
    {
        var text = new StringBuilder($"""
            # Error codes

            {Marker("LeveeErrors, src/Levee/Result.cs")}

            Levee's own codes, which any operation may answer besides those it declares; a client branches on the code, at
            its kind's HTTP status ([Failures](../failures.md)). A transient one may succeed if the same call is made later:
            jobs and `LeveeClient` try it again.

            | Code | Kind | HTTP | Transient | What it means |
            |---|---|---|---|---|

            """);
        Rows(text, Codes().Where(c => !c.Web && !c.Client));
        text.Append("""

            ## A web's own

            A `Levee.Web` web's own answers to a browser, never an operation's: no catalog lists them.

            | Code | Kind | HTTP | Transient | What it means |
            |---|---|---|---|---|

            """);
        Rows(text, Codes().Where(c => c.Web));
        text.Append("""

            ## A device's sign-in

            `Levee.Client`'s `LeveeDeviceSignIn` answers to the device, never an operation's: no catalog lists them.

            | Code | Kind | HTTP | Transient | What it means |
            |---|---|---|---|---|

            """);
        Rows(text, Codes().Where(c => c.Client));
        return text.ToString();

        void Rows(StringBuilder into, IEnumerable<Code> codes)
        {
            foreach (var code in codes.OrderBy(c => c.Value, StringComparer.Ordinal))
            {
                var kind = code.Kind!.Value;
                var transient = Transient(kind, code.Value);
                into.Append(CultureInfo.InvariantCulture, $"| `{code.Value}` | {kind} | {ProblemView.StatusOf(code.Value, kind)} | {transient} | {Cell(code.Means!)} |\n");
            }
        }
    }

    /// <summary>What <see cref="Error.Transient"/> answers for a failure of the code's kind: what jobs and clients act on.</summary>
    private static string Transient(ErrorKind kind, string code) => kind == ErrorKind.Internal
        ? (Error.Internal("trace").Transient, Error.Internal("trace", repeats: true).Transient) switch
        {
            (true, false) => "unless it repeats",
            (true, true) => "yes",
            _ => "no",
        }
        : Error.Of(kind, code, "").Transient ? "yes" : "no";

    private static string Xml(XElement element) => Regex.Replace(string.Concat(element.Nodes().Select(n => n switch
    {
        XText t => t.Value,
        XElement { Name.LocalName: "see" or "seealso" } e => $"`{((string?)e.Attribute("cref"))?.Split(':', 2)[^1].Split('.')[^1] ?? (string?)e.Attribute("langword")}`",
        XElement { Name.LocalName: "paramref" or "typeparamref" } e => $"`{(string?)e.Attribute("name")}`",
        XElement { Name.LocalName: "c" } e => $"`{e.Value}`",
        XElement e => Xml(e),
        _ => "",
    })), @"\s+", " ").Trim();

    // --- Startup and run-time checks. ---

    public sealed record Check(string Name, string Area, string Message, string Declared);

    public static IReadOnlyList<Check> Checks() => Declared<StartupCheck>(c => (c.Area, c.Message));

    public static IReadOnlyList<Check> RunTimeCheckList() => Declared<RunTimeCheck>(c => (c.Area, c.Message));

    private static List<Check> Declared<T>(Func<T, (string Area, string Message)> read) =>
    [
        .. Packages().Where(p => p.Id != "Levee.Cli").Select(p => Assembly.Load(p.Project))
            .SelectMany(a => a.GetTypes())
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Where(f => f.FieldType == typeof(T))
                .Select(f => read((T)f.GetValue(null)!) is var c ? new Check(f.Name, c.Area, c.Message, t.Name) : null!)),
    ];

    public static string StartupChecks() => CheckPage("Startup checks", "StartupCheck", """
        What Levee refuses as an app starts, before its first operation, each with what's wrong, then `Fix:` and the shape to
        write. "…" is what the check names from the app it found. What Postgres holds is checked against the database the
        context's own connection reaches; a database start didn't reach (a connection chosen per call, a server restarted
        since) is checked by its first operation, which fails with the same message.
        """, Checks());

    public static string RunTimeChecks() => CheckPage("Run-time checks", "RunTimeCheck", """
        What Levee refuses as an app runs, where no check at start could see it (a call's argument, what an operation did), each
        with what's wrong, then `Fix:` and the shape to write. "…" is what the check names from the app it found.
        """, RunTimeCheckList());

    private static string CheckPage(string title, string type, string intro, IReadOnlyList<Check> checks)
    {
        var text = new StringBuilder($"""
            # {title}

            {Marker($"each {type} in Levee's packages")}

            {intro}

            """);
        if (checks.Count == 0)
        {
            text.Append("\nNone yet.\n");
        }
        foreach (var area in checks.GroupBy(c => c.Area, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $"\n## {area.Key}\n");
            foreach (var check in area.OrderBy(c => c.Name, StringComparer.Ordinal))
            {
                text.Append(CultureInfo.InvariantCulture, $"\n### {Words(check.Name)}\n\n```text wrap\n{Holes(check.Message)}\n```\n");
            }
        }
        return text.ToString();
    }

    private static string Words(string name) =>
        string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? $" {char.ToLowerInvariant(c)}" : $"{c}"));

    // --- Options, read from the source, where every package's comments are. ---

    public static string Options()
    {
        var text = new StringBuilder($"""
            # Options

            {Marker("each public *Options type in src/")}

            What an app sets on Levee's options types, by package: each setting, its type, its default and what it does.

            """);
        foreach (var package in Packages())
        {
            var options = Directory.GetFiles(Repo.Path("src", package.Project), "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .SelectMany(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f)).GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
                .Where(t => t.Identifier.Text.EndsWith("Options", StringComparison.Ordinal) && IsPublic(t) && !t.Modifiers.Any(SyntaxKind.AbstractKeyword))
                .OrderBy(t => t.Identifier.Text, StringComparer.Ordinal)
                .ToList();
            if (options.Count == 0)
            {
                continue;
            }
            text.Append(CultureInfo.InvariantCulture, $"\n## {package.Id}\n");
            foreach (var type in options)
            {
                text.Append(CultureInfo.InvariantCulture, $"\n### {type.Identifier.Text}\n\n");
                if (Summary(type) is { } summary)
                {
                    text.Append(CultureInfo.InvariantCulture, $"{Prose(summary)}\n\n");
                }
                text.Append("| Setting | Type | Default | What it does |\n|---|---|---|---|\n");
                foreach (var (name, settingType, value, what) in Settings(type))
                {
                    text.Append(CultureInfo.InvariantCulture, $"| `{name}` | `{settingType}` | {(value is null ? "" : $"`{Cell(value)}`")} | {Cell(what ?? "")} |\n");
                }
            }
        }
        return text.ToString();
    }

    private static bool IsPublic(MemberDeclarationSyntax member) =>
        member.Modifiers.Any(SyntaxKind.PublicKeyword) && (member.Parent is not TypeDeclarationSyntax outer || IsPublic(outer));

    private static IEnumerable<(string Name, string Type, string? Default, string? What)> Settings(TypeDeclarationSyntax type)
    {
        if (type.ParameterList is { } parameters)
        {
            var docs = DocOf(type);
            foreach (var p in parameters.Parameters)
            {
                var what = docs?.Descendants("param").FirstOrDefault(e => (string?)e.Attribute("name") == p.Identifier.Text);
                yield return (p.Identifier.Text, p.Type!.ToString(), p.Default?.Value.ToString(), what is null ? null : Xml(what));
            }
        }
        foreach (var property in type.Members.OfType<PropertyDeclarationSyntax>()
            .Where(p => p.Modifiers.Any(SyntaxKind.PublicKeyword) && !p.Modifiers.Any(SyntaxKind.StaticKeyword)
                && (p.AccessorList?.Accessors.Any(a => a.Keyword.Text is "set" or "init" && !a.Modifiers.Any()) == true
                    // Get-only but configured in place (o.Filter.On<T>()): an object it's made with.
                    || p.Initializer?.Value is BaseObjectCreationExpressionSyntax)))
        {
            yield return (property.Identifier.Text, property.Type.ToString(), property.Initializer?.Value.ToString(), Summary(property));
        }
    }

    private static XElement? DocOf(SyntaxNode node)
    {
        var comment = node.GetLeadingTrivia().Select(t => t.GetStructure()).OfType<DocumentationCommentTriviaSyntax>().FirstOrDefault();
        if (comment is null)
        {
            return null;
        }
        var xml = string.Concat(comment.Content.Select(c => c.ToFullString())).Replace("///", "", StringComparison.Ordinal);
        return XElement.Parse($"<doc>{xml}</doc>");
    }

    private static string? Summary(SyntaxNode node) => DocOf(node)?.Element("summary") is { } summary ? Xml(summary) : null;

    // --- The product event, read from its record's source, where each field's comment is. ---

    public static string ProductEvents()
    {
        var text = new StringBuilder($"""
            # Product events

            {Marker("src/Levee/Events.cs")}

            What a drain is sent: each field of a `ProductEvent`, as `JsonLinesEventDrain` writes it (snake_cased), its type and
            what it holds. [Product events](../events.md) has how they're made and drained.

            """);
        var types = CSharpSyntaxTree.ParseText(Repo.Read("src/Levee/Events.cs")).GetRoot().DescendantNodes().OfType<RecordDeclarationSyntax>()
            .Where(t => IsPublic(t) && t.Identifier.Text.StartsWith("ProductEvent", StringComparison.Ordinal))
            .ToList();
        foreach (var type in types)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n## {type.Identifier.Text}\n\n");
            if (Summary(type) is { } summary)
            {
                text.Append(CultureInfo.InvariantCulture, $"{Prose(summary)}\n\n");
            }
            text.Append("| Field | Type | What it holds |\n|---|---|---|\n");
            foreach (var (name, fieldType, _, what) in Settings(type))
            {
                text.Append(CultureInfo.InvariantCulture, $"| `{System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(name)}` | `{fieldType}` | {Cell(what ?? "")} |\n");
            }
        }
        return text.ToString();
    }

    // --- Packages, for the README and the quickstart. ---

    public sealed record Package(string Project, string Id, string Description);

    /// <summary>Every package Levee ships, in the solution's order, each with its csproj's own description.</summary>
    public static IReadOnlyList<Package> Packages() =>
    [
        .. XDocument.Parse(Repo.Read("Levee.slnx")).Descendants("Project").Select(p => (string)p.Attribute("Path")!)
            .Where(p => p.StartsWith("src/", StringComparison.Ordinal))
            .Select(p => (Path: p, Project: XDocument.Parse(Repo.Read(p))))
            .Where(p => p.Project.Descendants("IsPackable").Any(e => e.Value == "true"))
            .Select(p => new Package(p.Path.Split('/')[1], p.Project.Descendants("PackageId").FirstOrDefault()?.Value ?? p.Path.Split('/')[1],
                p.Project.Descendants("Description").Single().Value.Replace("$(LeveeTagline) ", "", StringComparison.Ordinal))),
    ];

    public static string PackageTable() =>
        "| Package | |\n|---|---|\n" + string.Concat(Packages().Select(p => $"| `{p.Id}` | {Cell(p.Description)} |\n"));

    // --- Markdown. ---

    /// <summary>Prose as markdown reads it: a &lt; outside code isn't a tag.</summary>
    private static string Prose(string text) =>
        string.Concat(Regex.Split(text, "(`[^`]*`)").Select(part => part.StartsWith('`') ? part : part.Replace("<", "&lt;", StringComparison.Ordinal)));

    private static string Cell(string text) => Prose(text).Replace("|", "\\|", StringComparison.Ordinal).ReplaceLineEndings(" ");
}
