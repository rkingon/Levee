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

    public sealed record Page(string Slug, string Title, string Markdown);

    public static IReadOnlyList<Page> Pages { get; } = Load();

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
    public static string Read(string target)
    {
        var (slug, heading) = Parse(target);
        if (slug == "rules")
        {
            return Rule(heading);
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
            heading as written, or its anchor). A link in a page (`jobs.md#steps`, `../web.md#failures-and-422`) reads the
            same way. A rule is `dotnet levee explain LEVEEnnn`. Each page, then its sections:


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

    private static string Resource(System.Reflection.Assembly assembly, string name)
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
    private static string Clean(string markdown) => Marker().Replace(markdown, "").Replace("levee.cli@<version>", $"levee.cli@{Cli.Version}", StringComparison.Ordinal);

    [GeneratedRegex(@"^<!-- (snippet: [a-z0-9-]+|end-snippet|generated from .*?) -->\n", RegexOptions.Multiline)]
    private static partial Regex Marker();

    [GeneratedRegex(@"^(#{1,6}) (.+)$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"^https?://[^/]+/Levee/(?:v/[^/]+/)?(.*)$")]
    private static partial Regex SiteUrl();

    [GeneratedRegex(@"^levee\d{3}", RegexOptions.IgnoreCase)]
    private static partial Regex RuleId();
}
