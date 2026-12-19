using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee docs</c>: every guide and reference page, shipped inside the tool as markdown, so what a brief points at
/// is the pinned version's and an agent reads it whole or a section at a time, never the site's HTML.
/// </summary>
internal static partial class Docs
{
    public const string Command = "docs";

    /// <summary>The sidebar's sections an app reads; the decisions are the site's.</summary>
    private static readonly string[] Sections = ["Start", "Guides", "Reference"];

    /// <summary>
    /// The repository's tree for the tool's own version, as the build named it (<c>LeveeTree</c> in Directory.Build.props): a
    /// release's tag, <c>main</c> for a local build. Declared before the pages, which are cleaned with it as they load.
    /// </summary>
    internal static string Tree { get; } = typeof(Docs).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "LeveeTree").Value!;

    public sealed record Page(string Slug, string Title, string Markdown);

    public static IReadOnlyList<Page> Pages { get; } = Load();

    /// <param name="File">Its file's name without <c>.md</c>, as a page's link names it.</param>
    /// <param name="Superseded">What a later decision's <c>supersedes:</c> makes of it, as its listing says it; empty for none.</param>
    public sealed record Decision(string File, string Title, string Status, string Markdown, string Superseded = "");

    /// <summary>Every decision, as <c>docs/decisions/</c> has it: a page's link to one opens it here as on the site.</summary>
    public static IReadOnlyList<Decision> Decisions { get; } = LoadDecisions();

    public static void Run(Args a, TextWriter output)
    {
        if (a.Count == 0)
        {
            output.Write(Contents());
            return;
        }
        foreach (var target in a.Positionals(0))
        {
            output.WriteLine(Read(target));
        }
    }

    /// <summary>
    /// A page, or one section of it with what's under it. Read as a link in a page names it (<c>jobs.md#steps</c>,
    /// <c>../web.md#failures-and-422</c>), as the site serves it, or by a reference page's last segment (<c>api</c>); the
    /// heading by its anchor or as written. A rule's section is <c>explain</c>'s.
    /// </summary>
    public static string Read(string target) => Read(target, []);

    private static string Read(string target, HashSet<string> followed)
    {
        var (slug, heading) = Parse(target);
        try
        {
            return Read(slug, heading);
        }
        catch (CliException) when (Moved(slug, heading) is { } moved)
        {
            // Where the site sends a link a release published to what has since moved, so an older version's link still opens.
            if (!followed.Add($"{slug}#{heading}"))
            {
                throw new CliException($"{target} moves in a cycle: docs/sidebar.json's moved leads back to it.");
            }
            return moved.Contains("://", StringComparison.Ordinal) && !SiteUrl().IsMatch(moved)
                ? throw new CliException($"{slug}{(heading is null ? "" : "#" + heading)} moved outside the docs, to {moved}.")
                : Read(moved, followed);
        }
    }

    private static string Read(string slug, string? heading)
    {
        if (slug == "rules")
        {
            return Rule(heading);
        }
        if (slug is "decisions" or "decisions/why-not" || slug.StartsWith("decisions/", StringComparison.Ordinal))
        {
            return ReadDecision(slug, heading);
        }
        var page = Find(slug);
        if (heading is null)
        {
            return page.Markdown;
        }
        return Section(page.Markdown, heading) ?? throw new CliException(
            $"{page.Slug} has no heading {heading}. Its headings: {string.Join(", ", Headings(page.Markdown).Select(h => h.Text))}.");
    }

    /// <summary>The section under a heading, through what's nested in it; null when the page has no such heading.</summary>
    public static string? Section(string markdown, string heading)
    {
        var lines = markdown.Split('\n');
        var all = Headings(markdown).ToList();
        var at = all.FindIndex(h => Brief.Anchor(h.Text) == heading || string.Equals(h.Text, heading, StringComparison.OrdinalIgnoreCase));
        if (at < 0)
        {
            return null;
        }
        var (line, level, _) = all[at];
        var end = all.Skip(at + 1).FirstOrDefault(h => h.Level <= level).Line;
        return string.Join('\n', lines[line..(end > line ? end : lines.Length)]).TrimEnd() + "\n";
    }

    /// <summary>A page's headings below its title, outside its code, with the line each is on.</summary>
    public static IEnumerable<(int Line, int Level, string Text)> Headings(string markdown)
    {
        var fenced = false;
        var lines = markdown.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                fenced = !fenced;
            }
            else if (!fenced && HeadingLine().Match(lines[i]) is { Success: true } m && m.Groups[1].Length > 1)
            {
                yield return (i, m.Groups[1].Length, m.Groups[2].Value.Trim());
            }
        }
    }

    /// <summary>A page's path as a brief's doc names it (<c>docs/reference/api.md</c>) as its slug (<c>reference/api</c>).</summary>
    public static string Slug(string page) => Parse(page).Slug;

    /// <summary>Every heading <paramref name="by"/> levels deeper, outside code, so a page reads under another's heading.</summary>
    public static string Demote(string markdown, int by)
    {
        var lines = markdown.Split('\n');
        // The title is no heading Headings yields, and a section starts at its own.
        foreach (var line in Headings(markdown).Select(h => h.Line).Prepend(0).Distinct().Where(l => lines[l].StartsWith('#')))
        {
            lines[line] = new string('#', by) + lines[line];
        }
        return string.Join('\n', lines);
    }

    /// <summary>Each page with its sections, then how to read one.</summary>
    public static string Contents()
    {
        var text = new StringBuilder($"""
            # Levee {Cli.Version}: the docs

            `dotnet levee docs <page>` prints a page, `dotnet levee docs <page>#<heading>` one section and what's under it (a
            heading as written, or its anchor). A link in a page (`jobs.md#steps`, `../web.md#failures-and-422`,
            `decisions/<file>.md`) reads the same way. A rule is `dotnet levee explain LEVEEnnn`; `dotnet levee docs decisions`
            lists the decisions. Each page, then its sections:


            """);
        foreach (var page in Pages)
        {
            var sections = Headings(page.Markdown).Where(h => h.Level == 2).Select(h => h.Text);
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"- `{page.Slug}`: {page.Title}. {string.Join(" · ", sections)}\n");
        }
        return Files.Lf(text.ToString());
    }

    private static Page Find(string slug)
    {
        var page = Pages.FirstOrDefault(p => p.Slug == slug)
            ?? (Pages.Where(p => p.Slug.EndsWith("/" + slug, StringComparison.Ordinal)).ToList() is [var only] ? only : null);
        return page ?? throw new CliException($"There's no page {slug}. dotnet levee docs lists them.");
    }

    /// <summary>
    /// A decision by its file (<c>decisions/a-read-only-partition.md</c>, as a page links it) or by its title's anchor, as the
    /// site serves it (<c>decisions/#a-partitions-rows-it-reads-and-only-the-platform-writes</c>); the list, without either.
    /// </summary>
    private static string ReadDecision(string slug, string? heading)
    {
        var whyNot = slug == "decisions/why-not";
        var file = slug is "decisions" || whyNot ? null : slug["decisions/".Length..];
        var found = file is not null
            ? Decisions.FirstOrDefault(d => d.File == file)
            : heading is null ? null
            : Anchored(whyNot ? ["declined", "held"] : Statuses).GetValueOrDefault(heading)
                ?? Decisions.FirstOrDefault(d => string.Equals(d.Title, heading, StringComparison.OrdinalIgnoreCase));
        if (found is not null)
        {
            return found.Markdown;
        }
        // A status's heading on the page, as a link to the built ones names it: those decisions, listed. Only one the page
        // writes, which is a status some decision has.
        var status = heading is null ? null : (whyNot ? ["declined", "held"] : Statuses)
            .Where(s => Decisions.Any(d => d.Status == s)).FirstOrDefault(s => Brief.Anchor(Labels[s]) == heading);
        if (file is not null || (heading is not null && status is null))
        {
            throw new CliException($"There's no decision {file ?? heading}. dotnet levee docs decisions lists them.");
        }
        var listed = Decisions.Where(d => status is not null ? d.Status == status : !whyNot || d.Status is "held" or "declined");
        return Files.Lf($"# Decisions\n\nEach is read with `dotnet levee docs decisions/<file>.md`.\n\n"
            + string.Concat(listed.Select(d => $"- `decisions/{d.File}.md`: {d.Title} ({d.Status}{d.Superseded})\n")));
    }

    /// <summary>The order the site's decisions page lists the statuses in, each a heading of its own.</summary>
    private static readonly string[] Statuses = ["open", "built", "held", "declined"];

    /// <summary>Each status's heading on the site's decisions page.</summary>
    private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        ["open"] = "Open", ["built"] = "Built", ["held"] = "Held: the consumer changes", ["declined"] = "Declined",
    };

    /// <summary>
    /// Each decision by the anchor the site's page gives its title: under each status's heading, in the page's order, a title
    /// another heading took first suffixed <c>-1</c>, <c>-2</c>, as github-slugger does, so two decisions of one title (one
    /// superseding the other) open as the site's links do.
    /// </summary>
    private static Dictionary<string, Decision> Anchored(string[] statuses)
    {
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var anchored = new Dictionary<string, Decision>(StringComparer.Ordinal);
        foreach (var status in statuses.Where(s => Decisions.Any(d => d.Status == s)))
        {
            Unique(Labels[status]);
            foreach (var decision in Decisions.Where(d => d.Status == status))
            {
                anchored[Unique(decision.Title)] = decision;
            }
        }
        return anchored;

        string Unique(string heading)
        {
            var anchor = Brief.Anchor(heading);
            var unique = anchor;
            for (var n = 1; !taken.Add(unique); n++)
            {
                unique = $"{anchor}-{n}";
            }
            return unique;
        }
    }

    /// <summary>
    /// Where docs/sidebar.json's <c>moved</c> sends a page that's gone, or a fragment a page no longer has, as the site
    /// redirects it: a slug and heading of the docs (<c>quickstart/#packages</c>), or a URL; null where nothing moved.
    /// </summary>
    private static string? Moved(string slug, string? heading)
    {
        // A decision's file is no page of the site's, so one that's gone is mapped on the decisions page by its file's name.
        if (heading is null && slug.StartsWith("decisions/", StringComparison.Ordinal))
        {
            (slug, heading) = ("decisions", slug["decisions/".Length..]);
        }
        using var sidebar = JsonDocument.Parse(Resource(typeof(Docs).Assembly, "Levee.Cli.sidebar.json"));
        if (!sidebar.RootElement.GetProperty("moved").TryGetProperty(slug, out var moved))
        {
            return null;
        }
        if (heading is not null && moved.TryGetProperty("fragments", out var fragments) && fragments.TryGetProperty(heading, out var fragment))
        {
            return fragment.GetString();
        }
        // A page moved whole keeps the fragment it was linked at, as the site's redirect does.
        return moved.TryGetProperty("to", out var to) && to.GetString() is { Length: > 0 } page
            ? heading is null || page.Contains('#', StringComparison.Ordinal) ? page : $"{page}#{heading}"
            : null;
    }

    private static (string Slug, string? Heading) Parse(string target)
    {
        var t = target.Trim();
        // A URL the site serves: its tree's path, whichever version's.
        if (SiteUrl().Match(t) is { Success: true } url)
        {
            t = url.Groups[1].Value;
        }
        var hash = t.IndexOf('#', StringComparison.Ordinal);
        var (path, heading) = hash < 0 ? (t, null) : (t[..hash], t[(hash + 1)..]);
        while (path.StartsWith("../", StringComparison.Ordinal) || path.StartsWith("./", StringComparison.Ordinal))
        {
            path = path[(path.IndexOf('/', StringComparison.Ordinal) + 1)..];
        }
        path = path.StartsWith("docs/", StringComparison.Ordinal) ? path[5..] : path;
        path = path.TrimEnd('/');
        path = path.EndsWith(".md", StringComparison.Ordinal) ? path[..^3] : path;
        return (path.ToLowerInvariant(), string.IsNullOrEmpty(heading) ? null : heading);
    }

    private static string Rule(string? heading)
    {
        var rules = Explain.Rules();
        var id = heading is null ? null : RuleId().Match(heading) is { Success: true } m ? m.Value.ToUpperInvariant() : null;
        return id is not null && rules.TryGetValue(id, out var section)
            ? section + "\n"
            : throw new CliException("A rule is read with dotnet levee explain LEVEEnnn; dotnet levee explain lists them.");
    }

    private static List<Page> Load()
    {
        var assembly = typeof(Docs).Assembly;
        using var sidebar = JsonDocument.Parse(Resource(assembly, "Levee.Cli.sidebar.json"));
        var slugs = sidebar.RootElement.GetProperty("sections").EnumerateArray()
            .Where(s => Sections.Contains(s.GetProperty("label").GetString()))
            .SelectMany(s => s.GetProperty("pages").EnumerateArray().Select(p => p.GetString()!))
            .Where(s => s != "rules");
        return [.. slugs.Select(slug =>
        {
            var markdown = Clean(Resource(assembly, $"Levee.Cli.docs/{slug}.md"));
            var title = markdown.Split('\n')[0] is var h1 && h1.StartsWith("# ", StringComparison.Ordinal) ? h1[2..] : slug;
            return new Page(slug, title, markdown);
        })];
    }

    private static List<Decision> LoadDecisions()
    {
        const string Prefix = "Levee.Cli.decisions/";
        var assembly = typeof(Docs).Assembly;
        var read = assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(name =>
            {
                var file = name[Prefix.Length..^".md".Length];
                var match = DecisionFile().Match(Resource(assembly, name));
                if (!match.Success)
                {
                    throw new InvalidOperationException($"docs/decisions/{file}.md isn't front matter, a \"# \" title, then its answer.");
                }
                var fields = match.Groups[1].Value.Split('\n').Select(l => l.Split(": ", 2)).Where(f => f.Length == 2).ToDictionary(f => f[0], f => f[1]);
                return (File: file, Title: match.Groups[2].Value, Fields: fields, Body: match.Groups[3].Value.TrimEnd());
            })
            .ToList();
        // Only the later file names the link, so the earlier one is told of it here: read alone, it would answer as if it still held.
        var supersededBy = read.Where(d => d.Fields.ContainsKey("supersedes")).ToLookup(d => d.Fields["supersedes"], d => d.File);
        return [.. read.Select(d =>
        {
            var (status, release) = (d.Fields.GetValueOrDefault("status", "open"), d.Fields.GetValueOrDefault("release", "next"));
            // A decision links its siblings by file alone; read here, each names where it is, as a page's link does.
            var body = Sibling().Replace(d.Body, "](decisions/$1)");
            var when = release == "next" ? "the next release" : release;
            var supersedes = d.Fields.TryGetValue("supersedes", out var earlier) ? $"; supersedes `decisions/{earlier}.md`" : "";
            var superseded = supersededBy[d.File].Any()
                ? $"; {(d.Body.StartsWith("Partly superseded by ", StringComparison.Ordinal) ? "partly " : "")}superseded by "
                    + string.Join(", ", supersededBy[d.File].Select(later => $"`decisions/{later}.md`"))
                : "";
            return new Decision(d.File, d.Title, status,
                $"# {d.Title}\n\n_{Capitalized(status)}, {when}{supersedes}{superseded}._\n\n{body}\n", superseded);
        })];

        static string Capitalized(string status) => string.Concat(status[..1].ToUpperInvariant(), status[1..]);
    }

    private static string Resource(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"{name} isn't embedded in the tool.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>
    /// Without the docs' tooling's markers (a snippet's bounds, a generated page's note), which say nothing to a reader, and with
    /// the tool's own version where a page names it, as the site writes its own.
    /// </summary>
    private static string Clean(string markdown) =>
        OwnTree(Marker().Replace(markdown, "").Replace("levee.cli@<version>", $"levee.cli@{Cli.Version}", StringComparison.Ordinal), Tree);

    /// <summary>
    /// A page's link to main's files on GitHub as <paramref name="tree"/>'s, as the site writes it: main moves on from a release,
    /// and its changelog moves past the notes the release's upgrade reads.
    /// </summary>
    internal static string OwnTree(string markdown, string tree) => MainTree().Replace(markdown, $"https://github.com/rkingon/Levee/$1/{tree}/");

    [GeneratedRegex(@"^<!-- (snippet: [a-z0-9-]+|end-snippet|generated from .*?) -->\n", RegexOptions.Multiline)]
    private static partial Regex Marker();

    [GeneratedRegex(@"^---\n(.*?)\n---\n+# ([^\n]+)\n+(.*)$", RegexOptions.Singleline)]
    private static partial Regex DecisionFile();

    [GeneratedRegex(@"\]\(([a-z0-9-]+\.md(?:#[^)]*)?)\)")]
    private static partial Regex Sibling();

    [GeneratedRegex(@"^(#{1,6}) (.+)$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"^https?://[^/]+/Levee/(?:v/[^/]+/)?(.*)$")]
    private static partial Regex SiteUrl();

    [GeneratedRegex(@"^levee\d{3}", RegexOptions.IgnoreCase)]
    private static partial Regex RuleId();

    [GeneratedRegex(@"https://github\.com/rkingon/Levee/(blob|tree)/main/")]
    private static partial Regex MainTree();
}
