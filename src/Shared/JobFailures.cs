using System.Reflection;
using System.Text.RegularExpressions;

namespace Levee;

/// <summary>
/// What a job of Levee's tells Oxbow when its operation fails, and the one way it's read back for a person: compiled into
/// Levee.Oxbow, which writes it, and the tool, whose dev collector shows it. Only the code and the trace are told, never a
/// message, since a failure's message is whatever the handler wrote.
/// </summary>
internal static partial class JobFailures
{
    /// <summary>What Oxbow records as the attempt's error, after the exception's type: <c>&lt;code&gt;</c> or <c>&lt;code&gt; (trace &lt;id&gt;)</c>.</summary>
    public static string Told(string code, string? trace) => trace is null ? code : $"{code} (trace {trace})";

    // Oxbow's two are public and sealed, so a process can throw one with any message: only Levee's own codes are believed.
    private static readonly string[] Ends = ["JobCancelException", "JobRetryException", "OperationUnavailableException"];

    private static readonly HashSet<string> Levees = [.. typeof(LeveeErrors).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!)];

    /// <summary>
    /// An attempt's recorded error as a person may see it: how it ended, by the forms Oxbow itself writes; the exception's
    /// type; and the code and trace only where they're Levee's own after one of its ends. Never the message: whatever a
    /// handler, a process or a library wrote stays in the row, and an app's own refusal code is read from the attempt's call.
    /// </summary>
    public static Failure Read(string? error)
    {
        if (error is null)
        {
            return new(Ended.Threw, null, null, null);
        }
        if (error == "Stuck job rescued by Oxbow's rescuer.")
        {
            return new(Ended.Rescued, null, null, null);
        }
        if (error.StartsWith("TimeoutException: Job timed out after ", StringComparison.Ordinal))
        {
            return new(Ended.TimedOut, null, null, null);
        }
        if (error == "JobCancelledException: Job was cancelled remotely.")
        {
            return new(Ended.Cancelled, null, null, null);
        }
        var type = error.IndexOf(": ", StringComparison.Ordinal) is var at and > 0 && Identifier().IsMatch(error[..at]) ? error[..at] : null;
        return Recorded().Match(error) is { Success: true } told && Ends.Contains(told.Groups["end"].Value, StringComparer.Ordinal)
            && Levees.Contains(told.Groups["code"].Value)
            ? new(Ended.Threw, type, told.Groups["code"].Value, told.Groups["trace"].Success ? told.Groups["trace"].Value : null)
            : new(Ended.Threw, type, null, null);
    }

    internal enum Ended
    {
        Threw,
        Rescued,
        TimedOut,
        Cancelled,
    }

    internal sealed record Failure(Ended End, string? Exception, string? Code, string? Trace);

    [GeneratedRegex(@"^(?<end>[A-Za-z]+): (?<code>[a-z][a-z0-9_]*(?:\.[a-z][a-z0-9_]*)*)(?: \(trace (?<trace>[0-9a-f]{32})\))?$", RegexOptions.CultureInvariant)]
    private static partial Regex Recorded();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();
}
