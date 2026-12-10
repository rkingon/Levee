using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Levee.Docs.Tests;

/// <summary>
/// The shapes a flaky test took that can be seen in its source: time waited out or raced on the wall clock, and a listener that
/// hears every test running at once. Read from the syntax, so a shape quoted in a string (an analyzer's test input) isn't one.
/// </summary>
internal static class TestShapes
{
    public const string WallClock = "wall-clock";

    public const string Overheard = "overheard";

    /// <summary>
    /// Where a shape stands for now, and why: each must still be found where it's named, so one fixed can't stay excepted.
    /// </summary>
    public static readonly IReadOnlyDictionary<(string Shape, string Path), string> Excepted = new Dictionary<(string, string), string>
    {
        [(WallClock, "tests/Levee.Web.Tests/FragmentSignInTests.cs")] =
            "LeveeLive holds a push to the session's end by DateTimeOffset.UtcNow, not the TimeProvider the session is read by, so a "
            + "render outlasts it only by taking that long; it's a FakeTimeProvider advanced once LeveeLive takes the session's clock.",
        [(Overheard, "tests/Levee.IntegrationTests/Traced.cs")] =
            "It keeps every span, and is read back only by trace (InTrace, LinkedTo).",
    };

    public sealed record Finding(string Shape, string Path, int Line, string Message)
    {
        public override string ToString() => $"{Path}:{Line}: {Message}";
    }

    /// <summary>Every source of every test project, by its path from the repository's root.</summary>
    public static IEnumerable<string> TestSources() =>
        new[] { "tests", "docs/Examples" }.SelectMany(d => Directory.EnumerateFiles(Repo.Path(d), "*.csproj", SearchOption.AllDirectories))
            .Where(p => System.IO.Path.GetFileNameWithoutExtension(p).EndsWith("Tests", StringComparison.Ordinal) && !Built(p))
            .SelectMany(p => Directory.EnumerateFiles(System.IO.Path.GetDirectoryName(p)!, "*.cs", SearchOption.AllDirectories))
            .Where(p => !Built(p))
            .Select(p => System.IO.Path.GetRelativePath(Repo.Root, p).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);

    public static IReadOnlyList<Finding> InRepo() => [.. TestSources().SelectMany(p => Refused(p, Repo.Read(p)))];

    /// <summary>What a source holds, less the shape its path is excepted for.</summary>
    public static IEnumerable<Finding> Refused(string path, string source) => Find(path, source).Where(f => !Excepted.ContainsKey((f.Shape, f.Path)));

    public static IEnumerable<Finding> Find(string path, string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var found = new List<Finding>();
        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Sleep" } sleep }
                    when Rightmost(sleep.Expression) == "Thread":
                    found.Add(At(WallClock, path, node, "Thread.Sleep waits out wall-clock time, so the test passes or fails by how loaded the machine is. "
                        + ClockFix));
                    break;
                case IdentifierNameSyntax { Identifier.ValueText: "Stopwatch" }:
                    found.Add(At(WallClock, path, node, "A Stopwatch races the test against wall-clock time, so it passes or fails by how loaded the machine is. "
                        + ClockFix));
                    break;
                case InvocationExpressionSyntax invoked when Invoked(invoked) is "AddActivityListener" or "SetMeasurementEventCallback"
                    && !ComparesATrace(invoked):
                    found.Add(At(Overheard, path, node, "A listener here hears every test running at once, not only this one: its member compares no TraceId. "
                        + "Fix: hear spans through Traced (Traced.Start() in Levee.Tests; new Traced(), read back by InTrace or LinkedTo, in the "
                        + "integration tests), or keep only what's in the test's own root's trace: Activity.TraceId for a span, "
                        + "Activity.Current?.TraceId for a measurement or an event."));
                    break;
            }
        }
        return found.DistinctBy(f => (f.Shape, f.Line));
    }

    private const string ClockFix = "Fix: where the code under test takes a TimeProvider, give it a FakeTimeProvider and Advance it; otherwise "
        + "wait on what the code signals (a TaskCompletionSource it completes, a condition polled until it holds), never on a span of time.";

    private static bool Built(string path) =>
        path.Replace('\\', '/').Split('/') is var parts && (parts.Contains("bin") || parts.Contains("obj"));

    private static string? Rightmost(ExpressionSyntax expression) => expression switch
    {
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        SimpleNameSyntax name => name.Identifier.ValueText,
        _ => null,
    };

    private static string? Invoked(InvocationExpressionSyntax invocation) => Rightmost(invocation.Expression);

    /// <summary>
    /// Whether the member the listener is registered in compares a trace, which is how a test keeps only its own: a trace read
    /// and never compared keeps nothing out. A filter in another member isn't seen, so it's written where the listener is.
    /// </summary>
    private static bool ComparesATrace(SyntaxNode registered) =>
        (registered.Ancestors().FirstOrDefault(a => a is MemberDeclarationSyntax and not BaseTypeDeclarationSyntax) ?? registered)
            .DescendantNodes().Any(n => n switch
            {
                BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression) =>
                    NamesATrace(binary.Left) || NamesATrace(binary.Right),
                InvocationExpressionSyntax call when Invoked(call) is "Equals" or "Contains" => NamesATrace(call),
                IsPatternExpressionSyntax pattern => NamesATrace(pattern),
                _ => false,
            });

    private static bool NamesATrace(SyntaxNode node) =>
        node.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Any(n => n.Identifier.ValueText is "TraceId" or "ActivityTraceId");

    private static Finding At(string shape, string path, SyntaxNode node, string message) =>
        new(shape, path, node.GetLocation().GetLineSpan().StartLinePosition.Line + 1, message);
}
