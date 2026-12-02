using System.Text;

namespace Levee.Cli.Tests;

/// <summary>
/// The commands docs/quickstart.md says to run, read from each shell block under a <c>&lt;!-- runs: quickstart --&gt;</c>
/// line: what <see cref="ScaffoldOneLineTests"/> runs, so the page can't say a line that doesn't work.
/// </summary>
internal static class Quickstart
{
    private const string Marker = "<!-- runs: quickstart -->";

    public static IReadOnlyList<string[]> Commands(string repoRoot) =>
        Parse(File.ReadAllText(Path.Combine(repoRoot, "docs", "quickstart.md")).ReplaceLineEndings("\n"));

    public static IReadOnlyList<string[]> Parse(string page)
    {
        var lines = page.Split('\n');
        List<string[]> commands = [];
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i] != Marker)
            {
                continue;
            }
            Assert.True(i + 1 < lines.Length && lines[i + 1] == "```sh", $"docs/quickstart.md's {Marker} on line {i + 1} isn't followed by a ```sh block.");
            var command = new StringBuilder();
            for (i += 2; lines[i] != "```"; i++)
            {
                var line = Uncommented(lines[i]).TrimEnd();
                if (line.EndsWith('\\'))
                {
                    command.Append(line[..^1]).Append(' ');
                    continue;
                }
                command.Append(line);
                if (Words(command.ToString()) is { Length: > 0 } words)
                {
                    commands.Add(words);
                }
                command.Clear();
            }
        }
        Assert.NotEmpty(commands);
        return commands;
    }

    /// <summary>What a step is named in the test's plan, and found by among what the commands said.</summary>
    public static string Line(string[] command) => string.Join(' ', command);

    public static TimeSpan Limit(string[] command) => command switch
    {
        ["dnx", ..] => TimeSpan.FromMinutes(10),
        ["dotnet", "test", ..] or ["dotnet", "levee", "check", ..] => TimeSpan.FromMinutes(10),
        ["dotnet", "levee", "catalog" or "diff", ..] => TimeSpan.FromMinutes(4),
        // Read from the tool itself, building nothing.
        ["dotnet", "levee", "brief" or "docs" or "explain", ..] => TimeSpan.FromMinutes(1),
        _ => TimeSpan.FromMinutes(2),
    };

    // A # starts a comment where a shell's would: outside quotes, at a word's start.
    private static string Uncommented(string line)
    {
        char? quote = null;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote is not null)
            {
                quote = c == quote ? null : quote;
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1])))
            {
                return line[..i];
            }
        }
        return line;
    }

    private static string[] Words(string command)
    {
        List<string> words = [];
        var word = new StringBuilder();
        var inWord = false;
        char? quote = null;
        foreach (var c in command)
        {
            if (quote is not null)
            {
                if (c == quote)
                {
                    quote = null;
                }
                else
                {
                    word.Append(c);
                }
            }
            else if (c is '"' or '\'')
            {
                (quote, inWord) = (c, true);
            }
            else if (char.IsWhiteSpace(c))
            {
                if (inWord)
                {
                    words.Add(word.ToString());
                    word.Clear();
                    inWord = false;
                }
            }
            else
            {
                Assert.False(c is '|' or '&' or ';' or '>' or '<' or '$' or '`' or '\\',
                    $"The quickstart's '{command.Trim()}' uses a shell's syntax ('{c}') this test doesn't run. Fix: one plain command per line.");
                word.Append(c);
                inWord = true;
            }
        }
        if (inWord)
        {
            words.Add(word.ToString());
        }
        return [.. words];
    }
}

public sealed class QuickstartTests
{
    [Fact]
    public void A_marked_block_is_its_commands_comments_dropped_continuations_joined_quotes_kept_as_one_word()
    {
        var commands = Quickstart.Parse("""
            ```sh
            dotnet levee unmarked
            ```

            <!-- runs: quickstart -->
            ```sh
            dnx levee.cli --prerelease new Acme.Billing   # the app
            cd Acme.Billing

            dotnet levee generate operation notes.create CreateNote --summary "Writes a note #1." \
                --errors notes.too_long
            ```
            """.ReplaceLineEndings("\n"));

        Assert.Equal([
            ["dnx", "levee.cli", "--prerelease", "new", "Acme.Billing"],
            ["cd", "Acme.Billing"],
            ["dotnet", "levee", "generate", "operation", "notes.create", "CreateNote", "--summary", "Writes a note #1.", "--errors", "notes.too_long"],
        ], commands);
    }

    [Fact]
    public void The_quickstart_opens_with_its_one_line_and_runs_inside_the_app_it_writes()
    {
        var commands = Quickstart.Commands(RepoRoot());

        Assert.Equal(["dnx", "levee.cli", "--prerelease", "new", "Acme.Billing"], commands[0]);
        Assert.Equal(["cd", "Acme.Billing"], commands[1]);
        Assert.All(commands.Skip(2), c => Assert.Equal("dotnet", c[0]));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Levee.slnx")))
        {
            dir = dir.Parent;
        }
        return dir.FullName;
    }
}
