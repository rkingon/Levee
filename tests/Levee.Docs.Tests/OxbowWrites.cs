using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Levee.Docs.Tests;

/// <summary>
/// SQL of Levee's that writes Oxbow's queue by hand: a row of its job table inserted, updated or deleted, or a notification on
/// one of its channels named. Oxbow's own functions (<c>job_insert</c>, <c>job_cancel</c>, <c>job_retry</c>) do both as its
/// client does, so Levee's SQL calls them instead and goes on working as Oxbow changes what a write means. Read from every
/// string of the packages' source, a hole as it's written; the analyzers name the channels to refuse them, so they aren't read.
/// </summary>
internal static partial class OxbowWrites
{
    public const string Channel = "oxbow-channel";

    public const string Write = "oxbow-write";

    /// <summary>
    /// What stands for now, by its path and how its statement begins, and why: each must still be found there, exactly once, so
    /// one fixed can't stay excepted.
    /// </summary>
    public static readonly IReadOnlyDictionary<(string Path, string Statement), string> Excepted = new Dictionary<(string, string), string>
    {
        [("src/Levee.Oxbow/JobsRole.cs", "update {table} set metadata")] =
            "A job queued before 0.0.1-alpha.5 is stamped, as it first runs, with who its envelope names: a key of Levee's own in its "
            + "metadata, which no function of Oxbow's writes.",
        [("src/Levee.EntityFrameworkCore/LeveeSchema.Membership.cs", "update {table} set declared_roles")] =
            "Levee's membership tables, which the hole's name alone can't tell from a job table.",
    };

    public sealed record Finding(string Shape, string Path, int Line, string Statement)
    {
        public override string ToString() => $"{Path}:{Line}: {Statement}: " + (Shape == Channel
            ? "names one of Oxbow's channels, whose notifications its workers act on. Fix: call Oxbow's function for the change "
              + "(public.<prefix>job_insert, job_cancel or job_retry), which notifies as its client does, in the caller's transaction."
            : "writes Oxbow's job table by hand. Fix: call Oxbow's function for the change (public.<prefix>job_insert(kind, args, "
              + "max_attempts, queue), job_cancel(id), job_retry(id)), or ask Oxbow for one where it has none.");
    }

    /// <summary>Every source of every package, by its path from the repository's root, the analyzers' left out.</summary>
    public static IEnumerable<string> Sources() =>
        Directory.EnumerateFiles(Repo.Path("src"), "*.cs", SearchOption.AllDirectories)
            .Select(p => System.IO.Path.GetRelativePath(Repo.Root, p).Replace('\\', '/'))
            .Where(p => p.Split('/') is var parts && !parts.Contains("bin") && !parts.Contains("obj") && parts[1] != "Levee.Analyzers")
            .Order(StringComparer.Ordinal);

    public static IReadOnlyList<Finding> InRepo() => [.. Sources().SelectMany(p => Find(p, Repo.Read(p))).Where(f => !IsExcepted(f))];

    public static bool IsExcepted(Finding finding) =>
        Excepted.Keys.Any(e => e.Path == finding.Path && finding.Statement.StartsWith(e.Statement, StringComparison.Ordinal));

    public static IEnumerable<Finding> Find(string path, string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        foreach (var text in root.DescendantNodes().Where(n => n is InterpolatedStringExpressionSyntax
            || (n is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression) && n.Parent is not InterpolationSyntax)))
        {
            if (text.Ancestors().Any(a => a is InterpolatedStringExpressionSyntax))
            {
                continue;
            }
            var sql = SqlComment().Replace(text.ToString(), m => new string('\n', m.Value.Count(c => c == '\n')));
            var first = text.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            int Line(Match m) => first + sql[..m.Index].Count(c => c == '\n');
            foreach (Match m in Channels().Matches(sql))
            {
                yield return new(Channel, path, Line(m), m.Value);
            }
            foreach (Match m in Writes().Matches(sql))
            {
                yield return new(Write, path, Line(m), Regex.Replace(m.Value, @"\s+", " "));
            }
            foreach (Match m in FormattedWrites().Matches(sql))
            {
                yield return new(Write, path, Line(m), Regex.Replace(m.Value, @"\s+", " "));
            }
        }
    }

    [GeneratedRegex(@"--[^\n]*")]
    private static partial Regex SqlComment();

    /// <summary>A channel of Oxbow's at any prefix, written in or put in by a hole: <c>{prefix}control</c>, <c>{oxbow.TablePrefix}insert</c>, <c>oxbow_sequence</c>.</summary>
    [GeneratedRegex(@"(?:prefix\}+|oxbow_)(?:control|insert|sequence|leadership)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Channels();

    /// <summary>
    /// A statement writing the job table as Levee's SQL names it: Oxbow's at its prefix, or a hole holding it, and a few words of
    /// what it does.
    /// </summary>
    [GeneratedRegex(@"\b(?:insert\s+into|update|delete\s+from)\s+(?:only\s+)?(?:public\.)?(?:\{+prefix\}+job|oxbow_job|\{(?:job|jobs|table|table\.Name)\})(?![\w{])(?:\s+\w+)?(?:\s+[\w.]+)?",
        RegexOptions.IgnoreCase)]
    private static partial Regex Writes();

    /// <summary>One of the job table's writes put together in SQL: <c>format('insert into %s ...', p_jobs)</c>.</summary>
    [GeneratedRegex(@"format\('\s*(?:insert\s+into|update|delete\s+from)\s+%s\b[^']*'\s*,\s*p_jobs\b", RegexOptions.IgnoreCase)]
    private static partial Regex FormattedWrites();
}
