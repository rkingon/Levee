namespace Levee.Docs.Tests;

/// <summary>The repository, and the one way a generated page is held to its code: written when asked, compared otherwise.</summary>
internal static class Repo
{
    public static string Root { get; } = Find();

    public static string Path(params string[] parts) => System.IO.Path.Combine([Root, .. parts]);

    public static string Read(string relative) => File.ReadAllText(Path(relative)).ReplaceLineEndings("\n");

    /// <summary>Set, the pages are written from the code instead of compared with it.</summary>
    public static bool Writing => Environment.GetEnvironmentVariable("LEVEE_DOCS_WRITE") == "1";

    public const string Rewrite = "LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it";

    /// <summary>A whole page, generated: the file is exactly <paramref name="expected"/>.</summary>
    public static void Holds(string relative, string expected)
    {
        if (Writing)
        {
            File.WriteAllText(Path(relative), expected);
            return;
        }
        var actual = File.Exists(Path(relative)) ? Read(relative) : "";
        Assert.True(actual == expected, $"{relative} isn't what the code says: {Rewrite}.\n{FirstDifference(actual, expected)}");
    }

    /// <summary>A block of a hand-written page, generated: what's between its markers is exactly <paramref name="block"/>.</summary>
    public static void HoldsBlock(string relative, string name, string block)
    {
        var text = Read(relative);
        var open = $"<!-- generated: {name} -->\n";
        const string close = "<!-- end-generated -->";
        var start = text.IndexOf(open, StringComparison.Ordinal);
        var end = start < 0 ? -1 : text.IndexOf(close, start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"{relative} has no {open.Trim()} … {close} for {name}.");
        var expected = text[..(start + open.Length)] + block + text[end..];
        if (Writing)
        {
            File.WriteAllText(Path(relative), expected);
            return;
        }
        Assert.True(text == expected, $"{relative}'s {name} isn't what the code says: {Rewrite}.\n{FirstDifference(text, expected)}");
    }

    private static string FirstDifference(string actual, string expected)
    {
        var a = actual.Split('\n');
        var e = expected.Split('\n');
        for (var i = 0; i < Math.Max(a.Length, e.Length); i++)
        {
            var (x, y) = (i < a.Length ? a[i] : "<end>", i < e.Length ? e[i] : "<end>");
            if (x != y)
            {
                return $"Line {i + 1}:\n  committed: {x}\n  generated: {y}";
            }
        }
        return "";
    }

    private static string Find()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(System.IO.Path.Combine(dir!.FullName, "Levee.slnx")))
        {
            dir = dir.Parent;
        }
        return dir.FullName;
    }
}
