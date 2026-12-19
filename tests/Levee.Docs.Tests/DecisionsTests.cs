using System.Text.RegularExpressions;

namespace Levee.Docs.Tests;

/// <summary>
/// A decision a later one supersedes says so itself, first: only the later file's <c>supersedes:</c> names the link, and an
/// earlier record read alone (an agent's <c>dotnet levee docs decisions/…</c>, the why-not page's answer) would otherwise give
/// its advice as if it still held. Its status stays what it was; a partial supersession says what still holds.
/// </summary>
public sealed partial class DecisionsTests
{
    [Fact]
    public void Every_superseded_decision_opens_with_what_superseded_it()
    {
        var files = Directory.GetFiles(Repo.Path("docs", "decisions"), "*.md")
            .ToDictionary(f => System.IO.Path.GetFileNameWithoutExtension(f), f => File.ReadAllText(f).ReplaceLineEndings("\n"));

        Assert.Empty(Problems(files));
    }

    [Fact]
    public void A_lead_is_refused_missing_naming_another_with_nothing_left_after_partly_or_on_a_decision_nothing_supersedes()
    {
        const string Later = "---\nstatus: built\nsupersedes: old\n---\n\n# New\n\nBuilt.\n";

        Assert.Empty(Problems(Files(Later, "Superseded by [New](new.md).")));
        Assert.Empty(Problems(Files(Later, "Superseded by [New](new.md), built in 0.11.0.")));
        Assert.Empty(Problems(Files(Later, "Partly superseded by [New](new.md): each send is still recorded.")));

        Assert.Equal(["docs/decisions/old.md: new supersedes it, so its answer opens with `Superseded by [<its title>](new.md)`, or "
            + "`Partly superseded by [<its title>](new.md): <what still holds>`."], Problems(Files(Later, "Held: the old answer.")));
        Assert.Equal(["docs/decisions/old.md: its lead names other.md, which doesn't supersede it: new does."],
            Problems(Files(Later, "Superseded by [Other](other.md).")));
        Assert.All(["Partly superseded by [New](new.md):", "Partly superseded by [New](new.md).", "Partly superseded by [New](new.md):\t",
            "Partly superseded by [New](new.md):\n \nEach send is still recorded."], lead => Assert.Equal(
                ["docs/decisions/old.md: its lead says it's partly superseded and not what still holds."], Problems(Files(Later, lead))));
        Assert.Equal(["docs/decisions/old.md: its lead names new.md, which doesn't supersede it: no decision does."],
            Problems(Files(Later.Replace("supersedes: old\n", "", StringComparison.Ordinal), "Superseded by [New](new.md).")));

        static Dictionary<string, string> Files(string later, string lead) => new()
        {
            ["new"] = later,
            ["old"] = $"---\nstatus: held\nrelease: 0.8.0\n---\n\n# Old\n\n{lead}\n\n**Why:** a reason.\n",
        };
    }

    private static List<string> Problems(IReadOnlyDictionary<string, string> files)
    {
        var parsed = files.ToDictionary(f => f.Key, f => DecisionFile().Match(f.Value) is { Success: true } m
            ? (Supersedes: Supersedes().Match(m.Groups[1].Value) is { Success: true } s ? s.Groups[1].Value : null,
                Lead: Paragraph().Split(m.Groups[2].Value, 2)[0])
            : throw new InvalidOperationException($"docs/decisions/{f.Key}.md isn't front matter, a title, then its answer."));
        var supersededBy = parsed.Where(d => d.Value.Supersedes is not null).ToLookup(d => d.Value.Supersedes!, d => d.Key);
        var problems = new List<string>();
        foreach (var (file, (_, lead)) in parsed.OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            var later = supersededBy[file].ToList();
            var named = Lead().Match(lead);
            if (!named.Success)
            {
                if (later.Count > 0)
                {
                    problems.Add($"docs/decisions/{file}.md: {later[0]} supersedes it, so its answer opens with `Superseded by [<its title>]({later[0]}.md)`, "
                        + $"or `Partly superseded by [<its title>]({later[0]}.md): <what still holds>`.");
                }
                continue;
            }
            var successor = named.Groups[2].Value;
            if (!later.Contains(successor))
            {
                problems.Add($"docs/decisions/{file}.md: its lead names {successor}.md, which doesn't supersede it: "
                    + (later.Count > 0 ? $"{string.Join(", ", later)} does." : "no decision does."));
            }
            else if (named.Groups[1].Value == "Partly superseded" && !Remainder().IsMatch(named.Groups[3].Value))
            {
                problems.Add($"docs/decisions/{file}.md: its lead says it's partly superseded and not what still holds.");
            }
        }
        return problems;
    }

    [GeneratedRegex(@"^---\n(.*?)\n---\n+# [^\n]+\n+(.*)$", RegexOptions.Singleline)]
    private static partial Regex DecisionFile();

    // A paragraph ends at a line with nothing on it but whitespace, as Markdown reads it.
    [GeneratedRegex(@"\n[ \t]*\n")]
    private static partial Regex Paragraph();

    // What still holds, said after the link: a colon, then something.
    [GeneratedRegex(@"^:\s+\S")]
    private static partial Regex Remainder();

    [GeneratedRegex(@"^supersedes: (\S+)$", RegexOptions.Multiline)]
    private static partial Regex Supersedes();

    [GeneratedRegex(@"^(Partly superseded|Superseded) by \[[^\]]+\]\(([a-z0-9-]+)\.md\)(.*)$", RegexOptions.Singleline)]
    private static partial Regex Lead();
}
