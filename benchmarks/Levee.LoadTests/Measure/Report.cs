using System.Globalization;
using System.Text;

namespace Levee.LoadTests;

/// <summary>A scenario's results as markdown: what ran it, then its tables, printed and kept as a file.</summary>
internal sealed class Report(string title)
{
    private readonly StringBuilder _text = new StringBuilder().Append("# ").AppendLine(title).AppendLine();

    public Report Line(string line)
    {
        _text.AppendLine(line);
        return this;
    }

    public Report Heading(string heading)
    {
        _text.AppendLine().Append("## ").AppendLine(heading).AppendLine();
        return this;
    }

    public Report Table(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows, int textColumns = 1)
    {
        _text.Append(Markdown.Table(headers, rows, textColumns)).AppendLine();
        return this;
    }

    public Report Code(string text)
    {
        _text.AppendLine("```").AppendLine(text.TrimEnd()).AppendLine("```").AppendLine();
        return this;
    }

    public override string ToString() => _text.ToString();

    /// <summary>Printed, and written as <c>&lt;scenario&gt;-&lt;utc&gt;.md</c> under <paramref name="directory"/>; its path.</summary>
    public async Task<string> WriteAsync(string directory, string scenario, DateTimeOffset at)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{scenario}-{at.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.md");
        await File.WriteAllTextAsync(path, ToString());
        Console.WriteLine(ToString());
        return path;
    }
}

internal static class Markdown
{
    /// <summary>
    /// A table whose first <paramref name="textColumns"/> columns are left-aligned and the rest, the numbers, right-aligned;
    /// a pipe in a cell is escaped so it can't split the row.
    /// </summary>
    public static string Table(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows, int textColumns = 1)
    {
        var text = new StringBuilder();
        text.Append("| ").AppendJoin(" | ", headers.Select(Cell)).AppendLine(" |");
        text.Append('|').AppendJoin('|', headers.Select((_, i) => i < textColumns ? "---" : "---:")).AppendLine("|");
        foreach (var row in rows)
        {
            if (row.Count != headers.Count)
            {
                throw new ArgumentException($"A row has {row.Count} cells for {headers.Count} columns.", nameof(rows));
            }
            text.Append("| ").AppendJoin(" | ", row.Select(Cell)).AppendLine(" |");
        }
        return text.ToString();
    }

    private static string Cell(string value) => value.Replace("|", "\\|", StringComparison.Ordinal).ReplaceLineEndings(" ");

    /// <summary>A latency as the microbenchmarks' page writes one: µs under a millisecond, ms under a second.</summary>
    public static string Latency(TimeSpan span) => span.TotalMilliseconds switch
    {
        < 1 => string.Create(CultureInfo.InvariantCulture, $"{span.TotalMicroseconds:0.0} µs"),
        < 1000 => string.Create(CultureInfo.InvariantCulture, $"{span.TotalMilliseconds:0.00} ms"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{span.TotalSeconds:0.00} s"),
    };

    public static string Number(double value) => value.ToString(value >= 100 ? "N0" : "N1", CultureInfo.InvariantCulture);

    public static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Bytes(long bytes) => bytes switch
    {
        < 1 << 20 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.0} KB"),
        < 1 << 30 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1048576.0:0.0} MB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1073741824.0:0.00} GB"),
    };

    /// <summary>The columns every timed table shares, for one summary.</summary>
    public static IReadOnlyList<string> Timed(Summary s) =>
        [Number(s.OkPerSecond), Latency(s.P50), Latency(s.P99), Latency(s.Max), Number((long)s.Ok), s.ErrorText];

    public static readonly IReadOnlyList<string> TimedHeaders = ["ok/s", "p50", "p99", "max", "ok", "errors"];
}
