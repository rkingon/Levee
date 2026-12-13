using System.Text.Json;
using System.Text.RegularExpressions;
using Levee.Cli;

namespace Levee.Cli.Tests;

/// <summary>
/// Every need the brief indexes has a guide's heading of its own, whose own text shows the shape an agent writes, compiled,
/// and tells whoever reviews it what's held and what the app decides (docs/contributing.md, "A need's section").
/// </summary>
public sealed partial class GuidesTests
{
    private const string Fix = "(docs/contributing.md#a-needs-section)";

    /// <summary>The sidebar's Guides, by slug.</summary>
    private static HashSet<string> Guides()
    {
        using var sidebar = JsonDocument.Parse(File.ReadAllText(Path.Combine(BriefTests.Repo, "docs", "sidebar.json")));
        return sidebar.RootElement.GetProperty("sections").EnumerateArray()
            .Single(s => s.TryGetProperty("guides", out var g) && g.GetBoolean())
            .GetProperty("pages").EnumerateArray().Select(p => p.GetString()!).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Each snippet a project of docs/Examples compiles as the right shape: a wrong shape's isn't one to write.</summary>
    private static HashSet<string> Compiled()
    {
        var examples = Path.Combine(BriefTests.Repo, "docs", "Examples");
        string[] skipped = ["bin", "obj", "node_modules", "wwwroot", "Wrong"];
        return Directory.EnumerateFiles(examples, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f) is ".cs" or ".razor" or ".ts")
            .Where(f => !Path.GetRelativePath(examples, f).Split(Path.DirectorySeparatorChar).Any(skipped.Contains))
            .SelectMany(f => Begin().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string? Page(string slug)
    {
        var path = Path.Combine(BriefTests.Repo, "docs", slug + ".md");
        return File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : null;
    }

    [Fact]
    public void Every_need_has_a_guide_heading_of_its_own_showing_its_compiled_shape_and_what_a_reviewer_needs()
    {
        Assert.Empty(Problems(Brief.Shapes(Brief.Types()), Page, Guides(), Compiled()));
    }

    [Fact]
    public void A_need_with_no_guide_a_heading_two_share_and_a_section_without_its_shape_or_its_note_all_fail()
    {
        const string Note = "**Held:** what refuses it.\n**You decide:** what's the app's.\n";
        var pages = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["g"] = $"""
                # G

                ## Whole

                <!-- snippet: right -->

                {Note}
                ## Shared

                <!-- snippet: right -->

                {Note}
                ## Wrong

                <!-- snippet: wrong -->

                {Note}
                ## Bare

                <!-- snippet: right -->

                ## Parent

                ### Child

                <!-- snippet: right -->

                {Note}
                ## Half

                <!-- snippet: right -->

                **Held:** what refuses it. **You decide:**

                ## Command

                ```sh
                dotnet levee catalog
                ```

                {Note}
                ## Command unshown

                <!-- snippet: right -->

                {Note}
                ## Trailed

                <!-- snippet: right -->

                {Note}
                More prose, which a reviewer would read as the note's.

                ## Parted

                <!-- snippet: right -->

                **Held:** what refuses it.

                **You decide:** what's the app's.
                """,
        };
        Brief.Shape Shape(string need, string doc, string type = "IShape") => new(need, type, "A shape.", doc, $"`{type}`");

        var problems = Problems(
            [
                Shape("Written", "docs/g.md#Whole"),
                Shape("Ruled", "LEVEE001"),
                Shape("Started", "docs/s.md#Whole"),
                Shape("Paged", "docs/g.md"),
                Shape("One", "docs/g.md#Shared"),
                Shape("Two", "docs/g.md#Shared"),
                Shape("Refused", "docs/g.md#Wrong"),
                Shape("Unnoted", "docs/g.md#Bare"),
                Shape("Nested", "docs/g.md#Parent"),
                Shape("Halved", "docs/g.md#Half"),
                Shape("Run", "docs/g.md#Command", "dotnet levee catalog"),
                Shape("Unrun", "docs/g.md#Command unshown", "dotnet levee diff"),
                Shape("Missing", "docs/g.md#Nowhere"),
                Shape("Trailed", "docs/g.md#Trailed"),
                Shape("Parted", "docs/g.md#Parted"),
            ],
            slug => pages.GetValueOrDefault(slug),
            new HashSet<string>(StringComparer.Ordinal) { "g" },
            new HashSet<string>(StringComparer.Ordinal) { "right" });

        Assert.Equal(13, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("Ruled: no shape of it names a guide's heading (LEVEE001)", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Started: no shape of it names a guide's heading (docs/s.md#Whole)", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Paged: IShape names the whole of docs/g.md", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("docs/g.md#shared is the heading of 2 needs (One, Two)", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Refused: docs/g.md#Wrong shows no compiled shape", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Unnoted: docs/g.md#Bare doesn't end with what's held", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Nested: docs/g.md#Parent shows no compiled shape", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Nested: docs/g.md#Parent doesn't end with what's held", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Halved: docs/g.md#Half doesn't end with what's held", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Unrun: docs/g.md#Command unshown shows no compiled shape", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Missing: docs/g.md#Nowhere is no heading", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Trailed: docs/g.md#Trailed doesn't end with what's held", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Parted: docs/g.md#Parted doesn't end with what's held", StringComparison.Ordinal));
    }

    private static List<string> Problems(IEnumerable<Brief.Shape> shapes, Func<string, string?> page, HashSet<string> guides,
        HashSet<string> compiled)
    {
        var problems = new List<string>();
        var headings = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var need in Brief.Needs(shapes))
        {
            var named = false;
            foreach (var shape in need)
            {
                if (Brief.IsRule(shape.Doc) || Guide(shape.Doc, guides) is not var (slug, heading))
                {
                    continue;
                }
                named = true;
                if (heading is null)
                {
                    problems.Add($"{need.Key}: {shape.Type} names the whole of docs/{slug}.md. Fix: name the heading that shows it {Fix}.");
                    continue;
                }
                var at = $"docs/{slug}.md#{heading}";
                var anchor = Brief.Anchor(heading);
                var key = $"docs/{slug}.md#{anchor}";
                if (!headings.TryGetValue(key, out var needs))
                {
                    headings[key] = needs = new SortedSet<string>(StringComparer.Ordinal);
                }
                needs.Add(need.Key);
                if (Own(page(slug) ?? "", anchor) is not { } body)
                {
                    problems.Add($"{need.Key}: {at} is no heading. Fix: name one docs/{slug}.md has.");
                    continue;
                }
                // A command's shape is the command run; what it writes may be shown beside it.
                var shown = shape.Type.StartsWith("dotnet levee ", StringComparison.Ordinal)
                    ? Shell().Matches(body).Any(m => m.Groups[1].Value.Contains(shape.Type, StringComparison.Ordinal))
                    : Marker().Matches(body).Any(m => compiled.Contains(m.Groups[1].Value));
                if (!shown)
                {
                    problems.Add($"{need.Key}: {at} shows no compiled shape in its own text, above any heading under it. "
                        + $"Fix: a <!-- snippet: name --> of docs/Examples outside Wrong/, or for a command, a sh block running it {Fix}.");
                }
                if (!Noted(body))
                {
                    problems.Add($"{need.Key}: {at} doesn't end with what's held and what the app decides. "
                        + $"Fix: a paragraph \"**Held:** <what refuses the wrong shape>. **You decide:** <what's the app's>.\" {Fix}.");
                }
            }
            if (!named)
            {
                problems.Add($"{need.Key}: no shape of it names a guide's heading ({string.Join(", ", need.Select(s => s.Doc))}). "
                    + $"Fix: point a shape's Doc at the guide section showing it {Fix}.");
            }
        }
        problems.AddRange(headings.Where(h => h.Value.Count > 1).Select(h =>
            $"{h.Key} is the heading of {h.Value.Count} needs ({string.Join(", ", h.Value)}). Fix: a heading for each {Fix}."));
        return problems;
    }

    /// <summary>A doc on a guide, as its slug and heading; null when it names another page.</summary>
    private static (string Slug, string? Heading)? Guide(string doc, HashSet<string> guides)
    {
        var hash = doc.IndexOf('#', StringComparison.Ordinal);
        var path = hash < 0 ? doc : doc[..hash];
        if (!path.StartsWith("docs/", StringComparison.Ordinal) || !path.EndsWith(".md", StringComparison.Ordinal))
        {
            return null;
        }
        var slug = path["docs/".Length..^".md".Length];
        return guides.Contains(slug) ? (slug, hash < 0 ? null : doc[(hash + 1)..]) : null;
    }

    /// <summary>
    /// The note is the section's last paragraph, both halves said: anything after it would be read as the reviewer's, and a
    /// half left empty says nothing.
    /// </summary>
    private static bool Noted(string body)
    {
        var last = body.TrimEnd().Split("\n\n").Last().Trim();
        return Note().Match(last) is { Success: true } note
            && new[] { note.Groups["held"].Value, note.Groups["decide"].Value }.All(half => half.Any(char.IsLetter)
                && !half.Contains("<!--", StringComparison.Ordinal) && !half.Contains("```", StringComparison.Ordinal));
    }

    /// <summary>A section's own text: under its heading, up to the next heading of any level.</summary>
    private static string? Own(string markdown, string anchor)
    {
        var all = Docs.Headings(markdown).ToList();
        var at = all.FindIndex(h => Brief.Anchor(h.Text) == anchor);
        if (at < 0)
        {
            return null;
        }
        var lines = markdown.Split('\n');
        var end = at + 1 < all.Count ? all[at + 1].Line : lines.Length;
        return string.Join('\n', lines[(all[at].Line + 1)..end]);
    }

    [GeneratedRegex(@"begin-snippet: ([a-z0-9-]+)")]
    private static partial Regex Begin();

    [GeneratedRegex(@"^<!-- snippet: ([a-z0-9-]+) -->$", RegexOptions.Multiline)]
    private static partial Regex Marker();

    [GeneratedRegex(@"^```(?:sh|shell|bash)\n([\s\S]*?)^```", RegexOptions.Multiline)]
    private static partial Regex Shell();

    [GeneratedRegex(@"^\*\*Held:\*\*\s+(?<held>[\s\S]+?)\s+\*\*You decide:\*\*\s+(?<decide>[\s\S]+)$")]
    private static partial Regex Note();
}
